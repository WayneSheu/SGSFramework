using System.Text.RegularExpressions;

namespace SGSFramework.Core.Ai;

/// <summary>推理模型（Qwen3…）思考控制與端點組裝的純函式規則（沿用 MTG ChatCompletionRules 的行為）。</summary>
public static class ReasoningRules
{
    /// <summary>Qwen3 系列的「不要思考」軟開關；放在最後一則使用者訊息尾端。</summary>
    public const string NoThinkSwitch = "/no_think";

    private static readonly Regex ClosedThink = new(@"<think>.*?</think>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    /// <summary>移除 <c>&lt;think&gt;…&lt;/think&gt;</c>；沒有結尾標籤（輸出被截斷）時從 &lt;think&gt; 起全部丟棄。</summary>
    public static string StripReasoning(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var withoutClosed = ClosedThink.Replace(text, string.Empty);
        var open = withoutClosed.IndexOf("<think>", StringComparison.OrdinalIgnoreCase);
        return (open >= 0 ? withoutClosed[..open] : withoutClosed).Trim();
    }

    /// <summary>附加 <see cref="NoThinkSwitch"/>（已附加則不重複）。</summary>
    public static string AppendNoThink(string text) =>
        text.TrimEnd().EndsWith(NoThinkSwitch, StringComparison.Ordinal) ? text : text.TrimEnd() + "\n" + NoThinkSwitch;

    /// <summary>OpenAI SDK 的端點需含 <c>/v1</c>；設定未含時補上。</summary>
    public static Uri BuildOpenAiEndpoint(string baseUrl)
    {
        var trimmed = baseUrl.Trim().TrimEnd('/');
        if (!trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) trimmed += "/v1";
        return new Uri(trimmed + "/");
    }

    /// <summary>
    /// 從模型輸出取出 JSON 本體：去除思考區塊與 Markdown 圍欄（<c>```json … ```</c>），再截取第一個 <c>{</c>／<c>[</c> 到最後一個對應括號。
    /// 本機模型在 json_schema 模式下偶爾仍會包圍欄或前後加說明文字。
    /// </summary>
    public static string ExtractJson(string? text)
    {
        var s = StripReasoning(text);
        if (s.Length == 0) return s;
        var fenceStart = s.IndexOf("```", StringComparison.Ordinal);
        if (fenceStart >= 0)
        {
            var bodyStart = s.IndexOf('\n', fenceStart);
            var fenceEnd = bodyStart >= 0 ? s.IndexOf("```", bodyStart, StringComparison.Ordinal) : -1;
            if (bodyStart >= 0 && fenceEnd > bodyStart) s = s[(bodyStart + 1)..fenceEnd].Trim();
        }

        var obj = s.IndexOf('{');
        var arr = s.IndexOf('[');
        var start = obj < 0 ? arr : arr < 0 ? obj : Math.Min(obj, arr);
        if (start < 0) return s;
        var close = s[start] == '{' ? '}' : ']';
        var end = s.LastIndexOf(close);
        return end > start ? s[start..(end + 1)] : s[start..];
    }
}
