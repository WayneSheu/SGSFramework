using System.Text.Json.Nodes;
using FluentAssertions;
using SGSFramework.DynamicForms.Builder;
using SGSFramework.DynamicForms.Engine;
using SGSFramework.DynamicForms.Schema;
using Xunit;

namespace SGSFramework.DynamicForms.Tests;

/// <summary>預設值特殊代碼 @today／@now：以伺服器時鐘帶入、台北時區、唯讀欄位不可竄改。</summary>
public class DefaultValueTokenTests
{
    /// <summary>固定的測試時鐘；2026-12-08 16:30 UTC＝台北 2026-12-09 00:30（跨日，用來驗證時區）。</summary>
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly DateTimeOffset CrossDay = new(2026, 12, 8, 16, 30, 0, TimeSpan.Zero);

    private static FormBuilderModel Model(Action<BuilderField>? createdAt = null, FieldComponent component = FieldComponent.Date, string? defaultText = "@today")
    {
        var field = new BuilderField
        {
            Key = "createdAt",
            Label = "建立日期",
            Component = component,
            DefaultValue = defaultText is null ? null : JsonValue.Create(defaultText),
        };
        createdAt?.Invoke(field);
        return new FormBuilderModel
        {
            FormCode = "T",
            Title = "T",
            Steps =
            [
                new BuilderStep
                {
                    Id = "s1", Title = "基本",
                    Fields = [new BuilderField { Key = "name", Label = "名稱", Component = FieldComponent.Text }, field],
                },
            ],
        };
    }

    private static FormSchema Schema(FormBuilderModel model)
    {
        var result = FormBuilderCompiler.Compile(model);
        result.Errors.Select(e => e.Path + ":" + e.Message).Should().BeEmpty();
        return result.Schema!;
    }

    [Fact]
    public void Today_on_date_field_uses_server_clock_in_taipei_time()
    {
        var data = FormEngine.CreateInitialData(Schema(Model()), new FixedClock(CrossDay));

        data["createdAt"]!.GetValue<string>().Should().Be("2026-12-09");
    }

    [Fact]
    public void Now_on_datetime_field_uses_taipei_time_to_the_minute()
    {
        var data = FormEngine.CreateInitialData(Schema(Model(component: FieldComponent.DateTime, defaultText: "@now")), new FixedClock(CrossDay));

        data["createdAt"]!.GetValue<string>().Should().Be("2026-12-09T00:30");
    }

    [Fact]
    public void Today_on_datetime_field_is_midnight_of_the_day()
    {
        var data = FormEngine.CreateInitialData(Schema(Model(component: FieldComponent.DateTime, defaultText: " @TODAY ")), new FixedClock(CrossDay));

        data["createdAt"]!.GetValue<string>().Should().Be("2026-12-09T00:00");
    }

    [Fact]
    public void Fixed_default_date_is_left_untouched()
    {
        var data = FormEngine.CreateInitialData(Schema(Model(defaultText: "2026-01-02")), new FixedClock(CrossDay));

        data["createdAt"]!.GetValue<string>().Should().Be("2026-01-02");
    }

    [Theory]
    [InlineData(FieldComponent.Text, "@today")]
    [InlineData(FieldComponent.Date, "@now")]
    [InlineData(FieldComponent.Number, "@now")]
    public void Compiler_rejects_token_on_unsupported_component(FieldComponent component, string token)
    {
        var result = FormBuilderCompiler.Compile(Model(component: component, defaultText: token));

        result.Errors.Should().Contain(e => e.Message.Contains(token));
    }

    [Fact]
    public void Readonly_token_field_ignores_client_value_and_uses_server_time_for_new_record()
    {
        var schema = Schema(Model(f => f.Readonly = true));
        var raw = new JsonObject { ["name"] = "x", ["createdAt"] = "1999-01-01" };

        var result = FormEngine.Process(schema, raw, validate: true, clock: new FixedClock(CrossDay));

        result.Data["createdAt"]!.GetValue<string>().Should().Be("2026-12-09");
    }

    [Fact]
    public void Readonly_token_field_keeps_the_draft_original_value_on_later_saves()
    {
        var schema = Schema(Model(f => f.Readonly = true));
        var previous = new JsonObject { ["name"] = "x", ["createdAt"] = "2026-12-01" };
        var raw = new JsonObject { ["name"] = "x", ["createdAt"] = "2030-05-05" };

        var result = FormEngine.Process(schema, raw, validate: true, previous: previous, clock: new FixedClock(CrossDay));

        result.Data["createdAt"]!.GetValue<string>().Should().Be("2026-12-01");
    }

    [Fact]
    public void Editable_token_field_keeps_what_the_user_entered()
    {
        var schema = Schema(Model());
        var raw = new JsonObject { ["name"] = "x", ["createdAt"] = "2026-11-30" };

        var result = FormEngine.Process(schema, raw, validate: true, clock: new FixedClock(CrossDay));

        result.Data["createdAt"]!.GetValue<string>().Should().Be("2026-11-30");
    }

    [Fact]
    public void Readonly_field_without_token_is_not_overridden()
    {
        var schema = Schema(Model(f => f.Readonly = true, defaultText: "2026-01-02"));
        var raw = new JsonObject { ["name"] = "x", ["createdAt"] = "2026-03-04" };

        var result = FormEngine.Process(schema, raw, validate: true, clock: new FixedClock(CrossDay));

        result.Data["createdAt"]!.GetValue<string>().Should().Be("2026-03-04");
    }

    [Fact]
    public void Condition_leaf_without_field_gives_clear_error()
    {
        var model = Model(f => f.RequiredWhen = new ConditionGroup { Conditions = [new ConditionLeaf { Field = "" }] });

        var result = FormBuilderCompiler.Compile(model);

        result.Errors.Should().ContainSingle(e => e.Message.Contains("尚未選擇欄位"));
    }
}
