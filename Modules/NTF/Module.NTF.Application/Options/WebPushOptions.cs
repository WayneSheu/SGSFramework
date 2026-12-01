using System.ComponentModel.DataAnnotations;

namespace SGS.Modules.NTF.Application.Options;

/// <summary>
/// Web Push（VAPID）設定（appsettings 區段 Notification:WebPush）。
/// PrivateKey 為機密：appsettings.json 一律留空，實際值放環境變數 <c>Notification__WebPush__PrivateKey</c> 或 claudesettings.json。
/// PublicKey / PrivateKey / Subject 任一未設定時 Web Push 停用（站內通知不受影響）。
/// </summary>
public sealed class WebPushOptions
{
    public const string SectionName = "Notification:WebPush";

    /// <summary>預設允許的推播服務主機（後綴比對）：Chrome/Edge(FCM)、Firefox、Edge 舊版(WNS)、Safari</summary>
    public static readonly IReadOnlyList<string> DefaultAllowedEndpointHosts =
    [
        "fcm.googleapis.com",
        "push.services.mozilla.com",
        "notify.windows.com",
        "push.apple.com"
    ];

    /// <summary>總開關（金鑰已設定時才實際生效）</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>VAPID 公鑰（base64url，65 bytes 未壓縮 P-256 點）</summary>
    public string PublicKey { get; set; } = string.Empty;

    /// <summary>VAPID 私鑰（base64url，32 bytes）— 機密</summary>
    public string PrivateKey { get; set; } = string.Empty;

    /// <summary>VAPID 聯絡資訊：mailto:xxx@domain 或 https://網址（推播服務出問題時聯絡用）</summary>
    public string Subject { get; set; } = string.Empty;

    /// <summary>推播服務保留訊息的秒數（裝置離線期間）</summary>
    [Range(0, 2419200)]
    public int TtlSeconds { get; set; } = 86400;

    /// <summary>連續暫時性失敗達此次數即刪除訂閱</summary>
    [Range(1, 100)]
    public int MaxFailures { get; set; } = 5;

    /// <summary>每位使用者最多保留的訂閱（裝置）數，超過時刪除最舊者</summary>
    [Range(1, 50)]
    public int MaxSubscriptionsPerUser { get; set; } = 10;

    /// <summary>單一投遞工作的推播並行數</summary>
    [Range(1, 32)]
    public int MaxParallelism { get; set; } = 8;

    /// <summary>允許的推播服務主機（後綴比對；空白時使用 <see cref="DefaultAllowedEndpointHosts"/>）。防止以訂閱端點作 SSRF。</summary>
    public string[] AllowedEndpointHosts { get; set; } = [];

    public IReadOnlyList<string> EffectiveAllowedHosts =>
        AllowedEndpointHosts is { Length: > 0 } ? AllowedEndpointHosts : DefaultAllowedEndpointHosts;

    public bool HasKeys =>
        Enabled
        && !string.IsNullOrWhiteSpace(PublicKey)
        && !string.IsNullOrWhiteSpace(PrivateKey)
        && !string.IsNullOrWhiteSpace(Subject);
}
