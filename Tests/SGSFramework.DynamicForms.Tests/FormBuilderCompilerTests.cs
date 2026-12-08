using System.Text.Json.Nodes;
using FluentAssertions;
using SGSFramework.DynamicForms.Builder;
using SGSFramework.DynamicForms.Schema;
using Xunit;

namespace SGSFramework.DynamicForms.Tests;

internal static class SampleForms
{
    /// <summary>樣本：檢驗申請（類別 → 條件顯示原因；明細 qty × price；合計 / 稅額公式）。</summary>
    public static FormBuilderModel Order() => new()
    {
        FormCode = "TEST_ORDER",
        Title = "檢驗申請",
        Steps =
        [
            new BuilderStep
            {
                Id = "basic",
                Title = "基本資料",
                Fields =
                [
                    new BuilderField { Key = "applicant", Label = "申請人", Component = FieldComponent.Text, Required = true,
                        Validation = new FieldValidation { MaxLength = 20 } },
                    new BuilderField { Key = "category", Label = "類別", Component = FieldComponent.Select, Required = true,
                        Options = [new() { Value = "N", Label = "一般" }, new() { Value = "U", Label = "急件" }] },
                    new BuilderField
                    {
                        Key = "urgentReason", Label = "急件原因", Component = FieldComponent.TextArea,
                        VisibleWhen = new ConditionGroup { Conditions = [new() { Field = "category", Operator = ConditionOperator.Equals, Value = JsonValue.Create("U") }] },
                        Required = true,
                    },
                    new BuilderField { Key = "startDate", Label = "開始日", Component = FieldComponent.Date },
                    new BuilderField { Key = "endDate", Label = "結束日", Component = FieldComponent.Date },
                ],
            },
            new BuilderStep
            {
                Id = "items",
                Title = "明細",
                Fields =
                [
                    new BuilderField
                    {
                        Key = "items", Label = "項目", Component = FieldComponent.Repeater, MinRows = 1,
                        Columns =
                        [
                            new BuilderField { Key = "name", Label = "品名", Component = FieldComponent.Text, Required = true },
                            new BuilderField { Key = "qty", Label = "數量", Component = FieldComponent.Number, Precision = 0,
                                Validation = new FieldValidation { Min = 1 } },
                            new BuilderField { Key = "price", Label = "單價", Component = FieldComponent.Number },
                            new BuilderField { Key = "amount", Label = "金額", Component = FieldComponent.Formula,
                                FormulaText = "{qty} * {price}", Precision = 2 },
                        ],
                    },
                    new BuilderField { Key = "total", Label = "合計", Component = FieldComponent.Formula, FormulaText = "SUM({items.amount})" },
                    new BuilderField { Key = "tax", Label = "稅額", Component = FieldComponent.Formula,
                        FormulaText = "ROUND({total} * 0.05, 0, \"HalfEven\")" },
                    new BuilderField { Key = "grand", Label = "總計", Component = FieldComponent.Formula, FormulaText = "{total} + {tax}" },
                ],
            },
        ],
        ValidationRules =
        [
            new BuilderValidationRule { Id = "dateOrder", TargetField = "endDate", ErrorWhen = "NOT EMPTY({endDate}) AND {endDate} < {startDate}",
                ErrorMessage = "結束日不可早於開始日" },
        ],
    };

    public static FormSchema OrderSchema()
    {
        var result = FormBuilderCompiler.Compile(Order());
        result.Errors.Should().BeEmpty();
        return result.Schema!;
    }
}

public class FormBuilderCompilerTests
{
    [Fact]
    public void Compiles_sample_and_orders_formulas_topologically()
    {
        var schema = SampleForms.OrderSchema();
        var order = schema.FormulaOrder;
        order.IndexOf("items.amount").Should().BeLessThan(order.IndexOf("total"));
        order.IndexOf("total").Should().BeLessThan(order.IndexOf("tax"));
        order.IndexOf("tax").Should().BeLessThan(order.IndexOf("grand"));
    }

    [Fact]
    public void Compiled_schema_round_trips_through_json()
    {
        var schema = SampleForms.OrderSchema();
        var json = DynamicFormJson.Serialize(schema);
        var back = DynamicFormJson.DeserializeSchema(json);
        back.AllFields().Select(f => f.Key).Should().Equal(schema.AllFields().Select(f => f.Key));
        json.Should().Contain("\"component\":\"Repeater\"");
    }

    [Fact]
    public void Detects_formula_cycle()
    {
        var model = new FormBuilderModel
        {
            Title = "cycle",
            Steps =
            [
                new BuilderStep
                {
                    Fields =
                    [
                        new BuilderField { Key = "a", Label = "A", Component = FieldComponent.Formula, FormulaText = "{b} + 1" },
                        new BuilderField { Key = "b", Label = "B", Component = FieldComponent.Formula, FormulaText = "{a} * 2" },
                    ],
                },
            ],
        };
        var result = FormBuilderCompiler.Compile(model);
        result.Success.Should().BeFalse();
        result.Errors.Should().Contain(e => e.Message.Contains("循環"));
    }

    [Fact]
    public void Detects_self_reference()
    {
        var model = new FormBuilderModel
        {
            Title = "self",
            Steps = [new BuilderStep { Fields = [new BuilderField { Key = "a", Label = "A", Component = FieldComponent.Formula, FormulaText = "{a} + 1" }] }],
        };
        FormBuilderCompiler.Compile(model).Errors.Should().Contain(e => e.Message.Contains("循環"));
    }

    [Theory]
    [InlineData("1abc")]
    [InlineData("has space")]
    [InlineData("form")]
    [InlineData("name_label")]
    public void Rejects_invalid_or_reserved_keys(string key)
    {
        var model = new FormBuilderModel
        {
            Title = "t",
            Steps = [new BuilderStep { Fields = [new BuilderField { Key = key, Label = "X" }] }],
        };
        FormBuilderCompiler.Compile(model).Success.Should().BeFalse();
    }

    [Fact]
    public void Rejects_duplicate_keys_across_steps()
    {
        var model = new FormBuilderModel
        {
            Title = "t",
            Steps =
            [
                new BuilderStep { Fields = [new BuilderField { Key = "a", Label = "A" }] },
                new BuilderStep { Fields = [new BuilderField { Key = "a", Label = "A2" }] },
            ],
        };
        FormBuilderCompiler.Compile(model).Errors.Should().Contain(e => e.Message.Contains("重複"));
    }

    [Fact]
    public void Rejects_unknown_references_and_data_sources()
    {
        var model = new FormBuilderModel
        {
            Title = "t",
            Steps =
            [
                new BuilderStep
                {
                    Fields =
                    [
                        new BuilderField { Key = "x", Label = "X", Component = FieldComponent.Formula, FormulaText = "{nope} + 1" },
                        new BuilderField { Key = "s", Label = "S", Component = FieldComponent.Select, DataSource = new FieldDataSource { Code = "evil.url" } },
                        new BuilderField
                        {
                            Key = "y", Label = "Y",
                            VisibleWhen = new ConditionGroup { Conditions = [new() { Field = "ghost", Operator = ConditionOperator.IsEmpty }] },
                        },
                    ],
                },
            ],
        };
        var result = FormBuilderCompiler.Compile(model, new FormCompileOptions { KnownDataSources = new HashSet<string> { "dfm.static" } });
        result.Errors.Select(e => e.Message).Should().Contain(m => m.Contains("nope"))
            .And.Contain(m => m.Contains("evil.url"))
            .And.Contain(m => m.Contains("ghost"));
    }

    [Fact]
    public void Repeater_column_cannot_be_used_as_scalar_outside_aggregate()
    {
        var model = SampleForms.Order();
        model.Steps[1].Fields.Add(new BuilderField { Key = "bad", Label = "Bad", Component = FieldComponent.Formula, FormulaText = "{items.qty} + 1" });
        FormBuilderCompiler.Compile(model).Errors.Should().Contain(e => e.Message.Contains("SUM"));
    }

    [Fact]
    public void Validation_rule_collects_async_functions_and_checks_registration()
    {
        var model = SampleForms.Order();
        model.ValidationRules.Add(new BuilderValidationRule { Id = "dup", TargetField = "applicant", ErrorWhen = "ASYNC(\"duplicateCheck\") > 0", ErrorMessage = "重複" });

        var ok = FormBuilderCompiler.Compile(model);
        ok.Schema!.ValidationRules.Single(r => r.Id == "dup").AsyncFunctions.Should().Equal("duplicateCheck");

        var strict = FormBuilderCompiler.Compile(model, new FormCompileOptions { KnownAsyncFunctions = new HashSet<string>() });
        strict.Errors.Should().Contain(e => e.Message.Contains("duplicateCheck"));
    }

    [Fact]
    public void Formula_parser_reports_syntax_errors()
    {
        var model = new FormBuilderModel
        {
            Title = "t",
            Steps =
            [
                new BuilderStep
                {
                    Fields =
                    [
                        new BuilderField { Key = "a", Label = "A", Component = FieldComponent.Number },
                        new BuilderField { Key = "b", Label = "B", Component = FieldComponent.Formula, FormulaText = "({a} + 1" },
                        new BuilderField { Key = "c", Label = "C", Component = FieldComponent.Formula, FormulaText = "EVAL({a})" },
                        new BuilderField { Key = "d", Label = "D", Component = FieldComponent.Formula, FormulaText = "{a} ; DROP" },
                    ],
                },
            ],
        };
        FormBuilderCompiler.Compile(model).Errors.Should().HaveCount(3);
    }
}
