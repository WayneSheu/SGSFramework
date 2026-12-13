using Microsoft.EntityFrameworkCore;
using SGS.Modules.PMS.Application.Rules;
using SGS.Modules.PMS.Infrastructure.Dbcontexts;
using SGS.Modules.PMS.Infrastructure.Entities;
using SGSFramework.Core.Workflows;

namespace SGS.Modules.PMS.Application.Services;

internal static class WorkflowVariableReader
{
    public static Guid? Guid(IReadOnlyDictionary<string, object?> variables, string name)
    {
        if (!variables.TryGetValue(name, out var value) || value is null) return null;
        return System.Guid.TryParse(value.ToString()?.Trim('"'), out var id) ? id : null;
    }
}

/// <summary>
/// 規則 pms.coop.overdue：依流程變數 contractId 檢查甲方協力事項逾期狀態。
/// 通知期限已過仍未通知＝Block；通知期限內尚未通知＝ManualReview；其餘通過。輸出 coopOverdueCount。
/// </summary>
public sealed class CoopOverdueRuleEvaluator(PMSDbContext db, HolidayService holidays, TimeProvider clock) : IWorkflowRuleEvaluator
{
    public string RuleKey => "pms.coop.overdue";

    public async Task<WorkflowRuleResult> EvaluateAsync(WorkflowRuleContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var contractId = WorkflowVariableReader.Guid(context.Variables, "contractId");
        if (contractId is null) return WorkflowRuleResult.Review("流程變數缺少 contractId，無法檢查協力事項。");

        var contract = await db.Contracts.AsNoTracking().Where(c => c.Id == contractId)
            .Select(c => new { c.CoopNoticeWorkdays }).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (contract is null) return WorkflowRuleResult.Review("找不到合約，無法檢查協力事項。");

        var items = await db.ContractCoopItems.AsNoTracking().Include(i => i.Notices)
            .Where(i => i.ContractId == contractId && !i.IsDeleted && i.Status == CoopStatus.Pending)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var today = DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(SlaCalculator.Offset).DateTime);
        var calendar = await holidays.LoadCalendarAsync(today.AddDays(-730), today.AddDays(730), cancellationToken).ConfigureAwait(false);

        var overdue = 0;
        var noticeDue = 0;
        foreach (var item in items)
        {
            var days = ContractFulfillmentRules.EffectiveNoticeWorkdays(item.NoticeWorkdays, contract.CoopNoticeWorkdays);
            switch (ContractFulfillmentRules.State(item, item.Notices.Count > 0, today, calendar, days))
            {
                case CoopState.LateNoticeOverdue: overdue++; break;
                case CoopState.LateNoticeDue: noticeDue++; break;
            }
        }

        var outputs = new Dictionary<string, object?> { ["coopOverdueCount"] = overdue + noticeDue };
        if (overdue > 0) return new(WorkflowRuleDecision.Block, [$"有 {overdue} 項甲方協力事項已逾通知期限仍未通知"], outputs);
        if (noticeDue > 0) return new(WorkflowRuleDecision.ManualReview, [$"有 {noticeDue} 項甲方協力事項已逾期，尚在通知期限內"], outputs);
        return new(WorkflowRuleDecision.Pass, [], outputs);
    }
}

/// <summary>
/// 規則 pms.gate.ssdlc：依流程變數 projectId 與參數（卡控節點名稱 Design／Build／Verification／Release）
/// 檢查該節點之前的所有卡控是否已放行；未放行＝Block，無紀錄＝ManualReview。
/// </summary>
public sealed class SsdlcGateRuleEvaluator(PMSDbContext db) : IWorkflowRuleEvaluator
{
    public string RuleKey => "pms.gate.ssdlc";

    public async Task<WorkflowRuleResult> EvaluateAsync(WorkflowRuleContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var projectId = WorkflowVariableReader.Guid(context.Variables, "projectId");
        if (projectId is null) return WorkflowRuleResult.Review("流程變數缺少 projectId，無法檢查卡控節點。");
        if (!Enum.TryParse<GateKind>(context.Argument?.Trim(), ignoreCase: true, out var target))
            return WorkflowRuleResult.Review("規則參數須為卡控節點名稱（Design、Build、Verification、Release）。");

        var gates = await db.ProjectGates.AsNoTracking().Where(g => g.ProjectId == projectId)
            .Select(g => new { g.Gate, g.Status }).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (gates.Count == 0) return WorkflowRuleResult.Review("專案尚無卡控節點紀錄。");

        var current = gates.ToDictionary(g => g.Gate, g => g.Status);
        var open = new List<string>();
        foreach (var gate in GateRule.Order)
        {
            if (gate >= target) break;
            if (!current.TryGetValue(gate, out var status) || status != GateStatus.Approved) open.Add(gate.ToString());
        }

        return open.Count == 0
            ? WorkflowRuleResult.Pass()
            : WorkflowRuleResult.Block($"{target} 之前尚有未放行的卡控節點：{string.Join("、", open)}");
    }
}
