using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace SGS.Modules.REQ.Application.Rules;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BaselineChangeKind
{
    Added = 0,
    Modified = 1,
    Removed = 2
}

/// <summary>單一欄位的前後值（可直接顯示的文字）。</summary>
public sealed record BaselineFieldChange(string Field, string? Before, string? After);

/// <summary>
/// 單一條目的變更。<see cref="NeedsTicket"/>：新增、移入範圍或標題／描述有變的範圍內條目；
/// 只改估算或優先序不產生新的開發工作。<see cref="LeavesScope"/>：刪除或移出範圍，既有工單須由 PM 處理。
/// </summary>
public sealed record BaselineItemChange(
    BaselineChangeKind Kind, string Code, string Title, IReadOnlyList<BaselineFieldChange> Fields, bool NeedsTicket, bool LeavesScope)
{
    [JsonIgnore] public BaselineItem? Before { get; init; }
}

/// <param name="OtherChanges">條目以外有變動的部分（例如六大維度、澄清假設）。</param>
public sealed record BaselineDiff(IReadOnlyList<BaselineItemChange> Items, IReadOnlyList<string> OtherChanges)
{
    public static readonly BaselineDiff Empty = new([], []);

    /// <summary>只保留需要拆解工單的條目。</summary>
    public BaselineSnapshot TicketScope(BaselineSnapshot current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var codes = Items.Where(i => i.NeedsTicket).Select(i => i.Code).ToHashSet(StringComparer.Ordinal);
        return current with { Items = current.Items.Where(i => codes.Contains(i.Code)).ToList() };
    }
}

/// <summary>兩版凍結基準的差異（純函式）；以條目代碼對應，條目改類別會換代碼，因此呈現為一刪一增。</summary>
public static class BaselineDiffRules
{
    private const int MaxFieldInDescription = 200;
    private const int MaxItemsInDescription = 60;

    private static readonly IReadOnlyList<(string Key, string Label)> OtherSections =
    [
        ("title", "文件標題"), ("customer", "客戶"), ("project_id", "關聯專案"), ("opportunity_id", "關聯商機"),
        ("summary", "需求摘要"), ("dimensions", "六大維度"), ("clarifications", "澄清題與報價假設")
    ];

    public static BaselineDiff Compare(string beforeJson, string afterJson)
    {
        var before = BaselineSnapshot.Parse(beforeJson).Items.ToDictionary(i => i.Code, StringComparer.Ordinal);
        var after = BaselineSnapshot.Parse(afterJson).Items.ToDictionary(i => i.Code, StringComparer.Ordinal);
        var items = new List<BaselineItemChange>();
        foreach (var code in before.Keys.Union(after.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var old = before.GetValueOrDefault(code);
            var now = after.GetValueOrDefault(code);
            if (now is null && old is not null)
            {
                items.Add(new BaselineItemChange(BaselineChangeKind.Removed, code, old.Title, [new("描述", old.Description, null)], false, old.InScope) { Before = old });
            }
            else if (old is null && now is not null)
            {
                items.Add(new BaselineItemChange(BaselineChangeKind.Added, code, now.Title, [new("描述", null, now.Description)], now.InScope, false));
            }
            else if (old is not null && now is not null)
            {
                var fields = Fields(old, now);
                if (fields.Count == 0) continue;
                var contentChanged = old.Title != now.Title || old.Description != now.Description;
                items.Add(new BaselineItemChange(BaselineChangeKind.Modified, code, now.Title, fields,
                    now.InScope && (!old.InScope || contentChanged), old.InScope && !now.InScope) { Before = old });
            }
        }

        var a = JsonNode.Parse(beforeJson) as JsonObject ?? throw new JsonException("基準內容格式錯誤。");
        var b = JsonNode.Parse(afterJson) as JsonObject ?? throw new JsonException("基準內容格式錯誤。");
        return new BaselineDiff(items, OtherSections.Where(s => !JsonNode.DeepEquals(a[s.Key], b[s.Key])).Select(s => s.Label).ToList());
    }

    /// <summary>變更單描述：差異摘要與前後版本雜湊；長文截短，完整內容以需求分析的基準為準。</summary>
    public static string Describe(string documentNo, int fromVersion, string fromHash, int toVersion, string toHash, BaselineDiff diff)
    {
        ArgumentNullException.ThrowIfNull(diff);
        var sb = new StringBuilder();
        sb.Append("需求基準變更：").Append(documentNo).Append(" v").Append(fromVersion).Append(" → v").Append(toVersion).AppendLine();
        sb.Append("新增 ").Append(Count(diff, BaselineChangeKind.Added)).Append("、修改 ").Append(Count(diff, BaselineChangeKind.Modified))
          .Append("、刪除 ").Append(Count(diff, BaselineChangeKind.Removed)).AppendLine(" 項");
        foreach (var item in diff.Items.Take(MaxItemsInDescription))
        {
            sb.AppendLine().Append('【').Append(KindLabel(item.Kind)).Append('】').Append(item.Code).Append(' ').AppendLine(item.Title);
            foreach (var f in item.Fields)
            {
                sb.Append("- ").Append(f.Field).Append('：');
                if (item.Kind == BaselineChangeKind.Modified) sb.Append(Short(f.Before)).Append(" → ").AppendLine(Short(f.After));
                else sb.AppendLine(Short(f.After ?? f.Before));
            }
        }
        if (diff.Items.Count > MaxItemsInDescription)
            sb.AppendLine().Append("其餘 ").Append(diff.Items.Count - MaxItemsInDescription).AppendLine(" 項請見需求分析。");
        if (diff.OtherChanges.Count > 0) sb.AppendLine().Append("其他變動：").AppendLine(string.Join("、", diff.OtherChanges));
        sb.AppendLine().Append('v').Append(fromVersion).Append(" SHA-256 ").AppendLine(fromHash);
        sb.Append('v').Append(toVersion).Append(" SHA-256 ").Append(toHash);
        return sb.ToString();
    }

    private static List<BaselineFieldChange> Fields(BaselineItem old, BaselineItem now)
    {
        var list = new List<BaselineFieldChange>();
        void Add(string field, string? before, string? after)
        {
            if (!string.Equals(before, after, StringComparison.Ordinal)) list.Add(new BaselineFieldChange(field, before, after));
        }
        Add("標題", old.Title, now.Title);
        Add("描述", old.Description, now.Description);
        Add("優先序", old.Moscow, now.Moscow);
        Add("估算（樂觀／可能／悲觀）", Pert(old), Pert(now));
        return list;
    }

    private static string? Pert(BaselineItem i) =>
        i.O is null && i.M is null && i.P is null ? null : $"{Days(i.O)}／{Days(i.M)}／{Days(i.P)} 天";

    private static string Days(decimal? d) => d?.ToString("0.##", CultureInfo.InvariantCulture) ?? "—";

    private static int Count(BaselineDiff diff, BaselineChangeKind kind) => diff.Items.Count(i => i.Kind == kind);

    private static string KindLabel(BaselineChangeKind kind) => kind switch
    {
        BaselineChangeKind.Added => "新增",
        BaselineChangeKind.Removed => "刪除",
        _ => "修改"
    };

    private static string Short(string? s) =>
        string.IsNullOrWhiteSpace(s) ? "（無）" : s.Length <= MaxFieldInDescription ? s : s[..MaxFieldInDescription] + "…";
}
