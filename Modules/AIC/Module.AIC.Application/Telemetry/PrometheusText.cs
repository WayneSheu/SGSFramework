using System.Globalization;
using System.Text;

namespace SGS.Modules.AIC.Application.Telemetry;

public sealed record MetricSample(string Name, IReadOnlyDictionary<string, string> Labels, double Value);

/// <summary>Prometheus 文字格式解析（只取需要的指標；格式不符的行直接略過）。</summary>
public static class PrometheusText
{
    public static IReadOnlyList<MetricSample> Parse(string text, IReadOnlySet<string> names)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(names);
        var samples = new List<MetricSample>();
        foreach (var raw in text.AsSpan().EnumerateLines())
        {
            var line = raw.Trim();
            if (line.IsEmpty || line[0] == '#') continue;
            var end = line.IndexOfAny("{ \t");
            if (end <= 0) continue;
            var name = line[..end].ToString();
            if (!names.Contains(name)) continue;

            var labels = new Dictionary<string, string>(StringComparer.Ordinal);
            var rest = line[end..];
            if (rest[0] == '{')
            {
                var consumed = ReadLabels(rest, labels);
                if (consumed < 0) continue;
                rest = rest[consumed..];
            }
            rest = rest.Trim();
            var space = rest.IndexOfAny(' ', '\t'); // 數值之後可能有時間戳記
            var number = space < 0 ? rest : rest[..space];
            if (double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value))
                samples.Add(new MetricSample(name, labels, value));
        }
        return samples;
    }

    /// <summary>讀取 <c>{a="1",b="2"}</c>，回傳耗用字元數；格式錯誤回傳 -1。</summary>
    private static int ReadLabels(ReadOnlySpan<char> text, Dictionary<string, string> labels)
    {
        var i = 1;
        while (i < text.Length)
        {
            while (i < text.Length && text[i] is ' ' or ',') i++;
            if (i < text.Length && text[i] == '}') return i + 1;
            var eq = text[i..].IndexOf('=');
            if (eq <= 0 || i + eq + 1 >= text.Length || text[i + eq + 1] != '"') return -1;
            var key = text.Slice(i, eq).Trim().ToString();
            i += eq + 2;
            var value = new StringBuilder();
            while (i < text.Length && text[i] != '"')
            {
                if (text[i] == '\\' && i + 1 < text.Length)
                {
                    i++;
                    value.Append(text[i] == 'n' ? '\n' : text[i]);
                }
                else
                {
                    value.Append(text[i]);
                }
                i++;
            }
            if (i >= text.Length) return -1;
            i++;
            labels[key] = value.ToString();
        }
        return -1;
    }
}
