using System.Text.Json.Nodes;
using FluentAssertions;
using SGS.Modules.WFL.Application.Engine;
using SGS.Modules.WFL.Application.Extensions;
using SGS.Modules.WFL.Infrastructure.Entities;
using Xunit;

namespace SGS.Modules.WFL.Tests;

/// <summary>流程定義 DSL：驗證器與推進器</summary>
public sealed class WflEngineTests
{
    internal static WorkflowModel AmountRouted() => new()
    {
        Nodes =
        [
            new WorkflowNode { Id = "start", Type = NodeType.Start, Next = "manager" },
            new WorkflowNode
            {
                Id = "manager", Type = NodeType.Approval, Name = "主管", Approvers = [new ApproverSpec { Type = ApproverKind.User, Value = "m1" }],
                OnApproved = "check", OnRejected = "rejected"
            },
            new WorkflowNode
            {
                Id = "check", Type = NodeType.Condition,
                Branches = [new ConditionBranch { When = JsonNode.Parse("""{">=":[{"var":"amount"},100000]}"""), Next = "ceo" }],
                Else = "approved"
            },
            new WorkflowNode
            {
                Id = "ceo", Type = NodeType.Approval, Name = "總經理", Approvers = [new ApproverSpec { Type = ApproverKind.User, Value = "ceo" }],
                OnApproved = "approved"
            },
            new WorkflowNode { Id = "approved", Type = NodeType.End, Outcome = ProcessStatus.Approved },
            new WorkflowNode { Id = "rejected", Type = NodeType.End, Outcome = ProcessStatus.Rejected }
        ]
    };

    [Fact]
    public void Seeded_Dfm_Definition_Is_Valid() =>
        WorkflowDefinitionValidator.Validate(WflSeeder.DfmVersionApproval()).Should().BeEmpty();

    [Fact]
    public void Amount_Routed_Definition_Is_Valid() =>
        WorkflowDefinitionValidator.Validate(AmountRouted()).Should().BeEmpty();

    [Fact]
    public void Json_Round_Trip_Keeps_Structure()
    {
        var json = AmountRouted().ToJson();
        var parsed = WorkflowModel.TryParse(json, out var error);
        error.Should().BeNull();
        WorkflowDefinitionValidator.Validate(parsed).Should().BeEmpty();
        parsed!.Find("check")!.Branches.Should().HaveCount(1);
    }

    [Fact]
    public void Validator_Reports_Structural_Errors()
    {
        var model = new WorkflowModel
        {
            Nodes =
            [
                new WorkflowNode { Id = "start", Type = NodeType.Start, Next = "a" },
                new WorkflowNode { Id = "a", Type = NodeType.Approval, Name = "A", Approvers = [], OnApproved = "missing" },
                new WorkflowNode { Id = "orphan", Type = NodeType.End },
                new WorkflowNode { Id = "a", Type = NodeType.End }
            ]
        };

        var errors = WorkflowDefinitionValidator.Validate(model);
        errors.Should().Contain(e => e.Contains("重複"));
        errors.Should().Contain(e => e.Contains("未設定簽核人"));
        errors.Should().Contain(e => e.Contains("不存在的節點"));
    }

    [Fact]
    public void Validator_Rejects_Unreachable_Node_And_Missing_Start()
    {
        var unreachable = AmountRouted() with
        {
            Nodes = [.. AmountRouted().Nodes, new WorkflowNode { Id = "island", Type = NodeType.End }]
        };
        WorkflowDefinitionValidator.Validate(unreachable).Should().Contain(e => e.Contains("island"));

        var noStart = new WorkflowModel { Nodes = AmountRouted().Nodes.Where(n => n.Type != NodeType.Start).ToList() };
        WorkflowDefinitionValidator.Validate(noStart).Should().Contain(e => e.Contains("起點"));
    }

    [Fact]
    public void Validator_Rejects_Bad_Json_Logic()
    {
        var model = AmountRouted();
        var bad = model with
        {
            Nodes = model.Nodes.Select(n => n.Id == "check"
                ? n with { Branches = [new ConditionBranch { When = JsonNode.Parse("""{"no_such_op":[1]}"""), Next = "ceo" }] }
                : n).ToList()
        };
        WorkflowDefinitionValidator.Validate(bad).Should().Contain(e => e.Contains("條件不合法"));
    }

    [Theory]
    [InlineData("dfm.version.approval", true)]
    [InlineData("pur", true)]
    [InlineData("Bad.Key", false)]
    [InlineData("a..b", false)]
    [InlineData("", false)]
    public void Definition_Key_Format(string key, bool valid) =>
        WorkflowDefinitionValidator.IsValidDefinitionKey(key).Should().Be(valid);

    [Fact]
    public void Navigator_Stops_At_First_Approval() =>
        WorkflowNavigator.FromStart(AmountRouted(), new JsonObject()).WaitAt!.Id.Should().Be("manager");

    [Theory]
    [InlineData(50_000, null)]
    [InlineData(100_000, "ceo")]
    public void Condition_Routes_By_Amount(decimal amount, string? expectedWait)
    {
        var model = AmountRouted();
        var nav = WorkflowNavigator.AfterDecision(model, model.Find("manager")!, approved: true, new JsonObject { ["amount"] = amount });
        if (expectedWait is null)
        {
            nav.EndOutcome.Should().Be(ProcessStatus.Approved);
        }
        else
        {
            nav.WaitAt!.Id.Should().Be(expectedWait);
        }
    }

    [Fact]
    public void Rejection_Without_Exit_Ends_Rejected()
    {
        var model = AmountRouted();
        WorkflowNavigator.AfterDecision(model, model.Find("ceo")!, approved: false, null).EndOutcome.Should().Be(ProcessStatus.Rejected);
        WorkflowNavigator.AfterDecision(model, model.Find("manager")!, approved: false, null).EndOutcome.Should().Be(ProcessStatus.Rejected);
    }

    [Fact]
    public void Condition_Loop_Without_Approval_Is_An_Error()
    {
        var model = new WorkflowModel
        {
            Nodes =
            [
                new WorkflowNode { Id = "start", Type = NodeType.Start, Next = "c1" },
                new WorkflowNode { Id = "c1", Type = NodeType.Condition, Branches = [new ConditionBranch { When = JsonNode.Parse("true"), Next = "c2" }], Else = "c2" },
                new WorkflowNode { Id = "c2", Type = NodeType.Condition, Branches = [new ConditionBranch { When = JsonNode.Parse("true"), Next = "c1" }], Else = "c1" }
            ]
        };
        WorkflowNavigator.FromStart(model, null).IsError.Should().BeTrue();
    }
}
