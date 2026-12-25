using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace SGSFramework.DynamicForms.Schema;

/// <summary>
/// 執行期表單結構（SchemaJson）。由 <see cref="Builder.FormBuilderCompiler"/> 自設計器模型編譯而來，
/// 發佈後不可變；所有條件與公式皆為 JSON Logic，前後端以同一份評估器執行。
/// </summary>
public sealed class FormSchema
{
    /// <summary>Schema 格式版本；未來格式演進時供相容處理。</summary>
    public int SchemaFormat { get; set; } = 1;
    public string FormCode { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public List<FormStep> Steps { get; set; } = [];
    /// <summary>跨欄位驗證規則（條件成立即為錯誤）。</summary>
    public List<FormValidationRule> ValidationRules { get; set; } = [];
    /// <summary>公式欄位的計算順序（拓撲排序結果，節點為 "key" 或 "repeater.column"）。</summary>
    public List<string> FormulaOrder { get; set; } = [];

    /// <summary>依序列出所有頂層欄位（跨步驟）。</summary>
    public IEnumerable<FormField> AllFields() => Steps.SelectMany(s => s.Fields);

    public FormField? FindField(string key) =>
        AllFields().FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.Ordinal));
}

public sealed class FormStep
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public List<FormField> Fields { get; set; } = [];
}

/// <summary>欄位元件類型。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FieldComponent>))]
public enum FieldComponent
{
    Text,
    TextArea,
    Number,
    Date,
    DateTime,
    Select,
    MultiSelect,
    Radio,
    Checkbox,
    /// <summary>附件（值為 FMS 檔案 Id 陣列）。</summary>
    FileUpload,
    /// <summary>電子簽名（值為 FMS 檔案 Id）。</summary>
    Signature,
    /// <summary>明細子表（值為列物件陣列）。</summary>
    Repeater,
    /// <summary>計算欄位（唯讀，值由公式產生）。</summary>
    Formula,
    /// <summary>純說明文字，不產生資料。</summary>
    Label,
}

/// <summary>修約方式（RFP R-08）。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RoundingMode>))]
public enum RoundingMode
{
    /// <summary>四捨五入（遠離零）。</summary>
    HalfUp,
    /// <summary>四捨六入五成雙（銀行家捨入）。</summary>
    HalfEven,
    /// <summary>無條件進位（往正無限大）。</summary>
    Ceiling,
    /// <summary>無條件捨去（往零）。</summary>
    Truncate,
}

public class FormFieldBase
{
    /// <summary>資料鍵；表單內唯一（明細欄位在所屬子表內唯一）。</summary>
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public FieldComponent Component { get; set; } = FieldComponent.Text;
    public string? Placeholder { get; set; }
    public string? HelpText { get; set; }
    /// <summary>格線寬度（1~12）。</summary>
    public int Width { get; set; } = 12;
    public JsonNode? DefaultValue { get; set; }
    /// <summary>靜態選項（Select / MultiSelect / Radio）。</summary>
    public List<FieldOption>? Options { get; set; }
    /// <summary>動態選項來源（後端登記的 provider 代碼，不允許任意 URL）。</summary>
    public FieldDataSource? DataSource { get; set; }
    public FieldValidation? Validation { get; set; }
    /// <summary>數值精度（小數位數）；Number / Formula 適用。</summary>
    public int? Precision { get; set; }
    public RoundingMode? Rounding { get; set; }
    /// <summary>是否寫入查詢索引（Promoted Field），供提交紀錄篩選。</summary>
    public bool Indexed { get; set; }
    /// <summary>Repeater 最少 / 最多列數。</summary>
    public int? MinRows { get; set; }
    public int? MaxRows { get; set; }
}

public sealed class FormField : FormFieldBase
{
    public FieldRules? Rules { get; set; }
    /// <summary>計算公式（JSON Logic）；Formula 欄位或明細計算欄位使用。</summary>
    public JsonNode? Formula { get; set; }
    /// <summary>Repeater 的欄位定義。</summary>
    public List<FormField>? Columns { get; set; }

    [JsonIgnore]
    public bool HasValue => Component is not FieldComponent.Label;
}

public sealed class FieldOption
{
    public string Value { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
}

public sealed class FieldDataSource
{
    /// <summary>後端 IFormDataSourceProvider 的代碼。</summary>
    public string Code { get; set; } = string.Empty;
    /// <summary>級聯父欄位；父值變更時清空本欄並重新載入選項。</summary>
    public List<string> DependsOn { get; set; } = [];
    /// <summary>傳給 provider 的固定參數。</summary>
    public Dictionary<string, string>? Parameters { get; set; }
}

/// <summary>欄位動態狀態規則（JSON Logic）；null 代表採預設值（可見 / 非必填 / 可編輯）。</summary>
public sealed class FieldRules
{
    public JsonNode? Visible { get; set; }
    public JsonNode? Required { get; set; }
    public JsonNode? Readonly { get; set; }
}

public sealed class FieldValidation
{
    public int? MinLength { get; set; }
    public int? MaxLength { get; set; }
    public decimal? Min { get; set; }
    public decimal? Max { get; set; }
    public string? Pattern { get; set; }
    public string? PatternMessage { get; set; }
}

public sealed class FormValidationRule
{
    public string Id { get; set; } = string.Empty;
    /// <summary>錯誤歸屬欄位；空字串代表整張表單。</summary>
    public string TargetField { get; set; } = string.Empty;
    /// <summary>JSON Logic；評估為 truthy 即為錯誤。</summary>
    public JsonNode Condition { get; set; } = JsonValue.Create(false)!;
    public string ErrorMessage { get; set; } = string.Empty;
    /// <summary>此規則需要的非同步函式（後端 IAsyncFormFunction 名稱）；前端無法評估時略過。</summary>
    public List<string> AsyncFunctions { get; set; } = [];
}
