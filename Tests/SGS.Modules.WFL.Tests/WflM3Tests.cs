using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using SGS.Modules.WFL.Application.Engine;
using SGS.Modules.WFL.Application.Extensions;
using SGS.Modules.WFL.Application.Services;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Entities;
using SGSFramework.Core.UserNotifications;
using SGSFramework.Core.Workflows;
using Xunit;

namespace SGS.Modules.WFL.Tests;

/// <summary>M3：Action 節點（Notify / SetVariable / Invoke）與 Variable 簽核人的純函式行為</summary>
public sealed class WflM3EngineTests
{
    private static ApproverSpec Var(string name) => new() { Type = ApproverKind.Variable, Value = name };

    private static WorkflowModel WithAction(WorkflowNode action) => new()
    {
        Nodes =
        [
            new WorkflowNode { Id = "start", Type = NodeType.Start, Next = "act" },
            action with { Id = "act", Type = NodeType.Action, Next = "s1" },
            new WorkflowNode { Id = "s1", Type = NodeType.Approval, Name = "簽核", Approvers = [Var("approvers")], OnApproved = "ok", OnRejected = "no" },
            new WorkflowNode { Id = "ok", Type = NodeType.End, Outcome = ProcessStatus.Approved },
            new WorkflowNode { Id = "no", Type = NodeType.End, Outcome = ProcessStatus.Rejected }
        ]
    };

    [Fact]
    public void Navigator_Collects_Actions_And_Applies_SetVariable()
    {
        var model = WithAction(new WorkflowNode { ActionType = ActionKind.SetVariable, VariableName = "flag", VariableValue = JsonValue.Create(true) });
        var original = new JsonObject { ["a"] = 1 };

        var nav = WorkflowNavigator.FromStart(model, original);

        nav.WaitAt!.Id.Should().Be("s1");
        nav.Actions.Should().ContainSingle(n => n.Id == "act");
        nav.UpdatedVariables!["flag"]!.GetValue<bool>().Should().BeTrue();
        nav.UpdatedVariables["a"]!.GetValue<int>().Should().Be(1);
        original.ContainsKey("flag").Should().BeFalse("原變數樹不得被修改");
    }

    [Fact]
    public void Navigator_Condition_After_SetVariable_Sees_New_Value()
    {
        var model = new WorkflowModel
        {
            Nodes =
            [
                new WorkflowNode { Id = "start", Type = NodeType.Start, Next = "set" },
                new WorkflowNode { Id = "set", Type = NodeType.Action, ActionType = ActionKind.SetVariable, VariableName = "x", VariableValue = JsonValue.Create(5), Next = "c" },
                new WorkflowNode
                {
                    Id = "c", Type = NodeType.Condition,
                    Branches = [new ConditionBranch { When = JsonNode.Parse("""{"==":[{"var":"x"},5]}"""), Next = "ok" }],
                    Else = "no"
                },
                new WorkflowNode { Id = "ok", Type = NodeType.End, Outcome = ProcessStatus.Approved },
                new WorkflowNode { Id = "no", Type = NodeType.End, Outcome = ProcessStatus.Rejected }
            ]
        };

        WorkflowNavigator.FromStart(model, new JsonObject()).EndOutcome.Should().Be(ProcessStatus.Approved);
    }

    [Fact]
    public void Navigator_Without_Action_Has_No_Updates()
    {
        var nav = WorkflowNavigator.FromStart(WflEngineTests.AmountRouted(), new JsonObject());
        nav.Actions.Should().BeEmpty();
        nav.UpdatedVariables.Should().BeNull();
    }

    [Fact]
    public void Validator_Accepts_Valid_Action_Nodes()
    {
        WorkflowDefinitionValidator.Validate(WithAction(new WorkflowNode { ActionType = ActionKind.Invoke, ActionKey = "pms.cr.register-risk" })).Should().BeEmpty();
        WorkflowDefinitionValidator.Validate(WithAction(new WorkflowNode { ActionType = ActionKind.SetVariable, VariableName = "v1", VariableValue = JsonValue.Create(1) })).Should().BeEmpty();
        WorkflowDefinitionValidator.Validate(WithAction(new WorkflowNode
        {
            ActionType = ActionKind.Notify, ActionArgument = "請留意", Approvers = [new ApproverSpec { Type = ApproverKind.User, Value = "u1" }]
        })).Should().BeEmpty();
    }

    [Theory]
    [InlineData(ActionKind.Invoke, null, null, null)]
    [InlineData(ActionKind.Invoke, "Bad Key!", null, null)]
    [InlineData(ActionKind.SetVariable, null, null, null)]
    [InlineData(ActionKind.SetVariable, null, null, "1bad")]
    [InlineData(ActionKind.Notify, null, null, null)]
    public void Validator_Rejects_Incomplete_Action_Nodes(ActionKind kind, string? key, string? arg, string? variable)
    {
        var node = new WorkflowNode { ActionType = kind, ActionKey = key, ActionArgument = arg, VariableName = variable };
        WorkflowDefinitionValidator.Validate(WithAction(node)).Should().NotBeEmpty();
    }

    [Fact]
    public void Validator_Rejects_Variable_Approver_Without_Name()
    {
        var model = new WorkflowModel
        {
            Nodes =
            [
                new WorkflowNode { Id = "start", Type = NodeType.Start, Next = "s1" },
                new WorkflowNode { Id = "s1", Type = NodeType.Approval, Name = "簽核", Approvers = [Var("")], OnApproved = "ok" },
                new WorkflowNode { Id = "ok", Type = NodeType.End }
            ]
        };
        WorkflowDefinitionValidator.Validate(model).Should().Contain(e => e.Contains("流程變數"));
    }

    [Fact]
    public void Action_Node_Is_Reachable_And_Counted_In_Targets()
    {
        var model = WithAction(new WorkflowNode { ActionType = ActionKind.Invoke, ActionKey = "a.b" });
        WorkflowDefinitionValidator.Targets(model.Find("act")).Should().Equal("s1");
    }

    [Fact]
    public void Seeded_Pms_Contract_Definition_Is_Valid_And_Routes_Legal_By_Variable()
    {
        var model = SGS.Modules.WFL.Application.Extensions.WflSeeder.PmsContractApproval();
        WorkflowDefinitionValidator.Validate(model).Should().BeEmpty();
        model.Nodes.Select(n => n.Id).Should().Contain(["pm", "legal", "exec"]);

        var afterPm = WorkflowNavigator.AfterDecision(model, model.Find("pm")!, approved: true, new JsonObject { ["needsLegal"] = true });
        afterPm.WaitAt!.Id.Should().Be("legal");
        WorkflowNavigator.AfterDecision(model, model.Find("pm")!, approved: true, new JsonObject { ["needsLegal"] = false }).WaitAt!.Id.Should().Be("exec");
        WorkflowNavigator.AfterDecision(model, model.Find("exec")!, approved: false, new JsonObject()).EndOutcome.Should().Be(ProcessStatus.Rejected);
    }

    [Fact]
    public void Seeded_Cr_Definition_Is_Valid_And_Branches_On_DualSignoff()
    {
        var model = SGS.Modules.WFL.Application.Extensions.WflSeeder.PmsCrApproval();
        WorkflowDefinitionValidator.Validate(model).Should().BeEmpty();
        model.Nodes.Select(n => n.Id).Should().Contain(["pm", "tl", "any"]);
    }

    [Fact]
    public void Seeded_Coop_Escalation_Definition_Is_Valid_And_Routes_By_Rule()
    {
        var model = SGS.Modules.WFL.Application.Extensions.WflSeeder.PmsCoopEscalation();
        WorkflowDefinitionValidator.Validate(model).Should().BeEmpty();
        model.Nodes.Select(n => n.Id).Should().Contain(["rule", "route", "risk", "pm"]);
        model.Find("rule")!.RuleKey.Should().Be("pms.coop.overdue");
        model.Find("risk")!.ActionKey.Should().Be("pms.risk.register");
    }

    [Fact]
    public void Seeded_Qtn_Definition_Is_Valid_And_Has_All_Role_Nodes()
    {
        var model = SGS.Modules.WFL.Application.Extensions.WflSeeder.QtnQuoteApproval();
        WorkflowDefinitionValidator.Validate(model).Should().BeEmpty();
        model.Nodes.Select(n => n.Id).Should().Contain(["tl", "sm", "pmo", "cfo", "ceo", "legal"]);
    }

    [Fact]
    public void Seeded_Rul_Definition_Is_Valid() =>
        WorkflowDefinitionValidator.Validate(SGS.Modules.WFL.Application.Extensions.WflSeeder.SingleManagerApproval("主管核准", "核准生效")).Should().BeEmpty();

    [Theory]
    [InlineData("""{"ids":["u1","u2"]}""", 2)]
    [InlineData("""{"ids":"u1"}""", 1)]
    [InlineData("""{"ids":[]}""", 0)]
    [InlineData("""{"other":["u1"]}""", 0)]
    [InlineData("""{"ids":[1,null,"u3"]}""", 1)]
    public void ReadIds_Handles_Shapes(string json, int expected) =>
        ApproverResolver.ReadIds(JsonNode.Parse(json), "ids").Should().HaveCount(expected);
}

internal sealed class CapturingCompletionHandler : IWorkflowCompletionHandler
{
    public string BusinessModule => "TST";
    public List<WorkflowCompletedEvent> Received { get; } = [];

    public Task OnCompletedAsync(WorkflowCompletedEvent completed, CancellationToken cancellationToken = default)
    {
        Received.Add(completed);
        return Task.CompletedTask;
    }
}

internal sealed class RecordingActionHandler : IWorkflowActionHandler
{
    public string ActionKey => "tst.do-it";
    public List<WorkflowActionContext> Calls { get; } = [];
    public int FailTimes { get; set; }

    public Task<WorkflowActionResult> ExecuteAsync(WorkflowActionContext context, CancellationToken cancellationToken = default)
    {
        if (FailTimes > 0)
        {
            FailTimes--;
            return Task.FromResult(WorkflowActionResult.Fail("暫時失敗"));
        }

        Calls.Add(context);
        return Task.FromResult(WorkflowActionResult.Ok());
    }
}

/// <summary>M3：Action 節點執行（Outbox 非同步、重試、死信不卡流程）與 Variable 簽核人解析</summary>
public sealed class WflM3ServiceTests : IAsyncLifetime
{
    private ServiceProvider _root = null!;
    private AsyncServiceScope _scope;
    private readonly FakeDirectory _directory = new();
    private readonly RecordingActionHandler _action = new();
    private readonly IUserNotificationPublisher _publisher = Substitute.For<IUserNotificationPublisher>();

    private IServiceProvider Sp => _scope.ServiceProvider;
    private WFLDbContext Db => Sp.GetRequiredService<WFLDbContext>();
    private IWorkflowLauncher Launcher => Sp.GetRequiredService<IWorkflowLauncher>();

    public Task InitializeAsync()
    {
        var services = new ServiceCollection();
        var dbName = Guid.NewGuid().ToString();
        services.AddDbContext<WFLDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddLogging();
        services.AddModuleWflApplication(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Wfl:OutboxMaxRetries"] = "2" }).Build());
        services.AddSingleton<IUserDirectory>(_directory);
        services.AddSingleton<IOrgHierarchyReader>(new FakeOrg());
        services.AddSingleton<SGSFramework.Core.Calendars.IWorkCalendarProvider, SGSFramework.Core.Calendars.NullWorkCalendarProvider>();
        services.AddSingleton(_publisher);
        services.AddSingleton<IWorkflowActionHandler>(_action);
        _root = services.BuildServiceProvider();
        _scope = _root.CreateAsyncScope();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _scope.DisposeAsync();
        await _root.DisposeAsync();
    }

    private static WorkflowModel InvokeThenApprove(string approverVar = "approvers") => new()
    {
        Nodes =
        [
            new WorkflowNode { Id = "start", Type = NodeType.Start, Next = "act" },
            new WorkflowNode { Id = "act", Type = NodeType.Action, ActionType = ActionKind.Invoke, ActionKey = "tst.do-it", ActionArgument = "{\"k\":1}", Next = "s1" },
            new WorkflowNode
            {
                Id = "s1", Type = NodeType.Approval, Name = "簽核", Approvers = [new ApproverSpec { Type = ApproverKind.Variable, Value = approverVar }],
                OnApproved = "ok", OnRejected = "no"
            },
            new WorkflowNode { Id = "ok", Type = NodeType.End, Outcome = ProcessStatus.Approved },
            new WorkflowNode { Id = "no", Type = NodeType.End, Outcome = ProcessStatus.Rejected }
        ]
    };

    private async Task<WorkflowStartResult> PublishAndStartAsync(WorkflowModel model, Dictionary<string, object?> vars, string initiator = "applicant")
    {
        (await Sp.GetRequiredService<WorkflowDefinitionService>().SeedPublishedAsync("tst.m3", "tst.m3", "TST", "測試", model, default)).Should().BeTrue();
        return await Launcher.StartAsync(new WorkflowStartRequest
        {
            DefinitionKey = "tst.m3", BusinessModule = "TST", BusinessKey = "B-1", Title = "M3 測試", InitiatorUserId = initiator, Variables = vars
        });
    }

    [Fact]
    public async Task Variable_Approvers_Create_Tasks_And_Skip_Disabled_And_Initiator()
    {
        var started = await PublishAndStartAsync(InvokeThenApprove(),
            new() { ["approvers"] = new[] { "m1", "disabled-x", "applicant", "m1" } });
        started.Started.Should().BeTrue(started.Error);

        var tasks = await Db.Tasks.AsNoTracking().ToListAsync();
        tasks.Should().ContainSingle().Which.AssigneeUserId.Should().Be("m1");
    }

    [Fact]
    public async Task Variable_Approvers_Empty_Falls_Back_To_Admin_With_Warning()
    {
        _directory.Admins.Add("admin1");
        var started = await PublishAndStartAsync(InvokeThenApprove(), new() { ["approvers"] = Array.Empty<string>() });
        started.Started.Should().BeTrue(started.Error);

        (await Db.Tasks.AsNoTracking().SingleAsync()).AssigneeUserId.Should().Be("admin1");
        (await Db.Timeline.AsNoTracking().AnyAsync(t => t.EventType == TimelineEvents.Warning)).Should().BeTrue();
    }

    [Fact]
    public async Task Invoke_Action_Runs_Once_Through_Outbox_With_Stable_DedupKey()
    {
        (await PublishAndStartAsync(InvokeThenApprove(), new() { ["approvers"] = new[] { "m1" }, ["bizId"] = 42 })).Started.Should().BeTrue();

        // 起單當下尚未執行（非同步）
        _action.Calls.Should().BeEmpty();

        var dispatcher = Sp.GetRequiredService<WorkflowOutboxDispatcher>();
        (await dispatcher.DispatchPendingAsync(default)).Should().Be(1);

        var call = _action.Calls.Should().ContainSingle().Subject;
        call.ActionKey.Should().Be("tst.do-it");
        call.BusinessKey.Should().Be("B-1");
        call.Argument.Should().Be("{\"k\":1}");
        call.Variables.Should().ContainKey("bizId");
        call.DedupKey.Should().NotBeNullOrWhiteSpace();

        (await dispatcher.DispatchPendingAsync(default)).Should().Be(0, "已處理不會重送");
        (await Db.Timeline.AsNoTracking().AnyAsync(t => t.EventType == TimelineEvents.ActionRun)).Should().BeTrue();
    }

    [Fact]
    public async Task Invoke_Action_Retries_Then_Succeeds_With_Same_DedupKey()
    {
        _action.FailTimes = 1;
        (await PublishAndStartAsync(InvokeThenApprove(), new() { ["approvers"] = new[] { "m1" } })).Started.Should().BeTrue();
        var dispatcher = Sp.GetRequiredService<WorkflowOutboxDispatcher>();

        await dispatcher.DispatchPendingAsync(default);
        _action.Calls.Should().BeEmpty();

        // 跳過退避等待
        foreach (var m in await Db.OutboxMessages.ToListAsync()) m.ScheduledAtUtc = null;
        await Db.SaveChangesAsync();

        await dispatcher.DispatchPendingAsync(default);
        _action.Calls.Should().ContainSingle();
        (await Db.OutboxMessages.AsNoTracking().Where(m => m.Type == WorkflowRuntime.ActionEventType).SingleAsync()).RetryCount.Should().Be(1);
    }

    [Fact]
    public async Task Invoke_Action_Dead_Letter_Records_Warning_And_Does_Not_Block_Flow()
    {
        _action.FailTimes = 99;
        (await PublishAndStartAsync(InvokeThenApprove(), new() { ["approvers"] = new[] { "m1" } })).Started.Should().BeTrue();
        var dispatcher = Sp.GetRequiredService<WorkflowOutboxDispatcher>();

        for (var i = 0; i < 2; i++)
        {
            await dispatcher.DispatchPendingAsync(default);
            foreach (var m in await Db.OutboxMessages.ToListAsync()) m.ScheduledAtUtc = null;
            await Db.SaveChangesAsync();
        }

        (await Db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Type == WorkflowRuntime.ActionEventType)).IsDead.Should().BeTrue();
        (await Db.Timeline.AsNoTracking().AnyAsync(t => t.EventType == TimelineEvents.Warning && t.Comment!.Contains("tst.do-it"))).Should().BeTrue();

        // 流程本身仍可繼續簽核
        var task = await Db.Tasks.AsNoTracking().SingleAsync(t => t.AssigneeUserId == "m1" && t.Action == TaskAction.Pending);
        var decided = await Sp.GetRequiredService<ApprovalDecisionService>().DecideAsync(task.Id, new SGS.Modules.WFL.Application.Contracts.DecideRequest(SGS.Modules.WFL.Application.Contracts.DecisionKind.Approve, null, null), new SGS.Modules.WFL.Application.Contracts.WflActor("m1", "m1-名", false));
        decided.IsSuccess.Should().BeTrue();
    }

    private static WorkflowModel TwoSteps(bool excludePrior) => new()
    {
        Nodes =
        [
            new WorkflowNode { Id = "start", Type = NodeType.Start, Next = "pm" },
            new WorkflowNode
            {
                Id = "pm", Type = NodeType.Approval, Name = "PM 初審", SignMode = SignMode.Or, AllowReturn = false,
                Approvers = [new ApproverSpec { Type = ApproverKind.Variable, Value = "pmApprovers" }], OnApproved = "exec", OnRejected = "no"
            },
            new WorkflowNode
            {
                Id = "exec", Type = NodeType.Approval, Name = "高階核決", SignMode = SignMode.Or, AllowReturn = false, ExcludePriorApprovers = excludePrior,
                Approvers = [new ApproverSpec { Type = ApproverKind.Variable, Value = "execApprovers" }], OnApproved = "ok", OnRejected = "no"
            },
            new WorkflowNode { Id = "ok", Type = NodeType.End, Outcome = ProcessStatus.Approved },
            new WorkflowNode { Id = "no", Type = NodeType.End, Outcome = ProcessStatus.Rejected }
        ]
    };

    private async Task DecideAsync(string userId, SGS.Modules.WFL.Application.Contracts.DecisionKind kind, string? comment = null)
    {
        var task = await Db.Tasks.AsNoTracking().SingleAsync(t => t.AssigneeUserId == userId && t.Action == TaskAction.Pending);
        var r = await Sp.GetRequiredService<ApprovalDecisionService>().DecideAsync(task.Id,
            new SGS.Modules.WFL.Application.Contracts.DecideRequest(kind, comment, null), new SGS.Modules.WFL.Application.Contracts.WflActor(userId, $"{userId}-名", false));
        r.IsSuccess.Should().BeTrue(r.IsSuccess ? null : r.Error.Message);
    }

    [Fact]
    public async Task ExcludePriorApprovers_Removes_Earlier_Decider_From_Next_Step()
    {
        _directory.Admins.Add("admin1");
        (await PublishAndStartAsync(TwoSteps(excludePrior: true),
            new() { ["pmApprovers"] = new[] { "m1" }, ["execApprovers"] = new[] { "m1", "m2" } })).Started.Should().BeTrue();

        await DecideAsync("m1", SGS.Modules.WFL.Application.Contracts.DecisionKind.Approve);

        var pending = await Db.Tasks.AsNoTracking().Where(t => t.Action == TaskAction.Pending).ToListAsync();
        pending.Should().ContainSingle().Which.AssigneeUserId.Should().Be("m2", "m1 已決議第一關，不得再簽第二關");
    }

    [Fact]
    public async Task AllowRepeatApprover_Variable_Relaxes_ExcludePrior()
    {
        (await PublishAndStartAsync(TwoSteps(excludePrior: true),
            new() { ["pmApprovers"] = new[] { "m1" }, ["execApprovers"] = new[] { "m1" }, ["allowRepeatApprover"] = true })).Started.Should().BeTrue();

        await DecideAsync("m1", SGS.Modules.WFL.Application.Contracts.DecisionKind.Approve);

        (await Db.Tasks.AsNoTracking().Where(t => t.Action == TaskAction.Pending).SingleAsync()).AssigneeUserId.Should().Be("m1");
    }

    [Fact]
    public async Task AllowSelfApproval_Variable_Keeps_Initiator_As_Approver()
    {
        (await PublishAndStartAsync(InvokeThenApprove(), new() { ["approvers"] = new[] { "applicant" }, ["allowSelfApproval"] = true })).Started.Should().BeTrue();

        (await Db.Tasks.AsNoTracking().SingleAsync()).AssigneeUserId.Should().Be("applicant");
    }

    [Fact]
    public async Task Completed_Event_Carries_Step_Outcomes_With_Deciders()
    {
        var handler = new CapturingCompletionHandler();
        (await PublishAndStartAsync(TwoSteps(excludePrior: false),
            new() { ["pmApprovers"] = new[] { "m1" }, ["execApprovers"] = new[] { "m2" } })).Started.Should().BeTrue();

        await DecideAsync("m1", SGS.Modules.WFL.Application.Contracts.DecisionKind.Approve, "初審過");
        await DecideAsync("m2", SGS.Modules.WFL.Application.Contracts.DecisionKind.Reject, "不承接");

        var dispatcher = new WorkflowOutboxDispatcher(Db, [handler], [_action], Sp.GetRequiredService<IServiceScopeFactory>(), Microsoft.Extensions.Options.Options.Create(new WflOptions()),
            TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<WorkflowOutboxDispatcher>.Instance);
        await dispatcher.DispatchPendingAsync(default);

        var evt = handler.Received.Should().ContainSingle().Subject;
        evt.Outcome.Should().Be(WorkflowOutcome.Rejected);
        evt.Steps.Should().HaveCount(2);
        evt.Steps![0].Should().Match<WorkflowStepOutcome>(s => s.NodeId == "pm" && s.Result == WorkflowStepResult.Approved && s.DecidedByUserId == "m1" && s.Comment == "初審過");
        evt.Steps[1].Should().Match<WorkflowStepOutcome>(s => s.NodeId == "exec" && s.Result == WorkflowStepResult.Rejected && s.DecidedByUserId == "m2" && s.Comment == "不承接");
    }

    [Fact]
    public async Task Notify_And_SetVariable_Nodes_Run_At_Start()
    {
        var model = new WorkflowModel
        {
            Nodes =
            [
                new WorkflowNode { Id = "start", Type = NodeType.Start, Next = "set" },
                new WorkflowNode { Id = "set", Type = NodeType.Action, ActionType = ActionKind.SetVariable, VariableName = "approvers", VariableValue = new JsonArray("m9"), Next = "note" },
                new WorkflowNode
                {
                    Id = "note", Type = NodeType.Action, Name = "知會", ActionType = ActionKind.Notify, ActionArgument = "已送審",
                    Approvers = [new ApproverSpec { Type = ApproverKind.User, Value = "watcher" }], Next = "s1"
                },
                new WorkflowNode
                {
                    Id = "s1", Type = NodeType.Approval, Name = "簽核", Approvers = [new ApproverSpec { Type = ApproverKind.Variable, Value = "approvers" }],
                    OnApproved = "ok"
                },
                new WorkflowNode { Id = "ok", Type = NodeType.End }
            ]
        };
        WorkflowDefinitionValidator.Validate(model).Should().BeEmpty();

        (await PublishAndStartAsync(model, new())).Started.Should().BeTrue();

        (await Db.Tasks.AsNoTracking().SingleAsync()).AssigneeUserId.Should().Be("m9", "SetVariable 先寫入，簽核人才能由變數解析");
        await _publisher.Received().PublishAsync(Arg.Is<UserNotificationRequest>(r => r.UserIds.Contains("watcher") && r.Message == "已送審"), Arg.Any<CancellationToken>());
    }
}
