using System.Diagnostics.Metrics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.AGW.Application.Options;
using SGS.Modules.AGW.Application.Rules;
using SGSFramework.Core.Ai;

namespace SGS.Modules.AGW.Application.Pipeline;

/// <summary>
/// 提示防護：檢查系統訊息以外的內容（含工具回傳）。Monitor 只記錄並禁止外送，Block 直接拒絕。
/// 必須在個資遮罩之前執行，敏感詞才不會因遮罩而比對不到；日誌只含類別，不含原文。
/// </summary>
public sealed class PromptGuardChatClient(IChatClient inner, IOptionsMonitor<AgwOptions> options, ILogger<PromptGuardChatClient> logger) : DelegatingChatClient(inner)
{
    private static readonly Meter Meter = new(AiTelemetry.SourceName);
    private static readonly Counter<long> Hits = Meter.CreateCounter<long>("ai.gateway.guard_hits", description: "提示防護命中次數");

    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null, CancellationToken cancellationToken = default)
    {
        var list = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        Inspect(list, chatOptions);
        return base.GetResponseAsync(list, chatOptions, cancellationToken);
    }

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null, CancellationToken cancellationToken = default)
    {
        var list = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        Inspect(list, chatOptions);
        return base.GetStreamingResponseAsync(list, chatOptions, cancellationToken);
    }

    private void Inspect(IReadOnlyList<ChatMessage> messages, ChatOptions? chatOptions)
    {
        var guard = options.CurrentValue.Guard;
        var state = AgwCallState.From(chatOptions);
        var trace = chatOptions.GetAiTrace();
        var started = trace?.Start();
        var mode = state?.GuardMode ?? guard.Mode;
        if (mode == AgwGuardMode.Off) return;

        var categories = messages.Where(m => m.Role != ChatRole.System)
            .SelectMany(m => m.Contents)
            .Select(c => c switch { TextContent t => t.Text, FunctionResultContent r => AiToolResults.ToText(r), _ => null })
            .SelectMany(t => PromptGuardRules.Inspect(t, guard.SensitiveTerms).Categories)
            .Distinct(StringComparer.Ordinal).ToList();
        if (categories.Count == 0) return;

        if (state is not null) state.GuardFlagged = true;
        foreach (var c in categories)
        {
            Hits.Add(1, new KeyValuePair<string, object?>("ai.guard.category", c));
            trace?.Add(AiStepKind.Guard, c, mode == AgwGuardMode.Block ? AiStepStatus.Blocked : AiStepStatus.Flagged, started, 1);
        }

        var context = chatOptions.GetAiContext();
        logger.LogWarning("[AGW] 提示防護命中：模組 {Module}、工作 {Workload}、類別 {Categories}、處置 {Mode}。",
            context.Module, context.Workload, string.Join(',', categories), mode);
        if (mode == AgwGuardMode.Block) throw new AiPromptRejectedException("內容包含疑似操控 AI 的指令或禁止使用的詞彙，已拒絕處理。");
    }
}
