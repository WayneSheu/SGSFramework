using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using SGS.Modules.WFL.Application.Engine;
using SGS.Modules.WFL.Infrastructure.Configurations;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Outbox;
using SGSFramework.Core.UserNotifications;
using SGSFramework.Core.Workflows;

namespace SGS.Modules.WFL.Application.Services;

/// <summary>交易提交後才送出的通知（避免交易回滾卻已通知）</summary>
public sealed class PendingNotifications
{
    private readonly List<UserNotificationRequest> _items = [];
    public IReadOnlyList<UserNotificationRequest> Items => _items;
    public void Add(UserNotificationRequest request) => _items.Add(request);
}

/// <summary>時間軸事件類型</summary>
public static class TimelineEvents
{
    public const string Started = "Started";
    public const string StepCreated = "StepCreated";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
    public const string Returned = "Returned";
    public const string StepApproved = "StepApproved";
    public const string StepRejected = "StepRejected";
    public const string StepReturned = "StepReturned";
    public const string Completed = "Completed";
    public const string Withdrawn = "Withdrawn";
    public const string Warning = "Warning";
    public const string AddSignPre = "AddSignPre";
    public const string AddSignPost = "AddSignPost";
    public const string PreSignReplied = "PreSignReplied";
    public const string Transferred = "Transferred";
    public const string Reminded = "Reminded";
    public const string Escalated = "Escalated";
    public const string Resubmitted = "Resubmitted";
    public const string ActionRun = "ActionRun";
}

/// <summary>
/// 流程執行核心（不自行 SaveChanges，由呼叫端在同一交易內提交）：
/// 進入節點 → 建立關卡與待辦（含代理） → 或結案並寫入 Outbox 完成事件。
/// 推進下一關與簽核決議在同一個資料庫交易內完成，不存在「已提交但未喚醒」的中間狀態；
/// 只有通知來源模組（跨模組副作用）走 Outbox 冪等重試。
/// </summary>
public sealed class WorkflowRuntime(
    WFLDbContext db,
    ApproverResolver resolver,
    IUserDirectory users,
    WorkdayCalendar workdays,
    IMemoryCache cache,
    TimeProvider clock,
    ILogger<WorkflowRuntime> logger)
{
    public const string CompletedEventType = "wf.process.completed";
    public const string ActionEventType = "wf.action.invoke";
    public const string TasksUrl = "/sgs.modules.wfl/tasks";

    /// <summary>取得定義模型（已發佈版本內容不可變，可安全快取）</summary>
    public async Task<WorkflowModel?> LoadModelAsync(Guid definitionId, CancellationToken ct)
    {
        if (cache.TryGetValue(CacheKey(definitionId), out WorkflowModel? cached) && cached is not null) return cached;

        var def = await db.Definitions.AsNoTracking()
            .Where(d => d.Id == definitionId)
            .Select(d => new { d.DefinitionJson, d.Status })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (def is null) return null;

        var model = WorkflowModel.TryParse(def.DefinitionJson, out _);
        if (model is not null && def.Status is DefinitionStatus.Published or DefinitionStatus.Archived)
        {
            cache.Set(CacheKey(definitionId), model, TimeSpan.FromHours(1));
        }

        return model;
    }

    /// <summary>
    /// 執行推進途中穿越的 Action 節點：Notify 交易提交後發送、Invoke 寫入 Outbox（非同步、至少一次）；
    /// SetVariable 已於推進時套用。動作失敗不影響流程前進。
    /// </summary>
    private async Task RunActionsAsync(WorkflowProcess process, NavigationResult nav, PendingNotifications notifications, CancellationToken ct)
    {
        if (nav.Actions.Count == 0) return;
        var now = clock.GetUtcNow();
        var variables = ParseVariables(process.VariablesJson);

        foreach (var node in nav.Actions)
        {
            switch (node.ActionType)
            {
                case ActionKind.SetVariable:
                    AddTimeline(process.Id, TimelineEvents.ActionRun, node, null, null, $"寫入流程變數 {node.VariableName}", now);
                    break;

                case ActionKind.Notify:
                {
                    var resolution = await resolver.ResolveAsync(node with { AllowSelfApproval = true },
                        new ResolveContext(process.InitiatorUserId, process.BusinessModule, variables), ct).ConfigureAwait(false);
                    var ids = resolution.Approvers.Select(a => a.UserId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (ids.Count > 0)
                    {
                        notifications.Add(new UserNotificationRequest
                        {
                            UserIds = ids,
                            Category = NotificationCategories.Approval,
                            Severity = NotificationSeverity.Info,
                            Title = $"{node.Name ?? "流程通知"}：{process.Title}",
                            Message = Truncate(node.ActionArgument, 500) ?? $"單號 {process.BusinessKey}",
                            Url = process.BusinessUrl ?? $"/sgs.modules.wfl/processes/{process.Id}",
                            SourceModule = "SGS.Modules.WFL",
                            SourceRef = process.BusinessKey,
                            DedupKey = $"wfl:notify:{process.Id:N}:{node.Id}:{now.UtcTicks}"
                        });
                    }

                    AddTimeline(process.Id, TimelineEvents.ActionRun, node, null, null, $"已通知 {ids.Count} 人", now);
                    break;
                }

                case ActionKind.Invoke:
                {
                    var messageId = Guid.NewGuid();
                    var context = new WorkflowActionContext(
                        process.Id, process.BusinessModule, process.BusinessKey, node.ActionKey ?? string.Empty, node.Id,
                        node.ActionArgument, $"{process.Id:N}:{node.Id}:{messageId:N}", process.InitiatorUserId,
                        ToDictionary(variables));
                    db.OutboxMessages.Add(new OutboxMessage
                    {
                        Id = messageId,
                        Type = ActionEventType,
                        CorrelationId = process.Id.ToString(),
                        Content = JsonSerializer.Serialize(context, WorkflowModel.JsonOptions),
                        OccurredOnUtc = now.UtcDateTime
                    });
                    AddTimeline(process.Id, TimelineEvents.ActionRun, node, null, null, $"已排入業務動作 {node.ActionKey}", now);
                    break;
                }
            }
        }
    }

    private static Dictionary<string, object?> ToDictionary(JsonNode? variables)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (variables is JsonObject obj)
        {
            foreach (var (key, value) in obj) result[key] = value?.DeepClone();
        }

        return result;
    }

    private static string CacheKey(Guid id) => $"wfl:def:{id:N}";

    public static JsonNode? ParseVariables(string? json)
    {
        try
        {
            return string.IsNullOrWhiteSpace(json) ? new JsonObject() : JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return new JsonObject();
        }
    }

    /// <summary>
    /// 依推進結果進入節點：停在簽核關卡時建立 Step / Tasks；抵達結束節點時結案。
    /// 回傳 null 表成功，否則為錯誤訊息（呼叫端應放棄交易）。
    /// </summary>
    public async Task<string?> EnterAsync(WorkflowProcess process, NavigationResult nav, PendingNotifications notifications, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(process);
        ArgumentNullException.ThrowIfNull(nav);
        ArgumentNullException.ThrowIfNull(notifications);

        if (nav.IsError) return nav.Error;

        if (nav.UpdatedVariables is { } updated) process.VariablesJson = updated.ToJsonString();
        await RunActionsAsync(process, nav, notifications, ct).ConfigureAwait(false);

        if (nav.EndOutcome is { } outcome)
        {
            Complete(process, outcome, process.DecidedByUserId, process.DecidedByName, process.FinalComment, notifications);
            return null;
        }

        var node = nav.WaitAt ?? throw new InvalidOperationException("推進結果缺少等待節點。");
        var now = clock.GetUtcNow();

        var resolution = await resolver.ResolveAsync(node,
            new ResolveContext(process.InitiatorUserId, process.BusinessModule, ParseVariables(process.VariablesJson), process.Id), ct).ConfigureAwait(false);

        foreach (var warning in resolution.Warnings)
        {
            logger.LogWarning("[WFL] 流程 {ProcessId} 關卡 {NodeId}：{Warning}", process.Id, node.Id, warning);
            AddTimeline(process.Id, TimelineEvents.Warning, node, null, null, warning, now);
        }

        if (resolution.Approvers.Count == 0)
        {
            return $"關卡「{node.Name ?? node.Id}」解析不到任何簽核人，且系統未設定可用的系統管理員。";
        }

        var names = await users.GetDisplayNamesAsync(
            resolution.Approvers.SelectMany(a => a.ProxyUserId is null ? [a.UserId] : new[] { a.UserId, a.ProxyUserId }), ct).ConfigureAwait(false);

        process.StepCount += 1;
        process.CurrentNodeId = node.Id;
        var step = new ApprovalStep
        {
            Id = Guid.NewGuid(),
            ProcessId = process.Id,
            StepOrder = process.StepCount,
            NodeId = node.Id,
            StepName = Clip(node.Name ?? node.Id, 100),
            SignMode = node.SignMode,
            Status = StepStatus.Pending,
            CreatedAtUtc = now
        };
        db.Steps.Add(step);

        var sla = await workdays.ComputeAsync(now, node.DueHours, node.EscalateAfterHours, ct).ConfigureAwait(false);
        var seq = 0;
        var notifyUsers = new List<string>();
        foreach (var approver in resolution.Approvers)
        {
            seq++;
            var activeNow = node.SignMode != SignMode.Sequential || seq == 1;
            db.Tasks.Add(new ApprovalTask
            {
                Id = Guid.NewGuid(),
                StepId = step.Id,
                ProcessId = process.Id,
                TaskType = TaskType.Normal,
                SequenceNo = seq,
                AssigneeUserId = approver.UserId,
                AssigneeName = names.GetValueOrDefault(approver.UserId),
                ProxyUserId = approver.ProxyUserId,
                ProxyName = approver.ProxyUserId is null ? null : names.GetValueOrDefault(approver.ProxyUserId),
                Action = activeNow ? TaskAction.Pending : TaskAction.Queued,
                // 順序會簽尚未輪到者，於啟用時才起算期限
                DueAtUtc = activeNow ? sla.DueAtUtc : null,
                NextRemindAtUtc = activeNow ? sla.NextRemindAtUtc : null,
                EscalateAtUtc = activeNow ? sla.EscalateAtUtc : null,
                CreatedAtUtc = now
            });

            if (activeNow)
            {
                notifyUsers.Add(approver.UserId);
                if (approver.ProxyUserId is not null) notifyUsers.Add(approver.ProxyUserId);
            }
        }

        AddTimeline(process.Id, TimelineEvents.StepCreated, node, null, null,
            $"{SignModeName(node.SignMode)}：{string.Join("、", resolution.Approvers.Select(a => names.GetValueOrDefault(a.UserId) ?? a.UserId))}", now);

        NotifyApprovers(process, step.StepName, notifyUsers, notifications);
        return null;
    }

    /// <summary>順序會簽輪到下一位時才起算期限、提醒與升級時間</summary>
    public async Task ApplySlaAsync(ApprovalTask task, WorkflowNode node, DateTimeOffset startUtc, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(node);
        var sla = await workdays.ComputeAsync(startUtc, node.DueHours, node.EscalateAfterHours, ct).ConfigureAwait(false);
        task.DueAtUtc = sla.DueAtUtc;
        task.NextRemindAtUtc = sla.NextRemindAtUtc;
        task.EscalateAtUtc = sla.EscalateAtUtc;
    }

    /// <summary>結案：更新狀態、取消殘留待辦、寫時間軸與 Outbox 完成事件、通知申請人</summary>
    public void Complete(WorkflowProcess process, ProcessStatus outcome, string? decidedById, string? decidedByName, string? comment, PendingNotifications notifications)
    {
        ArgumentNullException.ThrowIfNull(process);
        var now = clock.GetUtcNow();
        process.Status = outcome;
        process.CompletedAtUtc = now;
        process.CurrentNodeId = null;
        process.DecidedByUserId = decidedById;
        process.DecidedByName = decidedByName;
        process.FinalComment = Truncate(comment, WflFieldLimits.Comment);

        AddTimeline(process.Id, outcome == ProcessStatus.Withdrawn ? TimelineEvents.Withdrawn : TimelineEvents.Completed,
            null, decidedById, decidedByName, OutcomeName(outcome), now);

        var evt = new WorkflowCompletedEvent(
            process.Id, process.BusinessModule, process.BusinessKey,
            outcome switch
            {
                ProcessStatus.Approved => WorkflowOutcome.Approved,
                ProcessStatus.Rejected => WorkflowOutcome.Rejected,
                _ => WorkflowOutcome.Withdrawn
            },
            decidedById, decidedByName, process.FinalComment, now);

        db.OutboxMessages.Add(new OutboxMessage
        {
            Type = CompletedEventType,
            CorrelationId = process.Id.ToString(),
            Content = JsonSerializer.Serialize(evt, WorkflowModel.JsonOptions),
            OccurredOnUtc = now.UtcDateTime
        });

        if (outcome != ProcessStatus.Withdrawn)
        {
            notifications.Add(new UserNotificationRequest
            {
                UserIds = [process.InitiatorUserId],
                Category = NotificationCategories.Approval,
                Severity = outcome == ProcessStatus.Approved ? NotificationSeverity.Info : NotificationSeverity.Warning,
                Title = $"簽核{OutcomeName(outcome)}：{process.Title}",
                Message = string.IsNullOrWhiteSpace(process.FinalComment) ? $"單號 {process.BusinessKey}" : $"單號 {process.BusinessKey}；意見：{process.FinalComment}",
                Url = process.BusinessUrl ?? $"/sgs.modules.wfl/processes/{process.Id}",
                SourceModule = "SGS.Modules.WFL",
                SourceRef = process.BusinessKey,
                DedupKey = $"wfl:done:{process.Id:N}"
            });
        }
    }

    public void NotifyApprovers(WorkflowProcess process, string stepName, IEnumerable<string> userIds, PendingNotifications notifications)
    {
        var ids = userIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (ids.Count == 0) return;
        notifications.Add(new UserNotificationRequest
        {
            UserIds = ids,
            Category = NotificationCategories.Approval,
            Title = $"待簽核：{process.Title}",
            Message = $"關卡「{stepName}」；申請人 {process.InitiatorName ?? process.InitiatorUserId}；單號 {process.BusinessKey}",
            Url = TasksUrl,
            SourceModule = "SGS.Modules.WFL",
            SourceRef = process.BusinessKey
        });
    }

    public void AddTimeline(Guid processId, string eventType, WorkflowNode? node, string? actorId, string? actorName, string? comment, DateTimeOffset at,
        string? onBehalfOfId = null, string? onBehalfOfName = null, string? stepName = null) =>
        db.Timeline.Add(new WorkflowTimelineEntry
        {
            ProcessId = processId,
            OccurredAtUtc = at,
            EventType = eventType,
            NodeId = node?.Id,
            StepName = Truncate(stepName ?? node?.Name, 100),
            ActorUserId = actorId,
            ActorName = actorName,
            OnBehalfOfUserId = onBehalfOfId,
            OnBehalfOfName = onBehalfOfName,
            Comment = Truncate(comment, WflFieldLimits.Comment)
        });

    public static string SignModeName(SignMode mode) => mode switch
    {
        SignMode.ParallelAnd => "會簽（全部同意）",
        SignMode.Or => "或簽（任一同意）",
        SignMode.Sequential => "順序會簽",
        _ => "單簽"
    };

    public static string OutcomeName(ProcessStatus status) => status switch
    {
        ProcessStatus.Approved => "核准",
        ProcessStatus.Rejected => "駁回",
        ProcessStatus.Withdrawn => "抽單",
        _ => "進行中"
    };

    public static string Clip(string value, int max) => value.Length <= max ? value : value[..max];

    public static string? Truncate(string? value, int max) =>
        value is null ? null : value.Length <= max ? value : value[..max];
}
