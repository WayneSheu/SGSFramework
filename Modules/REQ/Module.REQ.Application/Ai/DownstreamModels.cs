using System.Text;
using System.Text.Json.Serialization;
using SGS.Modules.REQ.Application.Rules;

namespace SGS.Modules.REQ.Application.Ai;

/// <summary>工單拆解的模型輸出（結構同 <see cref="TicketPlan"/>）。</summary>
public sealed record AiTicketPlanOutput
{
    [JsonPropertyName("epics")] public List<TicketPlanEpic> Epics { get; init; } = [];
}

public sealed record AiScopeFinding
{
    [JsonPropertyName("source_ref")] public string SourceRef { get; init; } = string.Empty;
    [JsonPropertyName("verdict")] public string Verdict { get; init; } = string.Empty;
    [JsonPropertyName("matched_item_codes")] public List<string> MatchedItemCodes { get; init; } = [];
    [JsonPropertyName("confidence")] public int Confidence { get; init; }
    [JsonPropertyName("rationale")] public string Rationale { get; init; } = string.Empty;
}

public sealed record AiScopeOutput
{
    [JsonPropertyName("findings")] public List<AiScopeFinding> Findings { get; init; } = [];
}

public static class ReqDownstreamPrompts
{
    public static string TicketSystem() =>
        $"""
        你是敏捷開發的技術負責人。依「已凍結的需求基準」拆解開發工單，只輸出 JSON：{"{"}"epics":[...]{"}"}，不要任何其他文字。
        規則（INVEST）：
        1. 每個 Epic 對應一組相關需求；每張工單須可獨立交付與驗收。
        2. story_points 為 1～{TicketPlanRules.MaxStoryPoints} 的整數；超過 {TicketPlanRules.MaxStoryPoints} 點必須拆成多張，依技術軌道分開。
        3. track 只能是：{string.Join("、", TicketPlanRules.Tracks)}。
        4. temp_id 全域唯一（Epic 用 E1、E2…；工單用 T1、T2…）；blocked_by_temp_ids 只能填其他工單的 temp_id，不可形成循環。
        5. requirement_item_codes 填此工單實作的需求條目代碼（例 FR-001），每張至少一個；不得新增基準沒有的功能。
        6. 標題與描述使用台灣繁體中文，描述寫驗收條件。
        欄位：epics[].temp_id、title、description、tickets[].temp_id、title、description、track、story_points、blocked_by_temp_ids、requirement_item_codes。
        """;

    public static string TicketUser(BaselineSnapshot b, BaselineDiff? diff = null)
    {
        var sb = new StringBuilder();
        sb.Append("專案：").AppendLine(b.Title);
        if (!string.IsNullOrWhiteSpace(b.Summary)) sb.Append("摘要：").AppendLine(b.Summary);
        if (diff is not null)
            sb.AppendLine("這是既有專案的需求變更：只針對下列新增或修改的條目拆解工單，未列出的條目已有工單，不可重複建立。修改的條目只拆解與原內容的差異工作，工單標題以「[變更] 」開頭。");
        var before = diff?.Items.Where(c => c.Before is { InScope: true }).ToDictionary(c => c.Code, c => c.Before, StringComparer.Ordinal);
        var scope = diff?.TicketScope(b).Items ?? b.Items.Where(i => i.InScope);
        sb.AppendLine(diff is null ? "=== 範圍內需求條目 ===" : "=== 新增或修改的需求條目 ===");
        foreach (var i in scope.Take(150))
        {
            sb.Append(i.Code).Append(" [").Append(i.Category).Append('/').Append(i.Moscow).Append("] ").Append(i.Title).Append("：").AppendLine(Short(i.Description, 300));
            if (before is not null && before.TryGetValue(i.Code, out var old) && old is not null)
                sb.Append("  （修改前）").Append(old.Title).Append("：").AppendLine(Short(old.Description, 300));
        }
        var oos = b.Items.Where(i => !i.InScope).Select(i => i.Title).ToList();
        if (oos.Count > 0) sb.Append("不在範圍內（不可開工單）：").AppendLine(string.Join("、", oos));
        return sb.ToString();
    }

    public static string ScopeSystem() =>
        """
        你是專案範疇管理顧問。比對「已凍結的需求基準」與一段新的對話／文字，找出可能的範疇蔓延（Scope Creep）。只輸出 JSON：{"findings":[...]}。
        每一筆 finding：
        - source_ref：原文方括號內的位置代碼（必須照抄，例如 seg12、txt3）。
        - verdict：WithinScope（基準已涵蓋）、OutOfScope（基準明確排除卻被要求）、NewRequirement（基準沒有的新功能或新規則）、Unclear。
        - matched_item_codes：相關的基準條目代碼。
        - confidence：1～5 的整數。
        - rationale：以台灣繁體中文說明判斷依據（引用基準條目代碼）。
        只回報有實質需求意涵的片段；寒暄、進度報告與既有範圍內的討論標 WithinScope 或不要輸出。
        """;

    public static string ScopeUser(BaselineSnapshot b, IReadOnlyList<SourceBlock> blocks)
    {
        var sb = new StringBuilder();
        sb.Append("基準文件：").Append(b.DocumentNo).Append(' ').AppendLine(b.Title);
        sb.AppendLine("=== 基準條目 ===");
        foreach (var i in b.Items.Take(200))
            sb.Append(i.Code).Append(" [").Append(i.Category).Append('/').Append(i.Moscow).Append("] ").Append(i.Title).Append("：").AppendLine(Short(i.Description, 200));
        sb.AppendLine("=== 待比對原文 ===");
        foreach (var block in blocks)
        {
            sb.Append('[').Append(block.Ref).Append("] ");
            if (!string.IsNullOrWhiteSpace(block.Speaker)) sb.Append('(').Append(block.Speaker).Append(") ");
            sb.AppendLine(block.Text);
        }
        return sb.ToString();
    }

    private static string Short(string s, int max) => (s.Length > max ? s[..max] : s).Replace('\n', ' ');
}
