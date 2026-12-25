using System.Globalization;
using Microsoft.EntityFrameworkCore;
using SGS.Modules.PMS.Application.Rules;
using SGS.Modules.PMS.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Governance;
using SGSFramework.Core.Workflows;

namespace SGS.Modules.PMS.Application.Services;

/// <summary>
/// 合約核決改走工作流程（M3-2）：系統配置啟用、WFL 已安裝且流程 pms.contract.approval 已發佈時，送審即起單，
/// 由 PM → 法務（視需要）→ 高階主管三關依序簽核；結案後回寫核決紀錄與合約狀態。未滿足任一條件即沿用內建核決。
/// </summary>
public sealed partial class ContractService
{
    /// <summary>工作流程鍵：合約核決（由 SGS.Modules.WFL 內建種子建立）</summary>
    public const string WorkflowDefinitionKey = "pms.contract.approval";

    /// <summary>工作流程中的來源模組代碼</summary>
    public const string WorkflowModule = WorkflowModuleKeys.PmsContract;

    // 流程定義中各核決關卡的節點代碼（管理者自訂定義時須沿用，否則依流程結果補記）
    internal const string PmNode = "pm";
    internal const string LegalNode = "legal";
    internal const string ExecutiveNode = "exec";

    /// <summary>業務單號含送審週期：避免前一週期遲到的結案事件誤套用到新週期</summary>
    public static string WorkflowKey(Guid contractId, int cycle) => $"{contractId:N}-{cycle}";

    private async Task<IWorkflowLauncher?> WorkflowLauncherAsync(CancellationToken ct)
    {
        if (!await governance.IsWorkflowEnabledAsync(WorkflowModuleKeys.PmsContract, ct).ConfigureAwait(false)) return null;
        if (InstalledLauncher() is not { } launcher) return null;
        return await launcher.HasPublishedDefinitionAsync(WorkflowDefinitionKey, ct).ConfigureAwait(false) ? launcher : null;
    }

    private IWorkflowLauncher? InstalledLauncher() =>
        services?.GetService(typeof(IWorkflowLauncher)) is IWorkflowLauncher { IsAvailable: true } l ? l : null;

    private async Task<bool> InWorkflowAsync(Contract c, CancellationToken ct) =>
        InstalledLauncher() is { } launcher
        && await launcher.GetStateAsync(WorkflowModule, WorkflowKey(c.Id, c.ApprovalCycle), ct).ConfigureAwait(false) == WorkflowProcessState.Running;

    private async Task<WorkflowStartRequest> BuildStartRequestAsync(
        Contract c, IReadOnlyList<ContractApprovalStep> steps, Guid userId, string actor, CancellationToken ct)
    {
        var members = Members(c);
        string[] Approvers(ContractApprovalStep step) =>
            members.Where(m => m.Role == ContractRules.RoleOfStep(step)).Select(m => m.UserId.ToString()).Distinct().ToArray();

        // 停用職責分離（系統配置）時，放寬申請人與同一人多關限制，與內建核決一致
        var relaxed = !await governance.IsContractSeparationRequiredAsync(ct).ConfigureAwait(false);
        return new WorkflowStartRequest
        {
            DefinitionKey = WorkflowDefinitionKey,
            BusinessModule = WorkflowModule,
            BusinessKey = WorkflowKey(c.Id, c.ApprovalCycle),
            Title = $"合約 {c.ContractNo}「{c.Title}」核決（第 {c.ApprovalCycle} 次送審）",
            InitiatorUserId = userId.ToString(),
            InitiatorName = actor,
            BusinessUrl = $"/sgs.modules.pms/contracts/{c.Id}",
            Variables = new Dictionary<string, object?>
            {
                ["businessType"] = "PMS_CONTRACT",
                ["contractNo"] = c.ContractNo,
                ["cycle"] = c.ApprovalCycle,
                ["amount"] = c.TotalAmount,
                ["needsLegal"] = steps.Contains(ContractApprovalStep.Legal),
                ["pmApprovers"] = Approvers(ContractApprovalStep.Pm),
                ["legalApprovers"] = Approvers(ContractApprovalStep.Legal),
                ["execApprovers"] = Approvers(ContractApprovalStep.Executive),
                ["allowSelfApproval"] = relaxed,
                ["allowRepeatApprover"] = relaxed
            }
        };
    }

    /// <summary>起單失敗時復原送審：回到送審前的狀態與週期，清除快照，並留下稽核事件。</summary>
    private async Task RevertSubmitAsync(Guid id, ContractStatus previousStatus, Guid userId, string actor, string reason, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var c = await db.Contracts.FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (c is null || c.Status != ContractStatus.PendingApproval) return;

        var now = clock.GetUtcNow();
        c.Status = previousStatus;
        c.ApprovalCycle = Math.Max(0, c.ApprovalCycle - 1);
        c.SnapshotHash = null;
        c.SubmittedBy = null;
        c.SubmittedAt = null;
        c.UpdatedBy = actor;
        c.UpdatedAtUtc = now;
        db.ContractEvents.Add(NewEvent(c.Id, ContractEventType.Withdrawn, $"送審已復原：{reason}", userId, actor, now));
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        db.ChangeTracker.Clear();
    }

    /// <summary>
    /// 工作流程結案回呼（由 <see cref="ContractWorkflowCompletionHandler"/> 呼叫，冪等）：
    /// 先驗證送審快照雜湊（防送審後被改動），再把每一關的決議寫回核決紀錄；
    /// 核准→全部步驟完成，待業務登錄簽約；PM／法務關駁回＝退回談判；高階主管駁回＝否決取消。
    /// 工作流程已依職責分離篩選簽核人，這裡不再比對成員角色，以流程結果為準。
    /// </summary>
    internal async Task ApplyWorkflowOutcomeAsync(WorkflowCompletedEvent e, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Outcome == WorkflowOutcome.Withdrawn) return;
        if (!TryParseWorkflowKey(e.BusinessKey, out var contractId, out var cycle)) return;

        var c = await db.Contracts.Include(x => x.Members).Include(x => x.ReviewItems).Include(x => x.Approvals)
            .AsSplitQuery().FirstOrDefaultAsync(x => x.Id == contractId, ct).ConfigureAwait(false);
        if (c is null || c.Status != ContractStatus.PendingApproval || c.ApprovalCycle != cycle) return;
        if (c.Approvals.Any(a => a.Cycle == cycle && a.Decision != ApprovalDecision.Approved)) return;
        if (e.Outcome == WorkflowOutcome.Approved && c.Approvals.Any(a => a.Cycle == cycle) && ContractRules.NextStep(
                ContractRules.RequiredSteps(c.ReviewItems, ContractRules.AutoFlags(c)), c.Approvals.Where(a => a.Cycle == cycle)) is null) return;

        var now = clock.GetUtcNow();
        var decidedBy = ParseUserId(e.DecidedByUserId);
        var decidedName = e.DecidedByName ?? e.DecidedByUserId ?? "工作流程";
        var required = ContractRules.RequiredSteps(c.ReviewItems, ContractRules.AutoFlags(c));
        var tag = $"（工作流程 {e.ProcessId.ToString("N")[..8]}）";

        // 防竄改：送審快照雜湊與目前內容不符，核決結果作廢並退回談判
        var currentHash = ContractRules.ComputeSnapshotHash(c, c.ReviewItems);
        if (e.Outcome == WorkflowOutcome.Approved
            && (c.SnapshotHash is null || !string.Equals(c.SnapshotHash, currentHash, StringComparison.OrdinalIgnoreCase)))
        {
            c.Status = ContractStatus.Negotiating;
            c.SnapshotHash = null;
            c.UpdatedBy = decidedName;
            c.UpdatedAtUtc = now;
            db.ContractEvents.Add(NewEvent(c.Id, ContractEventType.Returned, $"{tag}條款或審閱結果在送審後有異動，核決結果作廢，退回談判", decidedBy, decidedName, now));
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return;
        }

        var outcomes = (e.Steps ?? []).OrderBy(s => s.StepOrder).ToList();
        ContractApproval Record(ContractApprovalStep step, ApprovalDecision decision, string? comment, Guid by, string byName, DateTimeOffset at) => new()
        {
            Id = Guid.NewGuid(), ContractId = c.Id, Cycle = cycle, Step = step, Decision = decision,
            Comment = string.IsNullOrWhiteSpace(comment) ? null : Truncate(comment.Trim(), 1000), DecidedBy = by, DecidedByName = byName, DecidedAt = at
        };

        // 各關核准紀錄（每個步驟只記一次）
        var recorded = new HashSet<ContractApprovalStep>();
        foreach (var s in outcomes.Where(s => s.Result == WorkflowStepResult.Approved))
        {
            if (StepOf(s.NodeId) is not { } step || !recorded.Add(step)) continue;
            var by = ParseUserId(s.DecidedByUserId);
            var name = s.DecidedByName ?? s.DecidedByUserId ?? "工作流程";
            db.ContractApprovals.Add(Record(step, ApprovalDecision.Approved, s.Comment, by, name, s.DecidedAtUtc ?? now));
            db.ContractEvents.Add(NewEvent(c.Id, ContractEventType.Approved, $"{tag}{ContractRules.StepName(step)}：核准", by, name, s.DecidedAtUtc ?? now));
        }

        if (e.Outcome == WorkflowOutcome.Approved)
        {
            // 流程定義未涵蓋的必要步驟（管理者改了節點代碼）依最終結果補記，確保可登錄簽約
            foreach (var step in required.Where(r => !recorded.Contains(r)))
            {
                db.ContractApprovals.Add(Record(step, ApprovalDecision.Approved, "（流程未設定對應關卡，依流程核准結果補記）", decidedBy, decidedName, now));
                db.ContractEvents.Add(NewEvent(c.Id, ContractEventType.Approved, $"{tag}{ContractRules.StepName(step)}：核准（依流程結果補記）", decidedBy, decidedName, now));
            }
        }
        else
        {
            var rejected = outcomes.LastOrDefault(s => s.Result != WorkflowStepResult.Approved);
            var step = (rejected is null ? null : StepOf(rejected.NodeId)) ?? ContractApprovalStep.Pm;
            var by = rejected is null ? decidedBy : ParseUserId(rejected.DecidedByUserId);
            var name = rejected?.DecidedByName ?? rejected?.DecidedByUserId ?? decidedName;
            var comment = string.IsNullOrWhiteSpace(rejected?.Comment ?? e.FinalComment) ? "工作流程駁回" : (rejected?.Comment ?? e.FinalComment)!.Trim();

            if (step == ContractApprovalStep.Executive)
            {
                c.Status = ContractStatus.Cancelled;
                c.SnapshotHash = null;
                db.ContractApprovals.Add(Record(step, ApprovalDecision.Rejected, comment, by, name, rejected?.DecidedAtUtc ?? now));
                db.ContractEvents.Add(NewEvent(c.Id, ContractEventType.Rejected, $"{tag}{ContractRules.StepName(step)}：否決，合約取消（{comment}）", by, name, now));
            }
            else
            {
                c.Status = ContractStatus.Negotiating;
                c.SnapshotHash = null;
                db.ContractApprovals.Add(Record(step, ApprovalDecision.Returned, comment, by, name, rejected?.DecidedAtUtc ?? now));
                db.ContractEvents.Add(NewEvent(c.Id, ContractEventType.Returned, $"{tag}{ContractRules.StepName(step)}：退回修改（{comment}）", by, name, now));
            }
        }

        c.UpdatedBy = decidedName;
        c.UpdatedAtUtc = now;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private static ContractApprovalStep? StepOf(string nodeId) => nodeId switch
    {
        PmNode => ContractApprovalStep.Pm,
        LegalNode => ContractApprovalStep.Legal,
        ExecutiveNode => ContractApprovalStep.Executive,
        _ => null
    };

    private static Guid ParseUserId(string? value) => Guid.TryParse(value, out var id) ? id : Guid.Empty;

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    private static bool TryParseWorkflowKey(string key, out Guid contractId, out int cycle)
    {
        contractId = Guid.Empty;
        cycle = 0;
        var parts = key.Split('-', 2);
        return parts.Length == 2
               && Guid.TryParseExact(parts[0], "N", out contractId)
               && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out cycle);
    }
}

/// <summary>
/// 工作流程結案處理器（BusinessModule = PMS_CONTRACT）：由 SGS.Modules.WFL 的 Outbox 投遞，冪等。
/// </summary>
public sealed class ContractWorkflowCompletionHandler(ContractService contracts) : IWorkflowCompletionHandler
{
    public string BusinessModule => ContractService.WorkflowModule;

    public Task OnCompletedAsync(WorkflowCompletedEvent completed, CancellationToken cancellationToken = default) =>
        contracts.ApplyWorkflowOutcomeAsync(completed, cancellationToken);
}
