using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGSFramework.Core.Ai.Pipeline;

namespace SGSFramework.Core.Ai;

/// <summary>
/// 取得已組裝完成的企業 AI 管線（Core 契約，Singleton）。業務模組只依賴此介面，不直接建立 OpenAI／Ollama 用戶端。
/// <para>管線順序（由外到內，嚴禁調換）：OpenTelemetry 遙測 → 個資遮罩 → 算力排程 → Polly 韌性 → 推理控制 → Keyed 上游。
/// 安裝 SGS.Modules.AGW 後由完整閘道取代（另含快取、額度、防護與多目標路由）。</para>
/// <para>算力由管線取得，呼叫端不得再自行向 <see cref="IAiTaskScheduler"/> 取租約；優先序以 <see cref="AiRequestContext"/> 指定。</para>
/// </summary>
public interface IAiChatClientProvider
{
    /// <summary>組態是否啟用（未啟用時呼叫一律拋 <see cref="AiGatewayException"/>）。</summary>
    bool IsEnabled { get; }

    /// <summary>目前設定的模型名稱（顯示與稽核用）。</summary>
    string ModelName { get; }

    IChatClient GetChatClient();
}

/// <summary>結構化輸出結果：成功時 <see cref="Value"/> 不為 null；失敗時 <see cref="Error"/> 為可顯示的原因（不含模型原文）。</summary>
public sealed record AiStructuredResult<T>(T? Value, string? Error, string? ModelId) where T : class
{
    public bool Succeeded => Value is not null;
}

public static class AiChatClientExtensions
{
    private static readonly JsonSerializerOptions LenientJson = new(JsonSerializerDefaults.Web)
    {
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        // M.E.AI 產生 JSON Schema 時會把選項設為唯讀，必須明確指定型別解析器
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    /// <summary>
    /// 以 JSON Schema 強型別取得模型輸出（<c>GetResponseAsync&lt;T&gt;</c>）；本機模型偶發包 Markdown 圍欄或多餘說明時，
    /// 改以 <see cref="ReasoningRules.ExtractJson"/> 擷取後再解析一次。解析仍失敗回傳 Error，呼叫端應降級為人工處理。
    /// </summary>
    public static async Task<AiStructuredResult<T>> GetStructuredAsync<T>(this IChatClient client, IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default) where T : class
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(messages);

        var response = await client.GetResponseAsync<T>(messages, LenientJson, options, useJsonSchemaResponseFormat: true, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            if (response.TryGetResult(out var value) && value is not null)
                return new AiStructuredResult<T>(value, null, response.ModelId);
        }
        catch (JsonException)
        {
            // 落到下方寬鬆解析
        }

        try
        {
            var json = ReasoningRules.ExtractJson(response.Text);
            if (json.Length > 0 && JsonSerializer.Deserialize<T>(json, LenientJson) is { } parsed)
                return new AiStructuredResult<T>(parsed, null, response.ModelId);
        }
        catch (JsonException)
        {
            // 視為格式錯誤
        }

        return new AiStructuredResult<T>(null, "模型輸出不是有效的 JSON 結構。", response.ModelId);
    }
}

internal sealed class AiChatClientProvider : IAiChatClientProvider
{
    private readonly IOptionsMonitor<AiGatewayOptions> _options;
    private readonly IChatClient _pipeline;

    public AiChatClientProvider(
        [FromKeyedServices(AiServiceKeys.UpstreamRawChatClient)] IChatClient upstream,
        IAiTaskScheduler scheduler,
        IOptionsMonitor<AiGatewayOptions> options,
        ILoggerFactory loggerFactory)
    {
        _options = options;
        _pipeline = new ChatClientBuilder(upstream)
            // 最外層：遙測（不記錄 Prompt／回應內容，只有模型、延遲與 token 數）
            .UseOpenTelemetry(loggerFactory, AiTelemetry.SourceName, c => c.EnableSensitiveData = false)
            .Use(inner => new PiiMaskingChatClient(inner, options, loggerFactory.CreateLogger<PiiMaskingChatClient>()))
            .Use(inner => new SchedulingChatClient(inner, scheduler))
            .Use(inner => new ResilienceChatClient(inner, options, loggerFactory.CreateLogger<ResilienceChatClient>()))
            .Use(inner => new ReasoningControlChatClient(inner, options))
            .Build();
    }

    public bool IsEnabled => _options.CurrentValue.Enabled;

    public string ModelName => _options.CurrentValue.Model;

    public IChatClient GetChatClient() => _pipeline;
}

/// <summary>AI 遙測名稱（ActivitySource／Meter）。</summary>
public static class AiTelemetry
{
    public const string SourceName = "SGSFramework.Ai";
}
