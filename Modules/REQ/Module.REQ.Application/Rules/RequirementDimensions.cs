using System.Text.Json.Serialization;

namespace SGS.Modules.REQ.Application.Rules;

/// <summary>維度判定：Confirmed＝原文明確提及；Missing＝未提及；Ambiguous＝提及但定義模糊或互相矛盾。嚴禁模型自行假設。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DimensionState
{
    Missing = 0,
    Ambiguous = 1,
    Confirmed = 2
}

/// <summary>單一維度的值。單選維度 <see cref="Values"/> 最多 1 個；core_use_cases 可多選。</summary>
public sealed record DimensionValue
{
    public IReadOnlyList<string> Values { get; init; } = [];

    public DimensionState State { get; init; } = DimensionState.Missing;

    /// <summary>可回查的來源位置（seg12、p3…）；Confirmed 必填。</summary>
    public string? SourceRef { get; init; }

    public string? Note { get; init; }

    public static DimensionValue Missing { get; } = new();
}

/// <summary>
/// REQv3 六大核心架構維度（文件 DataJson 的主體）。屬性名稱即 JSON 鍵（snake_case 由序列化設定處理），
/// 列舉值以代碼保存（<see cref="DimensionCatalog"/>），顯示文字由前端對照。
/// </summary>
public sealed record RequirementDimensions
{
    public DimensionValue ExecutionMode { get; init; } = DimensionValue.Missing;
    public DimensionValue DeploymentEnv { get; init; } = DimensionValue.Missing;
    public DimensionValue MultiTenancy { get; init; } = DimensionValue.Missing;
    public DimensionValue ProjectNature { get; init; } = DimensionValue.Missing;
    public DimensionValue PrimaryUsers { get; init; } = DimensionValue.Missing;
    public DimensionValue CoreUseCases { get; init; } = DimensionValue.Missing;

    public IEnumerable<(string Key, DimensionValue Value)> All()
    {
        yield return (DimensionCatalog.ExecutionMode, ExecutionMode);
        yield return (DimensionCatalog.DeploymentEnv, DeploymentEnv);
        yield return (DimensionCatalog.MultiTenancy, MultiTenancy);
        yield return (DimensionCatalog.ProjectNature, ProjectNature);
        yield return (DimensionCatalog.PrimaryUsers, PrimaryUsers);
        yield return (DimensionCatalog.CoreUseCases, CoreUseCases);
    }

    public DimensionValue Get(string key) => key switch
    {
        DimensionCatalog.ExecutionMode => ExecutionMode,
        DimensionCatalog.DeploymentEnv => DeploymentEnv,
        DimensionCatalog.MultiTenancy => MultiTenancy,
        DimensionCatalog.ProjectNature => ProjectNature,
        DimensionCatalog.PrimaryUsers => PrimaryUsers,
        DimensionCatalog.CoreUseCases => CoreUseCases,
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "未知的維度。")
    };

    public RequirementDimensions With(string key, DimensionValue value) => key switch
    {
        DimensionCatalog.ExecutionMode => this with { ExecutionMode = value },
        DimensionCatalog.DeploymentEnv => this with { DeploymentEnv = value },
        DimensionCatalog.MultiTenancy => this with { MultiTenancy = value },
        DimensionCatalog.ProjectNature => this with { ProjectNature = value },
        DimensionCatalog.PrimaryUsers => this with { PrimaryUsers = value },
        DimensionCatalog.CoreUseCases => this with { CoreUseCases = value },
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "未知的維度。")
    };
}

/// <summary>文件 DataJson 的完整內容：六大維度 + 摘要。</summary>
public sealed record RequirementDocumentData
{
    public RequirementDimensions Dimensions { get; init; } = new();

    /// <summary>需求摘要（AI 產生或人工撰寫，≤ 2000 字）。</summary>
    public string? Summary { get; init; }
}

/// <summary>維度代碼與允許值目錄（單一來源，提示詞、驗證與前端選項共用）。</summary>
public static class DimensionCatalog
{
    public const string ExecutionMode = "execution_mode";
    public const string DeploymentEnv = "deployment_env";
    public const string MultiTenancy = "multi_tenancy";
    public const string ProjectNature = "project_nature";
    public const string PrimaryUsers = "primary_users";
    public const string CoreUseCases = "core_use_cases";

    public sealed record Option(string Code, string Label);

    public sealed record Dimension(string Key, string Label, bool MultiSelect, IReadOnlyList<Option> Options);

    public static IReadOnlyList<Dimension> Dimensions { get; } =
    [
        new(ExecutionMode, "執行模式", false,
        [
            new("realtime_streaming", "即時串流"),
            new("async_batch", "非同步批次"),
            new("event_driven_hitl", "事件驅動 HITL")
        ]),
        new(DeploymentEnv, "部署環境", false,
        [
            new("public_saas", "純公有雲 SaaS"),
            new("private_vpc", "私有雲 VPC"),
            new("on_premise", "完全地端隔離 On-Premise")
        ]),
        new(MultiTenancy, "多租戶", false,
        [
            new("single_tenant", "單一租戶"),
            new("department_workspace", "部門工作區隔離"),
            new("strict_multi_tenant", "商業級嚴格多租戶")
        ]),
        new(ProjectNature, "專案性質", false,
        [
            new("internal_tool", "內部效率工具"),
            new("enterprise_ai_platform", "企業 AI 中台"),
            new("commercial_product", "對外商業化產品")
        ]),
        new(PrimaryUsers, "主要使用者", false,
        [
            new("business_nocode", "無程式業務人員"),
            new("pm_analyst", "PM 與分析師"),
            new("rd_engineer", "研發工程師")
        ]),
        new(CoreUseCases, "核心用例", true,
        [
            new("rag_qa", "知識庫問答 RAG"),
            new("structured_report", "結構化報告生成"),
            new("cross_system_agent", "跨系統 AI Agent"),
            new("multimodal", "多模態處理")
        ])
    ];

    public static IReadOnlyList<string> Keys { get; } = Dimensions.Select(d => d.Key).ToList();

    public static Dimension? Find(string key) => Dimensions.FirstOrDefault(d => d.Key == key);

    public static bool IsValidValue(string key, string value) =>
        Find(key)?.Options.Any(o => o.Code == value) == true;
}
