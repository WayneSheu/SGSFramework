using System.ComponentModel;
using Microsoft.EntityFrameworkCore;

namespace SGS.Modules.NTF.Infrastructure.Entities;

/// <summary>使用者通知（站內通知中心）。不實作 IAuditable：高頻資料不寫入稽核日誌。</summary>
[DisplayName("使用者通知")]
[Comment("站內通知中心的每位使用者通知；已讀逾 Notification:ReadRetentionDays、未讀逾 UnreadRetentionDays 由排程清除")]
public class UserNotification
{
    public long Id { get; set; }

    [Comment("收件使用者識別碼 (ApplicationUser.Id)")]
    public string UserId { get; set; } = string.Empty;

    [Comment("分類：approval / reminder / system / announcement 或模組自訂")]
    public string Category { get; set; } = string.Empty;

    [Comment("嚴重度：0=Info 1=Warning 2=Critical")]
    public int Severity { get; set; }

    [Comment("標題")]
    public string Title { get; set; } = string.Empty;

    [Comment("內容（純文字）")]
    public string Message { get; set; } = string.Empty;

    [Comment("點擊導向的站內相對路徑")]
    public string? Url { get; set; }

    [Comment("來源模組，例如 SGS.Modules.PMS")]
    public string? SourceModule { get; set; }

    [Comment("來源參考（業務單號等）")]
    public string? SourceRef { get; set; }

    [Comment("去重鍵：同一使用者相同去重鍵只保留一筆")]
    public string? DedupKey { get; set; }

    [Comment("是否已讀")]
    public bool IsRead { get; set; }

    [Comment("已讀時間 (UTC)")]
    public DateTimeOffset? ReadAtUtc { get; set; }

    [Comment("建立時間 (UTC)")]
    public DateTimeOffset CreatedAtUtc { get; set; }
}

/// <summary>Web Push 訂閱（每個瀏覽器 / 裝置一筆）。</summary>
[DisplayName("Web Push 訂閱")]
[Comment("使用者瀏覽器的 Web Push 訂閱端點；推播服務回應 404/410 時自動刪除")]
public class PushSubscription
{
    public long Id { get; set; }

    [Comment("訂閱使用者識別碼")]
    public string UserId { get; set; } = string.Empty;

    [Comment("推播服務端點 URL")]
    public string Endpoint { get; set; } = string.Empty;

    [Comment("端點 SHA-256 雜湊（hex），唯一索引用")]
    public string EndpointHash { get; set; } = string.Empty;

    [Comment("用戶端公鑰 p256dh (base64url)")]
    public string P256dh { get; set; } = string.Empty;

    [Comment("用戶端驗證金鑰 auth (base64url)")]
    public string Auth { get; set; } = string.Empty;

    [Comment("訂閱時的瀏覽器 User-Agent（截斷）")]
    public string? UserAgent { get; set; }

    [Comment("建立時間 (UTC)")]
    public DateTimeOffset CreatedAtUtc { get; set; }

    [Comment("最後一次成功推播時間 (UTC)")]
    public DateTimeOffset? LastSuccessAtUtc { get; set; }

    [Comment("連續推播失敗次數（非 404/410 的暫時性錯誤）")]
    public int FailureCount { get; set; }
}
