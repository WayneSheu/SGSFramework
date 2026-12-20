using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Infrastructure.Entities;

namespace SGS.Modules.REQ.Application.Rules;

/// <summary>REQ 共用 JSON 設定（DataJson、ScenarioOptionsJson）：snake_case、字串列舉。</summary>
public static class ReqJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public static RequirementDocumentData ReadData(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new RequirementDocumentData();
        try
        {
            return JsonSerializer.Deserialize<RequirementDocumentData>(json, Options) ?? new RequirementDocumentData();
        }
        catch (JsonException)
        {
            return new RequirementDocumentData();
        }
    }

    public static string WriteData(RequirementDocumentData data) => JsonSerializer.Serialize(data, Options);

    public static ScenarioOptions ReadOptions(string? json)
    {
        var empty = new ScenarioOption(string.Empty, string.Empty, null);
        if (string.IsNullOrWhiteSpace(json)) return new ScenarioOptions(empty, empty, empty);
        try
        {
            return JsonSerializer.Deserialize<ScenarioOptions>(json, Options) ?? new ScenarioOptions(empty, empty, empty);
        }
        catch (JsonException)
        {
            return new ScenarioOptions(empty, empty, empty);
        }
    }

    public static string WriteOptions(ScenarioOptions options) => JsonSerializer.Serialize(options, Options);
}

/// <summary>文件編號（REQ-YYYY-NNNN，年度流水號，不重用）。</summary>
public static class DocumentNumbering
{
    public static string Prefix(int year) => $"REQ-{year:D4}-";

    public static string Next(int year, IEnumerable<string> existing)
    {
        var prefix = Prefix(year);
        var max = existing
            .Where(n => n.StartsWith(prefix, StringComparison.Ordinal))
            .Select(n => int.TryParse(n.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0)
            .DefaultIfEmpty(0).Max();
        return prefix + (max + 1).ToString("D4", CultureInfo.InvariantCulture);
    }
}

/// <summary>需求條目規則。</summary>
public static class ItemRules
{
    public const int MaxTitle = 200;
    public const int MaxDescription = 4000;
    public const int MaxItemsPerDocument = 500;
    public const decimal MaxDays = 999;

    private static readonly Regex SourceRefPattern = new(@"^(seg\d{1,6}|p\d{1,4}|para\d{1,6}|tbl\d{1,4}\.r\d{1,5}|txt\d{1,6}|manual)(,(seg\d{1,6}|p\d{1,4}|para\d{1,6}|tbl\d{1,4}\.r\d{1,5}|txt\d{1,6}))*$",
        RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));

    public static string CodePrefix(RequirementCategory category) => category switch
    {
        RequirementCategory.FR => "FR",
        RequirementCategory.NFR => "NFR",
        RequirementCategory.OutOfScope => "OOS",
        RequirementCategory.Constraint => "CON",
        _ => "REQ"
    };

    public static string NextCode(RequirementCategory category, IEnumerable<string> existing)
    {
        var prefix = CodePrefix(category) + "-";
        var max = existing
            .Where(c => c.StartsWith(prefix, StringComparison.Ordinal))
            .Select(c => int.TryParse(c.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0)
            .DefaultIfEmpty(0).Max();
        return prefix + (max + 1).ToString("D3", CultureInfo.InvariantCulture);
    }

    public static bool IsValidSourceRef(string? sourceRef) =>
        string.IsNullOrWhiteSpace(sourceRef) || (sourceRef.Length <= 128 && SourceRefPattern.IsMatch(sourceRef.Trim()));

    public static string? Validate(ItemInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!Enum.IsDefined(input.Category)) return "條目分類不正確。";
        if (!Enum.IsDefined(input.MoscowPriority)) return "MoSCoW 優先級不正確。";
        if (string.IsNullOrWhiteSpace(input.Title) || input.Title.Trim().Length > MaxTitle) return $"條目標題為必填且不得超過 {MaxTitle} 字。";
        if (string.IsNullOrWhiteSpace(input.Description) || input.Description.Trim().Length > MaxDescription) return $"條目說明為必填且不得超過 {MaxDescription} 字。";
        if (input.AmbiguityScore is < 1 or > 5) return "模糊度須介於 1 到 5。";
        if (!IsValidSourceRef(input.SourceRef)) return "來源位置格式不正確（例如 seg12、p3、para5，多個以逗號分隔）。";
        return ValidateEstimates(input.OptimisticDays, input.MostLikelyDays, input.PessimisticDays);
    }

    /// <summary>PERT：三點須同時提供或同時留空；0 ≤ O ≤ M ≤ P ≤ 999。</summary>
    public static string? ValidateEstimates(decimal? o, decimal? m, decimal? p)
    {
        var provided = new[] { o, m, p }.Count(v => v is not null);
        if (provided == 0) return null;
        if (provided != 3) return "PERT 三點估算須同時填寫最樂觀、最可能、最悲觀。";
        if (o < 0 || p > MaxDays) return $"估算人天須介於 0 到 {MaxDays}。";
        if (!(o <= m && m <= p)) return "PERT 估算須符合 最樂觀 ≤ 最可能 ≤ 最悲觀。";
        return null;
    }

    /// <summary>PERT 期望值 (O + 4M + P) / 6，四捨五入至 0.1 人天。</summary>
    public static decimal? PertExpected(decimal? o, decimal? m, decimal? p) =>
        o is { } a && m is { } b && p is { } c ? Math.Round((a + 4 * b + c) / 6m, 1, MidpointRounding.AwayFromZero) : null;
}

/// <summary>模糊度與澄清題規則。</summary>
public static class ClarificationRules
{
    /// <summary>規格紅線：AmbiguityScore ≥ 3 須產生蘇格拉底澄清題。</summary>
    public const byte Threshold = 3;

    public const int MaxQuestion = 1000;
    public const int MaxAssumption = 1000;
    public const int MaxOptionText = 1000;

    public static bool NeedsClarification(byte ambiguityScore) => ambiguityScore >= Threshold;

    public static bool IsValidOption(string? option) => option is "a" or "b" or "c";

    public static string? Validate(ClarificationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (string.IsNullOrWhiteSpace(input.TargetDimension) || input.TargetDimension.Length > 32) return "澄清對象為必填（維度代碼或 item）。";
        if (input.TargetDimension != "item" && !DimensionCatalog.Keys.Contains(input.TargetDimension)) return "澄清對象須為六大維度代碼或 item。";
        if (input.TargetDimension == "item" && input.RequirementItemId is null) return "針對條目的澄清題須指定條目。";
        if (string.IsNullOrWhiteSpace(input.QuestionText) || input.QuestionText.Length > MaxQuestion) return $"問題為必填且不得超過 {MaxQuestion} 字。";
        if (string.IsNullOrWhiteSpace(input.DefaultQuoteAssumption) || input.DefaultQuoteAssumption.Length > MaxAssumption)
            return $"預設報價假設為必填且不得超過 {MaxAssumption} 字（客戶未回覆前鎖定報價邊界）。";
        foreach (var o in new[] { input.Options.A, input.Options.B, input.Options.C })
        {
            if (string.IsNullOrWhiteSpace(o.Title) || o.Title.Length > 200) return "方案 A／B／C 標題為必填且不得超過 200 字。";
            if ((o.Detail?.Length ?? 0) > MaxOptionText || (o.Risk?.Length ?? 0) > MaxOptionText) return $"方案說明不得超過 {MaxOptionText} 字。";
        }
        return null;
    }

    public static string? ValidateAnswer(AnswerClarificationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.SelectedOption is not null && !IsValidOption(request.SelectedOption)) return "方案只能是 a、b 或 c。";
        if ((request.ClientReply?.Length ?? 0) > 4000) return "客戶回覆不得超過 4000 字。";
        if (!request.AcceptAssumption && request.SelectedOption is null && string.IsNullOrWhiteSpace(request.ClientReply))
            return "請選擇方案、填寫客戶回覆，或以預設報價假設接受。";
        if (request.NewAmbiguityScore is < 1 or > 5) return "模糊度須介於 1 到 5。";
        return null;
    }

    public static ClarificationStatus ResolveStatus(AnswerClarificationRequest request) =>
        request.AcceptAssumption && request.SelectedOption is null && string.IsNullOrWhiteSpace(request.ClientReply)
            ? ClarificationStatus.AcceptedAsAssumption
            : ClarificationStatus.Answered;
}

/// <summary>維度正規化（符號層，防幻覺）。</summary>
public static class DimensionRules
{
    /// <summary>
    /// 正規化維度：剔除目錄外的值、單選只保留一個、Confirmed 無值即 Missing；
    /// <paramref name="knownRefs"/> 不為 null 時，Confirmed 的來源必須存在於原文，否則降為 Ambiguous（AI 不得引用不存在的位置）。
    /// </summary>
    public static RequirementDimensions Normalize(RequirementDimensions dims, IReadOnlySet<string>? knownRefs)
    {
        ArgumentNullException.ThrowIfNull(dims);
        var result = dims;
        foreach (var (key, value) in dims.All())
        {
            var def = DimensionCatalog.Find(key);
            if (def is null) continue;
            var values = (value.Values ?? []).Select(v => v?.Trim() ?? string.Empty)
                .Where(v => DimensionCatalog.IsValidValue(key, v)).Distinct(StringComparer.Ordinal).ToList();
            var invalidCount = (value.Values?.Count ?? 0) - values.Count;
            if (!def.MultiSelect && values.Count > 1)
            {
                // 單選卻出現多個值：代表原文矛盾，標為模糊
                result = result.With(key, value with { Values = values, State = DimensionState.Ambiguous, Note = Append(value.Note, "原文出現多個互斥選項") });
                continue;
            }

            var state = value.State;
            var note = value.Note;
            if (invalidCount > 0) note = Append(note, "已剔除目錄外的值");
            if (values.Count == 0 && state == DimensionState.Confirmed) state = DimensionState.Missing;
            if (state == DimensionState.Missing) values = [];
            if (state == DimensionState.Confirmed && knownRefs is not null && !RefsExist(value.SourceRef, knownRefs))
            {
                state = DimensionState.Ambiguous;
                note = Append(note, "來源位置無法回查，需人工確認");
            }

            result = result.With(key, new DimensionValue
            {
                Values = values,
                State = state,
                SourceRef = state == DimensionState.Missing ? null : Trim(value.SourceRef, 128),
                Note = Trim(note, 500)
            });
        }
        return result;
    }

    /// <summary>人工儲存時的驗證：值必須在目錄內、單選最多一個。</summary>
    public static string? ValidateManual(RequirementDimensions dims)
    {
        ArgumentNullException.ThrowIfNull(dims);
        foreach (var (key, value) in dims.All())
        {
            var def = DimensionCatalog.Find(key);
            if (def is null) continue;
            if (value is null) return $"維度「{key}」不得為空。";
            if (!Enum.IsDefined(value.State)) return $"維度「{def.Label}」狀態不正確。";
            foreach (var v in value.Values ?? [])
                if (!DimensionCatalog.IsValidValue(key, v)) return $"維度「{def.Label}」的值「{v}」不在允許清單內。";
            if (!def.MultiSelect && (value.Values?.Count ?? 0) > 1) return $"維度「{def.Label}」只能選一個值。";
            if (value.State == DimensionState.Confirmed && (value.Values?.Count ?? 0) == 0) return $"維度「{def.Label}」標為已確認時須選擇值。";
            if (!ItemRules.IsValidSourceRef(value.SourceRef)) return $"維度「{def.Label}」來源位置格式不正確。";
            if ((value.Note?.Length ?? 0) > 500) return $"維度「{def.Label}」備註不得超過 500 字。";
        }
        return null;
    }

    /// <summary>每個來源引用都必須存在（多個以逗號分隔；manual 為人工）。</summary>
    public static bool RefsExist(string? sourceRef, IReadOnlySet<string> knownRefs)
    {
        if (string.IsNullOrWhiteSpace(sourceRef)) return false;
        return sourceRef.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .All(r => r == "manual" || knownRefs.Contains(r));
    }

    /// <summary>部署模式投影（清單篩選用）。</summary>
    public static string? DeploymentMode(RequirementDimensions dims) =>
        dims.DeploymentEnv.State == DimensionState.Confirmed ? dims.DeploymentEnv.Values.FirstOrDefault() : null;

    private static string? Append(string? note, string text) => string.IsNullOrWhiteSpace(note) ? text : $"{note}；{text}";

    private static string? Trim(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}

/// <summary>送審與會簽規則。</summary>
public static class ReviewRules
{
    public static readonly IReadOnlyList<SignoffRole> RequiredRoles = [SignoffRole.ProjectManager, SignoffRole.Architect, SignoffRole.Engineering];

    /// <summary>送審阻擋原因（空清單＝可送審）。</summary>
    public static IReadOnlyList<string> SubmitBlockers(
        RequirementDocumentData data,
        IReadOnlyCollection<RequirementItem> items,
        IReadOnlyCollection<RequirementClarification> clarifications,
        IReadOnlyCollection<GuardFindingDto> guardFindings)
    {
        ArgumentNullException.ThrowIfNull(data);
        var blockers = new List<string>();
        if (!items.Any(i => i.Category == RequirementCategory.FR)) blockers.Add("至少需要一筆功能需求（FR）。");

        var open = clarifications.Count(c => c.ResolutionStatus == ClarificationStatus.Open);
        if (open > 0) blockers.Add($"尚有 {open} 題澄清題未回覆（可選擇方案、填寫回覆，或以預設報價假設接受）。");

        foreach (var item in items.Where(i => ClarificationRules.NeedsClarification(i.AmbiguityScore)))
        {
            if (!clarifications.Any(c => c.RequirementItemId == item.Id && c.ResolutionStatus != ClarificationStatus.Open))
                blockers.Add($"條目 {item.ItemCode} 模糊度 {item.AmbiguityScore}（≥ {ClarificationRules.Threshold}），須有已回覆的澄清題或調降模糊度。");
        }

        foreach (var (key, value) in data.Dimensions.All())
        {
            if (value.State == DimensionState.Confirmed) continue;
            if (!clarifications.Any(c => c.TargetDimension == key && c.ResolutionStatus != ClarificationStatus.Open))
            {
                var label = DimensionCatalog.Find(key)?.Label ?? key;
                blockers.Add($"維度「{label}」為{(value.State == DimensionState.Missing ? "未提及" : "模糊")}，須確認或有已回覆的澄清題。");
            }
        }

        blockers.AddRange(guardFindings.Where(g => g.Severity == ArchitectureGuardRules.Error).Select(g => g.Message));
        return blockers;
    }

    /// <summary>
    /// 會簽檢查（職責分離）：送審人不得簽核、同一人不得簽兩個角色、同一角色不得重複簽。回傳 null 表示可簽。
    /// </summary>
    public static string? CanSign(Guid signerId, Guid? submittedBy, SignoffRole role, IReadOnlyCollection<RequirementSignoff> currentSignoffs)
    {
        ArgumentNullException.ThrowIfNull(currentSignoffs);
        if (!Enum.IsDefined(role)) return "簽核角色不正確。";
        if (submittedBy == signerId) return "送審人不得簽核自己送審的需求（Maker-Checker）。";
        if (currentSignoffs.Any(s => s.Role == role)) return "此角色已完成簽核。";
        if (currentSignoffs.Any(s => s.UserId == signerId)) return "同一人不得同時擔任兩個簽核角色。";
        return null;
    }

    /// <summary>三個角色都核准即可凍結。</summary>
    public static bool AllApproved(IReadOnlyCollection<RequirementSignoff> signoffs) =>
        RequiredRoles.All(r => signoffs.Any(s => s.Role == r && s.Decision == SignoffDecision.Approve));
}

/// <summary>凍結基準的 Canonical 內容組裝（不含時間戳與可變欄位，確保相同內容得到相同 SHA-256）。</summary>
public static class BaselinePayload
{
    public static JsonObject Build(RequirementDocument doc, IEnumerable<RequirementItem> items, IEnumerable<RequirementClarification> clarifications)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var data = ReqJson.ReadData(doc.DataJson);
        var itemList = items.ToList();
        var codeById = itemList.ToDictionary(i => i.Id, i => i.ItemCode);

        var dims = new JsonObject();
        foreach (var (key, value) in data.Dimensions.All())
        {
            dims[key] = new JsonObject
            {
                ["state"] = value.State.ToString(),
                ["values"] = new JsonArray(value.Values.OrderBy(v => v, StringComparer.Ordinal).Select(v => (JsonNode?)JsonValue.Create(v)).ToArray()),
                ["source_ref"] = value.SourceRef,
                ["note"] = value.Note
            };
        }

        var itemNodes = new JsonArray(itemList.OrderBy(i => i.ItemCode, StringComparer.Ordinal).Select(i => (JsonNode?)new JsonObject
        {
            ["item_code"] = i.ItemCode,
            ["category"] = i.Category.ToString(),
            ["moscow"] = i.MoscowPriority.ToString(),
            ["title"] = i.Title,
            ["description"] = i.Description,
            ["ambiguity_score"] = i.AmbiguityScore,
            ["source_ref"] = i.SourceRef,
            ["ai_generated"] = i.IsAiGenerated,
            ["pert"] = i.OptimisticDays is null ? null : new JsonObject
            {
                ["o"] = i.OptimisticDays, ["m"] = i.MostLikelyDays, ["p"] = i.PessimisticDays
            }
        }).ToArray());

        var clarNodes = new JsonArray(clarifications
            .OrderBy(c => c.TargetDimension, StringComparer.Ordinal)
            .ThenBy(c => c.RequirementItemId is { } id && codeById.TryGetValue(id, out var code) ? code : string.Empty, StringComparer.Ordinal)
            .ThenBy(c => c.QuestionText, StringComparer.Ordinal)
            .Select(c => (JsonNode?)new JsonObject
            {
                ["target"] = c.TargetDimension,
                ["item_code"] = c.RequirementItemId is { } id && codeById.TryGetValue(id, out var code) ? code : null,
                ["question"] = c.QuestionText,
                ["options"] = JsonNode.Parse(CanonicalJson.Canonicalize(string.IsNullOrWhiteSpace(c.ScenarioOptionsJson) ? "{}" : c.ScenarioOptionsJson)),
                ["default_quote_assumption"] = c.DefaultQuoteAssumption,
                ["selected_option"] = c.SelectedOption,
                ["client_reply"] = c.ClientReply,
                ["status"] = c.ResolutionStatus.ToString()
            }).ToArray());

        return new JsonObject
        {
            ["schema_version"] = doc.SchemaVersion,
            ["document_no"] = doc.DocumentNo,
            ["title"] = doc.Title,
            ["customer"] = doc.CustomerName,
            ["project_id"] = doc.ProjectId?.ToString("D"),
            ["opportunity_id"] = doc.OpportunityId?.ToString("D"),
            ["source_meeting_id"] = doc.SourceMeetingId?.ToString("D"),
            ["source_file_id"] = doc.SourceFileId?.ToString("D"),
            ["summary"] = data.Summary,
            ["dimensions"] = dims,
            ["items"] = itemNodes,
            ["clarifications"] = clarNodes
        };
    }

    /// <summary>Canonical JSON 與 SHA-256。</summary>
    public static (string Canonical, string Sha256) Hash(RequirementDocument doc, IEnumerable<RequirementItem> items, IEnumerable<RequirementClarification> clarifications)
    {
        var canonical = CanonicalJson.Serialize(Build(doc, items, clarifications));
        return (canonical, CanonicalJson.Sha256(canonical));
    }
}
