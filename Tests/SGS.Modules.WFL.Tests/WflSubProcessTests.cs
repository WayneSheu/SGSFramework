using System.Text.Json.Nodes;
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
using SGSFramework.Core.Results;
using SGSFramework.Core.UserNotifications;
using SGSFramework.Core.Workflows;
using Xunit;

namespace SGS.Modules.WFL.Tests;

internal static class WflSubModels
{
    private static WorkflowNode Appr(string id, string who, string next, string? onRejected = "no") => new()
    {
        Id = id, Type = NodeType.Approval, Name = id, Approvers = [new ApproverSpec { Type = ApproverKind.User, Value = who }],
        OnApproved = next, OnRejected = onRejected, AllowReturn = false, AllowSelfApproval = true
    };

    private static WorkflowNode End(string id, ProcessStatus outcome) => new() { Id = id, Type = NodeType.End, Outcome = outcome };

    /// <summary>start → sub(呼叫 childKey) →(核准) s2(u-2) → ok；子流程駁回走 onRejected</summary>
    public static WorkflowModel Parent(string childKey, string? onRejected = "no", string[]? inputs = null) => new()
    {
        Nodes =
        [
            new WorkflowNode { Id = "start", Type = NodeType.Start, Next = "sub" },
            new WorkflowNode
            {
                Id = "sub", Type = NodeType.SubProcess, Name = "子流程", SubDefinitionKey = childKey, SubInputVariables = inputs ?? ["amount"],
                SubOutputVariable = "subResult", OnApproved = "s2", OnRejected = onRejected
            },
            Appr("s2", "u-2", "ok"),
            End("ok", ProcessStatus.Approved),
            End("no", ProcessStatus.Rejected)
        ]
    };

    /// <summary>start → c1(approver) → ok</summary>
    public static WorkflowModel Child(string approver = "u-c") => new()
    {
        Nodes =
        [
            new WorkflowNode { Id = "start", Type = NodeType.Start, Next = "c1" },
            Appr("c1", approver, "ok"),
            End("ok", ProcessStatus.Approved),
            End("no", ProcessStatus.Rejected)
        ]
    };

    /// <summary>只含一個子流程呼叫的流程（用來串出循環／深度）：start → sub(→key) → s(u-x) → ok</summary>
    public static WorkflowModel Caller(string callee) => new()
    {
        Nodes =
        [
            new WorkflowNode { Id = "start", Type = NodeType.Start, Next = "sub" },
            new WorkflowNode { Id = "sub", Type = NodeType.SubProcess, Name = "呼叫", SubDefinitionKey = callee, OnApproved = "s", OnRejected = "no" },
            Appr("s", "u-x", "ok"),
            End("ok", ProcessStatus.Approved),
            End("no", ProcessStatus.Rejected)
        ]
    };
}

public sealed class WflSubProcessEngineTests
{
    [Fact]
    public void Navigator_Stops_At_SubProcess_As_System_Node() =>
        WorkflowNavigator.FromStart(WflSubModels.Parent("tst.child"), new JsonObject()).SystemNode!.Id.Should().Be("sub");

    [Fact]
    public void Valid_SubProcess_Model_Passes() =>
        WorkflowDefinitionValidator.Validate(WflSubModels.Parent("tst.child")).Should().BeEmpty();

    [Fact]
    public void Rejected_Exit_Is_Optional() =>
        WorkflowDefinitionValidator.Validate(WflSubModels.Parent("tst.child", onRejected: null)).Should().BeEmpty();

    [Theory]
    [InlineData("")]
    [InlineData("Bad Key")]
    public void SubDefinitionKey_Must_Be_Valid(string key) =>
        WorkflowDefinitionValidator.Validate(WflSubModels.Parent(key)).Should().Contain(e => e.Contains("子流程定義鍵"));

    [Fact]
    public void Missing_Approved_Exit_Is_Rejected()
    {
        var m = WflSubModels.Parent("tst.child");
        var bad = m with { Nodes = m.Nodes.Select(n => n.Id == "sub" ? n with { OnApproved = null } : n).ToList() };
        WorkflowDefinitionValidator.Validate(bad).Should().Contain(e => e.Contains("子流程核准後出口"));
    }

    [Fact]
    public void Long_NodeId_Is_Rejected_Because_Business_Key_Must_Fit()
    {
        var longId = new string('a', WorkflowDefinitionValidator.MaxSubProcessNodeIdLength + 1);
        var m = WflSubModels.Parent("tst.child");
        var bad = m with
        {
            Nodes = m.Nodes.Select(n => n.Id == "sub" ? n with { Id = longId } : n.Next == "sub" ? n with { Next = longId } : n).ToList()
        };
        WorkflowDefinitionValidator.Validate(bad).Should().Contain(e => e.Contains("不可超過"));
    }

    [Fact]
    public void Invalid_Input_And_Output_Variable_Names_Are_Rejected()
    {
        var m = WflSubModels.Parent("tst.child", inputs: ["1bad"]);
        var bad = m with { Nodes = m.Nodes.Select(n => n.Id == "sub" ? n with { SubOutputVariable = "bad name" } : n).ToList() };
        var errors = WorkflowDefinitionValidator.Validate(bad);
        errors.Should().Contain(e => e.Contains("輸入變數"));
        errors.Should().Contain(e => e.Contains("結果變數"));
    }

    [Fact]
    public void SubProcess_Inside_Fork_Branch_Is_Rejected()
    {
        var m = new WorkflowModel
        {
            Nodes =
            [
                new WorkflowNode { Id = "start", Type = NodeType.Start, Next = "fork" },
                new WorkflowNode { Id = "fork", Type = NodeType.Fork, ParallelBranches = ["a", "sub"], JoinNodeId = "join" },
                new WorkflowNode
                {
                    Id = "a", Type = NodeType.Approval, Name = "a", Approvers = [new ApproverSpec { Type = ApproverKind.User, Value = "u" }],
                    OnApproved = "join", OnRejected = "no"
                },
                new WorkflowNode { Id = "sub", Type = NodeType.SubProcess, SubDefinitionKey = "tst.child", OnApproved = "join", OnRejected = "no" },
                new WorkflowNode { Id = "join", Type = NodeType.Join, Next = "ok" },
                new WorkflowNode { Id = "ok", Type = NodeType.End, Outcome = ProcessStatus.Approved },
                new WorkflowNode { Id = "no", Type = NodeType.End, Outcome = ProcessStatus.Rejected }
            ]
        };
        WorkflowDefinitionValidator.Validate(m).Should().Contain(e => e.Contains("分支內不可含「sub」"));
    }

    [Fact]
    public void Diff_Reports_SubProcess_Field_Changes()
    {
        var a = WflSubModels.Parent("tst.child");
        var b = WflSubModels.Parent("tst.other");
        WorkflowDiff.Compare(a, b).Should().ContainSingle(d => d.NodeId == "sub" && d.Kind == "Changed");
    }
}

public sealed class WflSubProcessServiceTests : IAsyncLifetime
{
    private ServiceProvider _root = null!;
    private AsyncServiceScope _scope;
    private IServiceProvider Sp => _scope.ServiceProvider;
    private WFLDbContext Db => Sp.GetRequiredService<WFLDbContext>();
    private static WflActor A(string id) => new(id, $"{id}-名", false);
    private string _businessKey = string.Empty;

    public Task InitializeAsync()
    {
        var services = new ServiceCollection();
        var dbName = Guid.NewGuid().ToString();
        services.AddDbContext<WFLDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddLogging();
        services.AddModuleWflApplication(new ConfigurationBuilder().Build());
        services.AddSingleton<IUserDirectory>(new FakeDirectory());
        services.AddSingleton<IOrgHierarchyReader>(new FakeOrg());
        services.AddSingleton<SGSFramework.Core.Calendars.IWorkCalendarProvider, SGSFramework.Core.Calendars.NullWorkCalendarProvider>();
        services.AddSingleton(Substitute.For<IUserNotificationPublisher>());
        _root = services.BuildServiceProvider();
        _scope = _root.CreateAsyncScope();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _scope.DisposeAsync();
        await _root.DisposeAsync();
    }

    private async Task Seed(string key, WorkflowModel model) =>
        (await Sp.GetRequiredService<WorkflowDefinitionService>().SeedPublishedAsync(key, key, "TST", "測試", model, default)).Should().BeTrue();

    private async Task<WorkflowStartResult> StartAsync(string key)
    {
        _businessKey = Guid.NewGuid().ToString("N");
        return await Sp.GetRequiredService<IWorkflowLauncher>().StartAsync(new WorkflowStartRequest
        {
            DefinitionKey = key, BusinessModule = "TST", BusinessKey = _businessKey, Title = "父單", InitiatorUserId = "applicant",
            Variables = new Dictionary<string, object?> { ["amount"] = 5, ["secret"] = "x" }
        });
    }

    private Task<int> Dispatch() => Sp.GetRequiredService<WorkflowOutboxDispatcher>().DispatchPendingAsync(default);

    private async Task DecideAsync(string user, DecisionKind d = DecisionKind.Approve)
    {
        var task = await Db.Tasks.AsNoTracking().SingleAsync(t => t.AssigneeUserId == user && t.Action == TaskAction.Pending);
        var r = await Sp.GetRequiredService<ApprovalDecisionService>().DecideAsync(task.Id, new DecideRequest(d, d == DecisionKind.Approve ? null : "不同意", null, null), A(user));
        r.IsSuccess.Should().BeTrue(r.IsSuccess ? null : r.Error.Message);
    }

    private async Task<WorkflowProcess> ParentAsync() => await Db.Processes.AsNoTracking().SingleAsync(p => p.ParentProcessId == null);
    private async Task<WorkflowProcess> ChildAsync() => await Db.Processes.AsNoTracking().SingleAsync(p => p.ParentProcessId != null);

    private async Task SeedStandardAsync(string? onRejected = "no")
    {
        await Seed("tst.child", WflSubModels.Child());
        await Seed("tst.parent", WflSubModels.Parent("tst.child", onRejected));
    }

    [Fact]
    public async Task Parent_Pauses_And_Child_Starts_With_Whitelisted_Variables_Only()
    {
        await SeedStandardAsync();
        (await StartAsync("tst.parent")).Started.Should().BeTrue();

        var parent = await ParentAsync();
        var child = await ChildAsync();
        parent.Status.Should().Be(ProcessStatus.Running);
        parent.CurrentNodeId.Should().Be("sub");
        child.ParentProcessId.Should().Be(parent.Id);
        child.ParentNodeId.Should().Be("sub");
        child.BusinessModule.Should().Be(WorkflowRuntime.SubProcessModule);
        child.BusinessKey.Should().Be($"{parent.Id:N}:sub");
        child.InitiatorUserId.Should().Be("applicant");

        var vars = JsonNode.Parse(child.VariablesJson)!.AsObject();
        vars["amount"]!.GetValue<int>().Should().Be(5);
        vars.ContainsKey("secret").Should().BeFalse("未列入白名單的變數不得傳給子流程");

        (await Db.Tasks.AsNoTracking().Where(t => t.Action == TaskAction.Pending).Select(t => t.AssigneeUserId).ToListAsync()).Should().Equal("u-c");
        (await Db.Timeline.AsNoTracking().AnyAsync(t => t.ProcessId == parent.Id && t.EventType == TimelineEvents.SubStarted)).Should().BeTrue();
    }

    [Fact]
    public async Task Child_Approved_Resumes_Parent_And_Writes_Result_Variable()
    {
        await SeedStandardAsync();
        await StartAsync("tst.parent");
        await DecideAsync("u-c");
        (await Dispatch()).Should().BeGreaterThan(0);

        var parent = await ParentAsync();
        parent.CurrentNodeId.Should().Be("s2");
        JsonNode.Parse(parent.VariablesJson)!["subResult"]!.GetValue<string>().Should().Be("Approved");
        (await Db.Tasks.AsNoTracking().Where(t => t.Action == TaskAction.Pending).Select(t => t.AssigneeUserId).ToListAsync()).Should().Equal("u-2");

        await DecideAsync("u-2");
        await Dispatch();
        (await ParentAsync()).Status.Should().Be(ProcessStatus.Approved);
    }

    [Fact]
    public async Task Resume_Is_Idempotent_When_Event_Delivered_Twice()
    {
        await SeedStandardAsync();
        await StartAsync("tst.parent");
        await DecideAsync("u-c");
        await Dispatch();

        var child = await ChildAsync();
        // 模擬重複投遞：直接再呼叫一次續行服務
        // （用新的 Scope：本測試的 DbContext 仍追蹤著起單當下的父流程舊狀態，生產環境每次投遞都是獨立 Scope）
        await using var again = _root.CreateAsyncScope();
        (await again.ServiceProvider.GetRequiredService<WorkflowSubProcessService>().ResumeParentAsync(child.Id, default)).Should().BeNull();

        (await Db.Steps.AsNoTracking().CountAsync(s => s.NodeId == "s2")).Should().Be(1, "父流程不可因重複事件建立兩次後續關卡");
        (await Db.Timeline.AsNoTracking().CountAsync(t => t.EventType == TimelineEvents.SubDone)).Should().Be(1);
    }

    [Fact]
    public async Task Child_Rejected_Follows_OnRejected_Exit()
    {
        await SeedStandardAsync();
        await StartAsync("tst.parent");
        await DecideAsync("u-c", DecisionKind.Reject);
        await Dispatch();

        var parent = await ParentAsync();
        parent.Status.Should().Be(ProcessStatus.Rejected);
        JsonNode.Parse(parent.VariablesJson)!["subResult"]!.GetValue<string>().Should().Be("Rejected");
    }

    [Fact]
    public async Task Child_Rejected_Without_OnRejected_Rejects_Parent()
    {
        await SeedStandardAsync(onRejected: null);
        await StartAsync("tst.parent");
        await DecideAsync("u-c", DecisionKind.Reject);
        await Dispatch();
        (await ParentAsync()).Status.Should().Be(ProcessStatus.Rejected);
    }

    [Fact]
    public async Task Parent_Withdraw_Cascades_To_Running_Child_And_Late_Event_Is_Ignored()
    {
        await SeedStandardAsync();
        await StartAsync("tst.parent");

        (await Sp.GetRequiredService<IWorkflowLauncher>().WithdrawAsync("TST", _businessKey, "applicant", "不要了")).Should().BeTrue();
        (await ParentAsync()).Status.Should().Be(ProcessStatus.Withdrawn);
        var child = await ChildAsync();
        child.Status.Should().Be(ProcessStatus.Withdrawn);
        (await Db.Tasks.AsNoTracking().CountAsync(t => t.Action == TaskAction.Pending)).Should().Be(0);

        await Dispatch();
        (await ParentAsync()).Status.Should().Be(ProcessStatus.Withdrawn, "父流程已結案，子流程的結案事件不得再讓它續行");
        (await Db.Outbox().CountAsync(m => m.IsDead)).Should().Be(0);
    }

    [Fact]
    public async Task Unpublished_Child_Definition_Fails_The_Start_Visibly()
    {
        await Seed("tst.parent", WflSubModels.Parent("tst.missing"));
        var r = await StartAsync("tst.parent");
        r.Started.Should().BeFalse();
        r.Error.Should().Contain("尚未發佈");
        (await Db.Processes.AnyAsync()).Should().BeFalse("起單失敗時父子流程都不應留下資料");
    }

    [Fact]
    public async Task Direct_Cycle_Is_Blocked()
    {
        await Seed("tst.a", WflSubModels.Caller("tst.b"));
        await Seed("tst.b", WflSubModels.Caller("tst.a"));
        var r = await StartAsync("tst.a");
        r.Started.Should().BeFalse();
        r.Error.Should().Contain("循環");
    }

    [Fact]
    public async Task Self_Call_Is_Blocked()
    {
        await Seed("tst.self", WflSubModels.Caller("tst.self"));
        var r = await StartAsync("tst.self");
        r.Started.Should().BeFalse();
        r.Error.Should().Contain("循環");
    }

    [Fact]
    public async Task Nesting_Beyond_Max_Depth_Is_Blocked_But_Max_Depth_Works()
    {
        // d0 → d1 → d2 → d3（3 層子流程，允許）；再往下 d4 會超過上限
        await Seed("tst.d3", WflSubModels.Child("u-leaf"));
        await Seed("tst.d2", WflSubModels.Caller("tst.d3"));
        await Seed("tst.d1", WflSubModels.Caller("tst.d2"));
        await Seed("tst.d0", WflSubModels.Caller("tst.d1"));
        (await StartAsync("tst.d0")).Started.Should().BeTrue();
        (await Db.Processes.AsNoTracking().CountAsync()).Should().Be(4);
        (await Db.Tasks.AsNoTracking().Where(t => t.Action == TaskAction.Pending).Select(t => t.AssigneeUserId).ToListAsync()).Should().Equal("u-leaf");

        // 葉端核准後逐層回喚到最上層
        await DecideAsync("u-leaf");
        for (var i = 0; i < 6; i++) await Dispatch();
        (await Db.Tasks.AsNoTracking().Where(t => t.Action == TaskAction.Pending).Select(t => t.AssigneeUserId).ToListAsync()).Should().Equal("u-x");
    }

    [Fact]
    public async Task Too_Deep_Chain_Is_Rejected()
    {
        await Seed("tst.e4", WflSubModels.Child("u-leaf"));
        await Seed("tst.e3", WflSubModels.Caller("tst.e4"));
        await Seed("tst.e2", WflSubModels.Caller("tst.e3"));
        await Seed("tst.e1", WflSubModels.Caller("tst.e2"));
        await Seed("tst.e0", WflSubModels.Caller("tst.e1"));
        var r = await StartAsync("tst.e0");
        r.Started.Should().BeFalse();
        r.Error.Should().Contain("深度");
    }
}

internal static class WflSubDbExtensions
{
    public static IQueryable<SGSFramework.Core.Abstractions.Outbox.OutboxMessage> Outbox(this WFLDbContext db) => db.OutboxMessages.AsNoTracking();
}
