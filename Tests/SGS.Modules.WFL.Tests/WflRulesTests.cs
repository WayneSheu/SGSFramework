using FluentAssertions;
using SGS.Modules.WFL.Application.Rules;
using SGS.Modules.WFL.Infrastructure.Entities;
using Xunit;

namespace SGS.Modules.WFL.Tests;

/// <summary>純函式規則：會簽結束條件、鏈式代理、主管鏈與核決矩陣、操作者身分</summary>
public sealed class WflRulesTests
{
    private static TaskSnapshot T(int seq, TaskAction action) => new(Guid.NewGuid(), seq, action);

    // ---------------- SignModeEvaluator ----------------

    [Fact]
    public void Single_First_Approval_Wins() =>
        SignModeEvaluator.Evaluate(SignMode.Single, [T(1, TaskAction.Approved), T(2, TaskAction.Pending)]).Kind.Should().Be(StepDecisionKind.Approved);

    [Fact]
    public void Or_Pending_When_Nobody_Decided() =>
        SignModeEvaluator.Evaluate(SignMode.Or, [T(1, TaskAction.Pending), T(2, TaskAction.Pending)]).Kind.Should().Be(StepDecisionKind.Pending);

    [Fact]
    public void ParallelAnd_Needs_Everyone()
    {
        SignModeEvaluator.Evaluate(SignMode.ParallelAnd, [T(1, TaskAction.Approved), T(2, TaskAction.Pending)]).Kind.Should().Be(StepDecisionKind.Pending);
        SignModeEvaluator.Evaluate(SignMode.ParallelAnd, [T(1, TaskAction.Approved), T(2, TaskAction.Approved)]).Kind.Should().Be(StepDecisionKind.Approved);
    }

    [Fact]
    public void Any_Rejection_Rejects_Step_In_Every_Mode()
    {
        foreach (var mode in Enum.GetValues<SignMode>())
        {
            SignModeEvaluator.Evaluate(mode, [T(1, TaskAction.Approved), T(2, TaskAction.Rejected), T(3, TaskAction.Pending)])
                .Kind.Should().Be(StepDecisionKind.Rejected, $"{mode} 任一駁回即駁回");
        }
    }

    [Fact]
    public void Return_Takes_Precedence() =>
        SignModeEvaluator.Evaluate(SignMode.ParallelAnd, [T(1, TaskAction.Rejected), T(2, TaskAction.Returned)]).Kind.Should().Be(StepDecisionKind.Returned);

    [Fact]
    public void Sequential_Activates_Next_In_Order()
    {
        var second = T(2, TaskAction.Queued);
        var third = T(3, TaskAction.Queued);
        var decision = SignModeEvaluator.Evaluate(SignMode.Sequential, [third, T(1, TaskAction.Approved), second]);
        decision.Kind.Should().Be(StepDecisionKind.ActivateNext);
        decision.NextTaskId.Should().Be(second.TaskId);
    }

    [Fact]
    public void Sequential_Pending_While_Current_Undecided() =>
        SignModeEvaluator.Evaluate(SignMode.Sequential, [T(1, TaskAction.Pending), T(2, TaskAction.Queued)]).Kind.Should().Be(StepDecisionKind.Pending);

    [Fact]
    public void Sequential_Approved_When_All_Approved() =>
        SignModeEvaluator.Evaluate(SignMode.Sequential, [T(1, TaskAction.Approved), T(2, TaskAction.Approved)]).Kind.Should().Be(StepDecisionKind.Approved);

    [Fact]
    public void Cancelled_Tasks_Are_Ignored() =>
        SignModeEvaluator.Evaluate(SignMode.ParallelAnd, [T(1, TaskAction.Approved), T(2, TaskAction.Cancelled)]).Kind.Should().Be(StepDecisionKind.Approved);

    // ---------------- ProxyChainResolver ----------------

    private static readonly DateTimeOffset Now = new(2026, 12, 13, 8, 0, 0, TimeSpan.Zero);

    private static ProxyPeriod P(string principal, string proxy, string scope = "ALL", bool active = true, int startHours = -1, int endHours = 24) =>
        new(principal, proxy, scope, Now.AddHours(startHours), Now.AddHours(endHours), active);

    [Fact]
    public void No_Proxy_Means_Self() =>
        ProxyChainResolver.Resolve("A", "DFM", Now, []).ProxyUserId.Should().BeNull();

    [Fact]
    public void Direct_Proxy() =>
        ProxyChainResolver.Resolve("A", "DFM", Now, [P("A", "B")]).ProxyUserId.Should().Be("B");

    [Fact]
    public void Chained_Proxy_Up_To_Three_Hops()
    {
        var r = ProxyChainResolver.Resolve("A", "DFM", Now, [P("A", "B"), P("B", "C"), P("C", "D")]);
        r.ProxyUserId.Should().Be("D");
        r.Chain.Should().Equal("A", "B", "C", "D");
        r.Warning.Should().BeNull();
    }

    [Fact]
    public void More_Than_Three_Hops_Falls_Back_To_Principal()
    {
        var r = ProxyChainResolver.Resolve("A", null, Now, [P("A", "B"), P("B", "C"), P("C", "D"), P("D", "E")]);
        r.ProxyUserId.Should().BeNull();
        r.Warning.Should().Contain("超過");
    }

    [Fact]
    public void Cycle_Is_Detected()
    {
        var r = ProxyChainResolver.Resolve("A", null, Now, [P("A", "B"), P("B", "A")]);
        r.ProxyUserId.Should().BeNull();
        r.Warning.Should().Contain("循環");
    }

    [Fact]
    public void Expired_Inactive_Or_Out_Of_Scope_Proxy_Is_Ignored()
    {
        ProxyChainResolver.Resolve("A", "DFM", Now, [P("A", "B", endHours: -1, startHours: -5)]).ProxyUserId.Should().BeNull();
        ProxyChainResolver.Resolve("A", "DFM", Now, [P("A", "B", active: false)]).ProxyUserId.Should().BeNull();
        ProxyChainResolver.Resolve("A", "DFM", Now, [P("A", "B", scope: "QTN")]).ProxyUserId.Should().BeNull();
        ProxyChainResolver.Resolve("A", "QTN", Now, [P("A", "B", scope: "QTN")]).ProxyUserId.Should().Be("B");
    }

    [Fact]
    public void Module_Specific_Proxy_Wins_Over_All() =>
        ProxyChainResolver.Resolve("A", "DFM", Now, [P("A", "X"), P("A", "Y", scope: "DFM")]).ProxyUserId.Should().Be("Y");

    // ---------------- ApproverSelection ----------------

    private static readonly ManagerChainEntry[] Chain =
    [
        new(0, 10, "boss-dept", 3),
        new(1, 20, "boss-div", 5),
        new(2, 30, "ceo", 9)
    ];

    [Fact]
    public void Initiator_Who_Is_Dept_Manager_Skips_Own_Level()
    {
        var effective = ApproverSelection.EffectiveChain(Chain, "boss-dept");
        ApproverSelection.ManagerAtLevel(effective, 1)!.Value.ManagerUserId.Should().Be("boss-div");
        ApproverSelection.ManagerAtLevel(effective, 2)!.Value.ManagerUserId.Should().Be("ceo");
        ApproverSelection.ManagerAtLevel(effective, 3).Should().BeNull();
    }

    [Fact]
    public void Duplicate_Managers_Are_Collapsed()
    {
        var effective = ApproverSelection.EffectiveChain([new(0, 1, "m", 3), new(1, 2, "m", 3), new(2, 3, "top", 8)], "u");
        effective.Select(e => e.ManagerUserId).Should().Equal("m", "top");
    }

    [Fact]
    public void Matrix_Picks_Nearest_Department_Then_Global_And_Respects_Range()
    {
        MatrixRule[] rules =
        [
            new("PUR", null, 0, 100_000, 3),
            new("PUR", null, 100_000, null, 8),
            new("PUR", 20, 0, null, 5),
            new("QTN", null, 0, null, 9)
        ];

        ApproverSelection.PickMatrixRule(rules, "PUR", [10, 20, 30], 50_000)!.Value.RequiredJobLevel.Should().Be(5, "部門 20 的規則優先於全公司");
        ApproverSelection.PickMatrixRule(rules, "PUR", [10, 30], 50_000)!.Value.RequiredJobLevel.Should().Be(3);
        ApproverSelection.PickMatrixRule(rules, "PUR", [10, 30], 100_000)!.Value.RequiredJobLevel.Should().Be(8, "下限含、上限不含");
        ApproverSelection.PickMatrixRule(rules, "CR", [10], 1).Should().BeNull();
    }

    [Fact]
    public void First_Manager_With_Required_Job_Level()
    {
        var effective = ApproverSelection.EffectiveChain(Chain, "staff");
        ApproverSelection.FirstWithJobLevel(effective, 5)!.Value.ManagerUserId.Should().Be("boss-div");
        ApproverSelection.FirstWithJobLevel(effective, 10).Should().BeNull();
    }

    // ---------------- TaskActorRules ----------------

    [Fact]
    public void Only_Assignee_Or_Proxy_May_Act()
    {
        TaskActorRules.Resolve("a", "A", null).Should().Be(TaskActorRules.ActorRole.Assignee, "比對不分大小寫");
        TaskActorRules.Resolve("p", "a", "P").Should().Be(TaskActorRules.ActorRole.Proxy);
        TaskActorRules.Resolve("x", "a", "p").Should().Be(TaskActorRules.ActorRole.None);
        TaskActorRules.Resolve("", "a", null).Should().Be(TaskActorRules.ActorRole.None);
    }
}
