using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using SGSFramework.Core.Abstractions.Entities.AuditLogs;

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
