using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SGS.Modules.WFL.Application.Contracts;
using SGS.Modules.WFL.Application.Engine;
using SGS.Modules.WFL.Application.Rules;
using SGS.Modules.WFL.Infrastructure.Configurations;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Entities;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;

namespace SGS.Modules.WFL.Application.Services;

/// <summary>
/// 前加簽與轉辦（後加簽併在簽核決議中處理）。與 <see cref="ApprovalDecisionService"/> 相同的交易與加鎖順序：
/// 鎖定流程列 → 關卡列 → 待辦，驗證本人／有效代理人與職責分離後才異動；提交後才發送通知。
/// </summary>
public sealed class ApprovalAdjustmentService(
    WFLDbContext db,
    WorkflowRuntime runtime,
    ApprovalTaskFactory taskFactory,
    ApproverResolver resolver,
    IUserDirectory users,
    WflNotifier notifier,
    TimeProvider clock,
    ILogger<ApprovalAdjustmentService> logger)
{
    /// <summary>前加簽：原待辦暫停（WaitingPreSign），請指定人員先回覆意見；全部回覆後原待辦恢復待處理</summary>
    public Task<Result<bool>> AddSignAsync(Guid taskId, AddSignRequest request, WflActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return RunAsync(taskId, AdjustmentKind.PreSign, request.UserIds, request.Comment, actor, cancellationToken);
    }

    /// <summary>轉辦：把待辦改派給另一人（重算代理人）</summary>
    public Task<Result<bool>> TransferAsync(Guid taskId, TransferRequest request, WflActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return RunAsync(taskId, AdjustmentKind.Transfer, [request.ToUserId], request.Comment, actor, cancellationToken);
    }

    private async Task<Result<bool>> RunAsync(Guid taskId, AdjustmentKind kind, IReadOnlyList<string>? userIds, string? rawComment, WflActor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var comment = rawComment?.Trim();
        if (comment is { Length: > WflFieldLimits.Comment }) return Result.Failure<bool>(Error.Validation("WFL.COMMENT", "意見不可超過 1000 字。"));
        var targets = AddSignRules.Normalize(userIds);

        var keys = await db.Tasks.AsNoTracking().Where(t => t.Id == taskId)
            .Select(t => new { t.ProcessId, t.StepId })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (keys is null) return Result.Failure<bool>(Error.NotFound("WFL.TASK_NOT_FOUND", "找不到簽核待辦。"));

        var pending = new PendingNotifications();
        Result<bool> result;
        try
        {
            result = await WflTransaction.RunAsync(db, ct => CoreAsync(taskId, keys.ProcessId, keys.StepId, kind, targets, comment, actor, pending, ct), cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure<bool>(Error.Conflict("WFL.CONCURRENCY", "此關卡已被其他人處理，請重新整理。"));
        }

        if (result.IsSuccess) await notifier.FlushAsync(pending, cancellationToken).ConfigureAwait(false);
        return result;
    }

    private async Task<Result<bool>> CoreAsync(Guid taskId, Guid processId, Guid stepId, AdjustmentKind kind, IReadOnlyList<string> targets, string? comment,
        WflActor actor, PendingNotifications pending, CancellationToken ct)
    {
        var process = await WorkflowLauncher.LockProcessAsync(db, processId, ct).ConfigureAwait(false);
        if (process is null) return Error.NotFound("WFL.PROCESS_NOT_FOUND", "找不到流程。");
        var step = db.Database.IsSqlServer()
            ? (await db.Steps.FromSqlInterpolated($"SELECT * FROM wf.ApprovalSteps WITH (UPDLOCK, ROWLOCK) WHERE Id = {stepId}").ToListAsync(ct).ConfigureAwait(false)).FirstOrDefault()
            : await db.Steps.FirstOrDefaultAsync(s => s.Id == stepId, ct).ConfigureAwait(false);
        if (step is null) return Error.NotFound("WFL.STEP_NOT_FOUND", "找不到簽核關卡。");

        var task = await db.Tasks.FirstOrDefaultAsync(t => t.Id == taskId, ct).ConfigureAwait(false);
        if (task is null) return Error.NotFound("WFL.TASK_NOT_FOUND", "找不到簽核待辦。");

        var role = TaskActorRules.Resolve(actor.UserId, task.AssigneeUserId, task.ProxyUserId);
        if (role == TaskActorRules.ActorRole.None)
        {
            logger.LogWarning("[WFL] 使用者 {UserId} 嘗試對非本人待辦 {TaskId} 加簽或轉辦（已拒絕）。", actor.UserId, taskId);
            return Error.Forbidden("WFL.NOT_ASSIGNEE", "您不是此待辦的簽核人或有效代理人。");
        }

        if (process.Status != ProcessStatus.Running) return Error.Conflict("WFL.PROCESS_CLOSED", "流程已結案。");
        if (step.Status != StepStatus.Pending || task.Action != TaskAction.Pending)
            return Error.Conflict("WFL.TASK_CLOSED", "此待辦已處理或已不需簽核。");

        var model = await runtime.LoadModelAsync(process.DefinitionId, ct).ConfigureAwait(false);
        var node = model?.Find(step.NodeId);
        if (model is null || node is null) return Error.Unexpected("WFL.MODEL", "找不到流程定義或關卡節點。");

        if (!node.AllowSelfApproval && string.Equals(actor.UserId, process.InitiatorUserId, StringComparison.OrdinalIgnoreCase))
            return Error.Forbidden("WFL.SOD", "職責分離：申請人不得簽核自己的單。");

        var siblings = await db.Tasks.Where(t => t.StepId == step.Id).ToListAsync(ct).ConfigureAwait(false);
        var violation = AddSignRules.Validate(new AdjustmentContext(
            kind, actor.UserId, process.InitiatorUserId, node.AllowSelfApproval, node.AllowAddSign, node.AllowTransfer,
            task.TaskType, task.Action, targets, ApprovalDecisionService.LiveAssignees(siblings),
            siblings.Count(t => t.TaskType is TaskType.PreSign or TaskType.PostSign)));
        if (violation is { } v)
        {
            return v.Code == "WFL.SOD" ? Error.Forbidden(v.Code, v.Message) : Error.Validation(v.Code, v.Message);
        }

        var now = clock.GetUtcNow();
        var onBehalfId = role == TaskActorRules.ActorRole.Proxy ? task.AssigneeUserId : null;
        var onBehalfName = role == TaskActorRules.ActorRole.Proxy ? task.AssigneeName : null;

        if (kind == AdjustmentKind.PreSign)
        {
            var (created, error) = await taskFactory.CreateAsync(process, step, node, task, TaskType.PreSign, targets, applySla: true, "請協助審閱", pending, ct).ConfigureAwait(false);
            if (error is not null)
            {
                db.ChangeTracker.Clear();
                return error;
            }

            task.Action = TaskAction.WaitingPreSign;
            runtime.AddTimeline(process.Id, TimelineEvents.AddSignPre, node, actor.UserId, actor.Name,
                $"前加簽：{string.Join("、", created.Select(t => t.AssigneeName ?? t.AssigneeUserId))}" + (string.IsNullOrWhiteSpace(comment) ? "" : $"；{comment}"),
                now, onBehalfId, onBehalfName, step.StepName);
        }
        else
        {
            var targetId = targets[0];
            if (!await users.IsActiveUserAsync(targetId, ct).ConfigureAwait(false))
                return Error.Validation("WFL.ADJUST_TARGET", $"使用者 {targetId} 不存在或已停用。");

            var warnings = new List<string>();
            var resolved = (await resolver.ResolveProxiesAsync([targetId], process.BusinessModule, warnings, ct).ConfigureAwait(false)).First();
            foreach (var w in warnings) runtime.AddTimeline(process.Id, TimelineEvents.Warning, node, null, null, w, now, stepName: step.StepName);

            var names = await users.GetDisplayNamesAsync(
                resolved.ProxyUserId is null ? [resolved.UserId] : [resolved.UserId, resolved.ProxyUserId], ct).ConfigureAwait(false);

            var fromId = task.AssigneeUserId;
            var fromName = task.AssigneeName;
            task.TransferredFromUserId = fromId;
            task.TransferredFromName = fromName;
            task.AssigneeUserId = resolved.UserId;
            task.AssigneeName = names.GetValueOrDefault(resolved.UserId);
            task.ProxyUserId = resolved.ProxyUserId;
            task.ProxyName = resolved.ProxyUserId is null ? null : names.GetValueOrDefault(resolved.ProxyUserId);

            // 已升級的待辦轉辦後，未處理的升級待辦失去意義
            foreach (var esc in siblings.Where(t => t.TaskType == TaskType.Escalation && t.ParentTaskId == task.Id && t.Action == TaskAction.Pending))
            {
                esc.Action = TaskAction.Cancelled;
            }

            runtime.AddTimeline(process.Id, TimelineEvents.Transferred, node, actor.UserId, actor.Name,
                $"轉辦給 {task.AssigneeName ?? task.AssigneeUserId}" + (string.IsNullOrWhiteSpace(comment) ? "" : $"：{comment}"),
                now, onBehalfId, onBehalfName, step.StepName);
            runtime.NotifyApprovers(process, step.StepName,
                task.ProxyUserId is null ? [task.AssigneeUserId] : [task.AssigneeUserId, task.ProxyUserId], pending);
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }
}
