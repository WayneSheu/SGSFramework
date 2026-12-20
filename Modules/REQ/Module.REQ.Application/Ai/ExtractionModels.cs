using System.Text.Json.Serialization;

namespace SGS.Modules.REQ.Application.Ai;

// 模型輸出的強型別 DTO：JsonPropertyName 決定 JSON Schema 與解析的鍵名（對齊規格的 snake_case）。
// 列舉一律以字串接收，由符號層（ExtractionMergeRules）對照與防呆，模型輸出不合規時不會整份失敗。

public sealed class AiDimension
{
    [JsonPropertyName("values")] public List<string> Values { get; set; } = [];

    /// <summary>CONFIRMED／MISSING／AMBIGUOUS。</summary>
    [JsonPropertyName("state")] public string State { get; set; } = "MISSING";

    [JsonPropertyName("source_ref")] public string? SourceRef { get; set; }

    [JsonPropertyName("note")] public string? Note { get; set; }
}

public sealed class AiDimensions
{
    [JsonPropertyName("execution_mode")] public AiDimension ExecutionMode { get; set; } = new();
    [JsonPropertyName("deployment_env")] public AiDimension DeploymentEnv { get; set; } = new();
    [JsonPropertyName("multi_tenancy")] public AiDimension MultiTenancy { get; set; } = new();
    [JsonPropertyName("project_nature")] public AiDimension ProjectNature { get; set; } = new();
    [JsonPropertyName("primary_users")] public AiDimension PrimaryUsers { get; set; } = new();
    [JsonPropertyName("core_use_cases")] public AiDimension CoreUseCases { get; set; } = new();

    public IEnumerable<(string Key, AiDimension Value)> All()
    {
        yield return ("execution_mode", ExecutionMode);
        yield return ("deployment_env", DeploymentEnv);
        yield return ("multi_tenancy", MultiTenancy);
        yield return ("project_nature", ProjectNature);
        yield return ("primary_users", PrimaryUsers);
        yield return ("core_use_cases", CoreUseCases);
    }
}

public sealed class AiItem
{
    /// <summary>FR／NFR／OutOfScope／Constraint。</summary>
    [JsonPropertyName("category")] public string Category { get; set; } = "FR";

    /// <summary>Must／Should／Could／Wont。</summary>
    [JsonPropertyName("moscow")] public string Moscow { get; set; } = "Should";

    [JsonPropertyName("title")] public string Title { get; set; } = string.Empty;

    [JsonPropertyName("description")] public string Description { get; set; } = string.Empty;

    [JsonPropertyName("ambiguity_score")] public int AmbiguityScore { get; set; } = 1;

    [JsonPropertyName("source_ref")] public string? SourceRef { get; set; }
}

public sealed class AiOption
{
    [JsonPropertyName("title")] public string Title { get; set; } = string.Empty;

    [JsonPropertyName("detail")] public string Detail { get; set; } = string.Empty;

    /// <summary>缺點或合規／法律風險。</summary>
    [JsonPropertyName("risk")] public string? Risk { get; set; }
}

public sealed class AiClarification
{
    /// <summary>維度代碼，或 item（針對條目）。</summary>
    [JsonPropertyName("target")] public string Target { get; set; } = "item";

    /// <summary>target=item 時，對應 items 陣列的索引（0 起算）。</summary>
    [JsonPropertyName("item_index")] public int? ItemIndex { get; set; }

    [JsonPropertyName("question")] public string Question { get; set; } = string.Empty;

    [JsonPropertyName("option_a_strict")] public AiOption OptionAStrict { get; set; } = new();

    [JsonPropertyName("option_b_flexible")] public AiOption OptionBFlexible { get; set; } = new();

    [JsonPropertyName("option_c_recommended")] public AiOption OptionCRecommended { get; set; } = new();

    [JsonPropertyName("default_quote_assumption")] public string DefaultQuoteAssumption { get; set; } = string.Empty;
}

/// <summary>單次萃取（一個分段）的模型輸出。</summary>
public sealed class AiExtractionOutput
{
    [JsonPropertyName("summary")] public string? Summary { get; set; }

    [JsonPropertyName("dimensions")] public AiDimensions Dimensions { get; set; } = new();

    [JsonPropertyName("items")] public List<AiItem> Items { get; set; } = [];

    [JsonPropertyName("clarifications")] public List<AiClarification> Clarifications { get; set; } = [];
}

/// <summary>送入模型的來源區塊（已編號，可回查）。</summary>
public sealed record SourceBlock(string Ref, string? Speaker, string Text);
