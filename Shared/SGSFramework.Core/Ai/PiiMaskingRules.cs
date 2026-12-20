using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SGSFramework.Core.Ai;

/// <summary>遮罩結果：<see cref="Text"/> 為遮罩後文字，<see cref="Counts"/> 為各類別命中次數（只供遙測，不含原值）。</summary>
public sealed record PiiMaskResult(string Text, IReadOnlyDictionary<string, int> Counts)
{
    public int Total => Counts.Values.Sum();
}

/// <summary>
/// 送往模型前的個資與憑證遮罩（純函式，零外部 I/O）：台灣身分證／居留證（含檢核碼）、信用卡（Luhn）、手機、Email、
/// API Key／Bearer Token、連線字串密碼，一律替換為不可逆雜湊佔位符（例如 <c>[TWID#3f9a1c07]</c>）。
/// <para>
/// 佔位符以 HMAC-SHA256（金鑰由呼叫端提供，Core 於行程啟動時以 <see cref="RandomNumberGenerator"/> 產生）計算，
/// 同一行程內相同值對應相同佔位符，模型仍能辨識「同一個人／同一張卡」，但無法反推原值，也無法跨行程比對。
/// </para>
/// </summary>
public static class PiiMaskingRules
{
    public const string TaiwanId = "TWID";
    public const string CreditCard = "CARD";
    public const string Mobile = "PHONE";
    public const string Email = "EMAIL";
    public const string Secret = "SECRET";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    // 連線字串中的密碼段：只遮值，保留鍵名讓模型理解語意
    private static readonly Regex ConnectionSecretPattern = new(@"(?i)\b(password|pwd)(\s*=\s*)([^;'""\s]+)", RegexOptions.Compiled, RegexTimeout);

    private static readonly Regex KeyValueSecret = new(
        @"(?i)\b(api[_-]?key|secret|client[_-]?secret|access[_-]?key|token)(\s*[:=]\s*[""']?)([A-Za-z0-9_\-./+=]{12,})",
        RegexOptions.Compiled, RegexTimeout);

    private static readonly Regex BareSecret = new(
        @"(?i)\bbearer\s+[A-Za-z0-9\-._~+/]{16,}=*|\bsk-[A-Za-z0-9_\-]{16,}|\bAKIA[0-9A-Z]{16}\b|\bgh[pousr]_[A-Za-z0-9]{30,}\b|\beyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}",
        RegexOptions.Compiled, RegexTimeout);

    private static readonly Regex EmailPattern = new(@"\b[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}\b", RegexOptions.Compiled, RegexTimeout);

    private static readonly Regex TaiwanIdPattern = new(@"(?<![A-Za-z0-9])[A-Za-z][1289]\d{8}(?!\d)", RegexOptions.Compiled, RegexTimeout);

    private static readonly Regex CardPattern = new(@"(?<!\d)[3-6]\d(?:[ \-]?\d){11,17}(?!\d)", RegexOptions.Compiled, RegexTimeout);

    private static readonly Regex MobilePattern = new(@"(?<!\d)(?:\+?886[\- ]?9|09)\d{2}[\- ]?\d{3}[\- ]?\d{3}(?!\d)", RegexOptions.Compiled, RegexTimeout);

    /// <summary>遮罩文字；<paramref name="hmacKey"/> 至少 32 bytes。</summary>
    public static PiiMaskResult Mask(string? text, ReadOnlySpan<byte> hmacKey)
    {
        if (hmacKey.Length < 32) throw new ArgumentException("HMAC 金鑰至少 32 bytes。", nameof(hmacKey));
        if (string.IsNullOrEmpty(text)) return new PiiMaskResult(text ?? string.Empty, new Dictionary<string, int>());

        var key = hmacKey.ToArray();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        void Hit(string kind) => counts[kind] = counts.TryGetValue(kind, out var n) ? n + 1 : 1;

        try
        {
            var s = ConnectionSecretPattern.Replace(text, m => { Hit(Secret); return m.Groups[1].Value + m.Groups[2].Value + Placeholder(Secret, m.Groups[3].Value, key); });
            s = KeyValueSecret.Replace(s, m => { Hit(Secret); return m.Groups[1].Value + m.Groups[2].Value + Placeholder(Secret, m.Groups[3].Value, key); });
            s = BareSecret.Replace(s, m => { Hit(Secret); return Placeholder(Secret, m.Value, key); });
            s = EmailPattern.Replace(s, m => { Hit(Email); return Placeholder(Email, m.Value.ToLowerInvariant(), key); });
            s = TaiwanIdPattern.Replace(s, m =>
            {
                if (!IsValidTaiwanId(m.Value)) return m.Value;
                Hit(TaiwanId);
                return Placeholder(TaiwanId, m.Value.ToUpperInvariant(), key);
            });
            s = CardPattern.Replace(s, m =>
            {
                var digits = DigitsOnly(m.Value);
                if (digits.Length is < 13 or > 19 || !PassesLuhn(digits)) return m.Value;
                Hit(CreditCard);
                return Placeholder(CreditCard, digits, key);
            });
            s = MobilePattern.Replace(s, m =>
            {
                var digits = DigitsOnly(m.Value);
                if (digits.StartsWith("886", StringComparison.Ordinal)) digits = "0" + digits[3..];
                Hit(Mobile);
                return Placeholder(Mobile, digits, key);
            });
            return new PiiMaskResult(s, counts);
        }
        catch (RegexMatchTimeoutException)
        {
            // 病態輸入導致逾時：寧可整段不送，也不讓疑似個資外流
            return new PiiMaskResult("[MASKING_TIMEOUT]", new Dictionary<string, int> { [Secret] = 1 });
        }
    }

    /// <summary>台灣身分證／新式居留證檢核碼（第二碼 1、2、8、9）。</summary>
    public static bool IsValidTaiwanId(string? id)
    {
        if (id is null || id.Length != 10) return false;
        var upper = id.ToUpperInvariant();
        var letterCode = "ABCDEFGHJKLMNPQRSTUVXYWZIO".IndexOf(upper[0]);
        if (letterCode < 0) return false;
        letterCode += 10;
        if (upper[1] is not ('1' or '2' or '8' or '9')) return false;
        for (var i = 1; i < 10; i++) if (!char.IsAsciiDigit(upper[i])) return false;

        var sum = letterCode / 10 + letterCode % 10 * 9;
        int[] weights = [8, 7, 6, 5, 4, 3, 2, 1];
        for (var i = 0; i < 8; i++) sum += (upper[i + 1] - '0') * weights[i];
        sum += upper[9] - '0';
        return sum % 10 == 0;
    }

    /// <summary>Luhn 檢核（信用卡號）。</summary>
    public static bool PassesLuhn(string digits)
    {
        if (string.IsNullOrEmpty(digits)) return false;
        var sum = 0;
        var doubleIt = false;
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            if (!char.IsAsciiDigit(digits[i])) return false;
            var d = digits[i] - '0';
            if (doubleIt) { d *= 2; if (d > 9) d -= 9; }
            sum += d;
            doubleIt = !doubleIt;
        }
        return sum % 10 == 0;
    }

    private static string DigitsOnly(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var c in value) if (char.IsAsciiDigit(c)) sb.Append(c);
        return sb.ToString();
    }

    private static string Placeholder(string kind, string value, byte[] key)
    {
        var hash = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(kind + ":" + value));
        return $"[{kind}#{Convert.ToHexStringLower(hash.AsSpan(0, 4))}]";
    }
}
