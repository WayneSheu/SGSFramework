using Microsoft.Extensions.AI;
using SGS.Modules.AGW.Application.Options;
using SGSFramework.Core.Ai;

namespace SGS.Modules.AGW.Application.Routing;

/// <summary>未指定等級時的推定規則（純函式）；不為了分級而額外呼叫模型。</summary>
public static class TierRules
{
    public static AiModelTier Resolve(AiModelTier requested, IReadOnlyList<ChatMessage> messages, ChatOptions? options, AgwRoutingOptions routing)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(routing);
        if (requested != AiModelTier.Auto) return requested;
        if (HasNonText(messages)) return AiModelTier.Vision;

        var tokens = AiTokenEstimator.Estimate(messages);
        if (tokens >= routing.FlagshipTokenThreshold) return AiModelTier.Flagship;
        var structured = options?.ResponseFormat is ChatResponseFormatJson || options?.Tools is { Count: > 0 };
        return !structured && tokens < routing.LightTokenThreshold ? AiModelTier.Light : AiModelTier.Standard;
    }

    public static bool HasNonText(IEnumerable<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return messages.Any(m => m.Contents.Any(c => c is DataContent or UriContent or HostedFileContent));
    }

    /// <summary>可外送的內容型別只有純文字：圖片與檔案無法遮罩個資。</summary>
    public static bool IsTextOnly(IEnumerable<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return messages.All(m => m.Contents.All(c => c is TextContent));
    }
}
