using FluentAssertions;
using SGS.Modules.QTN.Application.Services;
using SGSFramework.Core.Workflows;
using Xunit;

namespace SGS.Modules.QTN.Tests;

public class QuoteMarginRuleEvaluatorTests
{
    private static Task<WorkflowRuleResult> Run(Dictionary<string, object?> vars) =>
        new QuoteMarginRuleEvaluator().EvaluateAsync(new WorkflowRuleContext(Guid.NewGuid(), "QTN_QUOTE", "k", "qtn.margin.policy", "n", null, "u", vars));

    [Fact]
    public async Task Green_Passes() =>
        (await Run(new() { ["finalPrice"] = 500_000m, ["marginRate"] = 0.45m })).Decision.Should().Be(WorkflowRuleDecision.Pass);

    [Fact]
    public async Task Yellow_And_Red_Need_Manual_Review()
    {
        (await Run(new() { ["finalPrice"] = 2_000_000m, ["marginRate"] = 0.45m })).Decision.Should().Be(WorkflowRuleDecision.ManualReview);
        (await Run(new() { ["finalPrice"] = 500_000m, ["marginRate"] = 0.25m })).Decision.Should().Be(WorkflowRuleDecision.ManualReview);
    }

    [Fact]
    public async Task Below_Lock_Floor_Blocks_Unless_Special_Approval()
    {
        (await Run(new() { ["finalPrice"] = 500_000m, ["marginRate"] = 0.1m })).Decision.Should().Be(WorkflowRuleDecision.Block);
        (await Run(new() { ["finalPrice"] = 500_000m, ["marginRate"] = 0.1m, ["specialApproval"] = true })).Decision.Should().Be(WorkflowRuleDecision.ManualReview);
    }

    [Fact]
    public async Task Missing_Variables_Need_Manual_Review() =>
        (await Run(new())).Decision.Should().Be(WorkflowRuleDecision.ManualReview);
}
