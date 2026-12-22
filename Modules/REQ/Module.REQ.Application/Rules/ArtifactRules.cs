using System.Text.RegularExpressions;

namespace SGS.Modules.REQ.Application.Rules;

/// <summary>
/// AI 產出物（Mermaid／HTML 原型）的萃取與淨化規則（純函式）。
/// 淨化採縱深防禦：後端移除外部資源與危險標籤並注入 CSP；前端再以 sandbox iframe（無 allow-same-origin）呈現。
/// </summary>
public static partial class ArtifactRules
{
    public const int MaxMermaidChars = 20_000;
    public const int MaxHtmlChars = 200_000;
    public const int MaxSelfCorrections = 3;

    /// <summary>原型可用的 Content-Security-Policy：禁止一切網路存取，只允許內嵌樣式／腳本與 data: 圖片。</summary>
    public const string PrototypeCsp =
        "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; img-src data:; font-src data:; form-action 'none'; base-uri 'none'";

    public static readonly IReadOnlyList<string> MermaidDiagramTypes =
        ["flowchart", "graph", "sequenceDiagram", "classDiagram", "stateDiagram", "stateDiagram-v2", "erDiagram", "journey", "gantt", "mindmap", "C4Context"];

    /// <summary>從 LLM 回應取出 Mermaid 原始碼（去除 ``` 圍欄與前後說明文字）。</summary>
    public static string ExtractMermaid(string? text)
    {
        var s = ReasoningStrip(text);
        var fence = MermaidFence().Match(s);
        if (fence.Success) s = fence.Groups["body"].Value;
        var lines = s.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var start = Array.FindIndex(lines, l => StartsWithDiagramType(l.Trim()) || l.TrimStart().StartsWith("%%", StringComparison.Ordinal));
        return start < 0 ? s.Trim() : string.Join('\n', lines.Skip(start)).Trim();
    }

    /// <summary>
    /// 移除 Mermaid 中可能觸發腳本或外部連結的語法：<c>click</c> 互動、<c>%%{init}</c> 指令（可改 securityLevel）、HTML 標籤與 javascript: URL。
    /// </summary>
    public static string SanitizeMermaid(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var kept = source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
            .Where(l =>
            {
                var t = l.TrimStart();
                return !t.StartsWith("click ", StringComparison.OrdinalIgnoreCase)
                    && !t.StartsWith("%%{", StringComparison.Ordinal)
                    && !t.StartsWith("href ", StringComparison.OrdinalIgnoreCase);
            });
        var s = string.Join('\n', kept);
        s = HtmlTag().Replace(s, string.Empty);
        s = JavascriptUrl().Replace(s, string.Empty);
        return Truncate(s.Trim(), MaxMermaidChars);
    }

    /// <summary>
    /// 自動修補地端 LLM 常見的 flowchart／graph 語法錯誤（純函式、保守修補，其他圖表型別原樣回傳）：
    /// 1) 同一行黏在一起的多個節點定義拆成多行；2) 未加引號且含括號的節點文字補上雙引號；3) 全形箭頭（－－＞、＝＝＞）轉半形。
    /// 修補後仍由前端 mermaid.parse 做最終判斷，失敗再交由 LLM 自我修正。
    /// </summary>
    public static string RepairMermaid(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var first = lines.Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("%%", StringComparison.Ordinal));
        if (first is null || !(first.StartsWith("flowchart", StringComparison.Ordinal) || first.StartsWith("graph", StringComparison.Ordinal)))
            return source;

        var output = new List<string>(lines.Length + 8);
        foreach (var line in lines)
        {
            if (line.TrimStart().StartsWith("%%", StringComparison.Ordinal) || line.TrimStart().StartsWith("subgraph", StringComparison.OrdinalIgnoreCase)
                || line.Trim().Length == 0)
            {
                output.Add(line);
                continue;
            }

            var indent = line[..(line.Length - line.TrimStart().Length)];
            var fixedLine = FullWidthArrow().Replace(line, m => m.Value.Contains('＝', StringComparison.Ordinal) ? "==>" : "-->");
            fixedLine = QuoteLabelsWithBrackets(fixedLine);
            foreach (var part in SplitGluedNodes(fixedLine))
                output.Add(indent + part);
        }
        return string.Join('\n', output);
    }

    /// <summary>引號內的內容先以占位符遮蔽；括號深度回到 0 後緊接「ID＋形狀開頭」即視為下一個黏住的節點。</summary>
    private static List<string> SplitGluedNodes(string line)
    {
        var quoted = new List<string>();
        var masked = QuotedText().Replace(line, m => { quoted.Add(m.Value); return $"\u0001{quoted.Count - 1}\u0001"; });
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < masked.Length; i++)
        {
            var c = masked[i];
            if (c is '[' or '(' or '{') depth++;
            else if (c is ']' or ')' or '}')
            {
                depth = Math.Max(0, depth - 1);
                if (depth == 0 && NextNode().IsMatch(masked.AsSpan(i + 1)))
                {
                    parts.Add(masked[start..(i + 1)]);
                    start = i + 1;
                }
            }
        }
        parts.Add(masked[start..]);
        return parts
            .Select(p => RestoreQuoted().Replace(p, m => quoted[int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)]).Trim())
            .Where(p => p.Length > 0)
            .ToList();
    }

    private static string QuoteLabelsWithBrackets(string line)
    {
        var quoted = new List<string>();
        var masked = QuotedText().Replace(line, m => { quoted.Add(m.Value); return $"\u0001{quoted.Count - 1}\u0001"; });
        // ID[文字(含括號)]、ID([文字(含括號)]) → 補雙引號
        masked = UnquotedRect().Replace(masked, m => NeedsQuote(m.Groups["t"].Value) ? $"{m.Groups["id"].Value}[\"{Clean(m.Groups["t"].Value)}\"]" : m.Value);
        masked = UnquotedStadium().Replace(masked, m => NeedsQuote(m.Groups["t"].Value) ? $"{m.Groups["id"].Value}([\"{Clean(m.Groups["t"].Value)}\"])" : m.Value);
        return RestoreQuoted().Replace(masked, m => quoted[int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)]);
    }

    private static bool NeedsQuote(string text) => text.IndexOfAny(['(', ')', '（', '）', '{', '}']) >= 0;

    private static string Clean(string text) => text.Replace("\"", "'", StringComparison.Ordinal).Trim();

    /// <summary>首行是否為已知圖表型別（前端 mermaid.parse 才是最終判斷；此處僅擋明顯不是圖的輸出）。</summary>
    public static bool LooksLikeMermaid(string source)
    {
        var first = source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
            .Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("%%", StringComparison.Ordinal));
        return first is not null && StartsWithDiagramType(first);
    }

    /// <summary>從 LLM 回應取出 HTML（去除 ``` 圍欄）。沒有 &lt;html&gt; 外殼時包成完整文件。</summary>
    public static string ExtractHtml(string? text)
    {
        var s = ReasoningStrip(text);
        var fence = HtmlFence().Match(s);
        if (fence.Success) s = fence.Groups["body"].Value;
        var start = s.IndexOf('<', StringComparison.Ordinal);
        if (start > 0) s = s[start..];
        s = s.Trim();
        if (!s.Contains("<html", StringComparison.OrdinalIgnoreCase))
            s = $"<!DOCTYPE html>\n<html lang=\"zh-Hant\"><head><meta charset=\"utf-8\"></head><body>\n{s}\n</body></html>";
        return s;
    }

    /// <summary>
    /// 淨化 HTML 原型：移除外部資源（src/href 指向 http(s)、//、javascript:）、iframe/object/embed/link/base/meta refresh、
    /// 表單 action，並在 &lt;head&gt; 注入 CSP。保留內嵌 script/style 以便原型互動（由 sandbox + CSP 隔離）。
    /// </summary>
    public static string SanitizeHtml(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var s = html;
        s = DangerousBlock().Replace(s, string.Empty);
        s = DangerousVoid().Replace(s, string.Empty);
        s = ExistingMetaCsp().Replace(s, string.Empty);
        s = ExternalScript().Replace(s, string.Empty);
        s = ExternalAttr().Replace(s, m => $"{m.Groups["attr"].Value}=\"#\"");
        s = FormAction().Replace(s, string.Empty);
        s = CssImport().Replace(s, string.Empty);
        s = CssExternalUrl().Replace(s, "url()");

        var meta = $"<meta http-equiv=\"Content-Security-Policy\" content=\"{PrototypeCsp}\">";
        var head = HeadOpen().Match(s);
        s = head.Success
            ? s.Insert(head.Index + head.Length, meta)
            : HtmlOpen().Match(s) is { Success: true } h
                ? s.Insert(h.Index + h.Length, $"<head>{meta}</head>")
                : meta + s;
        return Truncate(s, MaxHtmlChars);
    }

    private static bool StartsWithDiagramType(string line) =>
        MermaidDiagramTypes.Any(t => line.StartsWith(t, StringComparison.Ordinal)
            && (line.Length == t.Length || !char.IsLetterOrDigit(line[t.Length]) || t == "stateDiagram"));

    private static string ReasoningStrip(string? text) =>
        SGSFramework.Core.Ai.ReasoningRules.StripReasoning(text);

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    [GeneratedRegex("\"[^\"\n]*\"")]
    private static partial Regex QuotedText();

    [GeneratedRegex("\u0001(\\d+)\u0001")]
    private static partial Regex RestoreQuoted();

    // 緊接在節點定義之後、前面沒有連線符號的「ID＋形狀開頭」
    [GeneratedRegex(@"^[ \t]+[A-Za-z_][A-Za-z0-9_]*(?:\(\[|\[\[|\(\(|\[|\(|\{)")]
    private static partial Regex NextNode();

    [GeneratedRegex(@"[－—-]{2,}＞|＝{2,}＞")]
    private static partial Regex FullWidthArrow();

    [GeneratedRegex(@"(?<id>\b[A-Za-z_][A-Za-z0-9_]*)\[(?![""\[(\u0001])(?<t>[^\]\n]*?)\](?=\s|$|-|=|\.|~)")]
    private static partial Regex UnquotedRect();

    [GeneratedRegex(@"(?<id>\b[A-Za-z_][A-Za-z0-9_]*)\(\[(?!\u0001)(?<t>[^\n]*?)\]\)")]
    private static partial Regex UnquotedStadium();

    [GeneratedRegex(@"```(?:mermaid)?\s*\n(?<body>[\s\S]*?)```", RegexOptions.IgnoreCase)]
    private static partial Regex MermaidFence();

    [GeneratedRegex(@"```(?:html)?\s*\n(?<body>[\s\S]*?)```", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlFence();

    // 移除所有 HTML 標籤，只保留換行用的 <br>（Mermaid 箭頭如 -->、<|-- 不以字母開頭，不受影響）
    [GeneratedRegex(@"</?(?!br\s*/?>)[a-zA-Z][^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"javascript\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex JavascriptUrl();

    [GeneratedRegex(@"<\s*(iframe|object|embed|frameset|frame|portal)\b[\s\S]*?(</\s*\1\s*>|/?>)", RegexOptions.IgnoreCase)]
    private static partial Regex DangerousBlock();

    [GeneratedRegex(@"<\s*(link|base)\b[^>]*>|<\s*meta\b[^>]*http-equiv\s*=\s*[""']?refresh[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex DangerousVoid();

    [GeneratedRegex(@"<\s*meta\b[^>]*http-equiv\s*=\s*[""']?content-security-policy[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ExistingMetaCsp();

    [GeneratedRegex(@"<\s*script\b[^>]*\bsrc\s*=[^>]*>[\s\S]*?</\s*script\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex ExternalScript();

    [GeneratedRegex(@"(?<attr>\b(?:src|href|srcset|poster|data|formaction|xlink:href|background))\s*=\s*(?:""\s*(?:https?:|//|javascript:|vbscript:|data:text/html)[^""]*""|'\s*(?:https?:|//|javascript:|vbscript:|data:text/html)[^']*'|(?:https?:|//|javascript:)[^\s>]*)", RegexOptions.IgnoreCase)]
    private static partial Regex ExternalAttr();

    [GeneratedRegex(@"\baction\s*=\s*(""[^""]*""|'[^']*'|[^\s>]+)", RegexOptions.IgnoreCase)]
    private static partial Regex FormAction();

    [GeneratedRegex(@"@import\b[^;]*;", RegexOptions.IgnoreCase)]
    private static partial Regex CssImport();

    [GeneratedRegex(@"url\(\s*[""']?\s*(?:https?:|//)[^)]*\)", RegexOptions.IgnoreCase)]
    private static partial Regex CssExternalUrl();

    [GeneratedRegex(@"<\s*head\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex HeadOpen();

    [GeneratedRegex(@"<\s*html\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlOpen();
}
