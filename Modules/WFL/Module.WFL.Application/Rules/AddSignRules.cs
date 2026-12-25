using SGS.Modules.WFL.Infrastructure.Entities;

namespace SGS.Modules.WFL.Application.Rules;

/// <summary>加簽／轉辦類型</summary>
public enum AdjustmentKind
{
    /// <summary>前加簽：原簽核人先請他人回覆意見，原待辦暫停</summary>
    PreSign,

    /// <summary>後加簽：原簽核人同意後再加人續簽</summary>
    PostSign,

    /// <summary>轉辦：把待辦直接改派他人</summary>
    Transfer
}

/// <summary>加簽／轉辦檢核輸入（純函式）</summary>
public sealed record AdjustmentContext(
    AdjustmentKind Kind,
    string ActorUserId,
    string InitiatorUserId,
    bool AllowSelfApproval,
    bool NodeAllowsAddSign,
    bool NodeAllowsTransfer,
    TaskType TaskType,
    TaskAction TaskAction,
    IReadOnlyCollection<string> TargetUserIds,
    IReadOnlyCollection<string> StepLiveAssigneeIds,
    int StepAddSignTaskCount);

/// <summary>
/// 加簽／轉辦規則（純函式，易測）：
/// 目標人員不可是自己、申請人（除非節點允許自簽）或同關已有待辦者；單次最多 <see cref="MaxUsersPerRequest"/> 人，
/// 單關加簽待辦總數上限 <see cref="MaxAddSignTasksPerStep"/>；只有一般待辦可再加簽／轉辦，避免鏈狀加簽。
/// </summary>
public static class AddSignRules
{
    public const int MaxUsersPerRequest = 5;
    public const int MaxAddSignTasksPerStep = 10;

    /// <summary>去除空白與重複（不分大小寫）後的目標人員</summary>
    public static IReadOnlyList<string> Normalize(IEnumerable<string>? userIds) =>
        (userIds ?? [])
        .Where(u => !string.IsNullOrWhiteSpace(u))
        .Select(u => u.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <returns>null 表通過；否則為 (錯誤代碼, 訊息)</returns>
    public static (string Code, string Message)? Validate(AdjustmentContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var isTransfer = ctx.Kind == AdjustmentKind.Transfer;

        if (isTransfer ? !ctx.NodeAllowsTransfer : !ctx.NodeAllowsAddSign)
        {
            return ("WFL.ADJUST_NOT_ALLOWED", isTransfer ? "此關卡不允許轉辦。" : "此關卡不允許加簽。");
        }

        if (ctx.TaskType != TaskType.Normal) return ("WFL.ADJUST_TASK_TYPE", "加簽、升級的待辦不可再加簽或轉辦。");
        if (ctx.TaskAction != TaskAction.Pending) return ("WFL.TASK_CLOSED", "此待辦已處理或暫停中，無法加簽或轉辦。");

        var targets = Normalize(ctx.TargetUserIds);
        if (targets.Count == 0) return ("WFL.ADJUST_TARGET", isTransfer ? "請選擇轉辦對象。" : "請選擇加簽對象。");
        if (isTransfer && targets.Count != 1) return ("WFL.ADJUST_TARGET", "轉辦只能指定一位對象。");
        if (targets.Count > MaxUsersPerRequest) return ("WFL.ADJUST_TARGET", $"單次最多加簽 {MaxUsersPerRequest} 人。");

        if (targets.Any(t => string.Equals(t, ctx.ActorUserId, StringComparison.OrdinalIgnoreCase)))
            return ("WFL.ADJUST_SELF", isTransfer ? "不可轉辦給自己。" : "不可加簽自己。");

        if (!ctx.AllowSelfApproval && targets.Any(t => string.Equals(t, ctx.InitiatorUserId, StringComparison.OrdinalIgnoreCase)))
            return ("WFL.SOD", "職責分離：申請人不得擔任此單的簽核人。");

        var existing = new HashSet<string>(ctx.StepLiveAssigneeIds, StringComparer.OrdinalIgnoreCase);
        if (targets.Any(existing.Contains)) return ("WFL.ADJUST_DUPLICATE", "對象已是此關卡的簽核人。");

        if (!isTransfer && ctx.StepAddSignTaskCount + targets.Count > MaxAddSignTasksPerStep)
            return ("WFL.ADJUST_LIMIT", $"單一關卡的加簽人數上限為 {MaxAddSignTasksPerStep} 人。");

        return null;
    }
}
