using System.Text;
using SGS.Modules.REQ.Application.Ai;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Infrastructure.Entities;

namespace SGS.Modules.REQ.Application.Rules;

/// <summary>萃取後的條目草稿（尚未寫入資料庫）。</summary>
public sealed record ItemDraft(RequirementCategory Category, MoscowPriority Moscow, string Title, string Description, byte AmbiguityScore, string? SourceRef);

/// <summary>澄清題草稿：<see cref="ItemIndex"/> 對應 <see cref="ExtractionResult.Items"/> 索引。</summary>
public sealed record ClarificationDraft(string Target, int? ItemIndex, string Question, ScenarioOptions Options, string DefaultQuoteAssumption);

/// <summary>符號層整併後的萃取結果。<see cref="Notes"/> 為給使用者的處理說明（被剔除／降級的數量）。</summary>
public sealed record ExtractionResult(
    RequirementDimensions Dimensions,
    string? Summary,
    IReadOnlyList<ItemDraft> Items,
    IReadOnlyList<ClarificationDraft> Clarifications,
    IReadOnlyList<string> Notes);

/// <summary>
/// 分段萃取的確定性整併與防幻覺（純函式）：不再呼叫模型做 Reduce，避免二次推論引入新內容。
/// <list type="bullet">
/// <item>維度：各段 Confirmed 一致者採用；不同段落確認了互斥值 → Ambiguous；只有 Ambiguous → Ambiguous；皆未提及 → Missing。</item>
/// <item>條目：來源位置無法回查者剔除（無依據即幻覺）；部分可回查者保留可回查部分；同標題合併；模糊度夾在 1–5。</item>
/// <item>澄清題：模型漏出的（模糊度 ≥ 3 的條目、Missing／Ambiguous 維度）由規則補上通用題，確保紅線一定成立。</item>
/// </list>
/// </summary>
public static class ExtractionMergeRules
{
    public const int MaxItems = 300;
    public const int MaxClarifications = 120;

    /// <summary>把來源區塊切成不超過 <paramref name="maxChars"/> 的分段（以區塊為單位，不切斷句子）。</summary>
    public static IReadOnlyList<IReadOnlyList<SourceBlock>> Chunk(IReadOnlyList<SourceBlock> blocks, int maxChars)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        var chunks = new List<IReadOnlyList<SourceBlock>>();
        var current = new List<SourceBlock>();
        var size = 0;
        foreach (var b in blocks)
        {
            var text = b.Text.Length > maxChars ? b.Text[..maxChars] : b.Text;
            var block = text.Length == b.Text.Length ? b : b with { Text = text };
            var len = block.Text.Length + block.Ref.Length + 4;
            if (current.Count > 0 && size + len > maxChars)
            {
                chunks.Add(current);
                current = [];
                size = 0;
            }
            current.Add(block);
            size += len;
        }
        if (current.Count > 0) chunks.Add(current);
        return chunks;
    }

    public static ExtractionResult Merge(IReadOnlyList<AiExtractionOutput> outputs, IReadOnlySet<string> knownRefs)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        ArgumentNullException.ThrowIfNull(knownRefs);
        var notes = new List<string>();

        // ---------- 維度 ----------
        var dims = new RequirementDimensions();
        foreach (var key in DimensionCatalog.Keys)
        {
            var candidates = outputs.Select(o => o.Dimensions.All().First(d => d.Key == key).Value).ToList();
            dims = dims.With(key, MergeDimension(key, candidates));
        }
        dims = DimensionRules.Normalize(dims, knownRefs);

        // ---------- 條目 ----------
        var items = new List<ItemDraft>();
        var indexMap = new Dictionary<(int Output, int Item), int>();
        int dropped = 0, partial = 0;
        for (var o = 0; o < outputs.Count; o++)
        {
            for (var i = 0; i < outputs[o].Items.Count; i++)
            {
                var raw = outputs[o].Items[i];
                var title = Clean(raw.Title, ItemRules.MaxTitle);
                var description = Clean(string.IsNullOrWhiteSpace(raw.Description) ? raw.Title : raw.Description, ItemRules.MaxDescription);
                if (title.Length == 0) { dropped++; continue; }

                var (refs, allValid) = FilterRefs(raw.SourceRef, knownRefs);
                if (refs is null) { dropped++; continue; }
                if (!allValid) partial++;

                var draft = new ItemDraft(
                    ParseCategory(raw.Category), ParseMoscow(raw.Moscow), title, description,
                    (byte)Math.Clamp(raw.AmbiguityScore, 1, 5), refs);

                var existing = items.FindIndex(x => NormalizeTitle(x.Title) == NormalizeTitle(draft.Title) && x.Category == draft.Category);
                if (existing >= 0)
                {
                    // 同一需求出現在多段：合併來源、取較高模糊度與較高優先級
                    var e = items[existing];
                    items[existing] = e with
                    {
                        SourceRef = JoinRefs(e.SourceRef, draft.SourceRef),
                        AmbiguityScore = Math.Max(e.AmbiguityScore, draft.AmbiguityScore),
                        Moscow = (MoscowPriority)Math.Min((int)e.Moscow, (int)draft.Moscow)
                    };
                    indexMap[(o, i)] = existing;
                    continue;
                }
                if (items.Count >= MaxItems) { dropped++; continue; }
                indexMap[(o, i)] = items.Count;
                items.Add(draft);
            }
        }
        if (dropped > 0) notes.Add($"已剔除 {dropped} 筆無法回查來源或內容不完整的 AI 條目（防幻覺）。");
        if (partial > 0) notes.Add($"{partial} 筆條目的部分來源位置不存在，已只保留可回查的部分。");

        // ---------- 澄清題 ----------
        var clarifications = new List<ClarificationDraft>();
        for (var o = 0; o < outputs.Count; o++)
        {
            foreach (var c in outputs[o].Clarifications)
            {
                if (clarifications.Count >= MaxClarifications) break;
                var question = Clean(c.Question, ClarificationRules.MaxQuestion);
                if (question.Length == 0) continue;
                int? itemIndex = null;
                string target;
                if (c.Target == "item")
                {
                    if (c.ItemIndex is not { } idx || !indexMap.TryGetValue((o, idx), out var mapped)) continue;
                    itemIndex = mapped;
                    target = "item";
                }
                else if (DimensionCatalog.Keys.Contains(c.Target))
                {
                    target = c.Target;
                }
                else continue;

                if (clarifications.Any(x => x.Target == target && x.ItemIndex == itemIndex)) continue;

                var assumption = Clean(c.DefaultQuoteAssumption, ClarificationRules.MaxAssumption);
                clarifications.Add(new ClarificationDraft(target, itemIndex, question,
                    new ScenarioOptions(ToOption(c.OptionAStrict, "嚴格合規方案"), ToOption(c.OptionBFlexible, "簡便作業方案"), ToOption(c.OptionCRecommended, "漸進折衷方案")),
                    assumption.Length > 0 ? assumption : "以最小可行範圍報價，額外需求另行變更。"));
            }
        }

        // 規則補題：模糊度 ≥ 3 的條目、Missing／Ambiguous 維度一定要有澄清題
        var added = 0;
        for (var i = 0; i < items.Count; i++)
        {
            if (!ClarificationRules.NeedsClarification(items[i].AmbiguityScore)) continue;
            if (clarifications.Any(c => c.ItemIndex == i)) continue;
            clarifications.Add(GenericItemQuestion(i, items[i]));
            added++;
        }
        foreach (var (key, value) in dims.All())
        {
            if (value.State == DimensionState.Confirmed || clarifications.Any(c => c.Target == key)) continue;
            clarifications.Add(GenericDimensionQuestion(key, value.State));
            added++;
        }
        if (added > 0) notes.Add($"已依規則補上 {added} 題通用澄清題（模糊度 ≥ {ClarificationRules.Threshold} 或維度未確認）。");

        var summary = outputs.Select(o => o.Summary).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).ToList();
        var mergedSummary = summary.Count == 0 ? null : Clean(string.Join("\n", summary), 2000);

        return new ExtractionResult(dims, mergedSummary, items, clarifications, notes);
    }

    private static DimensionValue MergeDimension(string key, IReadOnlyList<AiDimension> candidates)
    {
        var confirmed = candidates.Where(c => ParseState(c.State) == DimensionState.Confirmed && c.Values.Count > 0).ToList();
        var ambiguous = candidates.Where(c => ParseState(c.State) == DimensionState.Ambiguous).ToList();
        var multi = DimensionCatalog.Find(key)?.MultiSelect == true;

        if (confirmed.Count > 0)
        {
            var values = confirmed.SelectMany(c => c.Values).Select(v => v.Trim()).Distinct(StringComparer.Ordinal).ToList();
            var refs = string.Join(',', confirmed.Select(c => c.SourceRef).Where(r => !string.IsNullOrWhiteSpace(r)));
            if (!multi && values.Count > 1)
                return new DimensionValue { Values = values, State = DimensionState.Ambiguous, SourceRef = refs, Note = "不同段落確認了互斥的選項" };
            return new DimensionValue { Values = values, State = DimensionState.Confirmed, SourceRef = refs, Note = confirmed[0].Note };
        }
        if (ambiguous.Count > 0)
        {
            var values = ambiguous.SelectMany(c => c.Values).Select(v => v.Trim()).Distinct(StringComparer.Ordinal).ToList();
            var refs = string.Join(',', ambiguous.Select(c => c.SourceRef).Where(r => !string.IsNullOrWhiteSpace(r)));
            return new DimensionValue { Values = values, State = DimensionState.Ambiguous, SourceRef = refs.Length == 0 ? null : refs, Note = ambiguous[0].Note };
        }
        return DimensionValue.Missing;
    }

    /// <summary>保留可回查的來源；完全無法回查回傳 null（條目應剔除）。</summary>
    public static (string? Refs, bool AllValid) FilterRefs(string? sourceRef, IReadOnlySet<string> knownRefs)
    {
        if (string.IsNullOrWhiteSpace(sourceRef)) return (null, false);
        var all = sourceRef.Split([',', '、', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(r => r.Trim('[', ']')).ToList();
        var valid = all.Where(knownRefs.Contains).Distinct(StringComparer.Ordinal).ToList();
        if (valid.Count == 0) return (null, false);
        var joined = string.Join(',', valid);
        while (joined.Length > 128 && valid.Count > 1)
        {
            valid.RemoveAt(valid.Count - 1);
            joined = string.Join(',', valid);
        }
        return (joined, valid.Count == all.Count);
    }

    public static RequirementCategory ParseCategory(string? s) => s?.Trim().ToUpperInvariant() switch
    {
        "NFR" => RequirementCategory.NFR,
        "OUTOFSCOPE" or "OUT_OF_SCOPE" or "OOS" => RequirementCategory.OutOfScope,
        "CONSTRAINT" or "CON" => RequirementCategory.Constraint,
        _ => RequirementCategory.FR
    };

    public static MoscowPriority ParseMoscow(string? s) => s?.Trim().ToUpperInvariant() switch
    {
        "MUST" => MoscowPriority.Must,
        "COULD" => MoscowPriority.Could,
        "WONT" or "WON'T" or "WON’T" => MoscowPriority.Wont,
        _ => MoscowPriority.Should
    };

    public static DimensionState ParseState(string? s) => s?.Trim().ToUpperInvariant() switch
    {
        "CONFIRMED" => DimensionState.Confirmed,
        "AMBIGUOUS" => DimensionState.Ambiguous,
        _ => DimensionState.Missing
    };

    private static ClarificationDraft GenericItemQuestion(int index, ItemDraft item) => new(
        "item", index,
        Clean($"「{item.Title}」的範圍與驗收標準尚不明確，請問貴單位期望的做法是？", ClarificationRules.MaxQuestion),
        new ScenarioOptions(
            new ScenarioOption("完整合規實作", "依最嚴格的法規與稽核要求完整實作，含完整稽核軌跡與覆核。", "成本與時程最高"),
            new ScenarioOption("最小可行實作", "只實作日常作業必要的最小功能。", "可能不符稽核或法規要求"),
            new ScenarioOption("分階段實作（建議）", "第一階段交付核心功能並保留擴充點，第二階段依實際使用補強。", null)),
        "以最小可行範圍報價，超出部分以需求變更處理。");

    private static ClarificationDraft GenericDimensionQuestion(string key, DimensionState state)
    {
        var def = DimensionCatalog.Find(key);
        var label = def?.Label ?? key;
        var options = def?.Options ?? [];
        string Opt(int i) => i < options.Count ? options[i].Label : "其他";
        var verb = state == DimensionState.Missing ? "訪談中尚未提及" : "訪談中的描述不夠明確";
        return new ClarificationDraft(key, null,
            $"「{label}」{verb}，請問系統應採用哪一種？",
            new ScenarioOptions(
                new ScenarioOption(Opt(0), $"採用「{Opt(0)}」。", null),
                new ScenarioOption(Opt(1), $"採用「{Opt(1)}」。", null),
                new ScenarioOption(Opt(2), $"採用「{Opt(2)}」。", null)),
            $"未回覆前，以「{Opt(Math.Min(1, Math.Max(0, options.Count - 1)))}」作為報價假設。");
    }

    private static ScenarioOption ToOption(AiOption? o, string fallbackTitle) =>
        new(Clean(o?.Title, 200) is { Length: > 0 } t ? t : fallbackTitle, Clean(o?.Detail, ClarificationRules.MaxOptionText), o?.Risk is null ? null : Clean(o.Risk, ClarificationRules.MaxOptionText));

    private static string JoinRefs(string? a, string? b)
    {
        var refs = $"{a},{b}".Split(',', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToList();
        var joined = string.Join(',', refs);
        while (joined.Length > 128 && refs.Count > 1) { refs.RemoveAt(refs.Count - 1); joined = string.Join(',', refs); }
        return joined;
    }

    private static string NormalizeTitle(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s.Normalize(NormalizationForm.FormKC))
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    private static string Clean(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return string.Empty;
        var t = s.Trim().Replace("\0", string.Empty, StringComparison.Ordinal);
        return t.Length <= max ? t : t[..max];
    }
}
