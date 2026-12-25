using System.Security.Cryptography;
using System.Text;
using SGSFramework.Core.UserNotifications;

namespace SGS.Modules.NTF.Application.Rules;

/// <summary>通知純邏輯（無 I/O，供單元測試）。</summary>
public static class NotificationRules
{
    /// <summary>截斷至指定長度（超過時以「…」結尾）；null 或空白回傳空字串。</summary>
    public static string Truncate(string? value, int maxLength)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, 1);
        var text = value?.Trim() ?? string.Empty;
        return text.Length <= maxLength ? text : string.Concat(text.AsSpan(0, maxLength - 1), "…");
    }

    /// <summary>可空欄位截斷：空白視為 null。</summary>
    public static string? TruncateOrNull(string? value, int maxLength) =>
        string.IsNullOrWhiteSpace(value) ? null : Truncate(value, maxLength);

    /// <summary>
    /// 只接受站內相對路徑（以單一 / 開頭，不含 // 、反斜線或控制字元），避免通知被用作開放式重新導向；不合格回傳 null。
    /// </summary>
    public static string? NormalizeUrl(string? url, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var value = url.Trim();
        if (value.Length > maxLength) return null;
        if (value[0] != '/' || value.StartsWith("//", StringComparison.Ordinal)) return null;
        if (value.Contains('\\') || value.Any(char.IsControl)) return null;
        return value;
    }

    /// <summary>分類正規化：小寫、去空白；空值為 system。</summary>
    public static string NormalizeCategory(string? category, int maxLength)
    {
        var value = string.IsNullOrWhiteSpace(category) ? NotificationCategories.System : category.Trim().ToLowerInvariant();
        return value.Length <= maxLength ? value : value[..maxLength];
    }

    /// <summary>合併收件者識別碼：去空白、去重（忽略大小寫，保留第一次出現的寫法）。</summary>
    public static IReadOnlyList<string> MergeRecipients(params IEnumerable<string?>[] sources)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var source in sources)
        {
            foreach (var id in source)
            {
                if (string.IsNullOrWhiteSpace(id)) continue;
                var trimmed = id.Trim();
                if (seen.Add(trimmed)) result.Add(trimmed);
            }
        }
        return result;
    }

    /// <summary>清理截止時間：已讀早於 readCutoff、未讀早於 unreadCutoff 者刪除。</summary>
    public static (DateTimeOffset ReadCutoff, DateTimeOffset UnreadCutoff) CleanupCutoffs(DateTimeOffset now, int readRetentionDays, int unreadRetentionDays)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(readRetentionDays, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(unreadRetentionDays, 1);
        return (now.AddDays(-readRetentionDays), now.AddDays(-unreadRetentionDays));
    }

    /// <summary>Web Push 端點的 SHA-256 雜湊（小寫 hex，64 字元），作為唯一索引鍵。</summary>
    public static string EndpointHash(string endpoint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint.Trim())));
    }

    public static string SeverityName(int severity) => severity switch
    {
        (int)NotificationSeverity.Warning => nameof(NotificationSeverity.Warning),
        (int)NotificationSeverity.Critical => nameof(NotificationSeverity.Critical),
        _ => nameof(NotificationSeverity.Info)
    };
}
