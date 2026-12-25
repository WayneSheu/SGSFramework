using Microsoft.EntityFrameworkCore;
using SGS.Modules.WFL.Application.Engine;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Entities;
using SGSFramework.Core.Errors;
using SGSFramework.Core.UserNotifications;

namespace SGS.Modules.WFL.Application.Services;

/// <summary>
/// 建立加簽／升級待辦（前加簽、後加簽、逾時升級共用）：驗證人員存在、解析有效代理、起算 SLA、寫時間軸並彙整通知。
/// 不自行 SaveChanges，由呼叫端在同一交易內提交。
/// </summary>
public sealed class ApprovalTaskFactory(
    WFLDbContext db,
    WorkflowRuntime runtime,
    ApproverResolver resolver,
    IUserDirectory users,
    TimeProvider clock)
{
    /// <param name="applySla">加簽待辦沿用節點的期限；升級待辦不再起算（避免再次升級）</param>
    public async Task<(IReadOnlyList<ApprovalTask> Tasks, Error? Error)> CreateAsync(
        WorkflowProcess process, ApprovalStep step, WorkflowNode node, ApprovalTask parent, TaskType type,
        IReadOnlyList<string> userIds, bool applySla, string notifyTitle, PendingNotifications pending, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(process);
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(userIds);
        ArgumentNullException.ThrowIfNull(pending);
        if (type == TaskType.Normal) throw new ArgumentOutOfRangeException(nameof(type), "加簽／升級待辦不可為一般待辦。");

        foreach (var id in userIds)
        {
            if (!await users.IsActiveUserAsync(id, ct).ConfigureAwait(false))
                return ([], Error.Validation("WFL.ADJUST_TARGET", $"使用者 {id} 不存在或已停用。"));
        }

        var now = clock.GetUtcNow();
        var warnings = new List<string>();
        var approvers = await resolver.ResolveProxiesAsync(userIds, process.BusinessModule, warnings, ct).ConfigureAwait(false);
        foreach (var w in warnings) runtime.AddTimeline(process.Id, TimelineEvents.Warning, node, null, null, w, now, stepName: step.StepName);

        var names = await users.GetDisplayNamesAsync(
            approvers.SelectMany(a => a.ProxyUserId is null ? [a.UserId] : new[] { a.UserId, a.ProxyUserId }), ct).ConfigureAwait(false);

        var maxSeq = await db.Tasks.Where(t => t.StepId == step.Id).MaxAsync(t => (int?)t.SequenceNo, ct).ConfigureAwait(false) ?? 0;
        var created = new List<ApprovalTask>(approvers.Count);
        foreach (var approver in approvers)
        {
            var task = new ApprovalTask
            {
                Id = Guid.NewGuid(),
                StepId = step.Id,
                ProcessId = process.Id,
                ParentTaskId = parent.Id,
                TaskType = type,
                SequenceNo = ++maxSeq,
                AssigneeUserId = approver.UserId,
                AssigneeName = names.GetValueOrDefault(approver.UserId),
                ProxyUserId = approver.ProxyUserId,
                ProxyName = approver.ProxyUserId is null ? null : names.GetValueOrDefault(approver.ProxyUserId),
                Action = TaskAction.Pending,
                CreatedAtUtc = now
            };
            if (applySla)
            {
                await runtime.ApplySlaAsync(task, node, now, ct).ConfigureAwait(false);
                task.EscalateAtUtc = null; // 加簽待辦只提醒，不再升級
            }

            db.Tasks.Add(task);
            created.Add(task);
        }

        var notifyIds = approvers.SelectMany(a => a.ProxyUserId is null ? [a.UserId] : new[] { a.UserId, a.ProxyUserId }).ToList();
        if (notifyIds.Count > 0)
        {
            pending.Add(new UserNotificationRequest
            {
                UserIds = notifyIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                Category = NotificationCategories.Approval,
                Title = $"{notifyTitle}：{process.Title}",
                Message = $"關卡「{step.StepName}」；申請人 {process.InitiatorName ?? process.InitiatorUserId}；單號 {process.BusinessKey}",
                Url = WorkflowRuntime.TasksUrl,
                SourceModule = "SGS.Modules.WFL",
                SourceRef = process.BusinessKey
            });
        }

        return (created, null);
    }
}
