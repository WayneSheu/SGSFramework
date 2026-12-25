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

/// <summary>M4-1：規則判定節點的純函式行為</summary>
public sealed class WflM4RuleEngineTests
{
    internal static WorkflowModel RuleModel(string ruleKey = "tst.rule") => new()
    {
        Nodes =
        [
            new WorkflowNode { Id = "start", Type = NodeType.Start, Next = "rule" },
            new WorkflowNode { Id = "rule", Type = NodeType.Rule, RuleKey = ruleKey, Next = "c" },
            new WorkflowNode
            {
                Id = "c", Type = NodeType.Condition,
                Branches = [new ConditionBranch { When = JsonNode.Parse("""{"==":[{"var":"ruleDecision"},"Block"]}"""), Next = "no" }],
                Else = "s1"
            },
            new WorkflowNode
            {
                Id = "s1", Type = NodeType.Approval, Name = "簽核", Approvers = [new ApproverSpec { Type = ApproverKind.Variable, Value = "approvers" }],
                OnApproved = "ok", OnRejected = "no"
            },
            new WorkflowNode { Id = "ok", Type = NodeType.End, Outcome = ProcessStatus.Approved },
            new WorkflowNode { Id = "no", Type = NodeType.End, Outcome = ProcessStatus.Rejected }
        ]
    };

    [Fact]
    public void Navigator_Stops_At_Rule_Node_As_SystemNode()
    {
        var nav = WorkflowNavigator.FromStart(RuleModel(), new JsonObject());
        nav.SystemNode!.Id.Should().Be("rule");
        nav.WaitAt.Should().BeNull();
        nav.EndOutcome.Should().BeNull();
    }

    [Fact]
    public void Navigator_Continues_After_Rule_Using_Result_Variables()
    {
        var model = RuleModel();
        var vars = new JsonObject { ["ruleDecision"] = "Block" };
        WorkflowNavigator.Walk(model, "c", vars).EndOutcome.Should().Be(ProcessStatus.Rejected);
        WorkflowNavigator.Walk(model, "c", new JsonObject { ["ruleDecision"] = "Pass" }).WaitAt!.Id.Should().Be("s1");
    }

    [Fact]
    public void Validator_Accepts_Valid_Rule_Node()
    {
        WorkflowDefinitionValidator.Validate(RuleModel("pms.coop.overdue")).Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Bad Key!")]
    public void Validator_Rejects_Bad_RuleKey(string? key)
    {
        WorkflowDefinitionValidator.Validate(RuleModel(key!)).Should().Contain(e => e.Contains("規則鍵"));
    }

    [Fact]
    public void Targets_Include_Rule_Next()
    {
        WorkflowDefinitionValidator.Targets(RuleModel().Find("rule")).Should().Equal("c");
    }
}

/// <summary>M4-1：規則判定節點在交易內的評估、降級與流程變數寫入</summary>
public sealed class WflM4RuleServiceTests : IAsyncLifetime
{
    private ServiceProvider _root = null!;
    private AsyncServiceScope _scope;
    private readonly FakeDirectory _directory = new();
    private readonly StubRule _rule = new();

    private IServiceProvider Sp => _scope.ServiceProvider;
    private WFLDbContext Db => Sp.GetRequiredService<WFLDbContext>();

    private sealed class StubRule : IWorkflowRuleEvaluator
    {
        public string RuleKey => "tst.rule";
        public Func<WorkflowRuleContext, Task<WorkflowRuleResult>> Impl { get; set; } = _ => Task.FromResult(WorkflowRuleResult.Pass());
        public Task<WorkflowRuleResult> EvaluateAsync(WorkflowRuleContext context, CancellationToken cancellationToken = default) => Impl(context);
    }

    public Task InitializeAsync()
    {
        var services = new ServiceCollection();
        var dbName = Guid.NewGuid().ToString();
        services.AddDbContext<WFLDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddLogging();
        services.AddModuleWflApplication(new ConfigurationBuilder().Build());
        services.AddSingleton<IUserDirectory>(_directory);
        services.AddSingleton<IOrgHierarchyReader>(new FakeOrg());
        services.AddSingleton<SGSFramework.Core.Calendars.IWorkCalendarProvider, SGSFramework.Core.Calendars.NullWorkCalendarProvider>();
        services.AddSingleton(Substitute.For<IUserNotificationPublisher>());
        services.AddSingleton<IWorkflowRuleEvaluator>(_rule);
        _root = services.BuildServiceProvider();
        _scope = _root.CreateAsyncScope();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _scope.DisposeAsync();
        await _root.DisposeAsync();
    }

    private async Task<WorkflowStartResult> StartAsync(string ruleKey = "tst.rule")
    {
        (await Sp.GetRequiredService<WorkflowDefinitionService>().SeedPublishedAsync("tst.m4", "tst.m4", "TST", "測試", WflM4RuleEngineTests.RuleModel(ruleKey), default)).Should().BeTrue();
        return await Sp.GetRequiredService<IWorkflowLauncher>().StartAsync(new WorkflowStartRequest
        {
            DefinitionKey = "tst.m4", BusinessModule = "TST", BusinessKey = "B-1", Title = "M4 測試", InitiatorUserId = "applicant",
            Variables = new Dictionary<string, object?> { ["approvers"] = new[] { "m1" }, ["bizId"] = 7 }
        });
    }

    [Fact]
    public async Task Pass_Writes_Variables_And_Reaches_Approval()
    {
        _rule.Impl = ctx => Task.FromResult(new WorkflowRuleResult(WorkflowRuleDecision.Pass, ["ok"], new Dictionary<string, object?> { ["score"] = 3 }));
        (await StartAsync()).Started.Should().BeTrue();

        var process = await Db.Processes.AsNoTracking().SingleAsync();
        process.Status.Should().Be(ProcessStatus.Running);
        process.CurrentNodeId.Should().Be("s1");
        var vars = JsonNode.Parse(process.VariablesJson)!;
        vars["ruleDecision"]!.GetValue<string>().Should().Be("Pass");
        vars["score"]!.GetValue<int>().Should().Be(3);
        (await Db.Timeline.AsNoTracking().AnyAsync(t => t.EventType == TimelineEvents.RuleEvaluated)).Should().BeTrue();
    }

    [Fact]
    public async Task Block_Routes_Through_Condition_To_Rejected_End()
    {
        _rule.Impl = ctx => Task.FromResult(WorkflowRuleResult.Block("違規"));
        (await StartAsync()).Started.Should().BeTrue();
        (await Db.Processes.AsNoTracking().SingleAsync()).Status.Should().Be(ProcessStatus.Rejected);
    }

    [Fact]
    public async Task Evaluator_Receives_Variables_And_Context()
    {
        WorkflowRuleContext? seen = null;
        _rule.Impl = ctx => { seen = ctx; return Task.FromResult(WorkflowRuleResult.Pass()); };
        (await StartAsync()).Started.Should().BeTrue();
        seen!.BusinessKey.Should().Be("B-1");
        seen.Variables.Should().ContainKey("bizId");
    }

    [Fact]
    public async Task Missing_Evaluator_Degrades_To_ManualReview_With_Warning()
    {
        (await StartAsync("other.rule")).Started.Should().BeTrue();
        var process = await Db.Processes.AsNoTracking().SingleAsync();
        JsonNode.Parse(process.VariablesJson)!["ruleDecision"]!.GetValue<string>().Should().Be("ManualReview");
        process.CurrentNodeId.Should().Be("s1");
        (await Db.Timeline.AsNoTracking().AnyAsync(t => t.EventType == TimelineEvents.Warning)).Should().BeTrue();
    }

    [Fact]
    public async Task Evaluator_Exception_Degrades_To_ManualReview_Without_Failing_Start()
    {
        _rule.Impl = _ => throw new InvalidOperationException("boom");
        (await StartAsync()).Started.Should().BeTrue();
        var process = await Db.Processes.AsNoTracking().SingleAsync();
        JsonNode.Parse(process.VariablesJson)!["ruleDecision"]!.GetValue<string>().Should().Be("ManualReview");
        process.Status.Should().Be(ProcessStatus.Running);
    }

    [Fact]
    public async Task Invalid_Output_Variable_Names_Are_Ignored()
    {
        _rule.Impl = _ => Task.FromResult(new WorkflowRuleResult(WorkflowRuleDecision.Pass, [], new Dictionary<string, object?> { ["bad name"] = 1, ["good_1"] = 2 }));
        (await StartAsync()).Started.Should().BeTrue();
        var vars = JsonNode.Parse((await Db.Processes.AsNoTracking().SingleAsync()).VariablesJson)!.AsObject();
        vars.ContainsKey("bad name").Should().BeFalse();
        vars["good_1"]!.GetValue<int>().Should().Be(2);
    }
}
