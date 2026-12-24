using Microsoft.Extensions.AI;
using SGS.Modules.AGW.Application.Options;

namespace SGS.Modules.AGW.Application.Pipeline;

/// <summary>單次呼叫的行程內狀態：由治理層建立，防護層與路由層填寫，供用量紀錄使用。</summary>
public sealed class AgwCallState
{
    // 前綴 sgs.ai. 的附加資訊會在送往模型前移除
    private const string Key = "sgs.ai.agw.state";

    /// <summary>提示防護命中；命中後不得送往雲端。</summary>
    public bool GuardFlagged { get; set; }

    public AgwGuardMode? GuardMode { get; set; }
    public string? Target { get; set; }
    public string? Model { get; set; }
    public bool IsCloud { get; set; }
    public string? RouteReason { get; set; }
    public Func<long, long, decimal>? CostOf { get; set; }

    public static ChatOptions Attach(ChatOptions? options, AgwCallState state)
    {
        var clone = options?.Clone() ?? new ChatOptions();
        clone.AdditionalProperties = clone.AdditionalProperties is { } p ? new AdditionalPropertiesDictionary(p) : [];
        clone.AdditionalProperties[Key] = state;
        return clone;
    }

    public static AgwCallState? From(ChatOptions? options) =>
        options?.AdditionalProperties?.TryGetValue(Key, out var v) == true ? v as AgwCallState : null;
}
