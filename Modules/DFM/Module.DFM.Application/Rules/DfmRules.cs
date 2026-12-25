using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SGS.Modules.DFM.Infrastructure.Entities;

namespace SGS.Modules.DFM.Application.Rules;

/// <summary>DFM 業務規則（純函式，便於單元測試）。</summary>
public static partial class DfmRules
{
    [GeneratedRegex("^[A-Z][A-Z0-9_]{1,49}$")]
    private static partial Regex FormCodePattern();

    [GeneratedRegex("^[A-Za-z0-9_-]{0,20}$")]
    private static partial Regex PrefixPattern();

    [GeneratedRegex("^[a-z][a-z0-9_.-]{0,49}$")]
    private static partial Regex ListCodePattern();

    private static readonly HashSet<string> AllowedDateFormats = new(StringComparer.Ordinal)
    {
        "yyyyMMdd", "yyyyMM", "yyyy", "yyMMdd", "yyMM", "yy",
    };

    /// <summary>表單代碼：大寫英文開頭，僅含大寫英數字與底線，2~50 字。</summary>
    public static bool IsValidFormCode(string? code) => code is not null && FormCodePattern().IsMatch(code);

    public static bool IsValidListCode(string? code) => code is not null && ListCodePattern().IsMatch(code);

    public static string? ValidateDocNoRule(string prefix, string? dateFormat, int seqDigits)
    {
        if (!PrefixPattern().IsMatch(prefix ?? string.Empty)) return "單號前綴僅可包含英數字、底線與連字號，最多 20 字。";
        if (!string.IsNullOrEmpty(dateFormat) && !AllowedDateFormats.Contains(dateFormat))
            return $"單號日期格式僅支援：{string.Join("、", AllowedDateFormats)}。";
        if (seqDigits is < 3 or > 8) return "流水號位數需介於 3~8。";
        return null;
    }

    /// <summary>職責分離：有送審者 Id 時以 Id 比對（名稱可能重複或被修改）；舊資料沒有 Id 才退回名稱比對。</summary>
    public static bool IsSelfApproval(string? submittedById, string? submittedBy, string reviewerId, string reviewerName) =>
        !string.IsNullOrWhiteSpace(submittedById)
            ? string.Equals(submittedById, reviewerId, StringComparison.Ordinal)
            : IsSelfApproval(submittedBy, reviewerName);

    /// <summary>Maker-Checker：送審者與審核者為同一人（忽略大小寫與前後空白）。</summary>
    public static bool IsSelfApproval(string? submittedBy, string reviewer) =>
        string.Equals(submittedBy?.Trim(), reviewer?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>可編修的版本狀態。</summary>
    public static bool IsEditable(FormVersionStatus status) => status is FormVersionStatus.Draft or FormVersionStatus.Rejected;

    /// <summary>「開放中」版本（同一張表單同時只允許一個）：草稿、待審、駁回。</summary>
    public static bool IsOpen(FormVersionStatus status) =>
        status is FormVersionStatus.Draft or FormVersionStatus.PendingApproval or FormVersionStatus.Rejected;

    /// <summary>使用者角色是否可填寫（AllowedRoles 空白代表不限）。</summary>
    public static bool IsRoleAllowed(string? allowedRoles, IReadOnlySet<string> userRoles)
    {
        if (string.IsNullOrWhiteSpace(allowedRoles)) return true;
        return allowedRoles.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(r => userRoles.Contains(r));
    }

    public static string? NormalizeRoles(string? roles)
    {
        if (string.IsNullOrWhiteSpace(roles)) return null;
        var list = roles.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return list.Count == 0 ? null : string.Join(",", list);
    }

    /// <summary>單號期間鍵：依日期格式；無日期格式時為 ALL（不分期間連續編號）。</summary>
    public static string PeriodKey(string? dateFormat, DateTimeOffset now) =>
        string.IsNullOrEmpty(dateFormat) ? "ALL" : now.ToString(dateFormat, CultureInfo.InvariantCulture);

    /// <summary>單號：前綴 + 日期 + 流水號，例如 QA-20261208-0001（R-09）。</summary>
    public static string FormatDocumentNo(string prefix, string? dateFormat, int seqDigits, DateTimeOffset now, int sequence)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(prefix)) parts.Add(prefix);
        if (!string.IsNullOrEmpty(dateFormat)) parts.Add(now.ToString(dateFormat, CultureInfo.InvariantCulture));
        parts.Add(sequence.ToString(CultureInfo.InvariantCulture).PadLeft(seqDigits, '0'));
        return string.Join("-", parts);
    }

    /// <summary>比較前後資料，列出異動的頂層欄位（*_label 快照不列入）。</summary>
    public static IReadOnlyList<string> ChangedFields(JsonObject? before, JsonObject after)
    {
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (k, _) in after) keys.Add(k);
        if (before is not null) foreach (var (k, _) in before) keys.Add(k);

        var changed = new List<string>();
        foreach (var key in keys)
        {
            if (key.EndsWith("_label", StringComparison.Ordinal)) continue;
            JsonNode? b = null;
            before?.TryGetPropertyValue(key, out b);
            after.TryGetPropertyValue(key, out var a);
            if (!JsonNode.DeepEquals(b, a)) changed.Add(key);
        }
        return changed;
    }
}
