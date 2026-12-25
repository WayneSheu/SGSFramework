using System.ComponentModel.DataAnnotations;
using SGS.Modules.AGW.Infrastructure.Entities;
using SGSFramework.Core.Ai;

namespace SGS.Modules.AGW.Application.Options;

/// <summary>
/// AI 閘道模組組態；與 Core 的 <see cref="AiGatewayOptions"/> 共用區段 <c>AiGateway</c>。
/// 沒有設定 <see cref="Targets"/> 時，沿用 <c>AiGateway:BaseUrl</c>／<c>Model</c> 作為唯一的地端目標。
/// </summary>
public sealed class AgwOptions
{
    public Dictionary<string, AgwTargetOptions> Targets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public AgwRoutingOptions Routing { get; set; } = new();

    /// <summary>依工作類型覆寫政策，鍵值為 <see cref="AiRequestContext.Workload"/>，例如 <c>req.extraction</c>。</summary>
    public Dictionary<string, AgwWorkloadOptions> Workloads { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public AgwGuardOptions Guard { get; set; } = new();
    public AgwCacheOptions Cache { get; set; } = new();
    public AgwGovernanceOptions Governance { get; set; } = new();
}

public enum AgwTargetKind
{
    Local = 0,
    Cloud = 1
}

public sealed class AgwTargetOptions
{
    public bool Enabled { get; set; } = true;
    public AgwTargetKind Kind { get; set; } = AgwTargetKind.Local;
    public string BaseUrl { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;

    /// <summary>僅允許環境變數注入：<c>AiGateway__Targets__{名稱}__ApiKey</c>。</summary>
    public string? ApiKey { get; set; }

    /// <summary>可處理的模型等級；空白＝全部。</summary>
    public IList<AiModelTier> Tiers { get; set; } = [];

    /// <summary>同條件時的先後順序，小者優先。</summary>
    public int Order { get; set; }

    /// <summary>
    /// 是否向算力排程取得節點（僅地端有效）。已安裝 AIC 並設定節點時，實際位址由排程決定。
    /// 獨立的第二座推論叢集請設為 false。
    /// </summary>
    public bool UseCompute { get; set; } = true;

    public bool? DisableReasoning { get; set; }
    public int? TotalTimeoutSeconds { get; set; }
    public int? AttemptTimeoutSeconds { get; set; }
    public int? MaxRetries { get; set; }

    /// <summary>每 1,000 個輸入／輸出 Token 的單價；地端可填攤提成本或 0。</summary>
    public decimal InputCostPer1K { get; set; }

    public decimal OutputCostPer1K { get; set; }
}

public sealed class AgwRoutingOptions
{
    /// <summary>路由策略鍵值：<c>LocalOnly</c>（預設）、<c>LocalFirst</c>、<c>CostOptimized</c>。</summary>
    [Required]
    public string Strategy { get; set; } = "LocalOnly";

    /// <summary>未指定等級時，輸入估算達此 Token 數視為 Flagship。</summary>
    [Range(100, 1_000_000)]
    public int FlagshipTokenThreshold { get; set; } = 12_000;

    /// <summary>未指定等級且不要求 JSON 時，輸入估算低於此 Token 數視為 Light。</summary>
    [Range(0, 1_000_000)]
    public int LightTokenThreshold { get; set; } = 500;

    /// <summary>還有其他可用目標時，在地端最多排隊幾秒就改用下一個。</summary>
    [Range(1, 3600)]
    public int FallbackQueueWaitSeconds { get; set; } = 30;

    [Range(2, 100)]
    public int BreakerMinimumFailures { get; set; } = 3;

    [Range(1, 3600)]
    public int BreakerBreakSeconds { get; set; } = 60;
}

public sealed class AgwWorkloadOptions
{
    /// <summary>覆寫資料分級。放寬為 Internal／Public 後，內容才可能送往雲端，須由管理者評估後設定。</summary>
    public AiDataClass? DataClass { get; set; }

    public AiModelTier? Tier { get; set; }
    public AiTaskPriority? Priority { get; set; }
    public AgwGuardMode? GuardMode { get; set; }
}

public enum AgwGuardMode
{
    Off = 0,

    /// <summary>只記錄；被標記的內容仍不得送往雲端。</summary>
    Monitor = 1,

    /// <summary>直接拒絕呼叫。</summary>
    Block = 2
}

public sealed class AgwGuardOptions
{
    /// <summary>預設只記錄：RFP 與逐字稿可能正當含有類似語句，全面攔截會誤擋。</summary>
    public AgwGuardMode Mode { get; set; } = AgwGuardMode.Monitor;

    /// <summary>敏感詞（例如未公開的專案代號），命中視同提示防護命中。</summary>
    public IList<string> SensitiveTerms { get; set; } = [];
}

public sealed class AgwCacheOptions
{
    /// <summary>總開關；另須呼叫端指定 <see cref="AiRequestContext.CacheScope"/> 才會快取。</summary>
    public bool Enabled { get; set; }

    [Range(0.5, 1.0)]
    public double SimilarityThreshold { get; set; } = 0.95;

    [Range(1, 10_080)]
    public int TtlMinutes { get; set; } = 240;

    [Range(1, 10_000)]
    public int MaxEntriesPerPartition { get; set; } = 200;

    [Range(1, 10_000)]
    public int MaxPartitions { get; set; } = 200;

    /// <summary>地端向量模型；空白＝只做精確比對。</summary>
    public string? EmbeddingModel { get; set; }

    /// <summary>向量服務位址（僅限內網）；空白＝沿用 <c>AiGateway:BaseUrl</c>。</summary>
    public string? EmbeddingBaseUrl { get; set; }

    [Range(1, 60)]
    public int EmbeddingTimeoutSeconds { get; set; } = 5;
}

public sealed class AgwGovernanceOptions
{
    /// <summary>每月雲端成本上限。預設 0＝不允許任何雲端呼叫，啟用雲端時必須明確設定。</summary>
    [Range(0, 100_000_000)]
    public decimal CloudMonthlyCostLimit { get; set; }

    [Range(1, 3650)]
    public int UsageRetentionDays { get; set; } = 400;

    /// <summary>單筆追蹤步驟的保留天數；用量統計不受影響。</summary>
    [Range(1, 400)]
    public int TraceRetentionDays { get; set; } = 30;

    /// <summary>是否由 SCH 模組註冊每日用量清理作業；排程帳號須有 scope <c>agw.usage.purge</c>。</summary>
    public bool PurgeJobEnabled { get; set; }

    /// <summary>自資料庫重新載入預算與本月累計的間隔。</summary>
    [Range(5, 3600)]
    public int RefreshSeconds { get; set; } = 60;

    [Range(100, 100_000)]
    public int UsageQueueCapacity { get; set; } = 5_000;
}
