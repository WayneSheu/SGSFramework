using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.WFL.Application.Contracts;
using SGS.Modules.WFL.Application.Engine;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Entities;
using SGSFramework.Core.UserNotifications;

namespace SGS.Modules.WFL.Application.Services;

/// <summary>
/// SLA 逾時巡檢（由排程定時呼叫）：
/// 1. 逾期提醒：待辦已過 <c>NextRemindAtUtc</c> → 通知簽核人（含代理）；首次提醒同時通知申請人；節點設定提醒間隔時排定下一次，達上限後停止；
/// 2. 逾期升級：待辦已過 <c>EscalateAtUtc</c> → 以「受指派人的上層主管」建立升級待辦（原簽核人仍有效），找不到時記錄警告。
/// 每筆待辦獨立短交易並重新驗證狀態（冪等：重複巡檢不會重複提醒或重複升級）；單筆失敗不影響其他筆。
/// 巡檢只比對已預先算好的時間欄位，不在巡檢時重算行事曆。
/// </summary>
public sealed class WorkflowSlaService(
    WFLDbContext db,
    WorkflowRuntime runtime,
    ApprovalTaskFactory taskFactory,
    ApproverResolver resolver,
    WorkdayCalendar workdays,
    WflNotifier notifier,
    IOptions<WflOptions> options,
    TimeProvider clock,
    ILogger<WorkflowSlaService> logger,
    WorkflowWaitService? waits = null)
{
    private enum Mode { Remind, Escalate }

    public async Task<SlaPatrolResultDto> PatrolAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var batch = Math.Clamp(options.Value.SlaPatrolBatchSize, 1, 1000);

        var remindIds = await db.Tasks.AsNoTracking()
            .Where(t => t.Action == TaskAction.Pending && t.NextRemindAtUtc != null && t.NextRemindAtUtc <= now)
            .OrderBy(t => t.NextRemindAtUtc).Select(t => t.Id).Take(batch)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var escalateIds = await db.Tasks.AsNoTracking()
            .Where(t => t.Action == TaskAction.Pending && t.TaskType == TaskType.Normal
                        && t.EscalateAtUtc != null && t.EscalateAtUtc <= now && t.EscalatedAtUtc == null)
            .OrderBy(t => t.EscalateAtUtc).Select(t => t.Id).Take(batch)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        int reminded = 0, escalated = 0, failed = 0;
        foreach (var id in remindIds)
        {
            switch (await ProcessAsync(id, Mode.Remind, cancellationToken).ConfigureAwait(false))
            {
                case true: reminded++; break;
                case null: failed++; break;
            }
        }

        foreach (var id in escalateIds)
        {
            switch (await ProcessAsync(id, Mode.Escalate, cancellationToken).ConfigureAwait(false))
            {
                case true: escalated++; break;
                case null: failed++; break;
            }
        }

        var scanned = remindIds.Union(escalateIds).Count();
        var (resumed, waitFailed) = waits is null ? (0, 0) : await waits.ResumeDueAsync(cancellationToken).ConfigureAwait(false);
        failed += waitFailed;
        var message = $"掃描 {scanned} 筆逾期待辦：提醒 {reminded}、升級 {escalated}、失敗 {failed}；等待期滿續行 {resumed} 筆。";
        logger.LogInformation("[WFL] SLA 巡檢：{Message}", message);
        return new SlaPatrolResultDto(scanned, reminded, escalated, failed, message, resumed);
    }

    /// <returns>true＝已處理；false＝狀態已變更而略過；null＝發生例外</returns>
    private async Task<bool?> ProcessAsync(Guid taskId, Mode mode, CancellationToken ct)
    {
        try
        {
            var keys = await db.Tasks.AsNoTracking().Where(t => t.Id == taskId)
                .Select(t => new { t.ProcessId, t.StepId }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (keys is null) return false;

            var pending = new PendingNotifications();
            var done = await WflTransaction.RunAsync(db, tct => ProcessCoreAsync(taskId, keys.ProcessId, keys.StepId, mode, pending, tct), ct).ConfigureAwait(false);
            if (done) await notifier.FlushAsync(pending, ct).ConfigureAwait(false);
            return done;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            db.ChangeTracker.Clear();
            logger.LogError(ex, "[WFL] SLA 巡檢處理待辦 {TaskId}（{Mode}）失敗。", taskId, mode);
            return null;
        }
    }

    private async Task<bool> ProcessCoreAsync(Guid taskId, Guid processId, Guid stepId, Mode mode, PendingNotifications pending, CancellationToken ct)
    {
        var process = await WorkflowLauncher.LockProcessAsync(db, processId, ct).ConfigureAwait(false);
        if (process is null || process.Status != ProcessStatus.Running) return false;
        var step = await WorkflowLauncher.LockStepAsync(db, stepId, ct).ConfigureAwait(false);
        if (step is null || step.Status != StepStatus.Pending) return false;
        var task = await db.Tasks.FirstOrDefaultAsync(t => t.Id == taskId, ct).ConfigureAwait(false);
        if (task is null || task.Action != TaskAction.Pending) return false;

        var now = clock.GetUtcNow();
        var model = await runtime.LoadModelAsync(process.DefinitionId, ct).ConfigureAwait(false);
        var node = model?.Find(step.NodeId);
        if (node is null) return false;

        return mode == Mode.Remind
            ? await RemindAsync(process, step, task, node, now, pending, ct).ConfigureAwait(false)
            : await EscalateAsync(process, step, task, node, now, pending, ct).ConfigureAwait(false);
    }

    private async Task<bool> RemindAsync(WorkflowProcess process, ApprovalStep step, ApprovalTask task, WorkflowNode node, DateTimeOffset now, PendingNotifications pending, CancellationToken ct)
    {
        if (task.NextRemindAtUtc is not { } due || due > now) return false;

        task.RemindCount += 1;
        task.LastRemindedAtUtc = now;
        task.NextRemindAtUtc = await workdays.NextReminderAsync(now, node.ReminderHours, task.RemindCount, ct).ConfigureAwait(false);

        var who = task.AssigneeName ?? task.AssigneeUserId;
        runtime.AddTimeline(process.Id, TimelineEvents.Reminded, node, null, null, $"逾期提醒（第 {task.RemindCount} 次）：{who}", now, stepName: step.StepName);

        pending.Add(new UserNotificationRequest
        {
            UserIds = (task.ProxyUserId is null ? [task.AssigneeUserId] : new[] { task.AssigneeUserId, task.ProxyUserId }).ToList(),
            Category = NotificationCategories.Approval,
            Severity = NotificationSeverity.Warning,
            Title = $"簽核逾期提醒：{process.Title}",
            Message = $"關卡「{step.StepName}」已超過簽核期限；單號 {process.BusinessKey}",
            Url = WorkflowRuntime.TasksUrl,
            SourceModule = "SGS.Modules.WFL",
            SourceRef = process.BusinessKey,
            DedupKey = $"wfl:remind:{task.Id:N}:{task.RemindCount}"
        });

        if (task.RemindCount == 1)
        {
            pending.Add(new UserNotificationRequest
            {
                UserIds = [process.InitiatorUserId],
                Category = NotificationCategories.Approval,
                Severity = NotificationSeverity.Info,
                Title = $"您的單據簽核逾期：{process.Title}",
                Message = $"關卡「{step.StepName}」由 {who} 簽核，已超過期限；單號 {process.BusinessKey}",
                Url = process.BusinessUrl ?? $"/sgs.modules.wfl/processes/{process.Id}",
                SourceModule = "SGS.Modules.WFL",
                SourceRef = process.BusinessKey,
                DedupKey = $"wfl:overdue:{task.Id:N}"
            });
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    private async Task<bool> EscalateAsync(WorkflowProcess process, ApprovalStep step, ApprovalTask task, WorkflowNode node, DateTimeOffset now, PendingNotifications pending, CancellationToken ct)
    {
        if (task.TaskType != TaskType.Normal || task.EscalatedAtUtc is not null || task.EscalateAtUtc is not { } at || at > now) return false;

        // 以受指派人為起點找上層主管（沿用主管鏈與系統管理員退路），再排除申請人與同關已有待辦者
        var synthetic = new WorkflowNode
        {
            Id = node.Id,
            Name = node.Name,
            Type = NodeType.Approval,
            Approvers = [new ApproverSpec { Type = ApproverKind.InitiatorManager, Level = 1 }],
            AllowSelfApproval = false
        };
        var resolution = await resolver.ResolveAsync(synthetic,
            new ResolveContext(task.AssigneeUserId, process.BusinessModule, WorkflowRuntime.ParseVariables(process.VariablesJson)), ct).ConfigureAwait(false);

        var existing = await db.Tasks.Where(t => t.StepId == step.Id && t.Action != TaskAction.Cancelled)
            .Select(t => t.AssigneeUserId).ToListAsync(ct).ConfigureAwait(false);
        var blocked = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
        if (!node.AllowSelfApproval) blocked.Add(process.InitiatorUserId);

        var targets = resolution.Approvers.Select(a => a.UserId).Where(u => !blocked.Contains(u)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        task.EscalatedAtUtc = now;

        if (targets.Count == 0)
        {
            runtime.AddTimeline(process.Id, TimelineEvents.Warning, node, null, null,
                $"待辦逾期但找不到可升級的上層主管（{task.AssigneeName ?? task.AssigneeUserId}），請人工處理。", now, stepName: step.StepName);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }

        var (created, error) = await taskFactory.CreateAsync(process, step, node, task, TaskType.Escalation, targets, applySla: false, "逾期升級待簽核", pending, ct).ConfigureAwait(false);
        if (error is not null)
        {
            db.ChangeTracker.Clear();
            logger.LogWarning("[WFL] 待辦 {TaskId} 逾期升級失敗：{Error}", task.Id, error.Message);
            throw new InvalidOperationException($"升級失敗：{error.Message}");
        }

        runtime.AddTimeline(process.Id, TimelineEvents.Escalated, node, null, null,
            $"逾期未簽核（{task.AssigneeName ?? task.AssigneeUserId}），升級給 {string.Join("、", created.Select(t => t.AssigneeName ?? t.AssigneeUserId))}", now, stepName: step.StepName);

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }
}
