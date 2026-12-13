using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SGS.Modules.WFL.Application.Contracts;
using SGS.Modules.WFL.Infrastructure.Configurations;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Entities;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;
using SGSFramework.Core.Workflows;

namespace SGS.Modules.WFL.Application.Services;

/// <summary>
/// 在途單批次改派（人員離職、長期請假）：把某人在執行中流程的待辦（一般待辦、尚未輪到的順序待辦）改派給另一人。
/// 每個流程獨立交易（鎖流程後重新驗證），遵守職責分離與「同關不得重複簽核人」；不符者略過並回報原因，不影響其他流程。
/// 單次最多處理 <see cref="MaxTasks"/> 筆待辦。
/// </summary>
public sealed class WorkflowReassignService(
    WFLDbContext db,
    WorkflowRuntime runtime,
    ApproverResolver resolver,
    IUserDirectory users,
    WflNotifier notifier,
    TimeProvider clock,
    ILogger<WorkflowReassignService> logger)
{
    public const int MaxTasks = 200;

    public async Task<Result<ReassignResultDto>> ReassignAsync(ReassignRequest request, WflActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);

        var fromUser = request.FromUserId?.Trim();
        var to = request.ToUserId?.Trim();
        var reason = request.Reason?.Trim();
        if (string.IsNullOrEmpty(fromUser) || string.IsNullOrEmpty(to)) return Result.Failure<ReassignResultDto>(Error.Validation("WFL.REASSIGN_USERS", "請指定原簽核人與新簽核人。"));
        if (string.Equals(fromUser, to, StringComparison.OrdinalIgnoreCase)) return Result.Failure<ReassignResultDto>(Error.Validation("WFL.REASSIGN_SAME", "新簽核人不可與原簽核人相同。"));
        if (reason is { Length: > WflFieldLimits.Comment }) return Result.Failure<ReassignResultDto>(Error.Validation("WFL.COMMENT", "原因不可超過 1000 字。"));
        if (!await users.IsActiveUserAsync(to, ct).ConfigureAwait(false)) return Result.Failure<ReassignResultDto>(Error.Validation("WFL.ADJUST_TARGET", $"使用者 {to} 不存在或已停用。"));

        var rows = await (from t in db.Tasks.AsNoTracking()
                          join p in db.Processes.AsNoTracking() on t.ProcessId equals p.Id
                          where p.Status == ProcessStatus.Running && t.AssigneeUserId == fromUser
                                && t.TaskType == TaskType.Normal && (t.Action == TaskAction.Pending || t.Action == TaskAction.Queued)
                          orderby t.CreatedAtUtc
                          select new { t.Id, t.ProcessId }).Take(MaxTasks).ToListAsync(ct).ConfigureAwait(false);

        var skipped = new List<string>();
        var reassigned = 0;
        foreach (var group in rows.GroupBy(r => r.ProcessId))
        {
            ct.ThrowIfCancellationRequested();
            var pending = new PendingNotifications();
            try
            {
                var (done, notes) = await WflTransaction.RunAsync(db, token => CoreAsync(group.Key, group.Select(g => g.Id).ToList(), fromUser, to, reason, actor, pending, token), ct).ConfigureAwait(false);
                reassigned += done;
                skipped.AddRange(notes);
                if (done > 0) await notifier.FlushAsync(pending, ct).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
                skipped.Add($"流程 {group.Key.ToString("N")[..8]}：同時被其他操作更新，請重試。");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                db.ChangeTracker.Clear();
                logger.LogError(ex, "[WFL] 流程 {ProcessId} 批次改派失敗。", group.Key);
                skipped.Add($"流程 {group.Key.ToString("N")[..8]}：改派失敗。");
            }
        }

        logger.LogInformation("[WFL] 管理者批次改派：符合 {Matched} 筆、成功 {Done} 筆、略過 {Skipped} 筆。", rows.Count, reassigned, skipped.Count);
        return new ReassignResultDto(rows.Count, reassigned, skipped);
    }

    private async Task<(int Done, List<string> Notes)> CoreAsync(Guid processId, List<Guid> taskIds, string fromUser, string to, string? reason, WflActor actor, PendingNotifications pending, CancellationToken ct)
    {
        var notes = new List<string>();
        var process = await WorkflowLauncher.LockProcessAsync(db, processId, ct).ConfigureAwait(false);
        if (process is null || process.Status != ProcessStatus.Running) return (0, notes);

        var model = await runtime.LoadModelAsync(process.DefinitionId, ct).ConfigureAwait(false);
        var tasks = await db.Tasks.Where(t => taskIds.Contains(t.Id)).ToListAsync(ct).ConfigureAwait(false);
        var steps = await db.Steps.Where(s => tasks.Select(t => t.StepId).Contains(s.Id)).ToListAsync(ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var tag = processId.ToString("N")[..8];
        var done = 0;

        var warnings = new List<string>();
        var resolved = (await resolver.ResolveProxiesAsync([to], process.BusinessModule, warnings, ct).ConfigureAwait(false)).First();
        var names = await users.GetDisplayNamesAsync(resolved.ProxyUserId is null ? [resolved.UserId] : [resolved.UserId, resolved.ProxyUserId], ct).ConfigureAwait(false);

        foreach (var task in tasks)
        {
            var step = steps.FirstOrDefault(s => s.Id == task.StepId);
            var node = model?.Find(step?.NodeId);
            if (step is null || node is null || step.Status != StepStatus.Pending
                || !string.Equals(task.AssigneeUserId, fromUser, StringComparison.OrdinalIgnoreCase)
                || task.TaskType != TaskType.Normal || task.Action is not (TaskAction.Pending or TaskAction.Queued))
            {
                continue;
            }

            if (!node.AllowSelfApproval && string.Equals(to, process.InitiatorUserId, StringComparison.OrdinalIgnoreCase))
            {
                notes.Add($"流程 {tag}「{step.StepName}」：職責分離，新簽核人是申請人，已略過。");
                continue;
            }

            var live = await db.Tasks.Where(t => t.StepId == step.Id && t.Action != TaskAction.Cancelled).Select(t => t.AssigneeUserId).ToListAsync(ct).ConfigureAwait(false);
            if (live.Any(u => string.Equals(u, resolved.UserId, StringComparison.OrdinalIgnoreCase)))
            {
                notes.Add($"流程 {tag}「{step.StepName}」：新簽核人已在同一關卡，已略過。");
                continue;
            }

            task.TransferredFromUserId = task.AssigneeUserId;
            task.TransferredFromName = task.AssigneeName;
            task.AssigneeUserId = resolved.UserId;
            task.AssigneeName = names.GetValueOrDefault(resolved.UserId);
            task.ProxyUserId = resolved.ProxyUserId;
            task.ProxyName = resolved.ProxyUserId is null ? null : names.GetValueOrDefault(resolved.ProxyUserId);

            foreach (var esc in await db.Tasks.Where(t => t.ParentTaskId == task.Id && t.TaskType == TaskType.Escalation && t.Action == TaskAction.Pending).ToListAsync(ct).ConfigureAwait(false))
                esc.Action = TaskAction.Cancelled;

            runtime.AddTimeline(process.Id, TimelineEvents.Reassigned, node, actor.UserId, actor.Name,
                $"管理者改派：{task.TransferredFromName ?? fromUser} → {task.AssigneeName ?? task.AssigneeUserId}" + (string.IsNullOrWhiteSpace(reason) ? "" : $"；{reason}"),
                now, stepName: step.StepName);
            if (task.Action == TaskAction.Pending)
                runtime.NotifyApprovers(process, step.StepName, task.ProxyUserId is null ? [task.AssigneeUserId] : [task.AssigneeUserId, task.ProxyUserId], pending);
            done++;
        }

        if (done > 0) await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return (done, notes);
    }
}
