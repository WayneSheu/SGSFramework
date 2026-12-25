using SGS.Modules.WFL.Infrastructure.Entities;

namespace SGS.Modules.WFL.Application.Rules;

/// <summary>關卡內單一待辦的狀態快照（純函式輸入）</summary>
public readonly record struct TaskSnapshot(Guid TaskId, int SequenceNo, TaskAction Action, TaskType TaskType = TaskType.Normal);

/// <summary>關卡決議種類</summary>
public enum StepDecisionKind
{
    /// <summary>尚未達成結束條件</summary>
    Pending,
    Approved,
    Rejected,
    Returned,
    /// <summary>順序會簽：開啟下一位</summary>
    ActivateNext
}

public readonly record struct StepDecision(StepDecisionKind Kind, Guid? NextTaskId = null)
{
    public bool IsFinal => Kind is StepDecisionKind.Approved or StepDecisionKind.Rejected or StepDecisionKind.Returned;
}

/// <summary>
/// 會簽結束條件（純函式）：
/// Single / Or：第一個決定即為整關結果；ParallelAnd：全部同意才通過、任一駁回即駁回；
/// Sequential：依序逐一，駁回即駁回，前一位同意後開啟下一位，最後一位同意即通過。
/// 任何模式下退回一律立即退回整關。系統取消的待辦不列入計算。
/// 加簽（M2）：<see cref="TaskType.PreSign"/>（前加簽，僅供意見）與 <see cref="TaskType.Escalation"/>（逾時升級，
/// 決議時已由服務複製到父待辦）不參與整關計算；<see cref="TaskType.PostSign"/>（後加簽）為額外必須同意的待辦——
/// 任一後加簽駁回即整關駁回，尚有後加簽待處理時整關不得通過、順序會簽也不得開啟下一位。
/// </summary>
public static class SignModeEvaluator
{
    public static StepDecision Evaluate(SignMode mode, IReadOnlyCollection<TaskSnapshot> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var core = tasks.Where(t => t.Action != TaskAction.Cancelled && t.TaskType == TaskType.Normal).ToList();
        var post = tasks.Where(t => t.Action != TaskAction.Cancelled && t.TaskType == TaskType.PostSign).ToList();
        if (core.Count == 0) return new StepDecision(StepDecisionKind.Pending);

        if (core.Any(t => t.Action == TaskAction.Returned)) return new StepDecision(StepDecisionKind.Returned);
        if (core.Any(t => t.Action == TaskAction.Rejected) || post.Any(t => t.Action == TaskAction.Rejected)) return new StepDecision(StepDecisionKind.Rejected);

        var decision = EvaluateCore(mode, core);

        // 後加簽閘門：尚有後加簽未同意時，整關不得通過、順序會簽也不得開啟下一位
        if (decision.Kind is StepDecisionKind.Approved or StepDecisionKind.ActivateNext && post.Any(t => t.Action != TaskAction.Approved))
        {
            return new StepDecision(StepDecisionKind.Pending);
        }

        return decision;
    }

    private static StepDecision EvaluateCore(SignMode mode, List<TaskSnapshot> live)
    {
        switch (mode)
        {
            case SignMode.Single:
            case SignMode.Or:
                return live.Any(t => t.Action == TaskAction.Approved)
                    ? new StepDecision(StepDecisionKind.Approved)
                    : new StepDecision(StepDecisionKind.Pending);

            case SignMode.ParallelAnd:
                return live.All(t => t.Action == TaskAction.Approved)
                    ? new StepDecision(StepDecisionKind.Approved)
                    : new StepDecision(StepDecisionKind.Pending);

            case SignMode.Sequential:
                if (live.All(t => t.Action == TaskAction.Approved)) return new StepDecision(StepDecisionKind.Approved);
                if (live.Any(t => t.Action is TaskAction.Pending or TaskAction.WaitingPreSign)) return new StepDecision(StepDecisionKind.Pending);
                var next = live.Where(t => t.Action == TaskAction.Queued).OrderBy(t => t.SequenceNo).FirstOrDefault();
                return next.TaskId == Guid.Empty
                    ? new StepDecision(StepDecisionKind.Pending)
                    : new StepDecision(StepDecisionKind.ActivateNext, next.TaskId);

            default:
                return new StepDecision(StepDecisionKind.Pending);
        }
    }

    /// <summary>整關決議後仍在等待的待辦一律系統取消（例如或簽一人同意後，其他人的待辦）</summary>
    public static bool ShouldCancelOnFinal(TaskAction action) =>
        action is TaskAction.Pending or TaskAction.Queued or TaskAction.WaitingPreSign;
}

/// <summary>職務代理期間快照</summary>
public readonly record struct ProxyPeriod(string PrincipalUserId, string ProxyUserId, string ScopeModule, DateTimeOffset StartAtUtc, DateTimeOffset EndAtUtc, bool IsActive);

/// <param name="ProxyUserId">最終生效代理人；null 表由本人簽核</param>
/// <param name="Warning">偵測到循環代理或超過跳數時的警告</param>
public sealed record ProxyResolution(string? ProxyUserId, IReadOnlyList<string> Chain, string? Warning);

/// <summary>
/// 鏈式職務代理解析（純函式）：A 請假由 B 代理，B 也請假且有代理 C → 由 C 代簽（最多 <see cref="MaxHops"/> 跳）。
/// 偵測到循環（甲 → 乙 → 甲）時不指派代理人並回傳警告，由原簽核人保留待辦。
/// </summary>
public static class ProxyChainResolver
{
    public const int MaxHops = 3;
    public const string AllModules = "ALL";

    public static bool IsEffective(ProxyPeriod p, string? module, DateTimeOffset now) =>
        p.IsActive
        && p.StartAtUtc <= now && now < p.EndAtUtc
        && (string.Equals(p.ScopeModule, AllModules, StringComparison.OrdinalIgnoreCase)
            || (module is not null && string.Equals(p.ScopeModule, module, StringComparison.OrdinalIgnoreCase)));

    public static ProxyResolution Resolve(string principalUserId, string? module, DateTimeOffset now, IReadOnlyCollection<ProxyPeriod> periods)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(principalUserId);
        ArgumentNullException.ThrowIfNull(periods);

        var chain = new List<string> { principalUserId };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { principalUserId };
        var current = principalUserId;

        for (var hop = 0; hop <= MaxHops; hop++)
        {
            var next = periods
                .Where(p => string.Equals(p.PrincipalUserId, current, StringComparison.OrdinalIgnoreCase) && IsEffective(p, module, now))
                // 模組專屬代理優先於 ALL；同層級取最晚生效者
                .OrderBy(p => string.Equals(p.ScopeModule, AllModules, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenByDescending(p => p.StartAtUtc)
                .Select(p => p.ProxyUserId)
                .FirstOrDefault();

            if (next is null)
            {
                return new ProxyResolution(chain.Count > 1 ? current : null, chain, null);
            }

            if (!seen.Add(next))
            {
                chain.Add(next);
                return new ProxyResolution(null, chain, $"偵測到循環職務代理：{string.Join(" → ", chain)}，改由原簽核人處理。");
            }

            if (hop == MaxHops)
            {
                return new ProxyResolution(null, chain, $"職務代理鏈超過 {MaxHops} 跳：{string.Join(" → ", chain)} → {next}，改由原簽核人處理。");
            }

            chain.Add(next);
            current = next;
        }

        return new ProxyResolution(null, chain, null);
    }
}

/// <summary>主管鏈節點（遞迴 CTE 結果；Depth 0 為申請人主部門）</summary>
public readonly record struct ManagerChainEntry(int Depth, int OrganizationId, string ManagerUserId, int? JobLevel);

/// <summary>核決矩陣規則快照</summary>
public readonly record struct MatrixRule(string BusinessType, int? OrganizationId, decimal MinAmount, decimal? MaxAmount, int RequiredJobLevel);

/// <summary>主管鏈與核決矩陣選取（純函式）</summary>
public static class ApproverSelection
{
    /// <summary>
    /// 去除申請人本人與重複主管後的有效主管序列：申請人即為該部門主管時自動上溯。
    /// </summary>
    public static IReadOnlyList<ManagerChainEntry> EffectiveChain(IEnumerable<ManagerChainEntry> chain, string initiatorUserId)
    {
        ArgumentNullException.ThrowIfNull(chain);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return chain
            .OrderBy(c => c.Depth)
            .Where(c => !string.IsNullOrWhiteSpace(c.ManagerUserId)
                        && !string.Equals(c.ManagerUserId, initiatorUserId, StringComparison.OrdinalIgnoreCase)
                        && seen.Add(c.ManagerUserId))
            .ToList();
    }

    /// <summary>第 N 層主管（1 = 直屬、2 = 隔級）；不足時回傳 null</summary>
    public static ManagerChainEntry? ManagerAtLevel(IReadOnlyList<ManagerChainEntry> effectiveChain, int level)
    {
        ArgumentNullException.ThrowIfNull(effectiveChain);
        return level >= 1 && level <= effectiveChain.Count ? effectiveChain[level - 1] : null;
    }

    /// <summary>
    /// 選取核決規則：金額落在 [Min, Max) 區間；部門專屬規則依主管鏈由近到遠優先，最後才用全公司規則（OrganizationId = null）。
    /// </summary>
    public static MatrixRule? PickMatrixRule(IEnumerable<MatrixRule> rules, string businessType, IReadOnlyList<int> orgChainNearestFirst, decimal amount)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(orgChainNearestFirst);

        var candidates = rules
            .Where(r => string.Equals(r.BusinessType, businessType, StringComparison.OrdinalIgnoreCase)
                        && amount >= r.MinAmount
                        && (r.MaxAmount is null || amount < r.MaxAmount))
            .ToList();

        foreach (var orgId in orgChainNearestFirst)
        {
            var hit = candidates.Where(r => r.OrganizationId == orgId).OrderByDescending(r => r.RequiredJobLevel).FirstOrDefault();
            if (hit.BusinessType is not null) return hit;
        }

        var global = candidates.Where(r => r.OrganizationId is null).OrderByDescending(r => r.RequiredJobLevel).FirstOrDefault();
        return global.BusinessType is null ? null : global;
    }

    /// <summary>沿有效主管鏈往上，取第一位職級 ≥ 最低核決職級者</summary>
    public static ManagerChainEntry? FirstWithJobLevel(IReadOnlyList<ManagerChainEntry> effectiveChain, int requiredJobLevel)
    {
        ArgumentNullException.ThrowIfNull(effectiveChain);
        foreach (var entry in effectiveChain)
        {
            if (entry.JobLevel is { } level && level >= requiredJobLevel) return entry;
        }

        return null;
    }
}

/// <summary>簽核操作者身分驗證（純函式）：本人或建立待辦時解析出的有效代理人才可處理，防止 IDOR 越權簽核</summary>
public static class TaskActorRules
{
    public enum ActorRole { None, Assignee, Proxy }

    public static ActorRole Resolve(string actorUserId, string assigneeUserId, string? proxyUserId)
    {
        if (string.IsNullOrWhiteSpace(actorUserId)) return ActorRole.None;
        if (string.Equals(actorUserId, assigneeUserId, StringComparison.OrdinalIgnoreCase)) return ActorRole.Assignee;
        if (proxyUserId is not null && string.Equals(actorUserId, proxyUserId, StringComparison.OrdinalIgnoreCase)) return ActorRole.Proxy;
        return ActorRole.None;
    }
}
