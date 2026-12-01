namespace SGS.Modules.NTF.Application.Contracts;

/// <summary>通知（前端顯示用；SignalR NotificationReceived 事件也是此結構）</summary>
public sealed record NotificationDto(
    long Id,
    string Category,
    string Severity,
    string Title,
    string Message,
    string? Url,
    string? SourceModule,
    bool IsRead,
    DateTimeOffset CreatedAtUtc);

/// <summary>通知查詢條件（POST search，Request Body 傳遞）</summary>
public sealed record NotificationSearchRequest(bool? UnreadOnly, string? Category, string? Keyword, int Page = 1, int PageSize = 20);

public sealed record NotificationPage(int Total, int Page, int PageSize, int UnreadCount, IReadOnlyList<NotificationDto> Items);

public sealed record UnreadSummaryDto(int UnreadCount, IReadOnlyList<NotificationDto> Recent);

/// <summary>SignalR NotificationRead 事件內容：All 為 true 時表示全部已讀</summary>
public sealed record NotificationReadMessage(IReadOnlyList<long> Ids, bool All, int UnreadCount);

/// <summary>標記已讀請求（批次）</summary>
public sealed record MarkReadRequest(IReadOnlyList<long> Ids);

public sealed record MarkReadResult(int Updated, int UnreadCount);

/// <summary>管理者發布公告</summary>
/// <param name="AllUsers">發給全體可登入使用者</param>
/// <param name="RoleNames">發給指定角色成員（AllUsers 為 false 時至少一個）</param>
/// <param name="Severity">0=Info 1=Warning 2=Critical</param>
/// <param name="SendEmail">同時寄送電子郵件</param>
public sealed record AnnouncementRequest(
    string Title,
    string Message,
    string? Url,
    bool AllUsers,
    IReadOnlyList<string>? RoleNames,
    int Severity = 0,
    bool SendEmail = false);

public sealed record PublishResultDto(int Recipients, int Created, int Skipped);

public sealed record NotificationCleanupResult(int DeletedRead, int DeletedUnread);

/// <summary>Web Push 設定（前端訂閱用）：Enabled 為 false 時前端隱藏推播開關</summary>
public sealed record PushConfigDto(bool Enabled, string? PublicKey);

/// <summary>瀏覽器訂閱（PushSubscription.toJSON() 的 endpoint 與 keys）</summary>
public sealed record PushSubscribeRequest(string Endpoint, string P256dh, string Auth);

/// <summary>解除訂閱（以端點識別；持有端點即代表控制該瀏覽器）</summary>
public sealed record PushUnsubscribeRequest(string Endpoint);

/// <summary>訂閱結果：DeviceCount 為目前使用者已登記的裝置數</summary>
public sealed record PushSubscribeResult(bool Success, string? Error, int DeviceCount);

/// <summary>測試推播結果：Devices 為排入推播的裝置數</summary>
public sealed record PushTestResult(int Devices);

/// <summary>新產生的 VAPID 金鑰（不儲存，僅供管理者設定到環境變數 / claudesettings.json）</summary>
public sealed record VapidKeyPairDto(
    string PublicKey,
    [property: SGSFramework.Core.Abstractions.Attributes.Masked] string PrivateKey,
    string ConfigHint);
