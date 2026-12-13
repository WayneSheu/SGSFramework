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
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;
using SGSFramework.Core.UserNotifications;
using SGSFramework.Core.Workflows;
using Xunit;

namespace SGS.Modules.WFL.Tests;

internal static class WflM5Models
{
    private static WorkflowNode Appr(string id, string who, string next, string? onRejected = "no", bool allowReturn = false) => new()
    {
        Id = id, Type = NodeType.Approval, Name = id, Approvers = [new ApproverSpec { Type = ApproverKind.User, Value = who }],
        OnApproved = next, OnRejected = onRejected, AllowReturn = allowReturn, AllowSelfApproval = true
    };

    /// <summary>start → fork(a: legal，b: finance → finance2) → join → final → ok</summary>
    public static WorkflowModel Parallel(JoinMode mode = JoinMode.All) => new()
    {
        Nodes =
        [
            new WorkflowNode { Id = "start", Type = NodeType.Start, Next = "fork" },
            new WorkflowNode { Id = "fork", Type = NodeType.Fork, Name = "會簽", ParallelBranches = ["legal", "fin1"], JoinNodeId = "join" },
            Appr("legal", "u-legal", "join"),
            Appr("fin1", "u-fin1", "fin2"),
            Appr("fin2", "u-fin2", "join"),
            new WorkflowNode { Id = "join", Type = NodeType.Join, Name = "合併", JoinMode = mode, Next = "final" },
            Appr("final", "u-final", "ok"),
            new WorkflowNode { Id = "ok", Type = NodeType.End, Outcome = ProcessStatus.Approved },
            new WorkflowNode { Id = "no", Type = NodeType.End, Outcome = ProcessStatus.Rejected }
        ]
    };

    public static WorkflowModel WaitModel(int hours = 24) => new()
    {
        Nodes =
        [
            new WorkflowNode { Id = "start", Type = NodeType.Start, Next = "wait" },
            new WorkflowNode { Id = "wait", Type = NodeType.Wait, Name = "冷靜期", WaitHours = hours, Next = "s1" },
            Appr("s1", "u-1", "ok"),
            new WorkflowNode { Id = "ok", Type = NodeType.End, Outcome = ProcessStatus.Approved },
            new WorkflowNode { Id = "no", Type = NodeType.End, Outcome = ProcessStatus.Rejected }
        ]
    };
}

/// <summary>M5-3：Fork／Join／Wait 的純函式行為與驗證</summary>
public sealed class WflM5EngineTests
{
    [Fact]
    public void Valid_Parallel_Model_Passes_Validation() =>
        WorkflowDefinitionValidator.Validate(WflM5Models.Parallel()).Should().BeEmpty();

    [Fact]
    public void Navigator_Stops_At_Fork_And_Join()
    {
        var m = WflM5Models.Parallel();
        WorkflowNavigator.FromStart(m, new JsonObject()).ForkAt!.Id.Should().Be("fork");
        WorkflowNavigator.Walk(m, "legal", new JsonObject()).WaitAt!.Id.Should().Be("legal");
        WorkflowNavigator.Walk(m, "join", new JsonObject()).JoinAt!.Id.Should().Be("join");
    }

    [Fact]
    public void Navigator_Stops_At_Wait_As_System_Node() =>
        WorkflowNavigator.FromStart(WflM5Models.WaitModel(), new JsonObject()).SystemNode!.Id.Should().Be("wait");

    [Fact]
    public void Single_Branch_Is_Rejected()
    {
        var m = WflM5Models.Parallel();
        var bad = m with { Nodes = m.Nodes.Select(n => n.Id == "fork" ? n with { ParallelBranches = ["legal"] } : n).ToList() };
        WorkflowDefinitionValidator.Validate(bad).Should().Contain(e => e.Contains("2～"));
    }

    [Fact]
    public void Branches_Sharing_A_Node_Are_Rejected()
    {
        var m = WflM5Models.Parallel();
        // legal 與 fin1 都改走 fin2 → fin2 同屬兩條分支
        var bad = m with { Nodes = m.Nodes.Select(n => n.Id == "legal" ? n with { OnApproved = "fin2" } : n).ToList() };
        WorkflowDefinitionValidator.Validate(bad).Should().Contain(e => e.Contains("交叉"));
    }

    [Fact]
    public void Branch_Rejection_Exit_Must_Be_End_Or_Empty()
    {
        var m = WflM5Models.Parallel();
        var bad = m with { Nodes = m.Nodes.Select(n => n.Id == "legal" ? n with { OnRejected = "final" } : n).ToList() };
        WorkflowDefinitionValidator.Validate(bad).Should().Contain(e => e.Contains("駁回出口必須是結束節點"));
    }

    [Fact]
    public void Branch_Must_Reach_Join()
    {
        var m = WflM5Models.Parallel();
        var bad = m with { Nodes = m.Nodes.Select(n => n.Id == "legal" ? n with { OnApproved = "ok" } : n).ToList() };
        WorkflowDefinitionValidator.Validate(bad).Should().NotBeEmpty();
    }

    [Fact]
    public void Nested_Fork_In_Branch_Is_Rejected()
    {
        var m = WflM5Models.Parallel();
        var bad = m with { Nodes = m.Nodes.Select(n => n.Id == "legal" ? n with { OnApproved = "fork" } : n).ToList() };
        WorkflowDefinitionValidator.Validate(bad).Should().NotBeEmpty();
    }

    [Fact]
    public void Join_Without_Fork_Is_Rejected()
    {
        var m = WflM5Models.Parallel();
        var bad = m with { Nodes = m.Nodes.Select(n => n.Id == "fork" ? n with { JoinNodeId = "legal" } : n).ToList() };
        WorkflowDefinitionValidator.Validate(bad).Should().NotBeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2161)]
    public void Wait_Hours_Out_Of_Range_Is_Rejected(int hours) =>
        WorkflowDefinitionValidator.Validate(WflM5Models.WaitModel(hours)).Should().Contain(e => e.Contains("等待時數"));

    [Fact]
    public void Wait_Model_Is_Valid() => WorkflowDefinitionValidator.Validate(WflM5Models.WaitModel()).Should().BeEmpty();
}

/// <summary>M5-3：平行分支與計時等待的服務層行為</summary>
public sealed class WflM5ServiceTests : IAsyncLifetime
{
    private ServiceProvider _root = null!;
    private AsyncServiceScope _scope;
    private IServiceProvider Sp => _scope.ServiceProvider;
    private WFLDbContext Db => Sp.GetRequiredService<WFLDbContext>();
    private ApprovalDecisionService Decisions => Sp.GetRequiredService<ApprovalDecisionService>();
    private static WflActor A(string id) => new(id, $"{id}-名", false);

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

    private async Task<Guid> StartAsync(WorkflowModel model)
    {
        (await Sp.GetRequiredService<WorkflowDefinitionService>().SeedPublishedAsync("tst.m5", "tst.m5", "TST", "測試", model, default)).Should().BeTrue();
        var r = await Sp.GetRequiredService<IWorkflowLauncher>().StartAsync(new WorkflowStartRequest
        {
            DefinitionKey = "tst.m5", BusinessModule = "TST", BusinessKey = Guid.NewGuid().ToString("N"), Title = "M5", InitiatorUserId = "applicant"
        });
        r.Started.Should().BeTrue(r.Error);
        return r.ProcessId!.Value;
    }

    private async Task<Result<DecideResultDto>> TryDecide(string user, DecisionKind d = DecisionKind.Approve, string? comment = null)
    {
        var task = await Db.Tasks.AsNoTracking().SingleAsync(t => t.AssigneeUserId == user && t.Action == TaskAction.Pending);
        return await Decisions.DecideAsync(task.Id, new DecideRequest(d, comment, null, null), A(user));
    }

    private async Task Decide(string user)
    {
        var r = await TryDecide(user);
        r.IsSuccess.Should().BeTrue(r.IsSuccess ? null : r.Error.Message);
    }

    private async Task<List<string>> PendingUsersAsync() =>
        await Db.Tasks.AsNoTracking().Where(t => t.Action == TaskAction.Pending).Select(t => t.AssigneeUserId).OrderBy(x => x).ToListAsync();

    private async Task<ProcessStatus> StatusAsync() => (await Db.Processes.AsNoTracking().SingleAsync()).Status;

    [Fact]
    public async Task Fork_Creates_One_Step_Per_Branch_Simultaneously()
    {
        await StartAsync(WflM5Models.Parallel());
        (await PendingUsersAsync()).Should().Equal("u-fin1", "u-legal");
        var steps = await Db.Steps.AsNoTracking().ToListAsync();
        steps.Select(s => s.BranchNodeId).Should().BeEquivalentTo(["legal", "fin1"]);
    }

    [Fact]
    public async Task All_Mode_Waits_For_Every_Branch_Including_Multi_Step_Branch()
    {
        await StartAsync(WflM5Models.Parallel());
        await Decide("u-legal");
        (await PendingUsersAsync()).Should().Equal("u-fin1");
        (await StatusAsync()).Should().Be(ProcessStatus.Running);

        await Decide("u-fin1");
        (await PendingUsersAsync()).Should().Equal("u-fin2");

        await Decide("u-fin2");
        (await PendingUsersAsync()).Should().Equal("u-final");
        (await Db.Steps.AsNoTracking().SingleAsync(s => s.NodeId == "final")).BranchNodeId.Should().BeNull();

        await Decide("u-final");
        (await StatusAsync()).Should().Be(ProcessStatus.Approved);
    }

    [Fact]
    public async Task Join_Fires_Exactly_Once_Regardless_Of_Order()
    {
        await StartAsync(WflM5Models.Parallel());
        await Decide("u-fin1");
        await Decide("u-fin2");
        await Decide("u-legal");
        (await Db.Timeline.AsNoTracking().CountAsync(t => t.EventType == TimelineEvents.Joined)).Should().Be(1);
        (await Db.Steps.AsNoTracking().CountAsync(s => s.NodeId == "final")).Should().Be(1);
    }

    [Fact]
    public async Task Any_Mode_First_Branch_Wins_And_Cancels_The_Rest()
    {
        await StartAsync(WflM5Models.Parallel(JoinMode.Any));
        await Decide("u-legal");

        (await PendingUsersAsync()).Should().Equal("u-final");
        (await Db.Steps.AsNoTracking().Where(s => s.NodeId == "fin1").Select(s => s.Status).SingleAsync()).Should().Be(StepStatus.Cancelled);
        (await Db.Tasks.AsNoTracking().Where(t => t.AssigneeUserId == "u-fin1").Select(t => t.Action).SingleAsync()).Should().Be(TaskAction.Cancelled);
    }

    [Fact]
    public async Task Branch_Rejection_Rejects_Process_And_Cancels_Sibling_Branches()
    {
        await StartAsync(WflM5Models.Parallel());
        var r = await TryDecide("u-legal", DecisionKind.Reject, "不同意");
        r.IsSuccess.Should().BeTrue();

        (await StatusAsync()).Should().Be(ProcessStatus.Rejected);
        (await PendingUsersAsync()).Should().BeEmpty();
        (await Db.Steps.AsNoTracking().Where(s => s.NodeId == "fin1").Select(s => s.Status).SingleAsync()).Should().Be(StepStatus.Cancelled);
        (await Db.Steps.AsNoTracking().Where(s => s.NodeId == "legal").Select(s => s.Status).SingleAsync()).Should().Be(StepStatus.Rejected, "駁回的那一關不可被覆蓋為作廢");
    }

    [Fact]
    public async Task Return_Inside_Branch_Is_Blocked()
    {
        await StartAsync(WflM5Models.Parallel());
        var r = await TryDecide("u-fin1", DecisionKind.Return, "退");
        r.IsSuccess.Should().BeFalse();
        r.Error.Code.Should().Be("WFL.RETURN_IN_PARALLEL");
    }

    [Fact]
    public async Task Wait_Pauses_Then_Resumes_After_Due()
    {
        await StartAsync(WflM5Models.WaitModel(24));
        var p = await Db.Processes.AsNoTracking().SingleAsync();
        p.CurrentNodeId.Should().Be("wait");
        p.WaitUntilUtc.Should().NotBeNull();
        (await Db.Tasks.AnyAsync()).Should().BeFalse();

        // 尚未到期：巡檢不處理
        (await Sp.GetRequiredService<WorkflowWaitService>().ResumeDueAsync(default)).Should().Be((0, 0));

        var tracked = await Db.Processes.SingleAsync();
        tracked.WaitUntilUtc = DateTimeOffset.UtcNow.AddMinutes(-1);
        await Db.SaveChangesAsync();

        (await Sp.GetRequiredService<WorkflowWaitService>().ResumeDueAsync(default)).Should().Be((1, 0));
        (await PendingUsersAsync()).Should().Equal("u-1");
        (await Db.Processes.AsNoTracking().SingleAsync()).WaitUntilUtc.Should().BeNull();

        // 冪等：再跑一次不會重複續行
        (await Sp.GetRequiredService<WorkflowWaitService>().ResumeDueAsync(default)).Should().Be((0, 0));
        (await Db.Steps.AsNoTracking().CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Sla_Patrol_Also_Resumes_Due_Waits()
    {
        await StartAsync(WflM5Models.WaitModel(24));
        var tracked = await Db.Processes.SingleAsync();
        tracked.WaitUntilUtc = DateTimeOffset.UtcNow.AddMinutes(-1);
        await Db.SaveChangesAsync();

        var result = await Sp.GetRequiredService<WorkflowSlaService>().PatrolAsync();
        result.WaitsResumed.Should().Be(1);
        (await PendingUsersAsync()).Should().Equal("u-1");
    }
}

/// <summary>M5-4：版本差異、流程變數遮罩、在途單批次改派</summary>
public sealed class WflM5AdminTests : IAsyncLifetime
{
    private ServiceProvider _root = null!;
    private AsyncServiceScope _scope;
    private IServiceProvider Sp => _scope.ServiceProvider;
    private WFLDbContext Db => Sp.GetRequiredService<WFLDbContext>();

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

    private async Task<Guid> StartAsync(WorkflowModel model, string key, IDictionary<string, object?>? vars = null)
    {
        (await Sp.GetRequiredService<WorkflowDefinitionService>().SeedPublishedAsync(key, key, "TST", "測試", model, default)).Should().BeTrue();
        var r = await Sp.GetRequiredService<IWorkflowLauncher>().StartAsync(new WorkflowStartRequest
        {
            DefinitionKey = key, BusinessModule = "TST", BusinessKey = Guid.NewGuid().ToString("N"), Title = "M5", InitiatorUserId = "applicant",
            Variables = vars is null ? null : new Dictionary<string, object?>(vars)
        });
        r.Started.Should().BeTrue(r.Error);
        return r.ProcessId!.Value;
    }

    private static readonly WflActor Admin = new("admin", "管理者", true);

    [Fact]
    public void Diff_Reports_Added_Removed_And_Changed_Fields()
    {
        var a = WflM5Models.Parallel();
        var b = a with
        {
            Nodes = a.Nodes.Where(n => n.Id != "fin2").Select(n => n.Id switch
            {
                "legal" => n with { DueHours = 8 },
                "fin1" => n with { OnApproved = "join" },
                _ => n
            }).Append(new WorkflowNode { Id = "extra", Type = NodeType.Wait, WaitHours = 4, Next = "join" }).ToList()
        };

        var diff = WorkflowDiff.Compare(a, b);
        diff.Should().Contain(d => d.Kind == "Added" && d.NodeId == "extra");
        diff.Should().Contain(d => d.Kind == "Removed" && d.NodeId == "fin2");
        diff.Single(d => d.NodeId == "legal").Changes.Should().ContainSingle(c => c.StartsWith("dueHours"));
        diff.Single(d => d.NodeId == "fin1").Changes.Should().ContainSingle(c => c.StartsWith("onApproved"));
        WorkflowDiff.Compare(a, a).Should().BeEmpty();
    }

    [Fact]
    public async Task Variables_Hide_Internal_Mask_Sensitive_And_Show_Plain()
    {
        var pid = await StartAsync(WflM5Models.Parallel(), "tst.vars", new Dictionary<string, object?> { ["amount"] = 1234, ["apiToken"] = "abc", ["customerEmail"] = "a@b.c" });
        var result = await Sp.GetRequiredService<WorkflowQueryService>().GetVariablesAsync(pid, Admin, default);

        result.IsSuccess.Should().BeTrue();
        var vars = result.Value!;
        vars.Should().NotContain(v => v.Name.StartsWith('_'));
        vars.Single(v => v.Name == "amount").Value.Should().Be("1234");
        vars.Single(v => v.Name == "apiToken").Should().Match<ProcessVariableDto>(v => v.Masked && v.Value == "[Masked]");
        vars.Single(v => v.Name == "customerEmail").Masked.Should().BeTrue();
    }

    [Fact]
    public async Task Variables_Are_Forbidden_For_Uninvolved_Non_Admin()
    {
        var pid = await StartAsync(WflM5Models.Parallel(), "tst.vars2");
        var r = await Sp.GetRequiredService<WorkflowQueryService>().GetVariablesAsync(pid, new WflActor("stranger", "路人", false), default);
        r.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task Reassign_Moves_Pending_Tasks_To_New_Assignee_And_Writes_Timeline()
    {
        await StartAsync(WflM5Models.Parallel(), "tst.re");
        var r = await Sp.GetRequiredService<WorkflowReassignService>().ReassignAsync(new ReassignRequest("u-legal", "u-new", "離職"), Admin, default);

        r.IsSuccess.Should().BeTrue();
        r.Value!.Matched.Should().Be(1);
        r.Value.Reassigned.Should().Be(1);
        var task = await Db.Tasks.AsNoTracking().SingleAsync(t => t.Action == TaskAction.Pending && t.AssigneeUserId == "u-new");
        task.TransferredFromUserId.Should().Be("u-legal");
        (await Db.Timeline.AsNoTracking().AnyAsync(t => t.EventType == TimelineEvents.Reassigned && t.Comment!.Contains("離職"))).Should().BeTrue();

        // 冪等：原簽核人已無待辦
        (await Sp.GetRequiredService<WorkflowReassignService>().ReassignAsync(new ReassignRequest("u-legal", "u-new"), Admin, default)).Value!.Matched.Should().Be(0);
    }

    [Fact]
    public async Task Reassign_Skips_Applicant_When_Self_Approval_Not_Allowed()
    {
        var model = new WorkflowModel
        {
            Nodes =
            [
                new WorkflowNode { Id = "start", Type = NodeType.Start, Next = "s1" },
                new WorkflowNode { Id = "s1", Type = NodeType.Approval, Name = "簽核", Approvers = [new ApproverSpec { Type = ApproverKind.User, Value = "u-1" }], OnApproved = "ok", OnRejected = "no" },
                new WorkflowNode { Id = "ok", Type = NodeType.End, Outcome = ProcessStatus.Approved },
                new WorkflowNode { Id = "no", Type = NodeType.End, Outcome = ProcessStatus.Rejected }
            ]
        };
        await StartAsync(model, "tst.sod");
        var r = await Sp.GetRequiredService<WorkflowReassignService>().ReassignAsync(new ReassignRequest("u-1", "applicant"), Admin, default);

        r.Value!.Reassigned.Should().Be(0);
        r.Value.Skipped.Should().ContainSingle(s => s.Contains("職責分離"));
        (await Db.Tasks.AsNoTracking().SingleAsync()).AssigneeUserId.Should().Be("u-1");
    }

    [Theory]
    [InlineData("", "x")]
    [InlineData("a", "a")]
    public async Task Reassign_Validates_Input(string from, string to)
    {
        var r = await Sp.GetRequiredService<WorkflowReassignService>().ReassignAsync(new ReassignRequest(from, to), Admin, default);
        r.IsSuccess.Should().BeFalse();
    }
}

/// <summary>畫布版面（Layout）：往返、驗證、舊定義相容、差異比對不受影響</summary>
public sealed class WflLayoutTests
{
    private static WorkflowModel Base() => WflM5Models.Parallel();

    [Fact]
    public void Layout_RoundTrips_Through_Json()
    {
        var model = Base() with
        {
            Layout = new WorkflowLayout
            {
                Nodes = new Dictionary<string, LayoutPoint> { ["start"] = new(10, 20), ["fork"] = new(-5.5, 300) },
                Edges = new Dictionary<string, IReadOnlyList<LayoutPoint>> { ["fork>0"] = [new(1, 2), new(3, 4)] }
            }
        };

        var parsed = WorkflowModel.TryParse(model.ToJson(), out var error);
        error.Should().BeNull();
        parsed!.Layout!.Nodes!["fork"].Should().Be(new LayoutPoint(-5.5, 300));
        parsed.Layout.Edges!["fork>0"].Should().HaveCount(2);
        WorkflowDefinitionValidator.Validate(parsed).Should().BeEmpty();
    }

    [Fact]
    public void Legacy_Definition_Without_Layout_Still_Valid()
    {
        var parsed = WorkflowModel.TryParse(Base().ToJson(), out _);
        parsed!.Layout.Should().BeNull();
        WorkflowDefinitionValidator.Validate(parsed).Should().BeEmpty();
    }

    [Theory]
    [InlineData(30000, 0)]
    [InlineData(0, -30000)]
    [InlineData(double.NaN, 0)]
    public void Out_Of_Range_Or_NonFinite_Coordinates_Are_Rejected(double x, double y)
    {
        var model = Base() with { Layout = new WorkflowLayout { Nodes = new Dictionary<string, LayoutPoint> { ["start"] = new(x, y) } } };
        WorkflowDefinitionValidator.Validate(model).Should().Contain(e => e.Contains("畫布座標"));
    }

    [Fact]
    public void Too_Many_Bend_Points_Are_Rejected_And_Unknown_Node_Keys_Are_Ignored()
    {
        var bad = Base() with
        {
            Layout = new WorkflowLayout { Edges = new Dictionary<string, IReadOnlyList<LayoutPoint>> { ["a>0"] = [new(1, 1), new(2, 2), new(3, 3)] } }
        };
        WorkflowDefinitionValidator.Validate(bad).Should().Contain(e => e.Contains("折點"));

        var unknown = Base() with { Layout = new WorkflowLayout { Nodes = new Dictionary<string, LayoutPoint> { ["ghost"] = new(1, 1) } } };
        WorkflowDefinitionValidator.Validate(unknown).Should().BeEmpty();
    }

    [Fact]
    public void Diff_Ignores_Layout_Changes()
    {
        var a = Base() with { Layout = new WorkflowLayout { Nodes = new Dictionary<string, LayoutPoint> { ["start"] = new(0, 0) } } };
        var b = Base() with { Layout = new WorkflowLayout { Nodes = new Dictionary<string, LayoutPoint> { ["start"] = new(500, 500) } } };
        WorkflowDiff.Compare(a, b).Should().BeEmpty();
    }
}
