using System.Text.Json.Nodes;
using FluentAssertions;
using SGSFramework.DynamicForms.Logic;
using SGSFramework.DynamicForms.Schema;
using Xunit;

namespace SGSFramework.DynamicForms.Tests;

public class JsonLogicTests
{
    private static JsonNode? Run(string rule, string data = "{}") => JsonLogic.Apply(JsonNode.Parse(rule), JsonNode.Parse(data));

    [Theory]
    [InlineData("""{"==":[1,1]}""", true)]
    [InlineData("""{"==":[1,"1"]}""", true)]
    [InlineData("""{"===":[1,"1"]}""", false)]
    [InlineData("""{"!=":["a","b"]}""", true)]
    [InlineData("""{">":[3,2]}""", true)]
    [InlineData("""{"<":[1,2,3]}""", true)]
    [InlineData("""{"<":[1,5,3]}""", false)]
    [InlineData("""{"<=":["2026-01-01","2026-02-01"]}""", true)]
    [InlineData("""{"and":[true,1,"a"]}""", true)]
    [InlineData("""{"or":[false,0,""]}""", false)]
    [InlineData("""{"!":[[]]}""", true)]
    [InlineData("""{"in":["b",["a","b"]]}""", true)]
    [InlineData("""{"in":["ell","hello"]}""", true)]
    [InlineData("""{"empty":[""]}""", true)]
    [InlineData("""{"empty":[0]}""", false)]
    public void Comparisons_and_logic(string rule, bool expected) =>
        JsonLogic.IsTruthy(Run(rule)).Should().Be(expected);

    [Fact]
    public void Var_supports_dot_paths_array_index_and_default()
    {
        var data = """{"form":{"a":5,"items":[{"q":2},{"q":3}]}}""";
        JsonLogic.ToNumber(Run("""{"var":"form.a"}""", data)).Should().Be(5);
        JsonLogic.ToNumber(Run("""{"var":"form.items.1.q"}""", data)).Should().Be(3);
        JsonLogic.ToNumber(Run("""{"var":["form.missing", 9]}""", data)).Should().Be(9);
    }

    [Fact]
    public void Arithmetic_uses_decimal_without_float_error()
    {
        JsonLogic.ToNumber(Run("""{"+":[0.1,0.2]}""")).Should().Be(0.3m);
        JsonLogic.ToNumber(Run("""{"*":[1.1,3]}""")).Should().Be(3.3m);
        Run("""{"/":[1,0]}""").Should().BeNull();
        JsonLogic.ToNumber(Run("""{"-":[5]}""")).Should().Be(-5);
    }

    [Fact]
    public void Number_nodes_strip_trailing_zeros()
    {
        Run("""{"*":[2.50,2]}""")!.ToJsonString().Should().Be("5");
    }

    [Fact]
    public void Aggregates_pluck_column_from_rows()
    {
        var data = """{"rows":[{"v":1},{"v":"2.5"},{"v":null},{"v":4}]}""";
        JsonLogic.ToNumber(Run("""{"sum":[{"var":"rows"},"v"]}""", data)).Should().Be(7.5m);
        JsonLogic.ToNumber(Run("""{"avg":[{"var":"rows"},"v"]}""", data)).Should().Be(2.5m);
        JsonLogic.ToNumber(Run("""{"count":[{"var":"rows"},"v"]}""", data)).Should().Be(3);
        JsonLogic.ToNumber(Run("""{"maxOf":[{"var":"rows"},"v"]}""", data)).Should().Be(4);
    }

    [Theory]
    [InlineData(2.345, 2, RoundingMode.HalfUp, 2.35)]
    [InlineData(2.345, 2, RoundingMode.HalfEven, 2.34)]
    [InlineData(2.355, 2, RoundingMode.HalfEven, 2.36)]
    [InlineData(2.341, 2, RoundingMode.Ceiling, 2.35)]
    [InlineData(2.349, 2, RoundingMode.Truncate, 2.34)]
    [InlineData(-2.5, 0, RoundingMode.HalfUp, -3)]
    public void Sgs_rounding_modes(double value, int digits, RoundingMode mode, double expected) =>
        SgsRounding.Round((decimal)value, digits, mode).Should().Be((decimal)expected);

    [Fact]
    public void Round_operator_accepts_mode_name()
    {
        JsonLogic.ToNumber(Run("""{"round":[2.345, 2, "HalfEven"]}""")).Should().Be(2.34m);
    }

    [Fact]
    public void Date_diff_in_days()
    {
        JsonLogic.ToNumber(Run("""{"dateDiff":["2026-12-01","2026-12-08","day"]}""")).Should().Be(7);
    }

    [Fact]
    public void Map_filter_reduce()
    {
        JsonLogic.ToNumber(Run("""{"reduce":[[1,2,3],{"+":[{"var":"current"},{"var":"accumulator"}]},0]}""")).Should().Be(6);
        Run("""{"filter":[[1,2,3],{">":[{"var":""},1]}]}""")!.AsArray().Count.Should().Be(2);
    }

    [Fact]
    public void Unknown_operator_throws()
    {
        var act = () => Run("""{"eval":["1"]}""");
        act.Should().Throw<JsonLogicException>();
    }

    [Fact]
    public void Excessive_nesting_throws_instead_of_overflowing()
    {
        JsonNode rule = JsonValue.Create(1)!;
        for (int i = 0; i < 200; i++) rule = new JsonObject { ["+"] = new JsonArray(rule) };
        var act = () => JsonLogic.Apply(rule, null);
        act.Should().Throw<JsonLogicException>();
    }

    [Fact]
    public void Result_nodes_are_detached_and_reusable()
    {
        var data = JsonNode.Parse("""{"a":{"b":1}}""");
        var result = JsonLogic.Apply(JsonNode.Parse("""{"var":"a"}"""), data);
        var holder = new JsonObject { ["x"] = result };
        holder["x"]!["b"]!.GetValue<decimal>().Should().Be(1);
    }
}
