using System.Text.Json.Nodes;
using FluentAssertions;
using SGSFramework.DynamicForms.Engine;
using SGSFramework.DynamicForms.Logic;
using Xunit;

namespace SGSFramework.DynamicForms.Tests;

public class FormEngineTests
{
    private static JsonObject Valid() => JsonNode.Parse("""
        {
          "applicant": "王小明",
          "category": "N",
          "startDate": "2026-12-01",
          "endDate": "2026-12-05",
          "items": [
            { "name": "A", "qty": "2", "price": 10.5 },
            { "name": "B", "qty": 3, "price": "1.25" }
          ]
        }
        """)!.AsObject();

    private static decimal? Num(JsonNode? n) => JsonLogic.ToNumber(n);

    [Fact]
    public void MultiSelect_accepts_a_single_scalar_value_without_throwing()
    {
        var schema = SgsFormsTestSchemas.MultiSelect();
        var raw = new JsonObject { ["tags"] = "a" };

        var result = FormEngine.Process(schema, raw, asyncResults: null, validate: true);

        result.Data["tags"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("a");
    }

    [Fact]
    public void Process_recalculates_formulas_from_raw_input()
    {
        var result = FormEngine.Process(SampleForms.OrderSchema(), Valid());

        result.Errors.Should().BeEmpty();
        var items = result.Data["items"]!.AsArray();
        Num(items[0]!["amount"]).Should().Be(21m);
        Num(items[1]!["amount"]).Should().Be(3.75m);
        Num(result.Data["total"]).Should().Be(24.75m);
        Num(result.Data["tax"]).Should().Be(1m);          // 1.2375 → 四捨六入 0 位 = 1
        Num(result.Data["grand"]).Should().Be(25.75m);
    }

    [Fact]
    public void Tampered_formula_values_are_overwritten_by_server()
    {
        var raw = Valid();
        raw["total"] = 999999;
        raw["items"]![0]!["amount"] = 1;
        var result = FormEngine.Process(SampleForms.OrderSchema(), raw);
        Num(result.Data["total"]).Should().Be(24.75m);
    }

    [Fact]
    public void Unknown_keys_and_label_snapshots_are_dropped()
    {
        var raw = Valid();
        raw["isAdmin"] = true;
        raw["category_label"] = "偽造";
        raw["items"]![0]!["hack"] = "x";
        var result = FormEngine.Process(SampleForms.OrderSchema(), raw);

        result.Data.ContainsKey("isAdmin").Should().BeFalse();
        result.Data.ContainsKey("category_label").Should().BeFalse();
        result.Data["items"]![0]!.AsObject().ContainsKey("hack").Should().BeFalse();
    }

    [Fact]
    public void Hidden_field_value_is_cleared_and_not_required()
    {
        var raw = Valid();
        raw["urgentReason"] = "殘留文字";
        var result = FormEngine.Process(SampleForms.OrderSchema(), raw);

        result.State["urgentReason"].Visible.Should().BeFalse();
        result.Data["urgentReason"].Should().BeNull();
        result.Errors.Should().NotContainKey("urgentReason");
    }

    [Fact]
    public void Conditionally_visible_field_becomes_required()
    {
        var raw = Valid();
        raw["category"] = "U";
        var result = FormEngine.Process(SampleForms.OrderSchema(), raw);

        result.State["urgentReason"].Should().Be(new FieldState(true, true, false));
        result.Errors.Should().ContainKey("urgentReason");
    }

    [Fact]
    public void Reports_required_type_option_range_and_precision_errors()
    {
        var raw = Valid();
        raw["applicant"] = "";
        raw["category"] = "X";
        raw["items"]![0]!["qty"] = "abc";
        raw["items"]![1]!["qty"] = 1.5;
        raw["items"]!.AsArray().Add(new JsonObject { ["name"] = "C", ["qty"] = 0 });
        var result = FormEngine.Process(SampleForms.OrderSchema(), raw);

        result.Errors.Should().ContainKey("applicant");
        result.Errors.Should().ContainKey("category");
        result.Errors.Should().ContainKey("items[0].qty");
        result.Errors["items[1].qty"].Should().Contain(m => m.Contains("整數"));
        result.Errors["items[2].qty"].Should().Contain(m => m.Contains("不可小於"));
    }

    [Fact]
    public void Text_length_validation()
    {
        var raw = Valid();
        raw["applicant"] = new string('x', 21);
        FormEngine.Process(SampleForms.OrderSchema(), raw).Errors.Should().ContainKey("applicant");
    }

    [Fact]
    public void Repeater_min_rows_enforced()
    {
        var raw = Valid();
        raw["items"] = new JsonArray();
        FormEngine.Process(SampleForms.OrderSchema(), raw).Errors.Should().ContainKey("items");
    }

    [Fact]
    public void Cross_field_rule_reports_on_target()
    {
        var raw = Valid();
        raw["endDate"] = "2026-11-30";
        FormEngine.Process(SampleForms.OrderSchema(), raw).Errors["endDate"].Should().Contain("結束日不可早於開始日");
    }

    [Fact]
    public void Dates_are_normalized_to_iso()
    {
        var raw = Valid();
        raw["startDate"] = "2026/12/1";
        FormEngine.Process(SampleForms.OrderSchema(), raw).Data["startDate"]!.GetValue<string>().Should().Be("2026-12-01");
    }

    [Fact]
    public void Initial_data_contains_defaults_and_min_rows()
    {
        var data = FormEngine.CreateInitialData(SampleForms.OrderSchema());
        data["items"]!.AsArray().Should().HaveCount(1);
        Num(data["total"]).Should().Be(0m);
    }

    [Fact]
    public void Static_labels_are_snapshotted()
    {
        var schema = SampleForms.OrderSchema();
        var result = FormEngine.Process(schema, Valid());
        FormEngine.ApplyStaticLabels(schema, result.Data);
        result.Data["category_label"]!.GetValue<string>().Should().Be("一般");
    }

    [Fact]
    public void Async_rules_skipped_without_results_and_applied_with_results()
    {
        var model = SampleForms.Order();
        model.ValidationRules.Add(new Builder.BuilderValidationRule
        {
            Id = "dup", TargetField = "applicant", ErrorWhen = "ASYNC(\"duplicateCheck\") > 0", ErrorMessage = "已有相同申請",
        });
        var schema = Builder.FormBuilderCompiler.Compile(model).Schema!;

        FormEngine.Process(schema, Valid()).Errors.Should().NotContainKey("applicant");
        var asyncResults = new JsonObject { ["duplicateCheck"] = 1 };
        FormEngine.Process(schema, Valid(), asyncResults).Errors["applicant"].Should().Contain("已有相同申請");
    }

    [Fact]
    public void Step_validation_only_checks_that_step()
    {
        var schema = SampleForms.OrderSchema();
        var data = FormEngine.CreateInitialData(schema);
        var state = FormEngine.EvaluateState(schema, data);
        var errors = FormEngine.ValidateStep(schema, schema.Steps[1], data, state);
        errors.Keys.Should().OnlyContain(k => k.StartsWith("items"));
    }
}

internal static class SgsFormsTestSchemas
{
    public static SGSFramework.DynamicForms.Schema.FormSchema MultiSelect()
    {
        var builder = new SGSFramework.DynamicForms.Builder.FormBuilderModel
        {
            FormCode = "MS",
            Title = "多選",
            Steps =
            [
                new SGSFramework.DynamicForms.Builder.BuilderStep
                {
                    Id = "s1",
                    Title = "基本",
                    Fields =
                    [
                        new SGSFramework.DynamicForms.Builder.BuilderField
                        {
                            Key = "tags", Label = "標籤", Component = SGSFramework.DynamicForms.Schema.FieldComponent.MultiSelect,
                            Options = [new() { Value = "a", Label = "A" }, new() { Value = "b", Label = "B" }],
                        },
                    ],
                },
            ],
        };
        var result = SGSFramework.DynamicForms.Builder.FormBuilderCompiler.Compile(builder);
        result.Errors.Select(e => e.Path + ":" + e.Message).Should().BeEmpty();
        return result.Schema!;
    }
}
