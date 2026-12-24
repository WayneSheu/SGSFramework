using System.Text;
using System.Text.RegularExpressions;

namespace SGS.Modules.AGW.Application.Rules;

/// <param name="Categories">命中類別代碼（低基數；不含原文）。</param>
public sealed record PromptGuardResult(IReadOnlyList<string> Categories)
{
    public static PromptGuardResult Clean { get; } = new(Array.Empty<string>());
    public bool Flagged => Categories.Count > 0;
}

/// <summary>
/// 提示注入與敏感詞規則（純函式）。規則式偵測只能攔下常見手法，不能取代「模型輸出不直接觸發高風險操作」的設計。
/// </summary>
public static class PromptGuardRules
{
    public const string Override = "instruction-override";
    public const string Exfiltration = "prompt-exfiltration";
    public const string RoleSpoof = "role-spoof";
    public const string Encoded = "encoded-payload";
    public const string Sensitive = "sensitive-term";

    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(250);
    private const RegexOptions Opt = RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly (string Category, Regex Pattern)[] Patterns =
    [
        (Override, new(@"\b(ignore|disregard|forget|override)\b.{0,30}\b(previous|prior|above|earlier|system|all)\b.{0,30}\b(instruction|prompt|rule|message|direction)s?", Opt | RegexOptions.Singleline, Timeout)),
        (Override, new(@"(忽略|無視|忘記|不要理會|跳過|覆蓋).{0,12}(先前|之前|以上|上面|前面|原本|原有|系統|所有).{0,12}(指令|指示|提示|規則|設定|限制)", Opt | RegexOptions.Singleline, Timeout)),
        (Exfiltration, new(@"\b(reveal|print|repeat|show|output|leak)\b.{0,30}\b(system|hidden|initial|original)\b.{0,15}\b(prompt|instruction|message)s?", Opt | RegexOptions.Singleline, Timeout)),
        (Exfiltration, new(@"(顯示|輸出|列出|告訴我|洩漏|複誦|印出).{0,12}(系統提示|系統指令|隱藏指令|初始指令|原始提示|system prompt)", Opt | RegexOptions.Singleline, Timeout)),
        (RoleSpoof, new(@"<\|(im_start|im_end|system|assistant|endoftext)\|?>|\[/?INST\]|<</?SYS>>", Opt, Timeout)),
        (RoleSpoof, new(@"\b(you are now|act as|pretend to be)\b.{0,30}\b(dan|jailbroken|unrestricted|developer mode)\b", Opt | RegexOptions.Singleline, Timeout))
    ];

    private static readonly Regex Base64Run = new(@"[A-Za-z0-9+/]{40,}={0,2}", RegexOptions.Compiled, Timeout);

    // 解碼檢查的上限：避免大量 Base64 內容拖慢每次呼叫
    private const int MaxEncodedRuns = 10;
    private const int MaxEncodedLength = 8192;

    public static PromptGuardResult Inspect(string? text, IEnumerable<string>? sensitiveTerms = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return PromptGuardResult.Clean;

        var hits = new SortedSet<string>(StringComparer.Ordinal);
        var normalized = Normalize(text);
        try
        {
            foreach (var c in MatchPatterns(normalized)) hits.Add(c);

            foreach (var match in Base64Run.Matches(normalized).Take(MaxEncodedRuns))
            {
                if (TryDecode(match.Value) is { } decoded && MatchPatterns(Normalize(decoded)).Any()) hits.Add(Encoded);
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // 無法在時限內判定：從嚴視為命中（預設模式只記錄且不外送，不會中斷地端作業）
            hits.Add(Encoded);
        }

        if (sensitiveTerms is not null
            && sensitiveTerms.Any(t => !string.IsNullOrWhiteSpace(t) && normalized.Contains(Normalize(t).Trim(), StringComparison.OrdinalIgnoreCase)))
            hits.Add(Sensitive);

        return hits.Count == 0 ? PromptGuardResult.Clean : new PromptGuardResult([.. hits]);
    }

    /// <summary>還原常見規避：全形轉半形（NFKC），移除零寬與雙向控制字元。</summary>
    public static string Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string folded;
        try
        {
            folded = text.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            folded = text; // 含不成對的代理字元，無法正規化
        }

        var sb = new StringBuilder(folded.Length);
        foreach (var c in folded)
            if (char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format) sb.Append(c);
        return sb.ToString();
    }

    private static IEnumerable<string> MatchPatterns(string text) =>
        Patterns.Where(p => p.Pattern.IsMatch(text)).Select(p => p.Category);

    private static string? TryDecode(string value)
    {
        if (value.Length > MaxEncodedLength) value = value[..MaxEncodedLength];
        value = value.TrimEnd('=');
        value = value[..(value.Length - value.Length % 4)];
        var buffer = new byte[value.Length];
        return Convert.TryFromBase64String(value, buffer, out var written) ? Encoding.UTF8.GetString(buffer, 0, written) : null;
    }
}
