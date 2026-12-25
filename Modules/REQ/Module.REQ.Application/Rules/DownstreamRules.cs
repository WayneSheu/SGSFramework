using System.Text.Json;
using System.Text.Json.Serialization;
using SGSFramework.Core.ProjectContracts;

namespace SGS.Modules.REQ.Application.Rules;

// =====================================================================================
// 下游整合的符號層規則（純函式）：一律以「凍結基準的 Canonical JSON」為唯一事實來源，
// 不讀可編輯的草稿表，確保工單、報價、範疇偵測都對應到已會簽的內容。
// =====================================================================================

/// <summary>從基準 Canonical JSON 還原的唯讀快照。</summary>
public sealed record BaselineSnapshot(
    string DocumentNo,
    string Title,
    string? Customer,
    Guid? ProjectId,
    Guid? OpportunityId,
    string? Summary,
    IReadOnlyList<BaselineItem> Items,
    IReadOnlyList<BaselineClarification> Clarifications)
{
    public static BaselineSnapshot Parse(string canonicalJson)
    {
        var p = JsonSerializer.Deserialize<Payload>(canonicalJson, ReqJson.Options)
            ?? throw new JsonException("基準內容為空。");
        return new BaselineSnapshot(
            p.DocumentNo ?? string.Empty, p.Title ?? string.Empty, p.Customer,
            Guid.TryParse(p.ProjectId, out var pid) ? pid : null,
            Guid.TryParse(p.OpportunityId, out var oid) ? oid : null,
            p.Summary,
            (p.Items ?? []).Select(i => new BaselineItem(
                i.ItemCode ?? string.Empty, i.Category ?? string.Empty, i.Moscow ?? string.Empty, i.Title ?? string.Empty,
                i.Description ?? string.Empty, i.Pert?.O, i.Pert?.M, i.Pert?.P)).ToList(),
            (p.Clarifications ?? []).Select(c => new BaselineClarification(
                c.Target ?? string.Empty, c.ItemCode, c.Question ?? string.Empty, c.DefaultQuoteAssumption ?? string.Empty,
                c.SelectedOption, c.ClientReply, c.Status ?? string.Empty)).ToList());
    }

    private sealed record Payload(
        [property: JsonPropertyName("document_no")] string? DocumentNo,
        [property: JsonPropertyName("title")] string? Title,
        [property: JsonPropertyName("customer")] string? Customer,
        [property: JsonPropertyName("project_id")] string? ProjectId,
        [property: JsonPropertyName("opportunity_id")] string? OpportunityId,
        [property: JsonPropertyName("summary")] string? Summary,
        [property: JsonPropertyName("items")] List<PayloadItem>? Items,
        [property: JsonPropertyName("clarifications")] List<PayloadClarification>? Clarifications);

    private sealed record PayloadItem(
        [property: JsonPropertyName("item_code")] string? ItemCode,
        [property: JsonPropertyName("category")] string? Category,
        [property: JsonPropertyName("moscow")] string? Moscow,
        [property: JsonPropertyName("title")] string? Title,
        [property: JsonPropertyName("description")] string? Description,
        [property: JsonPropertyName("pert")] PayloadPert? Pert);

    private sealed record PayloadPert(
        [property: JsonPropertyName("o")] decimal? O,
        [property: JsonPropertyName("m")] decimal? M,
        [property: JsonPropertyName("p")] decimal? P);

    private sealed record PayloadClarification(
        [property: JsonPropertyName("target")] string? Target,
        [property: JsonPropertyName("item_code")] string? ItemCode,
        [property: JsonPropertyName("question")] string? Question,
        [property: JsonPropertyName("default_quote_assumption")] string? DefaultQuoteAssumption,
        [property: JsonPropertyName("selected_option")] string? SelectedOption,
        [property: JsonPropertyName("client_reply")] string? ClientReply,
        [property: JsonPropertyName("status")] string? Status);
}

public sealed record BaselineItem(string Code, string Category, string Moscow, string Title, string Description, decimal? O, decimal? M, decimal? P)
{
    public bool InScope => Category is "FR" or "NFR" && Moscow is "Must" or "Should" or "Could";
}

public sealed record BaselineClarification(
    string Target, string? ItemCode, string Question, string DefaultQuoteAssumption, string? SelectedOption, string? ClientReply, string Status);

// ---------------------------------- 工單拆解（INVEST） ----------------------------------

public sealed record TicketPlan
{
    /// <summary>拆解時比對的先前基準；null 表示完整拆解，有值表示只涵蓋與該版的差異（由伺服器寫入）。</summary>
    [JsonPropertyName("compared_baseline_id")] public Guid? ComparedBaselineId { get; init; }
    /// <summary>此計畫依據的凍結基準（由伺服器寫入，不採用用戶端值）。</summary>
    [JsonPropertyName("baseline_id")] public Guid? BaselineId { get; init; }
    [JsonPropertyName("epics")] public List<TicketPlanEpic> Epics { get; init; } = [];
}

public sealed record TicketPlanEpic
{
    [JsonPropertyName("temp_id")] public string TempId { get; init; } = string.Empty;
    [JsonPropertyName("title")] public string Title { get; init; } = string.Empty;
    [JsonPropertyName("description")] public string? Description { get; init; }
    [JsonPropertyName("tickets")] public List<TicketPlanTicket> Tickets { get; init; } = [];
}

public sealed record TicketPlanTicket
{
    [JsonPropertyName("temp_id")] public string TempId { get; init; } = string.Empty;
    [JsonPropertyName("title")] public string Title { get; init; } = string.Empty;
    [JsonPropertyName("description")] public string? Description { get; init; }
    [JsonPropertyName("track")] public string Track { get; init; } = string.Empty;
    [JsonPropertyName("story_points")] public int StoryPoints { get; init; }
    [JsonPropertyName("blocked_by_temp_ids")] public List<string> BlockedByTempIds { get; init; } = [];
    [JsonPropertyName("requirement_item_codes")] public List<string> RequirementItemCodes { get; init; } = [];
}

public sealed record PlanIssue(string Severity, string Message);

public static class TicketPlanRules
{
    /// <summary>INVEST 的 Small：單張工單 Story Point 上限，超過必須拆成更小的工單。</summary>
    public const int MaxStoryPoints = 5;
    public const int MaxEpics = 30;
    public const int MaxTickets = 300;

    /// <summary>與 PMS 冪等標記 [REQ:baselineId:tempId] 相容的字元集。</summary>
    private static readonly System.Text.RegularExpressions.Regex TempIdPattern =
        new("^[A-Za-z0-9._-]{1,40}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static readonly IReadOnlyList<string> Tracks = ["FRONTEND", "BACKEND", "AI_WORKFLOW", "INFRA_DEVOPS", "QA_TESTING"];

    public static TicketPlan Parse(string json) =>
        JsonSerializer.Deserialize<TicketPlan>(json, ReqJson.Options) ?? new TicketPlan();

    public static string Serialize(TicketPlan plan) => JsonSerializer.Serialize(plan, ReqJson.Options);

    /// <summary>修整輸入（去空白、軌道大寫、去重），不改變語意。</summary>
    public static TicketPlan Normalize(TicketPlan plan) => new()
    {
        BaselineId = plan.BaselineId,
        ComparedBaselineId = plan.ComparedBaselineId,
        Epics = plan.Epics.Select(e => e with
        {
            TempId = e.TempId.Trim(),
            Title = e.Title.Trim(),
            Description = string.IsNullOrWhiteSpace(e.Description) ? null : e.Description.Trim(),
            Tickets = e.Tickets.Select(t => t with
            {
                TempId = t.TempId.Trim(),
                Title = t.Title.Trim(),
                Description = string.IsNullOrWhiteSpace(t.Description) ? null : t.Description.Trim(),
                Track = t.Track.Trim().ToUpperInvariant().Replace('-', '_').Replace(' ', '_'),
                BlockedByTempIds = t.BlockedByTempIds.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToList(),
                RequirementItemCodes = t.RequirementItemCodes.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToList()
            }).ToList()
        }).ToList()
    };

    /// <summary>
    /// 為所有 temp_id 加前綴。內容改回舊版時沿用舊基準，PMS 冪等標記 [REQ:baselineId:tempId] 會與當時的工單相同，
    /// 不加前綴新工單會被當成既有而略過。
    /// </summary>
    public static TicketPlan PrefixIds(TicketPlan plan, string prefix) => plan with
    {
        Epics = plan.Epics.Select(e => e with
        {
            TempId = prefix + e.TempId,
            Tickets = e.Tickets.Select(t => t with { TempId = prefix + t.TempId, BlockedByTempIds = t.BlockedByTempIds.Select(b => prefix + b).ToList() }).ToList()
        }).ToList()
    };

    /// <summary>
    /// 驗證：error 阻擋推送，warning 僅提醒。
    /// 規則：Story Point 1～5、軌道白名單、temp_id 全域唯一、依賴須指向存在的工單且無循環、對應條目須在基準內、
    /// Must 功能條目須被至少一張工單涵蓋（warning）。
    /// </summary>
    public static IReadOnlyList<PlanIssue> Validate(TicketPlan plan, BaselineSnapshot baseline)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(baseline);
        var issues = new List<PlanIssue>();
        void Error(string m) => issues.Add(new PlanIssue("error", m));
        void Warn(string m) => issues.Add(new PlanIssue("warning", m));

        if (plan.Epics.Count == 0) Error("至少需要一個 Epic。");
        if (plan.Epics.Count > MaxEpics) Error($"Epic 不可超過 {MaxEpics} 個。");
        var tickets = plan.Epics.SelectMany(e => e.Tickets).ToList();
        if (tickets.Count > MaxTickets) Error($"工單不可超過 {MaxTickets} 張。");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in plan.Epics.Select(e => e.TempId).Concat(tickets.Select(t => t.TempId)))
        {
            if (!TempIdPattern.IsMatch(id)) Error($"temp_id「{id}」格式不正確（1～40 個英數字、點、底線或連字號）。");
            else if (!ids.Add(id)) Error($"temp_id「{id}」重複。");
        }

        var knownCodes = baseline.Items.Select(i => i.Code).ToHashSet(StringComparer.Ordinal);
        var ticketIds = tickets.Select(t => t.TempId).ToHashSet(StringComparer.Ordinal);
        foreach (var e in plan.Epics)
        {
            if (string.IsNullOrWhiteSpace(e.Title) || e.Title.Length > 200) Error($"Epic {e.TempId} 標題必填且不可超過 200 字。");
            if (e.Tickets.Count == 0) Warn($"Epic {e.TempId} 沒有任何工單。");
        }
        foreach (var t in tickets)
        {
            if (string.IsNullOrWhiteSpace(t.Title) || t.Title.Length > 200) Error($"工單 {t.TempId} 標題必填且不可超過 200 字。");
            if ((t.Description?.Length ?? 0) > 4000) Error($"工單 {t.TempId} 描述不可超過 4000 字。");
            if (!Tracks.Contains(t.Track)) Error($"工單 {t.TempId} 的軌道「{t.Track}」不在允許清單（{string.Join("／", Tracks)}）。");
            if (t.StoryPoints < 1) Error($"工單 {t.TempId} 的 Story Point 須 ≥ 1。");
            else if (t.StoryPoints > MaxStoryPoints) Error($"工單 {t.TempId} 為 {t.StoryPoints} 點，超過 {MaxStoryPoints} 點，請拆成更小的工單（INVEST）。");
            foreach (var b in t.BlockedByTempIds)
            {
                if (b == t.TempId) Error($"工單 {t.TempId} 不可依賴自己。");
                else if (!ticketIds.Contains(b)) Error($"工單 {t.TempId} 依賴的「{b}」不存在。");
            }
            foreach (var c in t.RequirementItemCodes.Where(c => !knownCodes.Contains(c)))
                Error($"工單 {t.TempId} 對應的條目 {c} 不在{(plan.ComparedBaselineId is null ? "基準內" : "此次變更範圍內")}。");
            if (t.RequirementItemCodes.Count == 0) Warn($"工單 {t.TempId} 未對應任何需求條目（無法追溯）。");
        }

        if (FindCycle(tickets) is { } cycle) Error($"工單依賴形成循環：{string.Join(" → ", cycle)}。");

        var covered = tickets.SelectMany(t => t.RequirementItemCodes).ToHashSet(StringComparer.Ordinal);
        foreach (var must in baseline.Items.Where(i => i.Category == "FR" && i.Moscow == "Must" && !covered.Contains(i.Code)))
            Warn($"Must 條目 {must.Code}「{must.Title}」沒有對應工單。");
        return issues;
    }

    public static bool HasErrors(IEnumerable<PlanIssue> issues) => issues.Any(i => i.Severity == "error");

    /// <summary>以 DFS 找出第一個依賴循環（回傳循環路徑），無循環回傳 null。</summary>
    public static IReadOnlyList<string>? FindCycle(IReadOnlyList<TicketPlanTicket> tickets)
    {
        var edges = tickets.GroupBy(t => t.TempId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().BlockedByTempIds, StringComparer.Ordinal);
        var state = new Dictionary<string, int>(StringComparer.Ordinal); // 0 未訪、1 訪問中、2 完成
        var stack = new List<string>();

        List<string>? Visit(string id)
        {
            state[id] = 1;
            stack.Add(id);
            foreach (var next in edges.TryGetValue(id, out var deps) ? deps : [])
            {
                if (!edges.ContainsKey(next)) continue;
                var s = state.GetValueOrDefault(next);
                if (s == 1) return [.. stack.Skip(stack.IndexOf(next)), next];
                if (s == 0 && Visit(next) is { } found) return found;
            }
            stack.RemoveAt(stack.Count - 1);
            state[id] = 2;
            return null;
        }

        foreach (var id in edges.Keys)
            if (state.GetValueOrDefault(id) == 0 && Visit(id) is { } cycle) return cycle;
        return null;
    }

    public static IReadOnlyList<RequirementEpicItem> ToContract(TicketPlan plan) =>
        plan.Epics.Select(e => new RequirementEpicItem(e.TempId, e.Title, e.Description,
            e.Tickets.Select(t => new RequirementTicketItem(t.TempId, t.Title, t.Description, t.Track, t.StoryPoints,
                t.BlockedByTempIds, t.RequirementItemCodes)).ToList())).ToList();
}

// ---------------------------------- 報價草稿 ----------------------------------

public static class QuoteDraftRules
{
    /// <summary>
    /// 由基準產生報價項目：範圍內（FR／NFR 且 Must／Should／Could）的條目各一列，依類別掛在群組列下；
    /// 每列須有 PERT 三點估算（缺少者回報錯誤，不推送）。假設＝未回覆而採預設的澄清題＋已選方案；排除＝OutOfScope 條目。
    /// </summary>
    public static (IReadOnlyList<RequirementQuoteItem> Items, IReadOnlyList<string> Assumptions, IReadOnlyList<string> OutOfScope, IReadOnlyList<string> Errors)
        Build(BaselineSnapshot baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        var errors = new List<string>();
        var items = new List<RequirementQuoteItem>();
        var inScope = baseline.Items.Where(i => i.InScope).OrderBy(i => i.Code, StringComparer.Ordinal).ToList();
        if (inScope.Count == 0) errors.Add("基準沒有範圍內的功能或非功能條目。");

        foreach (var group in inScope.GroupBy(i => i.Category).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var groupKey = $"grp-{group.Key}";
            var rows = new List<RequirementQuoteItem>();
            foreach (var i in group)
            {
                if (i.O is not { } o || i.M is not { } m || i.P is not { } p)
                {
                    errors.Add($"條目 {i.Code}「{i.Title}」尚未填寫 PERT 三點估算。");
                    continue;
                }
                rows.Add(new RequirementQuoteItem(i.Code, groupKey, Truncate($"{i.Code} {i.Title}", 200), Truncate(i.Description, 1000),
                    i.Moscow, o, m, p, i.Code));
            }
            if (rows.Count == 0) continue;
            // 群組列只作階層：QTN 只在葉節點配置工時，群組列天數由下層彙總
            items.Add(new RequirementQuoteItem(groupKey, null, group.Key == "FR" ? "功能需求" : "非功能需求", null, null, 0, 0, 0, null));
            items.AddRange(rows);
        }

        var assumptions = baseline.Clarifications
            .Select(c => c.Status switch
            {
                "AcceptedAsAssumption" => $"{Subject(c)}：{c.DefaultQuoteAssumption}",
                "Answered" when c.SelectedOption is { } opt => $"{Subject(c)}：客戶選擇方案 {opt.ToUpperInvariant()}{(string.IsNullOrWhiteSpace(c.ClientReply) ? "" : $"（{c.ClientReply}）")}",
                "Answered" when !string.IsNullOrWhiteSpace(c.ClientReply) => $"{Subject(c)}：{c.ClientReply}",
                _ => null
            })
            .OfType<string>().Select(a => Truncate(a, 500)).Distinct(StringComparer.Ordinal).ToList();
        var outOfScope = baseline.Items.Where(i => i.Category == "OutOfScope" || i.Moscow == "Wont")
            .Select(i => Truncate($"{i.Code} {i.Title}", 300)).ToList();
        return (items, assumptions, outOfScope, errors);
    }

    private static string Subject(BaselineClarification c) => c.ItemCode ?? c.Target;

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}

// ---------------------------------- 範疇蔓延偵測 ----------------------------------

public sealed record ScopeFindingDraft(string SourceRef, string Excerpt, string Verdict, IReadOnlyList<string> MatchedItemCodes, byte Confidence, string Rationale);

public static class ScopeRules
{
    /// <summary>信心門檻（1～5）：低於此值的判讀不列入，避免噪音。</summary>
    public const byte ConfidenceThreshold = 3;

    /// <summary>
    /// 過濾 LLM 判讀：只留「範圍外／新需求」且信心 ≥ 門檻；來源參照須為實際送出的區塊（防幻覺），
    /// 摘錄改用原文區塊內容而非模型改寫；對應條目只留基準內代碼；同一區塊只留信心最高的一筆。
    /// </summary>
    public static IReadOnlyList<ScopeFindingDraft> Filter(IEnumerable<ScopeFindingDraft> raw, IReadOnlyDictionary<string, string> blocks, BaselineSnapshot baseline)
    {
        var known = baseline.Items.Select(i => i.Code).ToHashSet(StringComparer.Ordinal);
        return raw
            .Where(f => f.Verdict is "OutOfScope" or "NewRequirement" && f.Confidence >= ConfidenceThreshold && f.Confidence <= 5)
            .Where(f => blocks.ContainsKey(f.SourceRef))
            .Select(f => f with
            {
                Excerpt = Truncate(blocks[f.SourceRef], 2000),
                MatchedItemCodes = f.MatchedItemCodes.Where(known.Contains).Distinct(StringComparer.Ordinal).ToList(),
                Rationale = Truncate(f.Rationale.Trim(), 2000)
            })
            .GroupBy(f => f.SourceRef, StringComparer.Ordinal)
            .Select(g => g.OrderByDescending(f => f.Confidence).First())
            .OrderByDescending(f => f.Confidence).ThenBy(f => f.SourceRef, StringComparer.Ordinal)
            .ToList();
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
