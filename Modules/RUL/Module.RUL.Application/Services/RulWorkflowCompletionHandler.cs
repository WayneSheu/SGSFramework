using SGSFramework.Core.Workflows;

namespace SGS.Modules.RUL.Application.Services;

/// <summary>
/// 工作流程結案處理器（BusinessModule = RUL）：由 SGS.Modules.WFL 的 Outbox 投遞，
/// 依流程結果核准（規則生效）或駁回變更申請。冪等：申請已不在待審狀態時不做任何事。
/// </summary>
public sealed class RulWorkflowCompletionHandler(RuleAdminService rules) : IWorkflowCompletionHandler
{
    public string BusinessModule => RuleAdminService.WorkflowModule;

    public async Task OnCompletedAsync(WorkflowCompletedEvent completed, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(completed);
        if (!long.TryParse(completed.BusinessKey, out var changeId)) return;

        var decidedBy = completed.DecidedByName ?? completed.DecidedByUserId ?? "工作流程";
        var comment = $"（工作流程 {completed.ProcessId.ToString("N")[..8]}）{completed.FinalComment}".Trim();

        switch (completed.Outcome)
        {
            case WorkflowOutcome.Approved:
            {
                var result = await rules.ApproveViaWorkflowAsync(decidedBy, changeId, comment, cancellationToken).ConfigureAwait(false);
                // 已處理（重送或先前已撤回）視為成功；其他失敗（例如提議內容已不合法）丟出讓 Outbox 重試並保留錯誤
                if (!result.IsSuccess && result.Error?.Code != "RUL.NOT_PENDING")
                    throw new InvalidOperationException($"套用規則變更 {changeId} 失敗：{result.Error?.Detail}");
                break;
            }
            case WorkflowOutcome.Rejected:
            {
                var result = await rules.RejectViaWorkflowAsync(decidedBy, changeId, comment, cancellationToken).ConfigureAwait(false);
                if (!result.IsSuccess && result.Error?.Code != "RUL.NOT_PENDING")
                    throw new InvalidOperationException($"駁回規則變更 {changeId} 失敗：{result.Error?.Detail}");
                break;
            }
            default:
                // 抽單由 RUL 自己的撤回流程處理，無需動作
                break;
        }
    }
}
