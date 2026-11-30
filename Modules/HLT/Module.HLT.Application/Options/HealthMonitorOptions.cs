using System.ComponentModel.DataAnnotations;

namespace SGS.Modules.HLT.Application.Options;

/// <summary>外部 HTTP 相依檢查目標（只要能連上且非 5xx 即視為可達）。</summary>
public sealed class HttpDependencyTarget
{
    [Required] public string Name { get; set; } = string.Empty;
    [Required, Url] public string Url { get; set; } = string.Empty;

    /// <summary>true：不可達視為 Unhealthy；false：僅 Degraded。</summary>
    public bool Critical { get; set; }
}

/// <summary>健康監控設定（組態節點 HealthMonitor）。</summary>
public sealed class HealthMonitorOptions
{
    public const string SectionName = "HealthMonitor";

    /// <summary>是否啟用模組的背景功能（排程探測 job 註冊於 SCH，需同時啟用）。</summary>
    public bool Enabled { get; set; }

    [Range(1, 3650)] public int RetentionDays { get; set; } = 30;

    /// <summary>連續幾次非 Healthy 才發出告警（避免瞬斷造成洪水）。</summary>
    [Range(1, 100)] public int FailureThreshold { get; set; } = 3;

    /// <summary>已告警的探針持續異常時，每隔幾小時再提醒一次；0 = 不提醒。</summary>
    [Range(0, 720)] public int ReminderHours { get; set; } = 6;

    [Range(1, 120)] public int ProbeTimeoutSeconds { get; set; } = 10;

    /// <summary>磁碟空間檢查路徑（本機磁碟或 UNC；UNC 僅檢查可存取）。空白時檢查應用程式所在磁碟。</summary>
    public string[] DiskPaths { get; set; } = [];

    [Range(1, 90)] public int MinFreeDiskPercent { get; set; } = 10;

    /// <summary>行程工作集上限 (MB)，0 = 不檢查。</summary>
    [Range(0, 1048576)] public int MaxWorkingSetMb { get; set; }

    public HttpDependencyTarget[] HttpTargets { get; set; } = [];

    public string[] DisabledProbes { get; set; } = [];
}
