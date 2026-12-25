using Microsoft.EntityFrameworkCore;
using SGS.Modules.WFL.Application.Contracts;
using SGS.Modules.WFL.Infrastructure.Configurations;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Entities;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;

namespace SGS.Modules.WFL.Application.Services;

/// <summary>待辦匣、我的申請、流程明細與抽單（唯讀查詢一律 AsNoTracking 並投影為 DTO）</summary>
public sealed class WorkflowQueryService(
    WFLDbContext db,
    WorkflowRuntime runtime,
    ApprovalDecisionService decisions,
    WflNotifier notifier,
    TimeProvider clock)
{
    /// <summary>我的待辦：本人為簽核人，或為建立待辦時解析出的代理人</summary>
    public async Task<WflPage<TaskSummaryDto>> SearchTasksAsync(TaskSearchRequest request, WflActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);
        var page = Math.Max(1, request.Page);
        var size = Math.Clamp(request.PageSize, 1, 100);
        var uid = actor.UserId;

        var q = from t in db.Tasks.AsNoTracking()
                join s in db.Steps.AsNoTracking() on t.StepId equals s.Id
                join p in db.Processes.AsNoTracking() on t.ProcessId equals p.Id
                where t.AssigneeUserId == uid || t.ProxyUserId == uid
                select new { t, s, p };

        q = request.IncludeCompleted
            ? q.Where(x => x.t.ActualUserId == uid || x.t.Action == TaskAction.Pending)
            : q.Where(x => x.t.Action == TaskAction.Pending && x.p.Status == ProcessStatus.Running);

        if (!string.IsNullOrWhiteSpace(request.BusinessModule)) q = q.Where(x => x.p.BusinessModule == request.BusinessModule);
        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var k = request.Keyword.Trim();
            q = q.Where(x => x.p.Title.Contains(k) || x.p.BusinessKey.Contains(k) || (x.p.InitiatorName != null && x.p.InitiatorName.Contains(k)));
        }

        var total = await q.CountAsync(ct).ConfigureAwait(false);
        var rows = await q.OrderBy(x => x.t.Action == TaskAction.Pending ? 0 : 1)
            .ThenByDescending(x => x.t.CreatedAtUtc)
            .Skip((page - 1) * size).Take(size)
            .Select(x => new
            {
                x.t.Id, x.t.ProcessId, x.p.Title, x.p.BusinessModule, x.p.BusinessKey, x.p.BusinessUrl, x.p.DefinitionId,
                x.s.StepName, x.s.NodeId, x.s.SignMode, x.p.InitiatorName, x.t.AssigneeUserId, x.t.AssigneeName, x.t.ProxyUserId,
                x.t.Action, x.t.CreatedAtUtc, x.t.DueAtUtc, x.t.CompletedAtUtc, x.t.TaskType, x.t.TransferredFromName
            })
            .ToListAsync(ct).ConfigureAwait(false);

        var items = new List<TaskSummaryDto>(rows.Count);
        var nowUtc = clock.GetUtcNow();
        foreach (var r in rows)
        {
            IReadOnlyList<ReturnTargetDto> targets = [];
            var canAddSign = false;
            var canTransfer = false;
            if (r.Action == TaskAction.Pending)
            {
                var model = await runtime.LoadModelAsync(r.DefinitionId, ct).ConfigureAwait(false);
                var node = model?.Find(r.NodeId);
                if (node is not null)
                {
                    // 前／後加簽待辦不可退回；只有一般待辦可再加簽或轉辦
                    if (r.TaskType is not (TaskType.PreSign or TaskType.PostSign)) targets = await decisions.ReturnTargetsAsync(r.ProcessId, node, ct).ConfigureAwait(false);
                    canAddSign = r.TaskType == TaskType.Normal && node.AllowAddSign;
                    canTransfer = r.TaskType == TaskType.Normal && node.AllowTransfer;
                }
            }

            items.Add(new TaskSummaryDto(
                r.Id, r.ProcessId, r.Title, r.BusinessModule, r.BusinessKey, r.BusinessUrl, r.StepName, r.SignMode, r.InitiatorName,
                r.AssigneeUserId, r.AssigneeName,
                !string.Equals(r.AssigneeUserId, uid, StringComparison.OrdinalIgnoreCase),
                r.Action, r.CreatedAtUtc, r.DueAtUtc, r.CompletedAtUtc, targets.Count > 0, targets,
                r.TaskType, canAddSign, canTransfer, r.Action == TaskAction.Pending && r.DueAtUtc is { } due && due < nowUtc, r.TransferredFromName));
        }

        return new WflPage<TaskSummaryDto>(items, total, page, size);
    }

    public async Task<int> CountPendingTasksAsync(WflActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var uid = actor.UserId;
        return await db.Tasks.AsNoTracking()
            .Where(t => (t.AssigneeUserId == uid || t.ProxyUserId == uid) && t.Action == TaskAction.Pending)
            .Join(db.Processes.AsNoTracking().Where(p => p.Status == ProcessStatus.Running), t => t.ProcessId, p => p.Id, (t, _) => t.Id)
            .CountAsync(ct).ConfigureAwait(false);
    }

    /// <summary>流程查詢：一般使用者只看自己申請的；工作流管理者可查全部</summary>
    public async Task<WflPage<ProcessSummaryDto>> SearchProcessesAsync(ProcessSearchRequest request, WflActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);
        var page = Math.Max(1, request.Page);
        var size = Math.Clamp(request.PageSize, 1, 100);

        var q = db.Processes.AsNoTracking();
        if (request.MineOnly || !actor.IsWorkflowAdmin) q = q.Where(p => p.InitiatorUserId == actor.UserId);
        if (request.Status is { } status) q = q.Where(p => p.Status == status);
        if (!string.IsNullOrWhiteSpace(request.BusinessModule)) q = q.Where(p => p.BusinessModule == request.BusinessModule);
        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var k = request.Keyword.Trim();
            q = q.Where(p => p.Title.Contains(k) || p.BusinessKey.Contains(k));
        }

        var total = await q.CountAsync(ct).ConfigureAwait(false);
        var rows = await q.OrderByDescending(p => p.CreatedAtUtc)
            .Skip((page - 1) * size).Take(size)
            .Select(p => new ProcessSummaryDto(
                p.Id, p.Title, p.BusinessModule, p.BusinessKey, p.BusinessUrl, p.DefinitionKey, p.DefinitionVersion, p.InitiatorName, p.Status,
                db.Steps.Where(s => s.ProcessId == p.Id && s.Status == StepStatus.Pending).OrderByDescending(s => s.StepOrder).Select(s => s.StepName).FirstOrDefault(),
                p.CreatedAtUtc, p.CompletedAtUtc, p.ResubmitCount))
            .ToListAsync(ct).ConfigureAwait(false);
        return new WflPage<ProcessSummaryDto>(rows, total, page, size);
    }

    /// <summary>流程明細：申請人、曾經或目前的簽核人／代理人、工作流管理者可檢視</summary>
    public async Task<Result<ProcessDetailDto>> GetProcessAsync(Guid processId, WflActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var p = await db.Processes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == processId, ct).ConfigureAwait(false);
        if (p is null) return Result.Failure<ProcessDetailDto>(Error.NotFound("WFL.PROCESS_NOT_FOUND", "找不到流程。"));
        return await BuildDetailAsync(p, actor, ct).ConfigureAwait(false);
    }

    /// <summary>依業務單查詢最近一筆流程明細（業務頁面嵌入時間軸用）</summary>
    public async Task<Result<ProcessDetailDto>> GetByBusinessKeyAsync(string businessModule, string businessKey, WflActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var p = await db.Processes.AsNoTracking()
            .Where(x => x.BusinessModule == businessModule && x.BusinessKey == businessKey)
            .OrderByDescending(x => x.CreatedAtUtc)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (p is null) return Result.Failure<ProcessDetailDto>(Error.NotFound("WFL.PROCESS_NOT_FOUND", "此業務單沒有簽核流程。"));
        return await BuildDetailAsync(p, actor, ct).ConfigureAwait(false);
    }

    private async Task<Result<ProcessDetailDto>> BuildDetailAsync(WorkflowProcess p, WflActor actor, CancellationToken ct)
    {
        var tasks = await db.Tasks.AsNoTracking().Where(t => t.ProcessId == p.Id).OrderBy(t => t.SequenceNo).ToListAsync(ct).ConfigureAwait(false);
        var uid = actor.UserId;
        var involved = string.Equals(p.InitiatorUserId, uid, StringComparison.OrdinalIgnoreCase)
            || tasks.Any(t => string.Equals(t.AssigneeUserId, uid, StringComparison.OrdinalIgnoreCase)
                              || string.Equals(t.ProxyUserId, uid, StringComparison.OrdinalIgnoreCase)
                              || string.Equals(t.ActualUserId, uid, StringComparison.OrdinalIgnoreCase));
        if (!involved && !actor.IsWorkflowAdmin)
            return Result.Failure<ProcessDetailDto>(Error.Forbidden("WFL.PROCESS_FORBIDDEN", "您無權檢視此流程。"));

        var steps = await db.Steps.AsNoTracking().Where(s => s.ProcessId == p.Id).OrderBy(s => s.StepOrder).ToListAsync(ct).ConfigureAwait(false);
        var timeline = await db.Timeline.AsNoTracking().Where(t => t.ProcessId == p.Id).OrderBy(t => t.OccurredAtUtc).ThenBy(t => t.Id)
            .Select(t => new TimelineEntryDto(t.OccurredAtUtc, t.EventType, t.NodeId, t.StepName, t.ActorName, t.OnBehalfOfName, t.Comment))
            .ToListAsync(ct).ConfigureAwait(false);

        var stepDtos = steps.Select(s => new StepDto(
            s.Id, s.StepOrder, s.NodeId, s.StepName, s.SignMode, s.Status, s.CreatedAtUtc, s.CompletedAtUtc,
            tasks.Where(t => t.StepId == s.Id).Select(t => new StepTaskDto(
                t.Id, t.SequenceNo, t.AssigneeUserId, t.AssigneeName, t.ProxyName, t.Action, t.ActualName, t.Comment, t.CompletedAtUtc,
                t.TaskType, t.DueAtUtc, t.ParentTaskId, t.TransferredFromName)).ToList()))
            .ToList();

        var summary = new ProcessSummaryDto(
            p.Id, p.Title, p.BusinessModule, p.BusinessKey, p.BusinessUrl, p.DefinitionKey, p.DefinitionVersion, p.InitiatorName, p.Status,
            string.Join(" ／ ", steps.Where(s => s.Status == StepStatus.Pending).OrderBy(s => s.StepOrder).Select(s => s.StepName)),
            p.CreatedAtUtc, p.CompletedAtUtc, p.ResubmitCount);

        var canWithdraw = p.Status == ProcessStatus.Running
            && (string.Equals(p.InitiatorUserId, uid, StringComparison.OrdinalIgnoreCase) || actor.IsWorkflowAdmin);

        var children = await db.Processes.AsNoTracking().Where(c => c.ParentProcessId == p.Id).OrderBy(c => c.CreatedAtUtc)
            .Select(c => new ChildProcessDto(c.Id, c.DefinitionKey, c.DefinitionVersion, c.ParentNodeId, c.Status)).ToListAsync(ct).ConfigureAwait(false);

        return new ProcessDetailDto(summary, p.InitiatorUserId, p.FinalComment, p.DecidedByName, stepDtos, timeline, canWithdraw, p.PreviousProcessId, p.ResubmitCount,
            p.ParentProcessId, children);
    }

    private static readonly System.Text.Json.JsonSerializerOptions PlainJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly System.Text.RegularExpressions.Regex SensitiveName =
        new("pass|secret|token|key|credential|idcard|national|account|card|phone|mobile|email", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>流程變數唯讀檢視：與流程明細相同的可見範圍；底線開頭（引擎內部狀態）略過，疑似敏感名稱遮罩，值最長 500 字</summary>
    public async Task<Result<IReadOnlyList<ProcessVariableDto>>> GetVariablesAsync(Guid processId, WflActor actor, CancellationToken ct)
    {
        var detail = await GetProcessAsync(processId, actor, ct).ConfigureAwait(false);
        if (detail.IsFailure) return Result.Failure<IReadOnlyList<ProcessVariableDto>>(detail.Error);

        var json = await db.Processes.AsNoTracking().Where(p => p.Id == processId).Select(p => p.VariablesJson).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var list = new List<ProcessVariableDto>();
        if (WorkflowRuntime.ParseVariables(json) is System.Text.Json.Nodes.JsonObject obj)
        {
            foreach (var (name, value) in obj.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                if (name.StartsWith('_')) continue;
                if (SensitiveName.IsMatch(name)) { list.Add(new ProcessVariableDto(name, "[Masked]", true)); continue; }
                var text = value?.ToJsonString(PlainJson) ?? "null";
                list.Add(new ProcessVariableDto(name, text.Length > 500 ? text[..500] + "…" : text, false));
            }
        }

        return Result.Success<IReadOnlyList<ProcessVariableDto>>(list);
    }

    /// <summary>同一業務單的流程歷程（含抽單、駁回後重送），新到舊；申請人、曾參與的簽核人與工作流管理者可檢視</summary>
    public async Task<Result<IReadOnlyList<ProcessSummaryDto>>> GetHistoryAsync(string businessModule, string businessKey, WflActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var uid = actor.UserId;
        var rows = await db.Processes.AsNoTracking()
            .Where(p => p.BusinessModule == businessModule && p.BusinessKey == businessKey)
            .OrderByDescending(p => p.CreatedAtUtc)
            .Select(p => new
            {
                Summary = new ProcessSummaryDto(
                    p.Id, p.Title, p.BusinessModule, p.BusinessKey, p.BusinessUrl, p.DefinitionKey, p.DefinitionVersion, p.InitiatorName, p.Status,
                    db.Steps.Where(s => s.ProcessId == p.Id && s.Status == StepStatus.Pending).OrderByDescending(s => s.StepOrder).Select(s => s.StepName).FirstOrDefault(),
                    p.CreatedAtUtc, p.CompletedAtUtc, p.ResubmitCount),
                p.InitiatorUserId,
                Involved = db.Tasks.Any(t => t.ProcessId == p.Id && (t.AssigneeUserId == uid || t.ProxyUserId == uid || t.ActualUserId == uid))
            })
            .ToListAsync(ct).ConfigureAwait(false);

        if (rows.Count == 0) return Result.Failure<IReadOnlyList<ProcessSummaryDto>>(Error.NotFound("WFL.PROCESS_NOT_FOUND", "此業務單沒有簽核流程。"));
        var allowed = actor.IsWorkflowAdmin
            || rows.Any(r => r.Involved || string.Equals(r.InitiatorUserId, uid, StringComparison.OrdinalIgnoreCase));
        if (!allowed) return Result.Failure<IReadOnlyList<ProcessSummaryDto>>(Error.Forbidden("WFL.PROCESS_FORBIDDEN", "您無權檢視此流程。"));
        return Result.Success<IReadOnlyList<ProcessSummaryDto>>(rows.Select(r => r.Summary).ToList());
    }

    /// <summary>抽單：申請人本人或工作流管理者</summary>
    public async Task<Result<bool>> WithdrawAsync(Guid processId, WithdrawRequest request, WflActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);
        if (request.Reason is { Length: > WflFieldLimits.Comment }) return Result.Failure<bool>(Error.Validation("WFL.COMMENT", "抽單原因不可超過 1000 字。"));

        var p = await db.Processes.AsNoTracking().Where(x => x.Id == processId).Select(x => new { x.InitiatorUserId, x.Status }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (p is null) return Result.Failure<bool>(Error.NotFound("WFL.PROCESS_NOT_FOUND", "找不到流程。"));
        if (!actor.IsWorkflowAdmin && !string.Equals(p.InitiatorUserId, actor.UserId, StringComparison.OrdinalIgnoreCase))
            return Result.Failure<bool>(Error.Forbidden("WFL.NOT_INITIATOR", "只有申請人可以抽單。"));
        if (p.Status != ProcessStatus.Running) return Result.Failure<bool>(Error.Conflict("WFL.PROCESS_CLOSED", "流程已結案，無法抽單。"));

        var pending = new PendingNotifications();
        var ok = await WorkflowLauncher.WithdrawCore(db, runtime, processId, actor.UserId, actor.Name, request.Reason?.Trim(), pending, ct).ConfigureAwait(false);
        if (!ok) return Result.Failure<bool>(Error.Conflict("WFL.PROCESS_CLOSED", "流程已結案，無法抽單。"));
        await notifier.FlushAsync(pending, ct).ConfigureAwait(false);
        return Result.Success(true);
    }
}
