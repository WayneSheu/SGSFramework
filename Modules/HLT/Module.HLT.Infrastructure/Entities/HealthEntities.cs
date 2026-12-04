using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using SGSFramework.Core.Health;

namespace SGS.Modules.HLT.Infrastructure.Entities;

/// <summary>探針執行歷史（依保留天數清除）。</summary>
[DisplayName("探針執行紀錄")]
[Comment("每次探針執行的結果歷史；依 HealthMonitor:RetentionDays 清除")]
public class ProbeResult
{
    public long Id { get; set; }

    [Comment("探針名稱，例如 core-db")]
    public string ProbeName { get; set; } = string.Empty;

    [Comment("狀態：0=Healthy 1=Degraded 2=Unhealthy")]
    public HealthProbeStatus Status { get; set; }

    [Comment("執行耗時（毫秒）")]
    public int DurationMs { get; set; }

    [Comment("說明（已截斷；不含連線字串等機敏資訊）")]
    public string? Message { get; set; }

    [Comment("檢查時間 (UTC)")]
    public DateTimeOffset CheckedAtUtc { get; set; }
}

/// <summary>探針目前狀態：用於偵測狀態轉換與連續失敗次數，避免告警洪水。</summary>
[DisplayName("探針目前狀態")]
[Comment("每個探針一列的目前狀態，供轉換偵測與告警")]
public class ProbeState
{
    public string ProbeName { get; set; } = string.Empty;

    [Comment("目前狀態：0=Healthy 1=Degraded 2=Unhealthy")]
    public HealthProbeStatus Status { get; set; }

    [Comment("連續非 Healthy 次數")]
    public int ConsecutiveFailures { get; set; }

    [Comment("是否已發出告警（恢復時據此發出恢復通知）")]
    public bool AlertSent { get; set; }

    [Comment("最後一次發出告警（含提醒）的時間 (UTC)，供持續異常的定時提醒使用")]
    public DateTimeOffset? LastAlertedAtUtc { get; set; }

    [Comment("最後一次狀態轉換時間 (UTC)")]
    public DateTimeOffset LastChangedAtUtc { get; set; }

    [Comment("最後檢查時間 (UTC)")]
    public DateTimeOffset LastCheckedAtUtc { get; set; }

    [Comment("最後一次說明")]
    public string? LastMessage { get; set; }
}
