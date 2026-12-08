using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using SGSFramework.DynamicForms.Schema;

namespace SGSFramework.DynamicForms.Builder;

/// <summary>
/// 設計器模型（BuilderJson）：保存設計器可無損二次編輯的原始設定（條件群組、公式文字）。
/// 發佈時由 <see cref="FormBuilderCompiler"/> 編譯為執行期 <see cref="FormSchema"/>。
/// </summary>
public sealed class FormBuilderModel
{
    public string FormCode { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public List<BuilderStep> Steps { get; set; } = [];
    public List<BuilderValidationRule> ValidationRules { get; set; } = [];

    public IEnumerable<BuilderField> AllFields() => Steps.SelectMany(s => s.Fields);
}

public sealed class BuilderStep
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public List<BuilderField> Fields { get; set; } = [];
}

public sealed class BuilderField : FormFieldBase
{
    /// <summary>固定必填（RequiredWhen 有值時以條件為準）。</summary>
    public bool Required { get; set; }
    /// <summary>固定唯讀（ReadonlyWhen 有值時以條件為準）。</summary>
    public bool Readonly { get; set; }
    public ConditionGroup? VisibleWhen { get; set; }
    public ConditionGroup? RequiredWhen { get; set; }
    public ConditionGroup? ReadonlyWhen { get; set; }
    /// <summary>公式文字，例如 <c>ROUND({price} * {qty}, 2)</c>、<c>SUM({items.amount})</c>。</summary>
    public string? FormulaText { get; set; }
    public List<BuilderField>? Columns { get; set; }
}

[JsonConverter(typeof(JsonStringEnumConverter<ConditionCombinator>))]
public enum ConditionCombinator { And, Or }

[JsonConverter(typeof(JsonStringEnumConverter<ConditionOperator>))]
public enum ConditionOperator
{
    Equals,
    NotEquals,
    GreaterThan,
    GreaterThanOrEqual,
    LessThan,
    LessThanOrEqual,
    /// <summary>字串包含 / 多選包含。</summary>
    Contains,
    NotContains,
    /// <summary>值屬於清單（Value 為陣列）。</summary>
    In,
    IsEmpty,
    IsNotEmpty,
}

[JsonConverter(typeof(JsonStringEnumConverter<ConditionValueType>))]
public enum ConditionValueType { Constant, Field }

/// <summary>AND / OR 條件群組，可遞迴巢狀。</summary>
public sealed class ConditionGroup
{
    public ConditionCombinator Combinator { get; set; } = ConditionCombinator.And;
    public List<ConditionLeaf> Conditions { get; set; } = [];
    public List<ConditionGroup> SubGroups { get; set; } = [];

    [JsonIgnore]
    public bool IsEmpty => Conditions.Count == 0 && SubGroups.All(g => g.IsEmpty);
}

public sealed class ConditionLeaf
{
    /// <summary>比較的欄位鍵（明細欄位內可直接引用同列欄位）。</summary>
    public string Field { get; set; } = string.Empty;
    public ConditionOperator Operator { get; set; } = ConditionOperator.Equals;
    public ConditionValueType ValueType { get; set; } = ConditionValueType.Constant;
    /// <summary>常數值，或 ValueType=Field 時為另一欄位鍵（字串）。</summary>
    public JsonNode? Value { get; set; }
}

public sealed class BuilderValidationRule
{
    public string Id { get; set; } = string.Empty;
    public string TargetField { get; set; } = string.Empty;
    /// <summary>錯誤條件運算式（成立即報錯），例如 <c>{endDate} &lt; {startDate}</c>；可用 ASYNC("name") 取後端查詢結果。</summary>
    public string ErrorWhen { get; set; } = string.Empty;
    public string ErrorMessage { get; set; } = string.Empty;
}
