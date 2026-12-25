using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using SGS.Modules.WFL.Application.Contracts;
using SGS.Modules.WFL.Application.Engine;
using SGS.Modules.WFL.Application.Extensions;
using SGS.Modules.WFL.Application.Services;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Entities;
using SGSFramework.Core.Calendars;
using SGSFramework.Core.Errors;
using SGSFramework.Core.UserNotifications;
using SGSFramework.Core.Workflows;
using Xunit;

namespace SGS.Modules.WFL.Tests;

/// <summary>可手動調整的時鐘（測試逾期巡檢用）</summary>
internal sealed class MutableClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Set(DateTimeOffset value) => _now = value;
}

/// <summary>M2：前／後加簽、轉辦、SLA 逾期提醒與升級、抽單後重送串聯（InMemory 資料庫）</summary>
public sealed class WflM2ServiceTests : IAsyncLifetime
{
    // 2026-12-14（星期一）10:00 台北時間
    private static readonly DateTimeOffset Start = new(2026, 12, 14, 10, 0, 0, TimeSpan.FromHours(8));

    private ServiceProvider _root = null!;
    private AsyncServiceScope _scope;
    private readonly FakeDirectory _directory = new();
    private readonly FakeOrg _org = new();
    private readonly RecordingHandler _handler = new();
    private readonly MutableClock _clock = new(Start);
    private readonly IUserNotificationPublisher _publisher = Substitute.For<IUserNotificationPublisher>();

    private IServiceProvider Sp => _scope.ServiceProvider;
    private WFLDbContext Db => Sp.GetRequiredService<WFLDbContext>();
    private IWorkflowLauncher Launcher => Sp.GetRequiredService<IWorkflowLauncher>();
    private ApprovalDecisionService Decisions => Sp.GetRequiredService<ApprovalDecisionService>();
    private ApprovalAdjustmentService Adjust => Sp.GetRequiredService<ApprovalAdjustmentService>();
    private WorkflowSlaService Sla => Sp.GetRequiredService<WorkflowSlaService>();
    private WorkflowQueryService Queries => Sp.GetRequiredService<WorkflowQueryService>();

    private static WflActor A(string id) => new(id, $"{id}-名", false);

    public Task InitializeAsync()
    {
        var services = new ServiceCollection();
        services.AddDbContext<WFLDbContext>(o => o.UseInMemoryDatabase(Guid.NewGuid().ToString()));
        services.AddLogging();
        services.AddSingleton<TimeProvider>(_clock);
        services.AddModuleWflApplication(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Wfl:TimeZoneId"] = "Asia/Taipei"
        }).Build());
        services.AddSingleton<IUserDirectory>(_directory);
        services.AddSingleton<IOrgHierarchyReader>(_org);
        services.AddSingleton<IWorkCalendarProvider, NullWorkCalendarProvider>();
        services.AddSingleton(_publisher);
        services.AddSingleton<IWorkflowCompletionHandler>(_handler);
        _root = services.BuildServiceProvider();
        _scope = _root.CreateAsyncScope();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _scope.DisposeAsync();
        await _root.DisposeAsync();
    }

    private static ApproverSpec U(string id) => new() { Type = ApproverKind.User, Value = id };

    private async Task PublishAsync(string key, SignMode mode = SignMode.Single, string[]? approvers = null, Func<WorkflowNode, WorkflowNode>? tweak = null)
    {
        var node = new WorkflowNode
        {
            Id = "s1", Type = NodeType.Approval, Name = "第一關", SignMode = mode,
            Approvers = (approvers ?? ["m1"]).Select(U).ToList(), OnApproved = "ok", OnRejected = "no"
        };
        if (tweak is not null) node = tweak(node);
        var model = new WorkflowModel
        {
            Nodes =
            [
                new WorkflowNode { Id = "start", Type = NodeType.Start, Next = "s1" },
                node,
                new WorkflowNode { Id = "ok", Type = NodeType.End, Outcome = ProcessStatus.Approved },
                new WorkflowNode { Id = "no", Type = NodeType.End, Outcome = ProcessStatus.Rejected }
            ]
        };
        WorkflowDefinitionValidator.Validate(model).Should().BeEmpty();
        (await Sp.GetRequiredService<WorkflowDefinitionService>().SeedPublishedAsync(key, key, "TST", "測試", model, default)).Should().BeTrue();
    }

    private Task<WorkflowStartResult> StartAsync(string key, string businessKey = "B-1") =>
        Launcher.StartAsync(new WorkflowStartRequest
        {
            DefinitionKey = key, BusinessModule = "TST", BusinessKey = businessKey, Title = "測試單", InitiatorUserId = "applicant"
        });

    private async Task<ApprovalTask> PendingOf(string user, TaskType? type = null) =>
        await Db.Tasks.AsNoTracking().SingleAsync(t => t.AssigneeUserId == user && t.Action == TaskAction.Pending && (type == null || t.TaskType == type));

    private async Task<DecideResultDto> Decide(string user, DecisionKind d = DecisionKind.Approve, string? comment = null, params string[] addSign)
    {
        var task = await PendingOf(user);
        var r = await Decisions.DecideAsync(task.Id, new DecideRequest(d, comment, null, addSign.Length == 0 ? null : addSign), A(user));
        r.IsSuccess.Should().BeTrue(r.IsSuccess ? null : r.Error.Message);
        return r.Value!;
    }

    private async Task<ProcessStatus> StatusAsync() => (await Db.Processes.AsNoTracking().OrderByDescending(p => p.CreatedAtUtc).FirstAsync()).Status;

    // ---------------- 前加簽 ----------------

    [Fact]
    public async Task PreSign_Pauses_Original_Then_Resumes_After_Reply()
    {
        await PublishAsync("t.pre");
        (await StartAsync("t.pre")).Started.Should().BeTrue();
        var original = await PendingOf("m1");

        (await Adjust.AddSignAsync(original.Id, new AddSignRequest(["x1"], "請先看"), A("m1"))).IsSuccess.Should().BeTrue();

        (await Db.Tasks.AsNoTracking().SingleAsync(t => t.Id == original.Id)).Action.Should().Be(TaskAction.WaitingPreSign);
        var pre = await PendingOf("x1", TaskType.PreSign);
        pre.ParentTaskId.Should().Be(original.Id);

        // 暫停中的原待辦不能簽
        var blocked = await Decisions.DecideAsync(original.Id, new DecideRequest(DecisionKind.Approve, null), A("m1"));
        blocked.IsSuccess.Should().BeFalse();
        blocked.Error.Type.Should().Be(ErrorType.Conflict);

        // 加簽人回覆（同意）→ 不推進整關，只喚醒原待辦
        var reply = await Decide("x1", comment: "沒問題");
        reply.ProcessStatus.Should().Be(ProcessStatus.Running);
        (await Db.Tasks.AsNoTracking().SingleAsync(t => t.Id == original.Id)).Action.Should().Be(TaskAction.Pending);

        (await Decide("m1")).ProcessStatus.Should().Be(ProcessStatus.Approved);
        (await Db.Timeline.AsNoTracking().Where(t => t.EventType == TimelineEvents.AddSignPre || t.EventType == TimelineEvents.PreSignReplied).CountAsync()).Should().Be(2);
        await _publisher.Received().PublishAsync(Arg.Is<UserNotificationRequest>(r => r.UserIds.Contains("x1") && r.Title.StartsWith("請協助審閱")), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PreSign_Waits_For_All_Replies_And_Rejection_Is_Advisory_Only()
    {
        await PublishAsync("t.pre2");
        (await StartAsync("t.pre2")).Started.Should().BeTrue();
        var original = await PendingOf("m1");
        (await Adjust.AddSignAsync(original.Id, new AddSignRequest(["x1", "x2"], null), A("m1"))).IsSuccess.Should().BeTrue();

        await Decide("x1", DecisionKind.Reject, "有疑慮");
        (await Db.Tasks.AsNoTracking().SingleAsync(t => t.Id == original.Id)).Action.Should().Be(TaskAction.WaitingPreSign, "還有人沒回覆");
        (await StatusAsync()).Should().Be(ProcessStatus.Running, "前加簽的駁回只是意見，不會駁回整關");

        await Decide("x2");
        (await Db.Tasks.AsNoTracking().SingleAsync(t => t.Id == original.Id)).Action.Should().Be(TaskAction.Pending);
    }

    [Fact]
    public async Task PreSign_Task_Cannot_Return_Or_AddSign_Again()
    {
        await PublishAsync("t.pre3");
        (await StartAsync("t.pre3")).Started.Should().BeTrue();
        var original = await PendingOf("m1");
        (await Adjust.AddSignAsync(original.Id, new AddSignRequest(["x1"], null), A("m1"))).IsSuccess.Should().BeTrue();
        var pre = await PendingOf("x1");

        (await Decisions.DecideAsync(pre.Id, new DecideRequest(DecisionKind.Return, "退"), A("x1"))).Error.Code.Should().Be("WFL.RETURN_NOT_ALLOWED");
        (await Adjust.AddSignAsync(pre.Id, new AddSignRequest(["x2"], null), A("x1"))).Error.Code.Should().Be("WFL.ADJUST_TASK_TYPE");
        (await Adjust.TransferAsync(pre.Id, new TransferRequest("x2", null), A("x1"))).Error.Code.Should().Be("WFL.ADJUST_TASK_TYPE");
    }

    [Fact]
    public async Task AddSign_Is_Denied_For_Non_Assignee_And_When_Node_Disallows()
    {
        await PublishAsync("t.deny", tweak: n => n with { AllowAddSign = false });
        (await StartAsync("t.deny")).Started.Should().BeTrue();
        var task = await PendingOf("m1");

        (await Adjust.AddSignAsync(task.Id, new AddSignRequest(["x1"], null), A("intruder"))).Error.Type.Should().Be(ErrorType.Forbidden);
        (await Adjust.AddSignAsync(task.Id, new AddSignRequest(["x1"], null), A("m1"))).Error.Code.Should().Be("WFL.ADJUST_NOT_ALLOWED");
        (await Adjust.AddSignAsync(task.Id, new AddSignRequest(["disabled-user"], null), A("m1"))).IsSuccess.Should().BeFalse();
        (await Db.Tasks.CountAsync()).Should().Be(1, "失敗不留下任何加簽待辦");
    }

    // ---------------- 後加簽 ----------------

    [Fact]
    public async Task PostSign_Requires_All_Added_Approvers_Before_Step_Passes()
    {
        await PublishAsync("t.post");
        (await StartAsync("t.post")).Started.Should().BeTrue();

        (await Decide("m1", comment: "同意，請 x1 x2 續簽", addSign: ["x1", "x2"])).ProcessStatus.Should().Be(ProcessStatus.Running);
        (await Db.Tasks.AsNoTracking().CountAsync(t => t.TaskType == TaskType.PostSign && t.Action == TaskAction.Pending)).Should().Be(2);

        (await Decide("x1")).ProcessStatus.Should().Be(ProcessStatus.Running);
        (await Decide("x2")).ProcessStatus.Should().Be(ProcessStatus.Approved);
        (await Sp.GetRequiredService<WorkflowOutboxDispatcher>().DispatchPendingAsync(default)).Should().Be(1);
        _handler.Received.Should().ContainSingle(e => e.Outcome == WorkflowOutcome.Approved);
    }

    [Fact]
    public async Task PostSign_Rejection_Rejects_Step_And_Cancels_Others()
    {
        await PublishAsync("t.post2");
        (await StartAsync("t.post2")).Started.Should().BeTrue();
        await Decide("m1", addSign: ["x1", "x2"]);

        (await Decide("x1", DecisionKind.Reject, "不同意")).ProcessStatus.Should().Be(ProcessStatus.Rejected);
        (await Db.Tasks.AsNoTracking().SingleAsync(t => t.AssigneeUserId == "x2")).Action.Should().Be(TaskAction.Cancelled);
    }

    [Fact]
    public async Task PostSign_Only_Allowed_On_Approve_Of_Normal_Task()
    {
        await PublishAsync("t.post3");
        (await StartAsync("t.post3")).Started.Should().BeTrue();
        var task = await PendingOf("m1");

        var onReject = await Decisions.DecideAsync(task.Id, new DecideRequest(DecisionKind.Reject, "不", null, ["x1"]), A("m1"));
        onReject.Error.Code.Should().Be("WFL.ADDSIGN_POST");

        var self = await Decisions.DecideAsync(task.Id, new DecideRequest(DecisionKind.Approve, null, null, ["m1"]), A("m1"));
        self.Error.Code.Should().Be("WFL.ADJUST_SELF");
        var initiator = await Decisions.DecideAsync(task.Id, new DecideRequest(DecisionKind.Approve, null, null, ["applicant"]), A("m1"));
        initiator.Error.Code.Should().Be("WFL.SOD");
        (await Db.Tasks.AsNoTracking().SingleAsync(t => t.Id == task.Id)).Action.Should().Be(TaskAction.Pending, "驗證失敗不得改動待辦");
    }

    [Fact]
    public async Task PostSign_In_Sequential_Defers_Next_Approver()
    {
        await PublishAsync("t.post4", SignMode.Sequential, ["m1", "m2"]);
        (await StartAsync("t.post4")).Started.Should().BeTrue();

        await Decide("m1", addSign: ["x1"]);
        (await Db.Tasks.AsNoTracking().SingleAsync(t => t.AssigneeUserId == "m2")).Action.Should().Be(TaskAction.Queued, "後加簽未完成前不輪到下一位");

        await Decide("x1");
        (await Db.Tasks.AsNoTracking().SingleAsync(t => t.AssigneeUserId == "m2")).Action.Should().Be(TaskAction.Pending);
        (await Decide("m2")).ProcessStatus.Should().Be(ProcessStatus.Approved);
    }

    // ---------------- 轉辦 ----------------

    [Fact]
    public async Task Transfer_Reassigns_Task_And_Keeps_History()
    {
        await PublishAsync("t.tr");
        (await StartAsync("t.tr")).Started.Should().BeTrue();
        var task = await PendingOf("m1");

        (await Adjust.TransferAsync(task.Id, new TransferRequest("m2", "我出差"), A("m1"))).IsSuccess.Should().BeTrue();

        var moved = await Db.Tasks.AsNoTracking().SingleAsync(t => t.Id == task.Id);
        moved.AssigneeUserId.Should().Be("m2");
        moved.TransferredFromUserId.Should().Be("m1");

        (await Decisions.DecideAsync(task.Id, new DecideRequest(DecisionKind.Approve, null), A("m1"))).Error.Type.Should().Be(ErrorType.Forbidden, "原簽核人轉辦後失去權限");
        (await Queries.SearchTasksAsync(new TaskSearchRequest(), A("m2"), default)).Items.Should().ContainSingle(i => i.TransferredFromName == "m1-名");
        (await Decide("m2")).ProcessStatus.Should().Be(ProcessStatus.Approved);
    }

    [Fact]
    public async Task Transfer_Rules_Self_Initiator_Duplicate_And_Proxy()
    {
        await PublishAsync("t.tr2", SignMode.ParallelAnd, ["m1", "m2"]);
        (await StartAsync("t.tr2")).Started.Should().BeTrue();
        var task = await PendingOf("m1");

        (await Adjust.TransferAsync(task.Id, new TransferRequest("m1", null), A("m1"))).Error.Code.Should().Be("WFL.ADJUST_SELF");
        (await Adjust.TransferAsync(task.Id, new TransferRequest("applicant", null), A("m1"))).Error.Type.Should().Be(ErrorType.Forbidden);
        (await Adjust.TransferAsync(task.Id, new TransferRequest("m2", null), A("m1"))).Error.Code.Should().Be("WFL.ADJUST_DUPLICATE");

        // 轉辦對象正在代理中 → 重算代理人
        Db.UserProxies.Add(new UserProxy
        {
            Id = Guid.NewGuid(), PrincipalUserId = "m3", ProxyUserId = "p3", ScopeModule = "ALL", IsActive = true,
            StartAtUtc = Start.AddDays(-1), EndAtUtc = Start.AddDays(7), CreatedBy = "t", CreatedAtUtc = Start
        });
        await Db.SaveChangesAsync();
        (await Adjust.TransferAsync(task.Id, new TransferRequest("m3", null), A("m1"))).IsSuccess.Should().BeTrue();
        (await Db.Tasks.AsNoTracking().SingleAsync(t => t.Id == task.Id)).ProxyUserId.Should().Be("p3");
    }

    // ---------------- SLA 逾期巡檢 ----------------

    [Fact]
    public async Task Sla_Remind_Once_Is_Idempotent_And_Notifies_Assignee_And_Initiator()
    {
        await PublishAsync("t.sla", tweak: n => n with { DueHours = 4 });
        (await StartAsync("t.sla")).Started.Should().BeTrue();
        var task = await PendingOf("m1");
        task.DueAtUtc.Should().Be(new DateTimeOffset(2026, 12, 14, 14, 0, 0, TimeSpan.FromHours(8)));

        _clock.Set(task.DueAtUtc!.Value.AddMinutes(-1));
        (await Sla.PatrolAsync()).Should().Match<SlaPatrolResultDto>(r => r.Scanned == 0);

        _clock.Set(task.DueAtUtc.Value.AddMinutes(1));
        var first = await Sla.PatrolAsync();
        first.Reminded.Should().Be(1);
        var again = await Sla.PatrolAsync();
        again.Reminded.Should().Be(0, "間隔為 0 只提醒一次；重複巡檢不會重複提醒");

        (await Db.Timeline.AsNoTracking().CountAsync(t => t.EventType == TimelineEvents.Reminded)).Should().Be(1);
        await _publisher.Received(1).PublishAsync(Arg.Is<UserNotificationRequest>(r => r.UserIds.Contains("m1") && r.Title.StartsWith("簽核逾期提醒")), Arg.Any<CancellationToken>());
        await _publisher.Received(1).PublishAsync(Arg.Is<UserNotificationRequest>(r => r.UserIds.Contains("applicant") && r.Title.StartsWith("您的單據簽核逾期")), Arg.Any<CancellationToken>());
        var queried = (await Queries.SearchTasksAsync(new TaskSearchRequest(), A("m1"), default)).Items.Single();
        queried.IsOverdue.Should().BeTrue();
    }

    [Fact]
    public async Task Sla_Repeating_Reminder_Stops_At_MaxReminders()
    {
        await PublishAsync("t.rep", tweak: n => n with { DueHours = 2, ReminderHours = 2 });
        (await StartAsync("t.rep")).Started.Should().BeTrue();

        var total = 0;
        for (var i = 0; i < 6; i++)
        {
            _clock.Set(_clock.GetUtcNow().AddDays(3));
            total += (await Sla.PatrolAsync()).Reminded;
        }

        total.Should().Be(3, "預設最多提醒 3 次");
        (await Db.Tasks.AsNoTracking().SingleAsync()).NextRemindAtUtc.Should().BeNull();
    }

    [Fact]
    public async Task Sla_Escalates_To_Assignees_Manager_And_Result_Copies_To_Original()
    {
        _org.Chains["m1"] = new ManagerChain([new(0, 10, "boss", 5)], [10]);
        await PublishAsync("t.esc", tweak: n => n with { DueHours = 4, EscalateAfterHours = 4 });
        (await StartAsync("t.esc")).Started.Should().BeTrue();
        var original = await PendingOf("m1");
        original.EscalateAtUtc.Should().Be(new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.FromHours(8)));

        _clock.Set(original.EscalateAtUtc!.Value.AddMinutes(1));
        var result = await Sla.PatrolAsync();
        result.Escalated.Should().Be(1);
        (await Sla.PatrolAsync()).Escalated.Should().Be(0, "升級只會發生一次");

        var esc = await PendingOf("boss", TaskType.Escalation);
        esc.ParentTaskId.Should().Be(original.Id);
        (await Db.Tasks.AsNoTracking().SingleAsync(t => t.Id == original.Id)).Action.Should().Be(TaskAction.Pending, "原簽核人仍有效");

        (await Decide("boss")).ProcessStatus.Should().Be(ProcessStatus.Approved);
        var parent = await Db.Tasks.AsNoTracking().SingleAsync(t => t.Id == original.Id);
        parent.Action.Should().Be(TaskAction.Approved);
        parent.ActualUserId.Should().Be("boss");
        parent.Comment.Should().Contain("逾時升級");
        (await Db.Timeline.AsNoTracking().AnyAsync(t => t.EventType == TimelineEvents.Escalated)).Should().BeTrue();
    }

    [Fact]
    public async Task Original_Assignee_Deciding_First_Cancels_Escalation_Task()
    {
        _org.Chains["m1"] = new ManagerChain([new(0, 10, "boss", 5)], [10]);
        await PublishAsync("t.esc2", SignMode.ParallelAnd, ["m1", "m2"], n => n with { DueHours = 2, EscalateAfterHours = 2 });
        (await StartAsync("t.esc2")).Started.Should().BeTrue();

        _clock.Set(_clock.GetUtcNow().AddDays(3));
        (await Sla.PatrolAsync()).Escalated.Should().BeGreaterThan(0);
        var esc = await Db.Tasks.AsNoTracking().SingleAsync(t => t.TaskType == TaskType.Escalation && t.AssigneeUserId == "boss");

        (await Decide("m1")).ProcessStatus.Should().Be(ProcessStatus.Running);
        (await Db.Tasks.AsNoTracking().SingleAsync(t => t.Id == esc.Id)).Action.Should().Be(TaskAction.Cancelled);
        (await Decisions.DecideAsync(esc.Id, new DecideRequest(DecisionKind.Approve, null), A("boss"))).Error.Type.Should().Be(ErrorType.Conflict);
    }

    [Fact]
    public async Task Sla_Escalation_Without_Manager_Records_Warning_Without_Retry()
    {
        await PublishAsync("t.esc3", tweak: n => n with { DueHours = 2, EscalateAfterHours = 2 });
        (await StartAsync("t.esc3")).Started.Should().BeTrue();

        _clock.Set(_clock.GetUtcNow().AddDays(3));
        (await Sla.PatrolAsync()).Escalated.Should().Be(1);
        (await Db.Tasks.AsNoTracking().CountAsync(t => t.TaskType == TaskType.Escalation)).Should().Be(0);
        (await Db.Timeline.AsNoTracking().CountAsync(t => t.EventType == TimelineEvents.Warning && t.Comment!.Contains("找不到可升級"))).Should().Be(1);
        (await Sla.PatrolAsync()).Escalated.Should().Be(0);
    }

    [Fact]
    public async Task Sequential_Next_Approver_Starts_Sla_Only_When_Activated()
    {
        await PublishAsync("t.sq", SignMode.Sequential, ["m1", "m2"], n => n with { DueHours = 4 });
        (await StartAsync("t.sq")).Started.Should().BeTrue();
        (await Db.Tasks.AsNoTracking().SingleAsync(t => t.AssigneeUserId == "m2")).DueAtUtc.Should().BeNull("尚未輪到，不起算期限");

        _clock.Set(Start.AddHours(2));
        await Decide("m1");
        var next = await Db.Tasks.AsNoTracking().SingleAsync(t => t.AssigneeUserId == "m2");
        next.DueAtUtc.Should().Be(new DateTimeOffset(2026, 12, 14, 16, 0, 0, TimeSpan.FromHours(8)), "從啟用當下（12:00）起算 4 工時");
    }

    [Fact]
    public async Task Patrol_Ignores_Closed_Processes()
    {
        await PublishAsync("t.cl", tweak: n => n with { DueHours = 2 });
        var started = await StartAsync("t.cl");
        await Decide("m1");

        _clock.Set(_clock.GetUtcNow().AddDays(3));
        (await Sla.PatrolAsync()).Reminded.Should().Be(0);
        started.Started.Should().BeTrue();
    }

    // ---------------- 抽單後重送串聯 ----------------

    [Fact]
    public async Task Resubmit_After_Withdraw_Links_Previous_Process()
    {
        await PublishAsync("t.re");
        var first = await StartAsync("t.re");
        first.Started.Should().BeTrue();
        (await Launcher.WithdrawAsync("TST", "B-1", "applicant", "改一下")).Should().BeTrue();

        _clock.Set(Start.AddHours(1));
        var second = await StartAsync("t.re");
        second.Started.Should().BeTrue();

        var p2 = await Db.Processes.AsNoTracking().SingleAsync(p => p.Id == second.ProcessId);
        p2.PreviousProcessId.Should().Be(first.ProcessId);
        p2.ResubmitCount.Should().Be(1);
        (await Db.Timeline.AsNoTracking().AnyAsync(t => t.ProcessId == p2.Id && t.EventType == TimelineEvents.Resubmitted)).Should().BeTrue();

        // 第三次：駁回後再送，次數累加
        await Decide("m1", DecisionKind.Reject, "不行");
        _clock.Set(Start.AddHours(2));
        var third = await StartAsync("t.re");
        (await Db.Processes.AsNoTracking().SingleAsync(p => p.Id == third.ProcessId)).ResubmitCount.Should().Be(2);

        var history = await Queries.GetHistoryAsync("TST", "B-1", A("applicant"), default);
        history.IsSuccess.Should().BeTrue();
        history.Value!.Select(h => h.ResubmitCount).Should().Equal(2, 1, 0);
        (await Queries.GetHistoryAsync("TST", "B-1", A("stranger"), default)).Error.Type.Should().Be(ErrorType.Forbidden);
        (await Queries.GetProcessAsync(third.ProcessId!.Value, A("applicant"), default)).Value!.PreviousProcessId.Should().Be(second.ProcessId);
    }

    [Fact]
    public async Task First_Submission_And_Approved_Process_Are_Not_Linked()
    {
        await PublishAsync("t.re2");
        var first = await StartAsync("t.re2");
        await Decide("m1");
        // 已核准的單據不會被視為「重送」來源（核准後不應再起單，但若業務模組允許，也不串聯）
        var second = await StartAsync("t.re2");
        (await Db.Processes.AsNoTracking().SingleAsync(p => p.Id == second.ProcessId)).PreviousProcessId.Should().BeNull();
        first.Started.Should().BeTrue();
    }
}
