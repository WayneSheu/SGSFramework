using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using SGS.Modules.WFL.Application.Contracts;
using SGS.Modules.WFL.Application.Engine;
using SGS.Modules.WFL.Application.Extensions;
using SGS.Modules.WFL.Application.Rules;
using SGS.Modules.WFL.Application.Services;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Entities;
using SGSFramework.Core.Errors;
using SGSFramework.Core.UserNotifications;
using SGSFramework.Core.Workflows;
using Xunit;

namespace SGS.Modules.WFL.Tests;

internal sealed class FakeDirectory : IUserDirectory
{
    public Dictionary<string, List<string>> Roles { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Admins { get; } = [];

    public Task<IReadOnlyList<string>> GetUsersInRoleAsync(string roleName, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>(Roles.TryGetValue(roleName, out var m) ? m : []);

    public Task<IReadOnlyDictionary<string, string>> GetDisplayNamesAsync(IEnumerable<string> userIds, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(userIds.Distinct().ToDictionary(u => u, u => $"{u}-名"));

    public Task<IReadOnlyList<string>> GetSystemAdminsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>(Admins);

    public Task<bool> IsActiveUserAsync(string userId, CancellationToken ct = default) => Task.FromResult(!userId.StartsWith("disabled", StringComparison.Ordinal));
}

internal sealed class FakeOrg : IOrgHierarchyReader
{
    public Dictionary<string, ManagerChain> Chains { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Task<ManagerChain> GetManagerChainAsync(string userId, CancellationToken ct = default) =>
        Task.FromResult(Chains.GetValueOrDefault(userId) ?? ManagerChain.Empty);

    public Task<string?> GetDeptManagerAsync(int organizationId, CancellationToken ct = default) => Task.FromResult<string?>(null);
}

internal sealed class RecordingHandler : IWorkflowCompletionHandler
{
    public List<WorkflowCompletedEvent> Received { get; } = [];
    public string BusinessModule => "TST";

    public Task OnCompletedAsync(WorkflowCompletedEvent completed, CancellationToken cancellationToken = default)
    {
        Received.Add(completed);
        return Task.CompletedTask;
    }
}

/// <summary>以 InMemory 資料庫驗證起單、簽核、會簽、代理、退回、抽單、Outbox 與定義 Maker-Checker 的整體流程</summary>
public sealed class WflServiceTests : IAsyncLifetime
{
    private ServiceProvider _root = null!;
    private AsyncServiceScope _scope;
    private readonly FakeDirectory _directory = new();
    private readonly FakeOrg _org = new();
    private readonly RecordingHandler _handler = new();
    private readonly IUserNotificationPublisher _publisher = Substitute.For<IUserNotificationPublisher>();

    private IServiceProvider Sp => _scope.ServiceProvider;
    private WFLDbContext Db => Sp.GetRequiredService<WFLDbContext>();
    private IWorkflowLauncher Launcher => Sp.GetRequiredService<IWorkflowLauncher>();
    private ApprovalDecisionService Decisions => Sp.GetRequiredService<ApprovalDecisionService>();
    private WorkflowQueryService Queries => Sp.GetRequiredService<WorkflowQueryService>();

    private static WflActor A(string id) => new(id, $"{id}-名", false);

    public Task InitializeAsync()
    {
        var services = new ServiceCollection();
        var dbName = Guid.NewGuid().ToString();
        services.AddDbContext<WFLDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddLogging();
        services.AddModuleWflApplication(new ConfigurationBuilder().Build());
        services.AddSingleton<IUserDirectory>(_directory);
        services.AddSingleton<IOrgHierarchyReader>(_org);
        services.AddSingleton<SGSFramework.Core.Calendars.IWorkCalendarProvider, SGSFramework.Core.Calendars.NullWorkCalendarProvider>();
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

    private async Task PublishAsync(string key, WorkflowModel model)
    {
        WorkflowDefinitionValidator.Validate(model).Should().BeEmpty();
        (await Sp.GetRequiredService<WorkflowDefinitionService>().SeedPublishedAsync(key, key, "TST", "測試", model, default)).Should().BeTrue();
    }

    private static WorkflowModel OneStep(SignMode mode, params ApproverSpec[] approvers) => new()
    {
        Nodes =
        [
            new WorkflowNode { Id = "start", Type = NodeType.Start, Next = "s1" },
            new WorkflowNode { Id = "s1", Type = NodeType.Approval, Name = "第一關", SignMode = mode, Approvers = approvers, OnApproved = "ok", OnRejected = "no" },
            new WorkflowNode { Id = "ok", Type = NodeType.End, Outcome = ProcessStatus.Approved },
            new WorkflowNode { Id = "no", Type = NodeType.End, Outcome = ProcessStatus.Rejected }
        ]
    };

    private static ApproverSpec U(string id) => new() { Type = ApproverKind.User, Value = id };

    private Task<WorkflowStartResult> StartAsync(string key, string businessKey = "B-1", string initiator = "applicant", Dictionary<string, object?>? vars = null) =>
        Launcher.StartAsync(new WorkflowStartRequest
        {
            DefinitionKey = key,
            BusinessModule = "TST",
            BusinessKey = businessKey,
            Title = "測試單",
            InitiatorUserId = initiator,
            Variables = vars ?? []
        });

    private async Task<ApprovalTask> PendingTaskOf(string userId) =>
        await Db.Tasks.AsNoTracking().SingleAsync(t => t.AssigneeUserId == userId && t.Action == TaskAction.Pending);

    private async Task<DecideResultDto> DecideOk(string userId, DecisionKind decision = DecisionKind.Approve, string? comment = null, string? returnTo = null)
    {
        var task = await PendingTaskOf(userId);
        var result = await Decisions.DecideAsync(task.Id, new DecideRequest(decision, comment, returnTo), A(userId));
        result.IsSuccess.Should().BeTrue(result.IsSuccess ? null : result.Error.Message);
        return result.Value!;
    }

    [Fact]
    public async Task Single_Approval_Completes_And_Outbox_Delivers_To_Handler()
    {
        await PublishAsync("tst.single", OneStep(SignMode.Single, U("m1")));
        var started = await StartAsync("tst.single");
        started.Started.Should().BeTrue(started.Error);

        (await Launcher.GetStateAsync("TST", "B-1")).Should().Be(WorkflowProcessState.Running);
        var result = await DecideOk("m1", comment: "同意");
        result.ProcessStatus.Should().Be(ProcessStatus.Approved);
        (await Launcher.GetStateAsync("TST", "B-1")).Should().Be(WorkflowProcessState.Approved);

        (await Sp.GetRequiredService<WorkflowOutboxDispatcher>().DispatchPendingAsync(default)).Should().Be(1);
        _handler.Received.Should().ContainSingle(e => e.Outcome == WorkflowOutcome.Approved && e.BusinessKey == "B-1" && e.DecidedByUserId == "m1");
        (await Sp.GetRequiredService<WorkflowOutboxDispatcher>().DispatchPendingAsync(default)).Should().Be(0, "已處理的訊息不會重送");

        await _publisher.Received().PublishAsync(Arg.Is<UserNotificationRequest>(r => r.UserIds.Contains("m1")), Arg.Any<CancellationToken>());
        await _publisher.Received().PublishAsync(Arg.Is<UserNotificationRequest>(r => r.UserIds.Contains("applicant")), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Non_Assignee_Is_Forbidden_And_Initiator_Is_Excluded()
    {
        await PublishAsync("tst.sod", OneStep(SignMode.ParallelAnd, U("applicant"), U("m1")));
        (await StartAsync("tst.sod")).Started.Should().BeTrue();

        (await Db.Tasks.CountAsync()).Should().Be(1, "職責分離自動排除申請人");
        var task = await PendingTaskOf("m1");
        var forbidden = await Decisions.DecideAsync(task.Id, new DecideRequest(DecisionKind.Approve, null), A("intruder"));
        forbidden.IsSuccess.Should().BeFalse();
        forbidden.Error.Type.Should().Be(ErrorType.Forbidden);
    }

    [Fact]
    public async Task Parallel_And_Waits_For_All()
    {
        await PublishAsync("tst.and", OneStep(SignMode.ParallelAnd, U("m1"), U("m2")));
        (await StartAsync("tst.and")).Started.Should().BeTrue();

        (await DecideOk("m1")).ProcessStatus.Should().Be(ProcessStatus.Running);
        (await DecideOk("m2")).ProcessStatus.Should().Be(ProcessStatus.Approved);
    }

    [Fact]
    public async Task Or_Sign_Cancels_Remaining_Tasks()
    {
        await PublishAsync("tst.or", OneStep(SignMode.Or, U("m1"), U("m2")));
        (await StartAsync("tst.or")).Started.Should().BeTrue();

        (await DecideOk("m2")).ProcessStatus.Should().Be(ProcessStatus.Approved);
        (await Db.Tasks.AsNoTracking().SingleAsync(t => t.AssigneeUserId == "m1")).Action.Should().Be(TaskAction.Cancelled);
    }

    [Fact]
    public async Task Sequential_Opens_Next_Approver_Only_After_Previous()
    {
        await PublishAsync("tst.seq", OneStep(SignMode.Sequential, U("m1"), U("m2")));
        (await StartAsync("tst.seq")).Started.Should().BeTrue();

        (await Db.Tasks.AsNoTracking().SingleAsync(t => t.AssigneeUserId == "m2")).Action.Should().Be(TaskAction.Queued);
        (await Queries.SearchTasksAsync(new TaskSearchRequest(), A("m2"), default)).Total.Should().Be(0, "尚未輪到不出現在待辦匣");

        (await DecideOk("m1")).ProcessStatus.Should().Be(ProcessStatus.Running);
        (await Queries.SearchTasksAsync(new TaskSearchRequest(), A("m2"), default)).Total.Should().Be(1);
        (await DecideOk("m2")).ProcessStatus.Should().Be(ProcessStatus.Approved);
    }

    [Fact]
    public async Task Rejection_Requires_Comment_And_Ends_Rejected()
    {
        await PublishAsync("tst.reject", OneStep(SignMode.Single, U("m1")));
        (await StartAsync("tst.reject")).Started.Should().BeTrue();

        var task = await PendingTaskOf("m1");
        (await Decisions.DecideAsync(task.Id, new DecideRequest(DecisionKind.Reject, " "), A("m1"))).Error.Type.Should().Be(ErrorType.Validation);
        (await DecideOk("m1", DecisionKind.Reject, "資料不全")).ProcessStatus.Should().Be(ProcessStatus.Rejected);

        await Sp.GetRequiredService<WorkflowOutboxDispatcher>().DispatchPendingAsync(default);
        _handler.Received.Should().ContainSingle(e => e.Outcome == WorkflowOutcome.Rejected && e.FinalComment == "資料不全");
    }

    [Fact]
    public async Task Decided_Task_Cannot_Be_Decided_Twice()
    {
        await PublishAsync("tst.twice", OneStep(SignMode.ParallelAnd, U("m1"), U("m2")));
        (await StartAsync("tst.twice")).Started.Should().BeTrue();
        var task = await PendingTaskOf("m1");
        (await Decisions.DecideAsync(task.Id, new DecideRequest(DecisionKind.Approve, null), A("m1"))).IsSuccess.Should().BeTrue();
        var again = await Decisions.DecideAsync(task.Id, new DecideRequest(DecisionKind.Approve, null), A("m1"));
        again.Error.Type.Should().Be(ErrorType.Conflict);
    }

    [Fact]
    public async Task Proxy_Can_Decide_On_Behalf_Of_Assignee()
    {
        Db.UserProxies.Add(new UserProxy
        {
            Id = Guid.NewGuid(), PrincipalUserId = "m1", ProxyUserId = "deputy", ScopeModule = "ALL",
            StartAtUtc = DateTimeOffset.UtcNow.AddDays(-1), EndAtUtc = DateTimeOffset.UtcNow.AddDays(1), IsActive = true, CreatedBy = "t"
        });
        await Db.SaveChangesAsync();
        await PublishAsync("tst.proxy", OneStep(SignMode.Single, U("m1")));
        (await StartAsync("tst.proxy")).Started.Should().BeTrue();

        (await Queries.SearchTasksAsync(new TaskSearchRequest(), A("deputy"), default)).Items.Should().ContainSingle(t => t.IsProxy);
        var task = await PendingTaskOf("m1");
        var result = await Decisions.DecideAsync(task.Id, new DecideRequest(DecisionKind.Approve, "代簽"), A("deputy"));
        result.IsSuccess.Should().BeTrue();
        result.Value!.ProcessStatus.Should().Be(ProcessStatus.Approved);
        (await Db.Timeline.AsNoTracking().SingleAsync(t => t.EventType == TimelineEvents.Approved)).OnBehalfOfUserId.Should().Be("m1");
    }

    [Fact]
    public async Task Return_Goes_Back_To_Previous_Step_As_New_Step()
    {
        var model = new WorkflowModel
        {
            Nodes =
            [
                new WorkflowNode { Id = "start", Type = NodeType.Start, Next = "s1" },
                new WorkflowNode { Id = "s1", Type = NodeType.Approval, Name = "第一關", Approvers = [U("m1")], OnApproved = "s2" },
                new WorkflowNode { Id = "s2", Type = NodeType.Approval, Name = "第二關", Approvers = [U("m2")], OnApproved = "ok" },
                new WorkflowNode { Id = "ok", Type = NodeType.End }
            ]
        };
        await PublishAsync("tst.return", model);
        (await StartAsync("tst.return")).Started.Should().BeTrue();
        await DecideOk("m1");

        var inbox = await Queries.SearchTasksAsync(new TaskSearchRequest(), A("m2"), default);
        inbox.Items.Single().ReturnTargets.Should().ContainSingle(t => t.NodeId == "s1");

        var task = await PendingTaskOf("m2");
        (await Decisions.DecideAsync(task.Id, new DecideRequest(DecisionKind.Return, "請補件", "s2"), A("m2"))).Error.Type.Should().Be(ErrorType.Validation, "不可退回至目前關卡");

        (await DecideOk("m2", DecisionKind.Return, "請補件", "s1")).CurrentStepName.Should().Be("第一關");
        var steps = await Db.Steps.AsNoTracking().OrderBy(s => s.StepOrder).ToListAsync();
        steps.Select(s => (s.NodeId, s.Status)).Should().Equal(("s1", StepStatus.Approved), ("s2", StepStatus.Returned), ("s1", StepStatus.Pending));

        await DecideOk("m1");
        (await DecideOk("m2")).ProcessStatus.Should().Be(ProcessStatus.Approved);
    }

    [Fact]
    public async Task Amount_Matrix_Resolves_Manager_By_Job_Level()
    {
        Db.ApprovalMatrix.Add(new ApprovalMatrixRule { Id = Guid.NewGuid(), BusinessType = "PUR", MinAmount = 0, MaxAmount = 100_000, RequiredJobLevel = 3, CreatedBy = "t" });
        Db.ApprovalMatrix.Add(new ApprovalMatrixRule { Id = Guid.NewGuid(), BusinessType = "PUR", MinAmount = 100_000, RequiredJobLevel = 8, CreatedBy = "t" });
        await Db.SaveChangesAsync();
        _org.Chains["applicant"] = new ManagerChain([new(0, 10, "lead", 3), new(1, 20, "director", 6), new(2, 30, "ceo", 9)], [10, 20, 30]);
        await PublishAsync("tst.matrix", OneStep(SignMode.Single, new ApproverSpec { Type = ApproverKind.AmountMatrix, Value = "PUR" }));

        (await StartAsync("tst.matrix", "small", vars: new() { ["amount"] = 5_000m })).Started.Should().BeTrue();
        (await StartAsync("tst.matrix", "large", vars: new() { ["amount"] = 500_000m })).Started.Should().BeTrue();

        var tasks = await Db.Tasks.AsNoTracking().Join(Db.Processes.AsNoTracking(), t => t.ProcessId, p => p.Id, (t, p) => new { p.BusinessKey, t.AssigneeUserId }).ToListAsync();
        tasks.Single(t => t.BusinessKey == "small").AssigneeUserId.Should().Be("lead");
        tasks.Single(t => t.BusinessKey == "large").AssigneeUserId.Should().Be("ceo");
    }

    [Fact]
    public async Task Unresolvable_Approver_Falls_Back_To_System_Admin_With_Warning()
    {
        _directory.Admins.Add("admin");
        await PublishAsync("tst.fallback", OneStep(SignMode.Single, new ApproverSpec { Type = ApproverKind.InitiatorManager, Level = 1 }));
        (await StartAsync("tst.fallback")).Started.Should().BeTrue();
        (await PendingTaskOf("admin")).Should().NotBeNull();
        (await Db.Timeline.AsNoTracking().AnyAsync(t => t.EventType == TimelineEvents.Warning)).Should().BeTrue();
    }

    [Fact]
    public async Task Start_Fails_Without_Any_Approver_Or_Admin()
    {
        await PublishAsync("tst.none", OneStep(SignMode.Single, new ApproverSpec { Type = ApproverKind.Role, Value = "Nobody" }));
        var started = await StartAsync("tst.none");
        started.Started.Should().BeFalse();
        (await Db.Processes.CountAsync()).Should().Be(0, "起單失敗不留下任何資料");
    }

    [Fact]
    public async Task Duplicate_Running_Business_Key_Is_Rejected_And_Unpublished_Key_Fails()
    {
        await PublishAsync("tst.dup", OneStep(SignMode.Single, U("m1")));
        (await StartAsync("tst.dup")).Started.Should().BeTrue();
        (await StartAsync("tst.dup")).Error.Should().Contain("進行中");
        (await StartAsync("tst.unknown", "B-2")).Error.Should().Contain("尚未發佈");
    }

    [Fact]
    public async Task Withdraw_By_Initiator_Cancels_Tasks_And_Notifies_Handler()
    {
        await PublishAsync("tst.withdraw", OneStep(SignMode.Single, U("m1")));
        var started = await StartAsync("tst.withdraw");

        (await Queries.WithdrawAsync(started.ProcessId!.Value, new WithdrawRequest("不需要了"), A("m1"), default)).Error.Type.Should().Be(ErrorType.Forbidden);
        (await Queries.WithdrawAsync(started.ProcessId.Value, new WithdrawRequest("不需要了"), A("applicant"), default)).IsSuccess.Should().BeTrue();

        (await Db.Tasks.AsNoTracking().SingleAsync()).Action.Should().Be(TaskAction.Cancelled);
        await Sp.GetRequiredService<WorkflowOutboxDispatcher>().DispatchPendingAsync(default);
        _handler.Received.Should().ContainSingle(e => e.Outcome == WorkflowOutcome.Withdrawn);
    }

    [Fact]
    public async Task Process_Detail_Is_Visible_Only_To_Involved_Users()
    {
        await PublishAsync("tst.detail", OneStep(SignMode.Single, U("m1")));
        var started = await StartAsync("tst.detail");
        var id = started.ProcessId!.Value;

        (await Queries.GetProcessAsync(id, A("applicant"), default)).Value!.CanWithdraw.Should().BeTrue();
        (await Queries.GetProcessAsync(id, A("m1"), default)).Value!.Timeline.Should().Contain(t => t.EventType == TimelineEvents.StepCreated);
        (await Queries.GetProcessAsync(id, A("stranger"), default)).Error.Type.Should().Be(ErrorType.Forbidden);
        (await Queries.GetProcessAsync(id, new WflActor("auditor", "稽核", true), default)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Definition_Maker_Checker_Publishes_New_Version_And_Archives_Old()
    {
        var svc = Sp.GetRequiredService<WorkflowDefinitionService>();
        await PublishAsync("tst.def", OneStep(SignMode.Single, U("m1")));

        var request = new SaveDefinitionRequest("tst.def", "新版", null, "TST", OneStep(SignMode.Or, U("m1"), U("m2")).ToJson(), "改為或簽");
        var draft = (await svc.CreateAsync(request, A("maker"), default)).Value!;
        draft.Version.Should().Be(2);
        (await svc.CreateAsync(request, A("maker"), default)).Error.Type.Should().Be(ErrorType.Conflict, "同鍵只能有一個未發佈版本");

        (await svc.SubmitAsync(draft.Id, A("maker"), default)).IsSuccess.Should().BeTrue();
        (await svc.ApproveAsync(draft.Id, new ReviewRequest(null), A("maker"), default)).Error.Type.Should().Be(ErrorType.Forbidden, "不可核准自己送審的版本");
        (await svc.ApproveAsync(draft.Id, new ReviewRequest("OK"), A("checker"), default)).Value!.Status.Should().Be(DefinitionStatus.Published);

        var versions = await svc.VersionsAsync("tst.def", default);
        versions.Single(v => v.Version == 1).Status.Should().Be(DefinitionStatus.Archived);
        versions.Single(v => v.Version == 2).Status.Should().Be(DefinitionStatus.Published);
    }

    [Fact]
    public async Task Submitting_Invalid_Definition_Returns_Validation_Errors()
    {
        var svc = Sp.GetRequiredService<WorkflowDefinitionService>();
        var draft = (await svc.CreateAsync(new SaveDefinitionRequest("tst.bad", "壞", null, null, """{"nodes":[{"id":"start","type":"Start"}]}""", null), A("maker"), default)).Value!;
        var submitted = await svc.SubmitAsync(draft.Id, A("maker"), default);
        submitted.IsSuccess.Should().BeFalse();
        submitted.Error.Should().BeOfType<ValidationError>();
    }

    [Fact]
    public async Task In_Flight_Process_Keeps_Its_Definition_Version()
    {
        var svc = Sp.GetRequiredService<WorkflowDefinitionService>();
        await PublishAsync("tst.side", OneStep(SignMode.Single, U("m1")));
        (await StartAsync("tst.side", "old")).Started.Should().BeTrue();

        var draft = (await svc.CreateAsync(new SaveDefinitionRequest("tst.side", "v2", null, null, OneStep(SignMode.Single, U("m9")).ToJson(), null), A("maker"), default)).Value!;
        await svc.SubmitAsync(draft.Id, A("maker"), default);
        await svc.ApproveAsync(draft.Id, new ReviewRequest(null), A("checker"), default);
        (await StartAsync("tst.side", "new")).Started.Should().BeTrue();

        var procs = await Db.Processes.AsNoTracking().ToListAsync();
        procs.Single(p => p.BusinessKey == "old").DefinitionVersion.Should().Be(1);
        procs.Single(p => p.BusinessKey == "new").DefinitionVersion.Should().Be(2);
        (await DecideOk("m1")).ProcessStatus.Should().Be(ProcessStatus.Approved, "舊單仍依 v1 由 m1 簽核");
        (await PendingTaskOf("m9")).Should().NotBeNull();
    }

    [Fact]
    public async Task Proxy_Settings_Are_Scoped_To_Own_Account_For_Non_Admins()
    {
        var svc = Sp.GetRequiredService<OrgSettingsService>();
        var now = DateTimeOffset.UtcNow;
        (await svc.SaveProxyAsync(null, new SaveUserProxyRequest("someone-else", "deputy", null, now, now.AddDays(3), null), A("me"), default))
            .Error.Type.Should().Be(ErrorType.Forbidden);
        (await svc.SaveProxyAsync(null, new SaveUserProxyRequest(null, "me", null, now, now.AddDays(3), null), A("me"), default))
            .Error.Type.Should().Be(ErrorType.Validation, "代理人不可為本人");
        var saved = await svc.SaveProxyAsync(null, new SaveUserProxyRequest(null, "deputy", "dfm", now.AddHours(-1), now.AddDays(3), "請假"), A("me"), default);
        saved.Value!.ScopeModule.Should().Be("DFM");
        saved.Value.IsEffectiveNow.Should().BeTrue();
    }

    [Fact]
    public async Task Matrix_Ranges_May_Not_Overlap()
    {
        var svc = Sp.GetRequiredService<OrgSettingsService>();
        (await svc.SaveMatrixAsync(null, new SaveApprovalMatrixRequest("pur", null, 0, 100_000, 3, null), A("admin"), default)).IsSuccess.Should().BeTrue();
        (await svc.SaveMatrixAsync(null, new SaveApprovalMatrixRequest("PUR", null, 50_000, null, 5, null), A("admin"), default)).Error.Type.Should().Be(ErrorType.Conflict);
        (await svc.SaveMatrixAsync(null, new SaveApprovalMatrixRequest("PUR", null, 100_000, null, 5, null), A("admin"), default)).IsSuccess.Should().BeTrue();
    }
}
