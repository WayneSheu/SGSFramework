using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenAI;
using Polly;
using Polly.Retry;
using Polly.Timeout;

namespace SGSFramework.Core.Ai.Pipeline;

/// <summary>
/// 第四層：送出前遮罩個資與憑證（<see cref="PiiMaskingRules"/>）。只改寫文字與工具回傳內容；圖片等其他內容原樣傳遞。
/// 命中數只記錄類別計數，不記錄原值或 Prompt。
/// </summary>
public sealed class PiiMaskingChatClient(IChatClient inner, IOptionsMonitor<AiGatewayOptions> options, ILogger<PiiMaskingChatClient> logger)
    : DelegatingChatClient(inner)
{
    // 行程啟動時產生，僅存在記憶體：佔位符無法跨行程比對或反推
    private static readonly byte[] HmacKey = RandomNumberGenerator.GetBytes(32);

    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null, CancellationToken cancellationToken = default) =>
        base.GetResponseAsync(Mask(messages, chatOptions.GetAiTrace()), chatOptions, cancellationToken);

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null, CancellationToken cancellationToken = default) =>
        base.GetStreamingResponseAsync(Mask(messages, chatOptions.GetAiTrace()), chatOptions, cancellationToken);

    private IEnumerable<ChatMessage> Mask(IEnumerable<ChatMessage> messages, AiCallTrace? trace)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (!options.CurrentValue.MaskPii) return messages;

        var started = trace?.Start();
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var result = new List<ChatMessage>();
        foreach (var m in messages)
        {
            var contents = new List<AIContent>(m.Contents.Count);
            foreach (var c in m.Contents)
            {
                if (c is TextContent t)
                {
                    var masked = PiiMaskingRules.Mask(t.Text, HmacKey);
                    foreach (var (kind, n) in masked.Counts) counts[kind] = counts.GetValueOrDefault(kind) + n;
                    contents.Add(new TextContent(masked.Text));
                }
                else if (c is FunctionResultContent r)
                {
                    var masked = PiiMaskingRules.Mask(AiToolResults.ToText(r), HmacKey);
                    foreach (var (kind, n) in masked.Counts) counts[kind] = counts.GetValueOrDefault(kind) + n;
                    contents.Add(new FunctionResultContent(r.CallId, masked.Text));
                }
                else
                {
                    contents.Add(c);
                }
            }
            result.Add(new ChatMessage(m.Role, contents) { AuthorName = m.AuthorName, MessageId = m.MessageId });
        }

        foreach (var (kind, n) in counts) trace?.Add(AiStepKind.Masking, kind, AiStepStatus.Ok, started, n);
        if (counts.Count > 0) logger.LogInformation("[AI] 送出前遮罩 {Count} 筆個資或憑證。", counts.Values.Sum());
        return result;
    }
}

/// <summary>
/// 第五層：Polly v8 三層韌性（外層總逾時 → 中層指數退避 + Jitter 重試 → 內層單次逾時）。
/// 只重試 HTTP 429/502/503/504、連線中斷與單次逾時；400/401/403/404 快速失敗。串流只套總逾時（已輸出的內容無法重放）。
/// 組態變更時自動重建管線。
/// </summary>
public sealed class ResilienceChatClient(IChatClient inner, IOptionsMonitor<AiGatewayOptions> options, ILogger<ResilienceChatClient> logger,
    AiTimeoutOverride? timeouts = null)
    : DelegatingChatClient(inner)
{
    private readonly object _sync = new();
    private (int Total, int Attempt, int Retries, double Delay) _key;
    private ResiliencePipeline? _pipeline;

    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null, CancellationToken cancellationToken = default)
    {
        var list = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        return GetPipeline().ExecuteAsync(
            static async (state, ct) => await state.Self.InnerGetAsync(state.List, state.Options, state.Log, ct).ConfigureAwait(false),
            (Self: this, List: list, Options: chatOptions, Log: new AttemptLog(chatOptions, cancellationToken)),
            cancellationToken).AsTask();
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(timeouts?.TotalSeconds ?? options.CurrentValue.TotalTimeoutSeconds));
        var log = new AttemptLog(chatOptions, cancellationToken);
        log.Begin();
        var updates = base.GetStreamingResponseAsync(messages, chatOptions, cts.Token).GetAsyncEnumerator(cts.Token);
        await using (updates.ConfigureAwait(false))
        {
            while (true)
            {
                try
                {
                    if (!await updates.MoveNextAsync().ConfigureAwait(false)) break;
                }
                catch (Exception ex)
                {
                    log.End(ex);
                    throw;
                }
                yield return updates.Current;
            }
        }
        log.End(null);
    }

    private async Task<ChatResponse> InnerGetAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? chatOptions, AttemptLog log, CancellationToken ct)
    {
        log.Begin();
        try
        {
            var response = await base.GetResponseAsync(messages, chatOptions, ct).ConfigureAwait(false);
            log.End(null);
            return response;
        }
        catch (Exception ex)
        {
            log.End(ex);
            throw;
        }
    }

    /// <summary>記錄每次實際送往模型的嘗試；單次呼叫內依序執行，不需同步。</summary>
    private sealed class AttemptLog(ChatOptions? options, CancellationToken caller)
    {
        private readonly AiCallTrace? _trace = options.GetAiTrace();
        private readonly string? _name = options.GetAiEndpoint()?.Name;
        private int _count;
        private long _started;

        public void Begin()
        {
            _count++;
            _started = _trace?.Start() ?? 0;
        }

        public void End(Exception? ex) => _trace?.Add(AiStepKind.Attempt, _name, ex is null ? AiStepStatus.Ok : AiStepStatus.Failed, _started, _count,
            AiErrorRules.Classify(ex, caller.IsCancellationRequested));
    }

    /// <summary>是否為可重試的暫時性錯誤（公開供單元測試）。</summary>
    public static bool IsTransient(Exception ex) => ex switch
    {
        TimeoutRejectedException => true,
        ClientResultException cre => cre.Status is 0 or 408 or 429 or 502 or 503 or 504,
        HttpRequestException hre => hre.StatusCode is null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
            or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout,
        _ => false
    };

    private ResiliencePipeline GetPipeline()
    {
        var o = options.CurrentValue;
        var total = timeouts?.TotalSeconds ?? o.TotalTimeoutSeconds;
        var attempt = Math.Min(timeouts?.AttemptSeconds ?? o.AttemptTimeoutSeconds, total);
        var key = (TotalTimeoutSeconds: total, attempt, MaxRetries: timeouts?.MaxRetries ?? o.MaxRetries, o.RetryBaseDelaySeconds);
        lock (_sync)
        {
            if (_pipeline is not null && _key == key) return _pipeline;

            var builder = new ResiliencePipelineBuilder().AddTimeout(TimeSpan.FromSeconds(key.TotalTimeoutSeconds));
            if (key.MaxRetries > 0)
            {
                builder.AddRetry(new RetryStrategyOptions
                {
                    ShouldHandle = new PredicateBuilder().Handle<Exception>(IsTransient),
                    MaxRetryAttempts = key.MaxRetries,
                    BackoffType = DelayBackoffType.Exponential,
                    UseJitter = true,
                    Delay = TimeSpan.FromSeconds(key.RetryBaseDelaySeconds),
                    OnRetry = args =>
                    {
                        logger.LogWarning("[AI] 模型呼叫暫時性失敗（{ExceptionType}），第 {Attempt} 次重試。",
                            args.Outcome.Exception?.GetType().Name, args.AttemptNumber + 1);
                        return ValueTask.CompletedTask;
                    }
                });
            }
            builder.AddTimeout(TimeSpan.FromSeconds(attempt));
            _pipeline = builder.Build();
            _key = key;
            return _pipeline;
        }
    }
}

/// <summary>個別目標的逾時與重試覆寫；null 欄位沿用 <see cref="AiGatewayOptions"/>。</summary>
public sealed record AiTimeoutOverride(int? TotalSeconds, int? AttemptSeconds, int? MaxRetries);

/// <summary>
/// 推理模型思考控制：關閉推理時在最後一則使用者訊息附 <c>/no_think</c>，並自回應移除 <c>&lt;think&gt;</c> 區塊
/// （思考內容可能含輸入片段，不保存也不顯示）。
/// </summary>
public sealed class ReasoningControlChatClient(IChatClient inner, IOptionsMonitor<AiGatewayOptions> options, bool? disableReasoning = null) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null, CancellationToken cancellationToken = default)
    {
        var response = await base.GetResponseAsync(Prepare(messages), chatOptions, cancellationToken).ConfigureAwait(false);
        foreach (var m in response.Messages)
        {
            for (var i = 0; i < m.Contents.Count; i++)
            {
                if (m.Contents[i] is TextContent t && t.Text is { Length: > 0 } text && text.Contains("<think>", StringComparison.OrdinalIgnoreCase))
                    m.Contents[i] = new TextContent(ReasoningRules.StripReasoning(text));
            }
            // 部分 SDK 會把推理內容放在獨立的 TextReasoningContent：一律移除
            for (var i = m.Contents.Count - 1; i >= 0; i--)
                if (m.Contents[i] is TextReasoningContent) m.Contents.RemoveAt(i);
        }
        return response;
    }

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null, CancellationToken cancellationToken = default) =>
        base.GetStreamingResponseAsync(Prepare(messages), chatOptions, cancellationToken);

    private IEnumerable<ChatMessage> Prepare(IEnumerable<ChatMessage> messages)
    {
        if (!(disableReasoning ?? options.CurrentValue.DisableReasoning)) return messages;
        var list = messages.ToList();
        var lastUser = list.FindLastIndex(m => m.Role == ChatRole.User);
        if (lastUser < 0) return list;

        var m = list[lastUser];
        var contents = m.Contents.ToList();
        var lastText = contents.FindLastIndex(c => c is TextContent);
        if (lastText < 0) return list;
        contents[lastText] = new TextContent(ReasoningRules.AppendNoThink(((TextContent)contents[lastText]).Text ?? string.Empty));
        list[lastUser] = new ChatMessage(m.Role, contents) { AuthorName = m.AuthorName, MessageId = m.MessageId };
        return list;
    }
}

/// <summary>
/// 最底層上游：依 <see cref="AiUpstreamEndpoint"/>（路由或排程指定）或 <see cref="AiGatewayOptions"/> 建立 OpenAI 相容用戶端；
/// 組態變更時自動使用新的用戶端（熱更新）。每次呼叫前重新檢查啟用狀態與位址：地端只允許內網、雲端須符合 <see cref="AiCloudOptions"/>，
/// 上層路由若有疏漏也無法外送。呼叫端未指定時套用預設溫度與輸出上限；OpenAI SDK 內建重試關閉。
/// </summary>
public sealed class ReloadingUpstreamChatClient(IOptionsMonitor<AiGatewayOptions> options) : IChatClient
{
    // 端點數量少且固定；上限只為避免組態反覆變更時無限累積
    private const int MaxClients = 32;
    private readonly object _sync = new();
    private readonly Dictionary<(string Url, string Model, string? Key), IChatClient> _clients = [];

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null, CancellationToken cancellationToken = default)
    {
        var (client, effective) = Resolve(chatOptions);
        return await client.GetResponseAsync(messages, effective, cancellationToken).ConfigureAwait(false);
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null, CancellationToken cancellationToken = default)
    {
        var (client, effective) = Resolve(chatOptions);
        return client.GetStreamingResponseAsync(messages, effective, cancellationToken);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
        lock (_sync)
        {
            foreach (var c in _clients.Values) c.Dispose();
            _clients.Clear();
        }
    }

    private (IChatClient Client, ChatOptions Options) Resolve(ChatOptions? chatOptions)
    {
        var o = options.CurrentValue;
        if (!o.Enabled) throw new AiGatewayException("AI 模型服務未啟用（AiGateway:Enabled=false）。");

        var endpoint = chatOptions.GetAiEndpoint() ?? new AiUpstreamEndpoint("default", o.BaseUrl, o.Model, o.ApiKey);
        if (endpoint.IsCloud)
        {
            if (!o.Cloud.IsAllowed(endpoint.BaseUrl)) throw new AiGatewayException("雲端 AI 服務未開放或不在允許清單。");
            if (!o.MaskPii) throw new AiGatewayException("未啟用個資遮罩時不得使用雲端 AI 服務。");
            if (chatOptions.GetAiContext().DataClass == AiDataClass.Confidential) throw new AiGatewayException("機密資料不得送往雲端 AI 服務。");
        }
        else if (!InternalUrlRules.IsAllowed(endpoint.BaseUrl))
        {
            throw new AiGatewayException("AI 模型服務位址必須是本機或內網位址。");
        }

        var effective = chatOptions?.Clone() ?? new ChatOptions();
        effective.RemoveAiInternals();
        effective.ModelId = chatOptions.GetAiEndpoint() is null ? effective.ModelId ?? endpoint.Model : endpoint.Model;
        effective.Temperature ??= o.Temperature;
        effective.MaxOutputTokens ??= o.MaxOutputTokens;

        var key = (endpoint.BaseUrl.Trim(), endpoint.Model, endpoint.ApiKey);
        lock (_sync)
        {
            if (!_clients.TryGetValue(key, out var client))
            {
                // 不 Dispose 舊用戶端：可能仍有進行中的呼叫，交由 GC 回收
                if (_clients.Count >= MaxClients) _clients.Clear();
                var sdkOptions = new OpenAIClientOptions
                {
                    Endpoint = ReasoningRules.BuildOpenAiEndpoint(endpoint.BaseUrl),
                    RetryPolicy = new ClientRetryPolicy(maxRetries: 0),
                    // 實際逾時由韌性層的取消權杖控制，這裡只設寬鬆上限
                    NetworkTimeout = TimeSpan.FromSeconds(7230)
                };
                // 本機服務通常不驗證金鑰，但 SDK 要求非空值
                var credential = new ApiKeyCredential(string.IsNullOrWhiteSpace(endpoint.ApiKey) ? "not-required" : endpoint.ApiKey);
                client = new OpenAIClient(credential, sdkOptions).GetChatClient(endpoint.Model).AsIChatClient();
                _clients[key] = client;
            }
            return (client, effective);
        }
    }
}
