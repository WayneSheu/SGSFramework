using System.ComponentModel.DataAnnotations;

namespace SGS.Modules.NTF.Application.Options;

/// <summary>通知中心設定（appsettings 區段 Notification）</summary>
public sealed class NotificationOptions
{
    public const string SectionName = "Notification";

    /// <summary>已讀通知保留天數（預設 90）</summary>
    [Range(1, 3650)]
    public int ReadRetentionDays { get; set; } = 90;

    /// <summary>未讀通知保留天數（預設 365；避免長期未登入帳號累積）</summary>
    [Range(1, 3650)]
    public int UnreadRetentionDays { get; set; } = 365;

    /// <summary>清理每批刪除筆數（避免長時間鎖表）</summary>
    [Range(100, 10000)]
    public int CleanupBatchSize { get; set; } = 1000;

    /// <summary>清理批次間隔（毫秒）</summary>
    [Range(0, 10000)]
    public int CleanupBatchDelayMs { get; set; } = 200;

    /// <summary>前端鈴鐺下拉清單顯示的最新筆數上限</summary>
    [Range(5, 100)]
    public int RecentLimit { get; set; } = 20;
}
