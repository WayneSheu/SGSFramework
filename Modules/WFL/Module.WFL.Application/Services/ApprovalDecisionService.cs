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
/// 簽核決議（同意 / 駁回 / 退回）。單一交易內：
/// 1. 以 UPDLOCK, ROWLOCK 依序鎖定流程列與關卡列（統一加鎖順序 Process → Step → Task，避免死結）；
/// 2. 驗證待辦仍為待處理、操作者為本人或有效代理人（防 IDOR）、申請人不得簽自己的單；
/// 3. 更新待辦 → 依會簽模式判定整關 → 整關決議時推進下一關或結案（結案寫 Outbox）；
/// 4. 提交後才發送通知。持有鎖期間不呼叫任何外部服務。
/// M2：支援後加簽（同意時帶 <see cref="DecideRequest.AddSignUserIds"/>）、前加簽待辦的回覆（只喚醒原待辦、不評估整關）、
/// 逾時升級待辦的決議（結果複製到父待辦），原簽核人先決議時取消其未處理的升級待辦。
/// </summary>
public sealed class ApprovalDecisionService(
    WFLDbContext db,
    WorkflowRuntime runtime,
    ApprovalTaskFactory taskFactory,
    WflNotifier notifier,
    TimeProvider clock,
    ILogger<ApprovalDecisionService> logger)
{
    public async Task<Result<DecideResultDto>> DecideAsync(Guid taskId, DecideRequest request, WflActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);

        if (!Enum.IsDefined(request.Decision)) return Result.Failure<DecideResultDto>(Error.Validation("WFL.DECISION", "簽核動作不正確。"));
        var comment = request.Comment?.Trim();
        if (comment is { Length: > WflFieldLimits.Comment }) return Result.Failure<DecideResultDto>(Error.Validation("WFL.COMMENT", "簽核意見不可超過 1000 字。"));
        if (request.Decision is DecisionKind.Reject or DecisionKind.Return && string.IsNullOrWhiteSpace(comment))
            return Result.Failure<DecideResultDto>(Error.Validation("WFL.COMMENT_REQUIRED", "駁回或退回時必須填寫意見。"));

        // 先以無鎖查詢取得 ProcessId / StepId，進交易後再依固定順序加鎖並重新驗證
        var keys = await db.Tasks.AsNoTracking().Where(t => t.Id == taskId)
            .Select(t => new { t.ProcessId, t.StepId })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (keys is null) return Result.Failure<DecideResultDto>(Error.NotFound("WFL.TASK_NOT_FOUND", "找不到簽核待辦。"));

        var pending = new PendingNotifications();
        Result<DecideResultDto> result;
        try
        {
            result = await WflTransaction.RunAsync(db, ct => DecideCoreAsync(taskId, keys.ProcessId, keys.StepId, request, comment, actor, pending, ct), cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure<DecideResultDto>(Error.Conflict("WFL.CONCURRENCY", "此關卡已被其他人處理，請重新整理。"));
        }

        if (result.IsSuccess) await notifier.FlushAsync(pending, cancellationToken).ConfigureAwait(false);
        return result;
    }

    private async Task<Result<DecideResultDto>> DecideCoreAsync(Guid taskId, Guid processId, Guid stepId, DecideRequest request, string? comment,
        WflActor actor, PendingNotifications pending, CancellationToken ct)
    {
        var process = await WorkflowLauncher.LockProcessAsync(db, processId, ct).ConfigureAwait(false);
        if (process is null) return Error.NotFound("WFL.PROCESS_NOT_FOUND", "找不到流程。");
        var step = await LockStepAsync(stepId, ct).ConfigureAwait(false);
        if (step is null) return Error.NotFound("WFL.STEP_NOT_FOUND", "找不到簽核關卡。");

        var task = await db.Tasks.FirstOrDefaultAsync(t => t.Id == taskId, ct).ConfigureAwait(false);
        if (task is null) return Error.NotFound("WFL.TASK_NOT_FOUND", "找不到簽核待辦。");

        var role = TaskActorRules.Resolve(actor.UserId, task.AssigneeUserId, task.ProxyUserId);
        if (role == TaskActorRules.ActorRole.None)
        {
            logger.LogWarning("[WFL] 使用者 {UserId} 嘗試處理非本人待辦 {TaskId}（已拒絕）。", actor.UserId, taskId);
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

        if (request.Decision == DecisionKind.Return && task.TaskType is TaskType.PreSign or TaskType.PostSign)
            return Error.Validation("WFL.RETURN_NOT_ALLOWED", "加簽待辦不可退回，請改用同意或駁回。");

        var postTargets = AddSignRules.Normalize(request.AddSignUserIds);
        if (postTargets.Count > 0 && (request.Decision != DecisionKind.Approve || task.TaskType != TaskType.Normal))
            return Error.Validation("WFL.ADDSIGN_POST", "只有一般簽核待辦在「同意」時可以後加簽。");

        var siblings = await db.Tasks.Where(t => t.StepId == step.Id).ToListAsync(ct).ConfigureAwait(false);

        if (postTargets.Count > 0)
        {
            var violation = AddSignRules.Validate(new AdjustmentContext(
                AdjustmentKind.PostSign, actor.UserId, process.InitiatorUserId, node.AllowSelfApproval, node.AllowAddSign, node.AllowTransfer,
                task.TaskType, task.Action, postTargets, LiveAssignees(siblings), siblings.Count(t => t.TaskType is TaskType.PreSign or TaskType.PostSign)));
            if (violation is { } v) return Error.Validation(v.Code, v.Message);
        }

        WorkflowNode? returnTarget = null;
        if (request.Decision == DecisionKind.Return && step.BranchNodeId is not null)
            return Error.Validation("WFL.RETURN_IN_PARALLEL", "平行分支內的關卡不可退回，請改用同意或駁回。");

        if (request.Decision == DecisionKind.Return)
        {
            var targets = await ReturnTargetsAsync(process.Id, node, ct).ConfigureAwait(false);
            returnTarget = targets.FirstOrDefault(t => string.Equals(t.NodeId, request.ReturnToNodeId, StringComparison.Ordinal)) is { } hit
                ? model.Find(hit.NodeId)
                : null;
            if (returnTarget is null) return Error.Validation("WFL.RETURN_TARGET", "退回目標必須是本流程先前已通過的簽核關卡。");
        }

        var now = clock.GetUtcNow();
        task.Action = request.Decision switch
        {
            DecisionKind.Approve => TaskAction.Approved,
            DecisionKind.Reject => TaskAction.Rejected,
            _ => TaskAction.Returned
        };
        task.ActualUserId = actor.UserId;
        task.ActualName = WorkflowRuntime.Truncate(actor.Name, WflFieldLimits.UserName);
        task.Comment = comment;
        task.CompletedAtUtc = now;

        var onBehalf = role == TaskActorRules.ActorRole.Proxy;
        runtime.AddTimeline(process.Id,
            task.TaskType == TaskType.PreSign
                ? TimelineEvents.PreSignReplied
                : request.Decision switch { DecisionKind.Approve => TimelineEvents.Approved, DecisionKind.Reject => TimelineEvents.Rejected, _ => TimelineEvents.Returned },
            node, actor.UserId, actor.Name,
            returnTarget is null ? comment : $"退回至「{returnTarget.Name ?? returnTarget.Id}」：{comment}",
            now, onBehalf ? task.AssigneeUserId : null, onBehalf ? task.AssigneeName : null, step.StepName);

        // 前加簽回覆：只供意見，不評估整關；同一原待辦的前加簽全部回覆後，原待辦恢復待處理
        if (task.TaskType == TaskType.PreSign)
        {
            ResumeParentAfterPreSign(process, step, task, siblings, pending);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return new DecideResultDto(process.Id, process.Status, step.Status, await CurrentStepNameAsync(process, ct).ConfigureAwait(false));
        }

        // 升級待辦的決議視同父待辦的決議：複製結果，並取消其餘未處理的升級待辦
        if (task.TaskType == TaskType.Escalation && task.ParentTaskId is { } parentId && siblings.FirstOrDefault(t => t.Id == parentId) is { } parent)
        {
            parent.Action = task.Action;
            parent.ActualUserId = actor.UserId;
            parent.ActualName = task.ActualName;
            parent.Comment = WorkflowRuntime.Truncate($"（逾時升級由 {actor.Name} 代簽）{comment}", WflFieldLimits.Comment);
            parent.CompletedAtUtc = now;
        }

        // 原簽核人（或升級代簽者）決議後，取消同一待辦下尚未處理的升級待辦
        var decidedRootId = task.TaskType == TaskType.Escalation ? task.ParentTaskId : task.Id;
        foreach (var esc in siblings.Where(t => t.TaskType == TaskType.Escalation && t.ParentTaskId == decidedRootId && t.Action == TaskAction.Pending && t.Id != task.Id))
        {
            esc.Action = TaskAction.Cancelled;
        }

        if (postTargets.Count > 0)
        {
            var (created, error) = await taskFactory.CreateAsync(process, step, node, task, TaskType.PostSign, postTargets, applySla: true, "加簽待簽核", pending, ct).ConfigureAwait(false);
            if (error is not null)
            {
                db.ChangeTracker.Clear();
                return error;
            }

            siblings.AddRange(created);
            runtime.AddTimeline(process.Id, TimelineEvents.AddSignPost, node, actor.UserId, actor.Name,
                $"同意並後加簽：{string.Join("、", created.Select(t => t.AssigneeName ?? t.AssigneeUserId))}", now, stepName: step.StepName);
        }

        var decision = SignModeEvaluator.Evaluate(step.SignMode, siblings.Select(t => new TaskSnapshot(t.Id, t.SequenceNo, t.Action, t.TaskType)).ToList());

        switch (decision.Kind)
        {
            case StepDecisionKind.ActivateNext:
                var next = siblings.First(t => t.Id == decision.NextTaskId);
                next.Action = TaskAction.Pending;
                next.CreatedAtUtc = now;
                await runtime.ApplySlaAsync(next, node, now, ct).ConfigureAwait(false);
                runtime.NotifyApprovers(process, step.StepName, next.ProxyUserId is null ? [next.AssigneeUserId] : [next.AssigneeUserId, next.ProxyUserId], pending);
                break;

            case StepDecisionKind.Approved:
            case StepDecisionKind.Rejected:
            case StepDecisionKind.Returned:
                step.Status = decision.Kind switch
                {
                    StepDecisionKind.Approved => StepStatus.Approved,
                    StepDecisionKind.Rejected => StepStatus.Rejected,
                    _ => StepStatus.Returned
                };
                step.CompletedAtUtc = now;
                foreach (var t in siblings.Where(t => SignModeEvaluator.ShouldCancelOnFinal(t.Action))) t.Action = TaskAction.Cancelled;

                runtime.AddTimeline(process.Id,
                    decision.Kind switch { StepDecisionKind.Approved => TimelineEvents.StepApproved, StepDecisionKind.Rejected => TimelineEvents.StepRejected, _ => TimelineEvents.StepReturned },
                    node, null, null, null, now, stepName: step.StepName);

                process.DecidedByUserId = actor.UserId;
                process.DecidedByName = WorkflowRuntime.Truncate(actor.Name, WflFieldLimits.UserName);
                process.FinalComment = comment;

                var variables = WorkflowRuntime.ParseVariables(process.VariablesJson);
                var nav = decision.Kind switch
                {
                    StepDecisionKind.Approved => WorkflowNavigator.AfterDecision(model, node, approved: true, variables),
                    StepDecisionKind.Rejected => WorkflowNavigator.AfterDecision(model, node, approved: false, variables),
                    _ => NavigationResult.Wait(returnTarget ?? node)
                };

                var advanceError = await runtime.EnterAsync(process, nav, pending, ct, model, step.BranchNodeId).ConfigureAwait(false);
                if (advanceError is not null)
                {
                    db.ChangeTracker.Clear();
                    logger.LogError("[WFL] 流程 {ProcessId} 推進失敗：{Error}", process.Id, advanceError);
                    return Error.Unprocessable("WFL.ADVANCE_FAILED", advanceError);
                }

                break;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new DecideResultDto(process.Id, process.Status, step.Status, await CurrentStepNameAsync(process, ct).ConfigureAwait(false));
    }

    private async Task<string?> CurrentStepNameAsync(WorkflowProcess process, CancellationToken ct) =>
        process.Status == ProcessStatus.Running
            ? await db.Steps.Where(s => s.ProcessId == process.Id && s.Status == StepStatus.Pending).OrderByDescending(s => s.StepOrder).Select(s => s.StepName).FirstOrDefaultAsync(ct).ConfigureAwait(false)
            : null;

    /// <summary>同關仍有效（未取消）的簽核人，供加簽／轉辦檢核「不得重複」</summary>
    internal static IReadOnlyList<string> LiveAssignees(IEnumerable<ApprovalTask> tasks) =>
        tasks.Where(t => t.Action != TaskAction.Cancelled).Select(t => t.AssigneeUserId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>某原待辦的前加簽全部回覆後，原待辦恢復待處理並通知原簽核人</summary>
    private void ResumeParentAfterPreSign(WorkflowProcess process, ApprovalStep step, ApprovalTask replied, List<ApprovalTask> siblings, PendingNotifications pending)
    {
        if (replied.ParentTaskId is not { } parentId) return;
        var parent = siblings.FirstOrDefault(t => t.Id == parentId);
        if (parent is null || parent.Action != TaskAction.WaitingPreSign) return;

        var stillWaiting = siblings.Any(t => t.TaskType == TaskType.PreSign && t.ParentTaskId == parentId && t.Action == TaskAction.Pending);
        if (stillWaiting) return;

        parent.Action = TaskAction.Pending;
        runtime.NotifyApprovers(process, step.StepName,
            parent.ProxyUserId is null ? [parent.AssigneeUserId] : [parent.AssigneeUserId, parent.ProxyUserId], pending);
    }

    /// <summary>可退回的目標：本流程中先前已通過、且仍存在於定義中的簽核關卡（不含目前關卡，依最近者優先、去重）</summary>
    public async Task<IReadOnlyList<ReturnTargetDto>> ReturnTargetsAsync(Guid processId, WorkflowNode currentNode, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(currentNode);
        if (!currentNode.AllowReturn) return [];

        var approved = await db.Steps.AsNoTracking()
            .Where(s => s.ProcessId == processId && s.Status == StepStatus.Approved && s.NodeId != currentNode.Id)
            .OrderByDescending(s => s.StepOrder)
            .Select(s => new { s.NodeId, s.StepName })
            .ToListAsync(ct).ConfigureAwait(false);

        return approved
            .DistinctBy(s => s.NodeId, StringComparer.Ordinal)
            .Select(s => new ReturnTargetDto(s.NodeId, s.StepName))
            .ToList();
    }

    private async Task<ApprovalStep?> LockStepAsync(Guid stepId, CancellationToken ct) =>
        db.Database.IsSqlServer()
            ? (await db.Steps.FromSqlInterpolated($"SELECT * FROM wf.ApprovalSteps WITH (UPDLOCK, ROWLOCK) WHERE Id = {stepId}")
                .ToListAsync(ct).ConfigureAwait(false)).FirstOrDefault()
            : await db.Steps.FirstOrDefaultAsync(s => s.Id == stepId, ct).ConfigureAwait(false);
}
