using System.Text;
using SGS.Modules.REQ.Application.Rules;

namespace SGS.Modules.REQ.Application.Ai;

/// <summary>
/// AI 提示詞（神經層）：只負責雜訊過濾、六維度萃取、條目拆解與澄清題草擬。
/// 閾值判定、來源回查、防呆與寫入一律由符號層（C# 規則）執行，不交給模型。
/// </summary>
public static class ReqPrompts
{
    public static string ExtractionSystem()
    {
        var sb = new StringBuilder();
        sb.AppendLine("你是 TIC（檢驗、驗證、認證）與企業軟體專案的資深需求分析師。任務：從客戶訪談逐字稿或 RFP 文字中，萃取結構化需求。");
        sb.AppendLine("一律使用台灣繁體中文撰寫內容，只輸出符合指定 JSON 結構的物件，不要任何其他文字。");
        sb.AppendLine();
        sb.AppendLine("【零幻覺紅線】");
        sb.AppendLine("1. 只能根據原文，嚴禁補上原文未提及的業務規則、數字、系統或流程。");
        sb.AppendLine("2. 每個維度與條目的 source_ref 必須是原文方括號內的位置代碼（例如 seg12、p3、para5），多個以逗號分隔；找不到依據就不要輸出該條目。");
        sb.AppendLine("3. 維度未提及標 MISSING（values 為空陣列）；提及但定義模糊或互相矛盾標 AMBIGUOUS；只有明確陳述才標 CONFIRMED。");
        sb.AppendLine("4. 原文的寒暄、離題、重複與口誤一律忽略。");
        sb.AppendLine();
        sb.AppendLine("【六大維度與允許值（values 只能用下列代碼）】");
        foreach (var d in DimensionCatalog.Dimensions)
        {
            sb.Append("- ").Append(d.Key).Append('（').Append(d.Label).Append(d.MultiSelect ? "，可多選" : "，單選").Append("）：");
            sb.AppendLine(string.Join("、", d.Options.Select(o => $"{o.Code}={o.Label}")));
        }
        sb.AppendLine();
        sb.AppendLine("【條目】category：FR（功能）、NFR（非功能：效能、安全、可用性、法規…）、OutOfScope（客戶明確排除或本期不做）、Constraint（限制：預算、時程、既有系統、法規）。");
        sb.AppendLine("moscow：Must／Should／Could／Wont。title ≤ 60 字，description 寫清楚可驗收的內容。");
        sb.AppendLine("ambiguity_score（1–5）：1＝明確可驗收；2＝小細節待補；3＝範圍或規則不清；4＝多種解讀且影響報價；5＝僅有方向。");
        sb.AppendLine();
        sb.AppendLine("【蘇格拉底式情境選擇題】對 ambiguity_score ≥ 3 的條目（target=item，item_index 為 items 陣列索引）以及 MISSING／AMBIGUOUS 的維度（target=維度代碼），各出一題情境選擇題：");
        sb.AppendLine("- option_a_strict：法規／合規最嚴格的做法（risk 寫成本與缺點）。");
        sb.AppendLine("- option_b_flexible：日常作業最簡便的做法（risk 寫合規或法律風險）。");
        sb.AppendLine("- option_c_recommended：漸進式折衷建議。");
        sb.AppendLine("- default_quote_assumption：客戶未回覆前的預設報價假設（鎖定報價邊界，必填）。");
        sb.AppendLine("題目聚焦領域實務模糊地帶，例如：數據修改稽核軌跡、主管請假代理簽核、儀器斷線補登、跨區／跨實驗室資料隔離、報告保存年限。");
        sb.AppendLine();
        sb.AppendLine("summary：100–300 字的需求摘要。");
        return sb.ToString();
    }

    /// <summary>使用者訊息：來源區塊以 <c>[ref] (說話者) 文字</c> 列出。</summary>
    public static string ExtractionUser(string title, string sourceKind, IReadOnlyList<SourceBlock> blocks, int part, int totalParts)
    {
        var sb = new StringBuilder();
        sb.Append("專案：").AppendLine(title);
        sb.Append("來源：").Append(sourceKind);
        if (totalParts > 1) sb.Append("（第 ").Append(part).Append('／').Append(totalParts).Append(" 段，只萃取本段內容）");
        sb.AppendLine();
        sb.AppendLine("=== 原文開始 ===");
        foreach (var b in blocks)
        {
            sb.Append('[').Append(b.Ref).Append("] ");
            if (!string.IsNullOrWhiteSpace(b.Speaker)) sb.Append('(').Append(b.Speaker).Append(") ");
            sb.AppendLine(b.Text);
        }
        sb.AppendLine("=== 原文結束 ===");
        return sb.ToString();
    }
}
