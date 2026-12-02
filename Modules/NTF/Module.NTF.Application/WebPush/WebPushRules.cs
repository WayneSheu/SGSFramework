using System.Text.Json;
using System.Text.Json.Serialization;
using SGS.Modules.NTF.Application.Rules;
using SGSFramework.Core.UserNotifications;

namespace SGS.Modules.NTF.Application.WebPush;

/// <summary>Service Worker 收到的推播內容（JSON，camelCase）。</summary>
public sealed record WebPushPayload(
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("body")] string Body,
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("tag")] string Tag,
    [property: JsonPropertyName("severity")] string Severity,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("id")] long? Id,
    // 測試推播：使用者正在看系統頁面時也要跳系統通知（一般通知此時改由站內 Toast 呈現）
    [property: JsonPropertyName("force"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Force = false);

/// <summary>Web Push 純邏輯（無 I/O，供單元測試）：訂閱驗證、推播內容組裝、緊急度對應。</summary>
public static class WebPushRules
{
    public const int PayloadTitleMax = 120;
    public const int PayloadBodyMax = 400;
    public const int EndpointMax = 2048;

    /// <summary>未指定 Url 時點擊系統通知開啟通知中心</summary>
    public const string DefaultClickUrl = "/sgs.modules.ntf/notifications";

    /// <summary>
    /// 驗證瀏覽器送來的訂閱：端點須為 HTTPS 且主機在允許清單（防 SSRF）、p256dh 為曲線上有效點、auth 為 16 bytes。
    /// 合格回傳 null，否則回傳錯誤訊息。
    /// </summary>
    public static string? ValidateSubscription(string? endpoint, string? p256dh, string? auth, IReadOnlyCollection<string> allowedHosts)
    {
        ArgumentNullException.ThrowIfNull(allowedHosts);

        if (string.IsNullOrWhiteSpace(endpoint)) return "缺少推播端點。";
        if (endpoint.Length > EndpointMax) return "推播端點過長。";
        if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return "推播端點必須是 HTTPS 網址。";
        if (!string.IsNullOrEmpty(uri.UserInfo)) return "推播端點格式不正確。";
        if (!IsAllowedHost(uri.Host, allowedHosts)) return $"不支援的推播服務：{uri.Host}";

        if (!WebPushCrypto.TryBase64UrlDecode(p256dh, out var key) || !WebPushCrypto.IsValidClientPublicKey(key))
            return "p256dh 公鑰格式不正確。";
        if (!WebPushCrypto.TryBase64UrlDecode(auth, out var secret) || !WebPushCrypto.IsValidAuthSecret(secret))
            return "auth 金鑰格式不正確。";

        return null;
    }

    /// <summary>主機後綴比對（不分大小寫）：host 等於允許值，或為其子網域。</summary>
    public static bool IsAllowedHost(string host, IEnumerable<string> allowedHosts)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        var h = host.Trim().TrimEnd('.').ToLowerInvariant();
        foreach (var raw in allowedHosts)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var allowed = raw.Trim().TrimStart('*').TrimStart('.').TrimEnd('.').ToLowerInvariant();
            if (allowed.Length == 0) continue;
            if (h == allowed || h.EndsWith("." + allowed, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>組裝推播內容（UTF-8 JSON）；標題 / 內文截斷，保證不超過加密明文上限。</summary>
    public static byte[] BuildPayload(long? notificationId, string title, string message, string? url, string category, int severity, bool forceDisplay = false)
    {
        var payload = new WebPushPayload(
            NotificationRules.Truncate(string.IsNullOrWhiteSpace(title) ? "通知" : title, PayloadTitleMax),
            NotificationRules.Truncate(message, PayloadBodyMax),
            NotificationRules.NormalizeUrl(url, 500) ?? DefaultClickUrl,
            notificationId is { } id ? $"ntf-{id}" : $"ntf-{Guid.NewGuid():N}",
            NotificationRules.SeverityName(severity),
            string.IsNullOrWhiteSpace(category) ? NotificationCategories.System : category,
            notificationId,
            forceDisplay);

        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        if (bytes.Length > WebPushCrypto.MaxPlaintextLength)
        {
            // 理論上不會發生（120 + 400 字元即使全部以 \uXXXX 跳脫為 6 bytes 仍在上限內），保險起見再縮短內文
            bytes = JsonSerializer.SerializeToUtf8Bytes(payload with { Body = NotificationRules.Truncate(payload.Body, 100) });
        }
        return bytes;
    }

    /// <summary>推播服務 Urgency 標頭：Critical 為 high，其餘 normal。</summary>
    public static string Urgency(int severity) =>
        severity == (int)NotificationSeverity.Critical ? "high" : "normal";
}
