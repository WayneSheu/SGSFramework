using System.Text;
using System.Text.RegularExpressions;

namespace SGS.Modules.AGW.Application.Rules;

/// <summary>語意快取比對規則（純函式）。</summary>
public static class SemanticMatchRules
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(250);

    // 數字、英數代碼（例如 REQ-2026-0001）與比較符號：向量相似度分辨不出差異，必須完全一致
    private static readonly Regex Literals = new(@"[A-Za-z]*[\-_./:]?\d[\w\-_./:]*|[<>≤≥=%]", RegexOptions.Compiled, Timeout);

    private static readonly string[] Negations =
        ["不", "沒", "無", "非", "未", "勿", "禁", "除了", "以外", " not ", "n't", " no ", " never ", " without ", " except "];

    public static double Cosine(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length == 0 || a.Length != b.Length) return 0;
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += (double)a[i] * b[i];
            na += (double)a[i] * a[i];
            nb += (double)b[i] * b[i];
        }
        return na == 0 || nb == 0 ? 0 : dot / Math.Sqrt(na * nb);
    }

    /// <summary>
    /// 不可忽略的差異指紋：依序的數字與代碼，加上各否定詞出現次數。兩句指紋不同時，即使相似度再高也不得共用答案。
    /// </summary>
    public static string Signature(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var normalized = " " + PromptGuardRules.Normalize(text).ToLowerInvariant() + " ";
        var sb = new StringBuilder();
        foreach (Match m in Literals.Matches(normalized)) sb.Append(m.Value).Append(';');
        sb.Append('|');
        foreach (var n in Negations)
        {
            var count = 0;
            for (var i = normalized.IndexOf(n, StringComparison.Ordinal); i >= 0; i = normalized.IndexOf(n, i + n.Length, StringComparison.Ordinal)) count++;
            sb.Append(count).Append(',');
        }
        return sb.ToString();
    }
}
