using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using SGS.Modules.AGW.Application.Options;
using SGS.Modules.AGW.Application.Routing;
using SGS.Modules.AGW.Application.Services;
using SGS.Modules.AGW.Infrastructure.Entities;
using SGSFramework.Core.Ai;

namespace SGS.Modules.AGW.Application.Pipeline;

/// <summary>
/// 語意快取（含略過開關）。採選用制：總開關開啟且呼叫端指定 <see cref="AiRequestContext.CacheScope"/>，並具備對應的使用者或實驗室身分才會啟用。
/// 只處理非串流、純文字、不使用工具的問答；比對對象為最後一則使用者訊息，其餘內容必須完全相同。
/// </summary>
public sealed class SemanticCacheChatClient(IChatClient inner, SemanticCache cache, ITextEmbedder embedder, TargetCatalog catalog, IUsageRecorder recorder,
    IOptionsMonitor<AgwOptions> options, TimeProvider time) : DelegatingChatClient(inner)
{
    private static readonly Meter Meter = new(AiTelemetry.SourceName);
    private static readonly Counter<long> Lookups = Meter.CreateCounter<long>("ai.gateway.cache", description: "語意快取查詢次數");

    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null, CancellationToken cancellationToken = default)
    {
        var list = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        var context = chatOptions.GetAiContext();
        if (Resolve(list, chatOptions, context) is not { } slot)
            return await base.GetResponseAsync(list, chatOptions, cancellationToken).ConfigureAwait(false);

        var started = time.GetTimestamp();
        float[]? vector = null;
        if (!context.BypassCache)
        {
            var hit = cache.FindExact(slot.Partition, slot.Query);
            var kind = "exact";
            if (hit is null)
            {
                vector = await embedder.EmbedAsync(slot.Query, cancellationToken).ConfigureAwait(false);
                hit = vector is null ? null : cache.FindSimilar(slot.Partition, slot.Query, vector);
                kind = "semantic";
            }
            Lookups.Add(1, new KeyValuePair<string, object?>("cache.hit", hit is null ? "miss" : kind));
            if (hit is not null)
            {
                recorder.Record(UsageRecordFactory.Create(context, AgwCallState.From(chatOptions), UsageOutcome.CacheHit, time.GetUtcNow(),
                    time.GetElapsedTime(started), model: hit.ModelId));
                return new ChatResponse(new ChatMessage(ChatRole.Assistant, hit.Text)) { ModelId = hit.ModelId, FinishReason = ChatFinishReason.Stop };
            }
        }

        var response = await base.GetResponseAsync(list, chatOptions, cancellationToken).ConfigureAwait(false);
        // 被截斷或空白的回答不快取
        if (!string.IsNullOrWhiteSpace(response.Text) && (response.FinishReason is null || response.FinishReason == ChatFinishReason.Stop))
        {
            vector ??= await embedder.EmbedAsync(slot.Query, cancellationToken).ConfigureAwait(false);
            cache.Store(slot.Partition, slot.Scope, slot.Query, vector, new CachedAnswer(response.Text, response.ModelId));
        }
        return response;
    }

    private sealed record Slot(string Partition, string Scope, string Query);

    private Slot? Resolve(IReadOnlyList<ChatMessage> messages, ChatOptions? chatOptions, AiRequestContext context)
    {
        if (!options.CurrentValue.Cache.Enabled || chatOptions?.Tools is { Count: > 0 } || !TierRules.IsTextOnly(messages)) return null;
        var owner = context.CacheScope switch { AiCacheScope.User => context.UserId, AiCacheScope.Lab => context.LabId, _ => null };
        // 無法確認身分時不快取，避免不同人共用到同一個「未知」分區
        if (string.IsNullOrWhiteSpace(owner)) return null;
        if (messages.Count == 0 || messages[^1].Role != ChatRole.User || string.IsNullOrWhiteSpace(messages[^1].Text)) return null;

        var scope = $"{context.CacheScope}:{owner}";
        var sb = new StringBuilder();
        void Add(string? part) => sb.Append(part?.Length ?? -1).Append(':').Append(part).Append('\n'); // 帶長度，避免不同欄位串接後相同
        Add(scope);
        // 使用者範圍也納入實驗室：切換實驗室後可見資料可能不同
        Add(context.LabId);
        Add(context.Module);
        Add(context.Workload);
        Add(context.Tier.ToString());
        Add(catalog.Current.Fingerprint);
        Add(chatOptions?.Temperature?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add(chatOptions?.MaxOutputTokens?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add(chatOptions?.Instructions);
        Add(chatOptions?.ResponseFormat is ChatResponseFormatJson json ? "json:" + json.Schema?.GetRawText() : chatOptions?.ResponseFormat?.GetType().Name);
        for (var i = 0; i < messages.Count - 1; i++) { Add(messages[i].Role.Value); Add(messages[i].Text); }
        return new Slot(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))), scope, messages[^1].Text.Trim());
    }
}
