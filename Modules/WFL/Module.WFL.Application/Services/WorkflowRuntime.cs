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
    public const string RuleEvaluated = "RuleEvaluated";
    public const string AiReviewStarted = "AiReviewStarted";
    public const string AiReviewDone = "AiReviewDone";
    public const string Reassigned = "Reassigned";
    public const string Waiting = "Waiting";
    public const string WaitDone = "WaitDone";
    public const string Forked = "Forked";
    public const string BranchArrived = "BranchArrived";
    public const string Joined = "Joined";
    public const string SubStarted = "SubStarted";
    public const string SubDone = "SubDone";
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
    ILogger<WorkflowRuntime> logger,
    IEnumerable<IWorkflowRuleEvaluator>? ruleEvaluators = null,
    IWorkflowAiReviewer? aiReviewer = null)
{
    public const string CompletedEventType = "wf.process.completed";
    public const string ActionEventType = "wf.action.invoke";
    public const string AiReviewEventType = "wf.ai.review";

    /// <summary>規則評估逾時（規則須快速、確定性；逾時視為需人工複核）</summary>
    public static readonly TimeSpan RuleTimeout = TimeSpan.FromSeconds(5);

    /// <summary>連續規則節點的處理上限（防止定義異常）</summary>
    private const int MaxRuleHops = 16;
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
    public async Task<string?> EnterAsync(
        WorkflowProcess process, NavigationResult nav, PendingNotifications notifications, CancellationToken ct, WorkflowModel? model = null, string? branchId = null)
    {
        ArgumentNullException.ThrowIfNull(process);
        ArgumentNullException.ThrowIfNull(nav);
        ArgumentNullException.ThrowIfNull(notifications);

        for (var hop = 0; ; hop++)
        {
            if (nav.IsError) return nav.Error;

            if (nav.UpdatedVariables is { } updated) process.VariablesJson = updated.ToJsonString();
            await RunActionsAsync(process, nav, notifications, ct).ConfigureAwait(false);

            if (nav.SystemNode is not { } system) break;
            if (model is null) return $"流程含系統節點「{system.Id}」，但呼叫端未提供流程定義。";
            if (hop >= MaxRuleHops) return "連續規則判定節點過多。";

            if (system.Type == NodeType.SubProcess)
            {
                return await StartSubProcessAsync(process, system, notifications, ct).ConfigureAwait(false);
            }

            if (system.Type == NodeType.Wait)
            {
                var waitNow = clock.GetUtcNow();
                var times = await workdays.ComputeAsync(waitNow, system.WaitHours, 0, ct).ConfigureAwait(false);
                process.CurrentNodeId = system.Id;
                process.WaitUntilUtc = times.DueAtUtc ?? waitNow;
                AddTimeline(process.Id, TimelineEvents.Waiting, system, null, null, $"等待 {system.WaitHours} 個工作小時（至 {process.WaitUntilUtc:yyyy-MM-dd HH:mm} UTC）", waitNow);
                return null;
            }

            if (system.Type == NodeType.AiReview)
            {
                if (aiReviewer is null)
                {
                    MergeAiOutcome(process, system, null, "未安裝 AI 初審模型，改由人工審查。");
                }
                else
                {
                    QueueAiReview(process, system);
                    return null;
                }
            }
            else
            {
                await EvaluateRuleAsync(process, system, ct).ConfigureAwait(false);
            }

            nav = WorkflowNavigator.Walk(model, system.Next, ParseVariables(process.VariablesJson));
        }

        if (nav.ForkAt is { } fork) return await EnterForkAsync(process, fork, model, notifications, ct).ConfigureAwait(false);
        if (nav.JoinAt is { } join) return await ArriveAtJoinAsync(process, join, branchId, model, notifications, ct).ConfigureAwait(false);

        if (nav.EndOutcome is { } outcome)
        {
            await CancelOpenBranchWorkAsync(process, ct).ConfigureAwait(false);
            Complete(process, outcome, process.DecidedByUserId, process.DecidedByName, process.FinalComment, notifications);
            return null;
        }

        var node = nav.WaitAt ?? throw new InvalidOperationException("推進結果缺少等待節點。");
        return await CreateStepAsync(process, node, branchId, notifications, ct).ConfigureAwait(false);
    }

    /// <summary>子流程固定的來源模組代碼（子單沒有業務模組，結案事件由 WFL 自己接手）</summary>
    public const string SubProcessModule = "WFL_SUB";

    /// <summary>巢狀子流程深度上限（父→子→孫…，含最上層共 4 層）</summary>
    public const int MaxSubProcessDepth = 3;

    /// <summary>
    /// 進入 SubProcess 節點：在同一交易內建立子流程並讓它推進到第一個等待點；父流程停在該節點，
    /// 待子流程結案（Outbox 事件）後由 <see cref="WorkflowSubProcessService"/> 續行。
    /// 擋下循環（祖先鏈含同一定義鍵）與過深巢狀；子流程起單失敗時回傳錯誤，整個交易放棄，不靜默吞掉。
    /// </summary>
    private async Task<string?> StartSubProcessAsync(WorkflowProcess parent, WorkflowNode node, PendingNotifications notifications, CancellationToken ct)
    {
        var key = node.SubDefinitionKey ?? string.Empty;
        if (!WorkflowDefinitionValidator.IsValidDefinitionKey(key)) return $"子流程節點「{node.Id}」的定義鍵不正確。";

        // 祖先鏈（含父流程本身）
        var chain = new List<string> { parent.DefinitionKey };
        var cursor = parent.ParentProcessId;
        while (cursor is { } id && chain.Count <= MaxSubProcessDepth + 1)
        {
            // 同一交易內剛建立、尚未儲存的祖先只存在於變更追蹤器，必須先查 Local，否則循環／深度防護會失效
            var tracked = db.Processes.Local.FirstOrDefault(p => p.Id == id);
            var up = tracked is not null
                ? new { tracked.DefinitionKey, tracked.ParentProcessId }
                : await db.Processes.AsNoTracking().Where(p => p.Id == id)
                    .Select(p => new { p.DefinitionKey, p.ParentProcessId }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (up is null) break;
            chain.Add(up.DefinitionKey);
            cursor = up.ParentProcessId;
        }

        if (chain.Contains(key, StringComparer.Ordinal)) return $"子流程節點「{node.Id}」會造成循環呼叫（{string.Join(" → ", chain.AsEnumerable().Reverse())} → {key}）。";
        if (chain.Count > MaxSubProcessDepth) return $"子流程巢狀深度不可超過 {MaxSubProcessDepth} 層。";

        var def = await db.Definitions.AsNoTracking()
            .Where(d => d.DefinitionKey == key && d.Status == DefinitionStatus.Published)
            .Select(d => new { d.Id, d.Version }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (def is null) return $"子流程定義 {key} 尚未發佈。";
        var childModel = await LoadModelAsync(def.Id, ct).ConfigureAwait(false);
        if (childModel is null) return $"子流程定義 {key} 內容無法解析。";

        var businessKey = $"{parent.Id:N}:{node.Id}";
        if (await db.Processes.AnyAsync(p => p.BusinessModule == SubProcessModule && p.BusinessKey == businessKey && p.Status == ProcessStatus.Running, ct).ConfigureAwait(false))
            return $"子流程節點「{node.Id}」已有進行中的子流程。";

        // 只複製白名單變數；底線開頭（引擎內部狀態）一律不傳
        var parentVars = ParseVariables(parent.VariablesJson) as JsonObject ?? new JsonObject();
        var childVars = new JsonObject();
        foreach (var name in node.SubInputVariables.Where(n => !n.StartsWith('_')))
        {
            if (parentVars.TryGetPropertyValue(name, out var value)) childVars[name] = value?.DeepClone();
        }

        var now = clock.GetUtcNow();
        var previous = await db.Processes.AsNoTracking()
            .Where(p => p.BusinessModule == SubProcessModule && p.BusinessKey == businessKey && p.Status != ProcessStatus.Running && p.Status != ProcessStatus.Approved)
            .OrderByDescending(p => p.CreatedAtUtc).Select(p => new { p.Id, p.ResubmitCount }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var child = new WorkflowProcess
        {
            Id = Guid.NewGuid(),
            DefinitionId = def.Id,
            DefinitionKey = key,
            DefinitionVersion = def.Version,
            BusinessModule = SubProcessModule,
            BusinessKey = businessKey,
            Title = Truncate($"{parent.Title}／{node.Name ?? node.Id}", WflFieldLimits.Title) ?? businessKey,
            BusinessUrl = null,
            InitiatorUserId = parent.InitiatorUserId,
            InitiatorName = parent.InitiatorName,
            Status = ProcessStatus.Running,
            VariablesJson = childVars.ToJsonString(),
            PreviousProcessId = previous?.Id,
            ResubmitCount = previous is null ? 0 : previous.ResubmitCount + 1,
            ParentProcessId = parent.Id,
            ParentNodeId = node.Id,
            CreatedAtUtc = now
        };
        db.Processes.Add(child);
        AddTimeline(child.Id, TimelineEvents.Started, childModel.StartNode, parent.InitiatorUserId, parent.InitiatorName,
            $"由父流程「{parent.Title}」的節點「{node.Id}」以 {key} v{def.Version} 起單", now);

        parent.CurrentNodeId = node.Id;
        AddTimeline(parent.Id, TimelineEvents.SubStarted, node, null, null, $"已起子流程 {key} v{def.Version}，等待其結案", now);

        var error = await EnterAsync(child, WorkflowNavigator.FromStart(childModel, childVars), notifications, ct, childModel).ConfigureAwait(false);
        return error is null ? null : $"子流程「{key}」起單失敗：{error}";
    }

    private const string JoinStateKey = "_joins";

    /// <summary>進入平行分支起點：每個分支各自推進並建立關卡；沒有簽核關卡的分支直接視為到達合併點</summary>
    private async Task<string?> EnterForkAsync(WorkflowProcess process, WorkflowNode fork, WorkflowModel? model, PendingNotifications notifications, CancellationToken ct)
    {
        if (model is null) return $"流程含平行分支「{fork.Id}」，但呼叫端未提供流程定義。";
        var join = model.Find(fork.JoinNodeId);
        if (join is null) return $"平行分支「{fork.Id}」找不到合併節點。";

        var now = clock.GetUtcNow();
        process.CurrentNodeId = fork.Id;
        AddTimeline(process.Id, TimelineEvents.Forked, fork, null, null, $"平行進入 {fork.ParallelBranches.Count} 條分支", now);

        foreach (var start in fork.ParallelBranches)
        {
            var n = WorkflowNavigator.Walk(model, start, ParseVariables(process.VariablesJson));
            if (n.IsError) return n.Error;
            if (n.UpdatedVariables is { } updated) process.VariablesJson = updated.ToJsonString();
            await RunActionsAsync(process, n, notifications, ct).ConfigureAwait(false);

            if (n.WaitAt is { } wait)
            {
                var error = await CreateStepAsync(process, wait, start, notifications, ct).ConfigureAwait(false);
                if (error is not null) return error;
            }
            else if (n.JoinAt is not null)
            {
                RegisterArrival(process, join, start);
                AddTimeline(process.Id, TimelineEvents.BranchArrived, join, null, null, $"分支「{start}」無需簽核，直接到達合併點", now);
            }
            else
            {
                return $"平行分支「{fork.Id}」的分支「{start}」推進結果不合法。";
            }
        }

        return await ContinueIfJoinedAsync(process, fork, join, model, notifications, ct).ConfigureAwait(false);
    }

    /// <summary>某分支抵達合併點：登記後判斷是否可繼續</summary>
    private async Task<string?> ArriveAtJoinAsync(WorkflowProcess process, WorkflowNode join, string? branchId, WorkflowModel? model, PendingNotifications notifications, CancellationToken ct)
    {
        if (model is null) return $"流程含合併節點「{join.Id}」，但呼叫端未提供流程定義。";
        if (branchId is null) return $"合併節點「{join.Id}」只能由平行分支抵達。";
        var fork = model.Nodes.FirstOrDefault(n => n.Type == NodeType.Fork && string.Equals(n.JoinNodeId, join.Id, StringComparison.Ordinal));
        if (fork is null) return $"合併節點「{join.Id}」沒有對應的平行分支。";

        RegisterArrival(process, join, branchId);
        AddTimeline(process.Id, TimelineEvents.BranchArrived, join, null, null, $"分支「{branchId}」已通過，到達合併點", clock.GetUtcNow());
        return await ContinueIfJoinedAsync(process, fork, join, model, notifications, ct).ConfigureAwait(false);
    }

    private async Task<string?> ContinueIfJoinedAsync(WorkflowProcess process, WorkflowNode fork, WorkflowNode join, WorkflowModel model, PendingNotifications notifications, CancellationToken ct)
    {
        var arrived = Arrivals(process, join.Id);
        var satisfied = join.JoinMode == JoinMode.Any ? arrived.Count >= 1 : arrived.Count >= fork.ParallelBranches.Count;
        if (!satisfied) return null;

        if (join.JoinMode == JoinMode.Any) await CancelOpenBranchWorkAsync(process, ct).ConfigureAwait(false);
        ClearArrivals(process, join.Id);
        AddTimeline(process.Id, TimelineEvents.Joined, join, null, null,
            join.JoinMode == JoinMode.Any ? "任一分支通過，繼續後續流程" : "所有分支皆已通過，繼續後續流程", clock.GetUtcNow());
        process.CurrentNodeId = join.Id;

        var nav = WorkflowNavigator.Walk(model, join.Next, ParseVariables(process.VariablesJson));
        return await EnterAsync(process, nav, notifications, ct, model, branchId: null).ConfigureAwait(false);
    }

    private static List<string> Arrivals(WorkflowProcess process, string joinId) =>
        ParseVariables(process.VariablesJson) is JsonObject root && root[JoinStateKey] is JsonObject joins && joins[joinId] is JsonArray arr
            ? arr.Select(x => x?.GetValue<string>() ?? string.Empty).Where(x => x.Length > 0).ToList()
            : [];

    private static void RegisterArrival(WorkflowProcess process, WorkflowNode join, string branchId)
    {
        var root = ParseVariables(process.VariablesJson) as JsonObject ?? new JsonObject();
        var joins = root[JoinStateKey] as JsonObject ?? new JsonObject();
        var arr = joins[join.Id] as JsonArray ?? new JsonArray();
        if (!arr.Any(x => string.Equals(x?.GetValue<string>(), branchId, StringComparison.Ordinal))) arr.Add(branchId);
        joins[join.Id] = arr;
        root[JoinStateKey] = joins;
        process.VariablesJson = root.ToJsonString();
    }

    private static void ClearArrivals(WorkflowProcess process, string joinId)
    {
        if (ParseVariables(process.VariablesJson) is JsonObject root && root[JoinStateKey] is JsonObject joins && joins.ContainsKey(joinId))
        {
            joins.Remove(joinId);
            process.VariablesJson = root.ToJsonString();
        }
    }

    /// <summary>作廢流程中仍在進行的平行分支關卡與待辦（任一分支駁回結案、Any 模式合併時使用）；非平行流程不受影響</summary>
    private async Task CancelOpenBranchWorkAsync(WorkflowProcess process, CancellationToken ct)
    {
        // 已追蹤的關卡（例如正在決議的那一關）記憶體狀態可能已改變，須再以記憶體狀態過濾，避免覆蓋剛決議的結果
        var openSteps = (await db.Steps.Where(s => s.ProcessId == process.Id && s.BranchNodeId != null && s.Status == StepStatus.Pending).ToListAsync(ct).ConfigureAwait(false))
            .Where(s => s.Status == StepStatus.Pending).ToList();
        if (openSteps.Count == 0) return;
        var ids = openSteps.Select(s => s.Id).ToList();
        foreach (var s in openSteps) s.Status = StepStatus.Cancelled;
        var tasks = await db.Tasks.Where(t => ids.Contains(t.StepId)).ToListAsync(ct).ConfigureAwait(false);
        foreach (var t in tasks.Where(t => Rules.SignModeEvaluator.ShouldCancelOnFinal(t.Action))) t.Action = TaskAction.Cancelled;
    }

    /// <summary>在節點建立簽核關卡與待辦（含代理、SLA、通知）；<paramref name="branchId"/> 為平行分支起點（非分支時 null）</summary>
    private async Task<string?> CreateStepAsync(WorkflowProcess process, WorkflowNode node, string? branchId, PendingNotifications notifications, CancellationToken ct)
    {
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
        if (branchId is null) process.CurrentNodeId = node.Id;
        var step = new ApprovalStep
        {
            Id = Guid.NewGuid(),
            ProcessId = process.Id,
            StepOrder = process.StepCount,
            NodeId = node.Id,
            BranchNodeId = branchId,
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

    /// <summary>
    /// 同步評估規則節點：找不到評估器、逾時或例外一律視為 ManualReview（並寫警示），結果合併進流程變數
    /// （ruleDecision、ruleReasons，以及評估器輸出的變數）。
    /// </summary>
    private async Task<WorkflowRuleResult> EvaluateRuleAsync(WorkflowProcess process, WorkflowNode node, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var key = node.RuleKey ?? string.Empty;
        var variables = ParseVariables(process.VariablesJson);
        WorkflowRuleResult result;

        var evaluator = (ruleEvaluators ?? []).FirstOrDefault(e => string.Equals(e.RuleKey, key, StringComparison.OrdinalIgnoreCase));
        if (evaluator is null)
        {
            result = WorkflowRuleResult.Review($"找不到規則評估器 {key}，改由人工複核。");
            AddTimeline(process.Id, TimelineEvents.Warning, node, null, null, result.Reasons[0], now);
        }
        else
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(RuleTimeout);
                result = await evaluator.EvaluateAsync(new WorkflowRuleContext(
                    process.Id, process.BusinessModule, process.BusinessKey, key, node.Id, node.ActionArgument, process.InitiatorUserId, ToDictionary(variables)),
                    cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                result = WorkflowRuleResult.Review($"規則 {key} 評估逾時，改由人工複核。");
                AddTimeline(process.Id, TimelineEvents.Warning, node, null, null, result.Reasons[0], now);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "[WFL] 流程 {ProcessId} 規則 {RuleKey} 評估失敗，改由人工複核。", process.Id, key);
                result = WorkflowRuleResult.Review($"規則 {key} 評估失敗，改由人工複核。");
                AddTimeline(process.Id, TimelineEvents.Warning, node, null, null, result.Reasons[0], now);
            }
        }

        var merged = variables is JsonObject o ? (JsonObject)o.DeepClone() : new JsonObject();
        merged["ruleDecision"] = result.Decision.ToString();
        merged["ruleReasons"] = new JsonArray(result.Reasons.Select(r => (JsonNode?)JsonValue.Create(r)).ToArray());
        if (result.Outputs is not null)
        {
            foreach (var (name, value) in result.Outputs)
            {
                if (!string.IsNullOrWhiteSpace(name) && char.IsLetter(name[0]) && name.All(c => char.IsLetterOrDigit(c) || c == '_'))
                    merged[name] = value is null ? null : JsonSerializer.SerializeToNode(value);
            }
        }

        process.VariablesJson = merged.ToJsonString();
        AddTimeline(process.Id, TimelineEvents.RuleEvaluated, node, null, null,
            Truncate($"{node.Name ?? key}：{result.Decision}{(result.Reasons.Count > 0 ? "；" + string.Join("；", result.Reasons) : string.Empty)}", WflFieldLimits.Comment), now);
        return result;
    }

    /// <summary>
    /// 進入 AI 初審節點：流程暫停於該節點，寫入 Outbox 由背景非同步呼叫模型（不佔用交易與鎖）。
    /// 只帶入定義白名單變數與 reviewContext，不送出其他資料。
    /// </summary>
    private void QueueAiReview(WorkflowProcess process, WorkflowNode node)
    {
        var now = clock.GetUtcNow();
        var variables = ParseVariables(process.VariablesJson) as JsonObject ?? new JsonObject();
        var inputs = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var name in node.AiInputVariables)
        {
            if (variables.TryGetPropertyValue(name, out var value)) inputs[name] = value?.DeepClone();
        }

        var context = variables.TryGetPropertyValue("reviewContext", out var rc) && rc is JsonValue rv && rv.TryGetValue<string>(out var text) ? text : null;
        var request = new WorkflowAiReviewRequest(process.Id, process.BusinessModule, process.BusinessKey, process.Title, node.ActionArgument, inputs, context);
        var message = new AiReviewMessage(process.Id, node.Id, Math.Clamp(node.AiTimeoutSeconds, 5, 300), request);

        process.CurrentNodeId = node.Id;
        db.OutboxMessages.Add(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            Type = AiReviewEventType,
            CorrelationId = process.Id.ToString(),
            Content = JsonSerializer.Serialize(message, WorkflowModel.JsonOptions),
            OccurredOnUtc = now.UtcDateTime
        });
        AddTimeline(process.Id, TimelineEvents.AiReviewStarted, node, null, null, "AI 初審進行中（輔助參考，不影響人工簽核）", now);
    }

    /// <summary>
    /// 把 AI 初審結果（或降級原因）寫進流程變數：aiStatus（Done／Fallback）、aiRiskScore、aiRiskLevel、aiSummary、aiFindings。
    /// 降級時 aiRiskLevel 為 Unknown，條件節點可據此走人工關卡。
    /// </summary>
    public void MergeAiOutcome(WorkflowProcess process, WorkflowNode node, WorkflowAiReviewResult? result, string? fallbackReason)
    {
        var now = clock.GetUtcNow();
        var merged = ParseVariables(process.VariablesJson) is JsonObject o ? (JsonObject)o.DeepClone() : new JsonObject();
        if (result is { Success: true })
        {
            var level = result.RiskScore >= node.AiHighRiskThreshold ? "High" : result.RiskScore >= node.AiHighRiskThreshold / 2 ? "Medium" : "Low";
            merged["aiStatus"] = "Done";
            merged["aiRiskScore"] = result.RiskScore;
            merged["aiRiskLevel"] = level;
            merged["aiSummary"] = Truncate(result.Summary, 1000);
            merged["aiFindings"] = new JsonArray(result.Findings.Take(10).Select(f => (JsonNode?)JsonValue.Create(Truncate(f, 300))).ToArray());
            AddTimeline(process.Id, TimelineEvents.AiReviewDone, node, null, null,
                Truncate($"AI 初審完成：風險 {level}（{result.RiskScore}）；{result.Summary}", WflFieldLimits.Comment), now);
        }
        else
        {
            var reason = fallbackReason ?? result?.FailureReason ?? "AI 初審未產出結果。";
            merged["aiStatus"] = "Fallback";
            merged["aiRiskScore"] = null;
            merged["aiRiskLevel"] = "Unknown";
            merged["aiSummary"] = null;
            merged["aiFindings"] = new JsonArray();
            AddTimeline(process.Id, TimelineEvents.Warning, node, null, null, Truncate($"AI 初審降級為人工審查：{reason}", WflFieldLimits.Comment), now);
        }

        process.VariablesJson = merged.ToJsonString();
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
        process.WaitUntilUtc = null;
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

/// <summary>AI 初審 Outbox 訊息內容</summary>
public sealed record AiReviewMessage(Guid ProcessId, string NodeId, int TimeoutSeconds, WorkflowAiReviewRequest Request);
