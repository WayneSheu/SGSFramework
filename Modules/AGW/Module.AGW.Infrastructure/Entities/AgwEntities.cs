using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Entities.AuditLogs;
using SGSFramework.Core.Ai;

namespace SGS.Modules.AGW.Infrastructure.Entities;

/// <summary>預算歸屬範圍；實驗室即系統的部門單位。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BudgetScope
{
    Lab = 0,
    Project = 1,
    Module = 2
}

/// <summary>超過上限時的處置。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BudgetAction
{
    /// <summary>只記錄警告，不影響呼叫。</summary>
    Warn = 0,

    /// <summary>拒絕呼叫（HTTP 429）。</summary>
    Block = 1
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum UsageOutcome
{
    Succeeded = 0,
    CacheHit = 1,
    Failed = 2,

    /// <summary>超過預算或速率上限。</summary>
    QuotaExceeded = 3,

    /// <summary>被提示防護攔截。</summary>
    Rejected = 4,
    Canceled = 5
}

/// <summary>快取查詢結果；未使用快取的呼叫為 null。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CacheLookup
{
    Miss = 0,

    /// <summary>問題完全相同。</summary>
    Exact = 1,

    /// <summary>語意相近。</summary>
    Semantic = 2
}

/// <summary>
/// AI 用量紀錄：每次呼叫一列，<b>不含提示詞與回應內容</b>；本表自身即為軌跡，不再產生資料異動稽核。
/// </summary>
[DisplayName("AI 用量紀錄")]
[Comment("每次 AI 呼叫的 Token 與成本；不含提示詞與回應內容，依保留天數清除")]
public class AiUsageRecord
{
    public long Id { get; set; }

    [Comment("發生時間 (UTC)")]
    public DateTimeOffset OccurredAtUtc { get; set; }

    [Comment("來源模組代碼")]
    public string Module { get; set; } = string.Empty;

    [Comment("工作類型")]
    public string Workload { get; set; } = string.Empty;

    [Comment("歸屬實驗室 (TenantLabId)")]
    public string? LabId { get; set; }

    [Comment("歸屬專案")]
    public string? ProjectId { get; set; }

    [Comment("呼叫者使用者 Id")]
    public string? UserId { get; set; }

    [Comment("實際使用的目標名稱")]
    public string? Target { get; set; }

    [Comment("實際使用的模型")]
    public string? Model { get; set; }

    [Comment("是否送往雲端")]
    public bool IsCloud { get; set; }

    [Comment("路由原因代碼（例如溢出、備援）")]
    public string? RouteReason { get; set; }

    [Comment("輸入 Token")]
    public long InputTokens { get; set; }

    [Comment("輸出 Token")]
    public long OutputTokens { get; set; }

    [Comment("Token 是否為估算值（上游未回傳用量）")]
    public bool IsEstimated { get; set; }

    [Comment("成本（依目標單價計算）")]
    public decimal Cost { get; set; }

    [Comment("結果")]
    public UsageOutcome Outcome { get; set; }

    [Comment("耗時（毫秒，含排隊）")]
    public int DurationMs { get; set; }

    [Comment("追蹤識別碼")]
    public string? TraceId { get; set; }

    [Comment("是否含處理步驟資訊；舊版寫入的紀錄為 0，不列入快取、備援與護欄統計")]
    public bool HasDetail { get; set; }

    [Comment("快取查詢結果：Miss / Exact / Semantic（空值＝未使用快取）")]
    public CacheLookup? CacheResult { get; set; }

    [Comment("命中快取省下的 Token")]
    public long SavedTokens { get; set; }

    [Comment("命中快取省下的成本")]
    public decimal SavedCost { get; set; }

    [Comment("命中快取省下的時間（毫秒）")]
    public int SavedMs { get; set; }

    [Comment("最終失敗原因分類（空值＝成功）")]
    public AiErrorKind? ErrorKind { get; set; }

    [Comment("重試次數")]
    public int Retries { get; set; }

    [Comment("更換算力節點次數")]
    public int NodeSwitches { get; set; }

    [Comment("更換模型目標次數")]
    public int Fallbacks { get; set; }

    [Comment("上游回應 429 的次數（含重試後成功者）")]
    public int RateLimitHits { get; set; }

    [Comment("逾時次數（含重試後成功者）")]
    public int TimeoutHits { get; set; }

    [Comment("連線失敗或模型服務 5xx 次數（含重試後成功者）")]
    public int ModelErrorHits { get; set; }

    [Comment("遮罩的個資與憑證筆數")]
    public int PiiMasked { get; set; }

    [Comment("提示防護命中的類別數")]
    public int GuardHits { get; set; }

    [Comment("工具呼叫次數")]
    public int ToolCalls { get; set; }

    [Comment("回應是否因輸出上限而被截斷")]
    public bool IsTruncated { get; set; }

    public ICollection<AiTraceStep> Steps { get; } = [];
}

/// <summary>AI 呼叫的處理步驟，供單筆追蹤。<b>不含提示詞、回應或工具參數</b>；保留天數短於用量紀錄。</summary>
[DisplayName("AI 追蹤步驟")]
[Comment("每次 AI 呼叫經過的處理步驟；只含名稱、類別、數量與耗時，不含任何內容")]
public class AiTraceStep
{
    public long Id { get; set; }

    [Comment("所屬用量紀錄")]
    public long UsageRecordId { get; set; }

    [Comment("順序")]
    public int Sequence { get; set; }

    [Comment("步驟種類")]
    public AiStepKind Kind { get; set; }

    [Comment("節點、目標、工具名稱或類別代碼")]
    public string Name { get; set; } = string.Empty;

    [Comment("結果")]
    public AiStepStatus Status { get; set; }

    [Comment("開始時間 (UTC)")]
    public DateTimeOffset StartedAtUtc { get; set; }

    [Comment("耗時（毫秒）")]
    public int DurationMs { get; set; }

    [Comment("遮罩筆數或第幾次嘗試")]
    public int Count { get; set; }

    [Comment("失敗原因分類")]
    public AiErrorKind? ErrorKind { get; set; }
}

/// <summary>
/// 管理者於畫面覆寫的閘道參數（單列）。空值＝沿用設定檔。異動由資料異動稽核自動記錄。
/// 會影響資料能否外送的參數（雲端開關、白名單、成本上限、位址、遮罩、金鑰）不在此表，只能由設定檔或環境變數管理。
/// </summary>
[DisplayName("AI 閘道參數")]
[Comment("管理者覆寫的 AI 閘道參數；空值代表沿用設定檔")]
public class AiGatewaySettings : IAuditable
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;

    [Comment("路由策略")]
    public string? RoutingStrategy { get; set; }

    [Comment("有備援目標時，地端最多排隊秒數")]
    public int? FallbackQueueWaitSeconds { get; set; }

    [Comment("觸發斷路的最少呼叫數")]
    public int? BreakerMinimumFailures { get; set; }

    [Comment("斷路後暫停秒數")]
    public int? BreakerBreakSeconds { get; set; }

    [Comment("提示防護模式：Off / Monitor / Block")]
    public string? GuardMode { get; set; }

    [Encrypted]
    [Comment("敏感詞（JSON 陣列，加密儲存）")]
    public string? SensitiveTerms { get; set; }

    [Comment("是否啟用語意快取")]
    public bool? CacheEnabled { get; set; }

    [Comment("語意相似度門檻")]
    public double? CacheSimilarityThreshold { get; set; }

    [Comment("快取保存分鐘數")]
    public int? CacheTtlMinutes { get; set; }

    [Comment("用量紀錄保留天數")]
    public int? UsageRetentionDays { get; set; }

    [Comment("追蹤步驟保留天數")]
    public int? TraceRetentionDays { get; set; }

    [Comment("建立者")]
    public string CreatedBy { get; set; } = string.Empty;

    [Comment("建立時間 (UTC)")]
    public DateTimeOffset CreatedAtUtc { get; set; }

    [Comment("最後修改者")]
    public string? UpdatedBy { get; set; }

    [Comment("最後修改時間 (UTC)")]
    public DateTimeOffset? UpdatedAtUtc { get; set; }

    [Timestamp]
    public byte[] RowVersion { get; set; } = [];
}

/// <summary>AI 預算與速率上限。異動由資料異動稽核自動記錄。</summary>
[DisplayName("AI 預算")]
[Comment("依實驗室、專案或模組設定的 AI Token、成本與速率上限")]
public class AiBudget : IAuditable
{
    public Guid Id { get; set; }

    [Comment("範圍：Lab / Project / Module")]
    public BudgetScope Scope { get; set; }

    [Comment("範圍鍵值：實驗室 Id、專案 Id 或模組代碼")]
    public string ScopeKey { get; set; } = string.Empty;

    [Comment("顯示名稱")]
    public string DisplayName { get; set; } = string.Empty;

    [Comment("每月 Token 上限（空值＝不限）")]
    public long? MonthlyTokenLimit { get; set; }

    [Comment("每月成本上限（空值＝不限）")]
    public decimal? MonthlyCostLimit { get; set; }

    [Comment("每分鐘請求數上限（空值＝不限）")]
    public int? RequestsPerMinute { get; set; }

    [Comment("每分鐘 Token 上限（空值＝不限）")]
    public int? TokensPerMinute { get; set; }

    [Comment("超限處置：Warn / Block")]
    public BudgetAction Action { get; set; }

    [Comment("是否啟用")]
    public bool IsActive { get; set; } = true;

    [Comment("建立者")]
    public string CreatedBy { get; set; } = string.Empty;

    [Comment("建立時間 (UTC)")]
    public DateTimeOffset CreatedAtUtc { get; set; }

    [Comment("最後修改者")]
    public string? UpdatedBy { get; set; }

    [Comment("最後修改時間 (UTC)")]
    public DateTimeOffset? UpdatedAtUtc { get; set; }

    [Timestamp]
    public byte[] RowVersion { get; set; } = [];
}
