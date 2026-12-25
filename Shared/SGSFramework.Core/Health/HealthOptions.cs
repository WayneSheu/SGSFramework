using System.ComponentModel.DataAnnotations;

namespace SGSFramework.Core.Health;

/// <summary>健康檢查設定（組態節點 Health）。</summary>
public sealed class HealthOptions
{
    public const string SectionName = "Health";

    /// <summary>單一探針逾時秒數。</summary>
    [Range(1, 60)]
    public int ProbeTimeoutSeconds { get; set; } = 3;

    /// <summary>探針結果快取秒數，避免匿名端點被高頻請求打爆資料庫。</summary>
    [Range(0, 60)]
    public int CacheSeconds { get; set; } = 5;

    /// <summary>匿名端點每分鐘每來源 IP 最大請求數。</summary>
    [Range(10, 6000)]
    public int RateLimitPerMinute { get; set; } = 120;

    /// <summary>停用的探針名稱清單。</summary>
    public string[] DisabledProbes { get; set; } = [];
}
