namespace SGSFramework.Core.UserNotifications;

/// <summary>通知投遞通道（可複選）。站內通知（InApp）一律寫入資料庫並以 SignalR 即時推播。</summary>
[Flags]
public enum NotificationChannels
{
    None = 0,

    /// <summary>站內通知：寫入通知中心並即時推播至使用者所有線上分頁</summary>
    InApp = 1,

    /// <summary>瀏覽器背景系統通知（Web Push，需使用者已訂閱）</summary>
    WebPush = 2,

    /// <summary>電子郵件（沿用系統 SMTP 設定）</summary>
    Email = 4,

    /// <summary>預設：站內 + Web Push</summary>
    Default = InApp | WebPush
}

/// <summary>通知嚴重度（影響前端圖示與色彩）</summary>
public enum NotificationSeverity
{
    Info = 0,
    Warning = 1,
    Critical = 2
}

/// <summary>通知分類（前端篩選與個人偏好設定使用）；模組可自訂其他小寫代碼。</summary>
public static class NotificationCategories
{
    /// <summary>待簽核 / 審批</summary>
    public const string Approval = "approval";

    /// <summary>到期、活動提醒</summary>
    public const string Reminder = "reminder";

    /// <summary>系統事件</summary>
    public const string System = "system";

    /// <summary>管理者發布的公告</summary>
    public const string Announcement = "announcement";
}

/// <summary>
/// 發送使用者通知的請求。收件者為 <see cref="UserIds"/>、<see cref="RoleNames"/> 成員的聯集；
/// <see cref="AllUsers"/> 為 true 時發給所有可登入使用者（公告用）。
/// </summary>
public sealed record UserNotificationRequest
{
    /// <summary>收件使用者識別碼（ApplicationUser.Id）</summary>
    public IReadOnlyCollection<string> UserIds { get; init; } = [];

    /// <summary>收件角色名稱（展開為角色成員）</summary>
    public IReadOnlyCollection<string> RoleNames { get; init; } = [];

    /// <summary>發給所有可登入使用者</summary>
    public bool AllUsers { get; init; }

    /// <summary>分類，見 <see cref="NotificationCategories"/></summary>
    public string Category { get; init; } = NotificationCategories.System;

    public NotificationSeverity Severity { get; init; } = NotificationSeverity.Info;

    /// <summary>標題（上限 200 字，超過截斷）</summary>
    public required string Title { get; init; }

    /// <summary>內容純文字（上限 2000 字，超過截斷；前端以純文字呈現，不解析 HTML）</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>點擊後導向的站內相對路徑，例如 /sgs.modules.pms/contracts/123；僅接受以 / 開頭的站內路徑</summary>
    public string? Url { get; init; }

    /// <summary>來源模組，例如 SGS.Modules.PMS</summary>
    public string? SourceModule { get; init; }

    /// <summary>來源參考（業務單號等），供追溯</summary>
    public string? SourceRef { get; init; }

    /// <summary>去重鍵：同一使用者已存在相同去重鍵的通知時略過（排程重送不重複通知）</summary>
    public string? DedupKey { get; init; }

    public NotificationChannels Channels { get; init; } = NotificationChannels.Default;
}

/// <param name="Recipients">展開後的收件人數</param>
/// <param name="Created">實際建立的通知筆數</param>
/// <param name="Skipped">因去重略過的筆數</param>
public sealed record UserNotificationPublishResult(int Recipients, int Created, int Skipped)
{
    public static readonly UserNotificationPublishResult Empty = new(0, 0, 0);
}

/// <summary>
/// 使用者通知發送（Core 契約）：由 SGS.Modules.NTF 外掛實作；其他模組只依賴此介面。
/// NTF 未安裝時由 <see cref="NullUserNotificationPublisher"/> 接管（不發送，不拋例外）。
/// 發送失敗不應影響呼叫端已完成的業務交易：實作只在參數錯誤時拋出例外。
/// </summary>
public interface IUserNotificationPublisher
{
    Task<UserNotificationPublishResult> PublishAsync(UserNotificationRequest request, CancellationToken cancellationToken = default);
}

/// <summary>未載入 SGS.Modules.NTF 時的預設實作：不發送任何通知。</summary>
public sealed class NullUserNotificationPublisher : IUserNotificationPublisher
{
    public Task<UserNotificationPublishResult> PublishAsync(UserNotificationRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(UserNotificationPublishResult.Empty);
}

/// <summary>
/// 使用者即時推播通道（Core 契約）：由 AuthTokenBucket 以既有 SessionHub 的 user:{id} 群組實作，
/// 使用者所有線上分頁、裝置都會收到。外掛模組經此推播，不需參照 Hub 型別。
/// </summary>
public interface IUserRealtimeSender
{
    Task SendToUsersAsync(IEnumerable<string> userIds, string eventName, object payload, CancellationToken cancellationToken = default);
}

/// <summary>通知相關的 SignalR 事件名稱（前端 Blazor 與 Vue 共用）</summary>
public static class UserNotificationEvents
{
    /// <summary>新通知：payload 為通知摘要</summary>
    public const string NotificationReceived = "NotificationReceived";

    /// <summary>已讀同步：payload 為 { Ids: long[], All: bool }</summary>
    public const string NotificationRead = "NotificationRead";
}
