using System.Text;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Infrastructure.Entities;

namespace SGS.Modules.REQ.Application.Ai;

/// <summary>Mermaid 圖表、HTML 原型與自我修正的提示詞。只送需求條目與摘要，不送原始逐字稿。</summary>
public static class ReqArtifactPrompts
{
    public static string DiagramSystem() =>
        """
        你是軟體架構師。依需求文件輸出一張 Mermaid 圖，只輸出 Mermaid 原始碼（可用 ```mermaid 圍欄），不要任何說明。
        規則：
        1. 節點文字使用台灣繁體中文，含空白或標點時以雙引號包住，例如 A["檢驗報告產生"]。
        2. 節點 Id 只用英數字與底線。
        3. 不可使用 click、href、%%{init} 指令或 HTML 標籤。
        4. 只畫需求文件中有的功能與流程，不可自行增加。
        """;

    public static string DiagramUser(DocumentDto doc, string diagramType)
    {
        var sb = new StringBuilder();
        sb.Append("圖表類型：").AppendLine(diagramType switch
        {
            "sequenceDiagram" => "sequenceDiagram（主要使用情境的系統互動）",
            "erDiagram" => "erDiagram（核心資料實體與關聯）",
            _ => "flowchart TD（主要業務流程，含判斷與例外分支）"
        });
        AppendDocument(sb, doc);
        return sb.ToString();
    }

    public static string PrototypeSystem() =>
        """
        你是 UI 原型設計師。依需求文件產出單一 HTML 檔的可點擊原型，只輸出 HTML（可用 ```html 圍欄），不要任何說明。
        規則：
        1. 所有 CSS 與 JavaScript 必須內嵌；不可引用任何外部資源（CDN、字型、圖片網址、API）。
        2. 不可使用 fetch、XMLHttpRequest、WebSocket、localStorage、cookie、表單送出（action）。
        3. 介面文字使用台灣繁體中文；以假資料呈現清單、表單與主要操作流程，切換畫面用 JavaScript 顯示／隱藏區塊。
        4. 只呈現需求文件中的功能（Must／Should 優先），不可自行增加功能。
        """;

    public static string PrototypeUser(DocumentDto doc)
    {
        var sb = new StringBuilder();
        AppendDocument(sb, doc);
        return sb.ToString();
    }

    public static string MermaidSelfCorrect(string source, string error)
    {
        var sb = new StringBuilder();
        sb.AppendLine("以下 Mermaid 原始碼在 mermaid.parse 時發生語法錯誤。請只修正語法，保留原本的節點與意義，只輸出修正後的 Mermaid 原始碼。");
        sb.AppendLine("=== 錯誤訊息 ===");
        sb.AppendLine(error.Length > 1000 ? error[..1000] : error);
        sb.AppendLine("=== 原始碼 ===");
        sb.AppendLine(source);
        return sb.ToString();
    }

    private static void AppendDocument(StringBuilder sb, DocumentDto doc)
    {
        sb.Append("專案：").AppendLine(doc.Title);
        if (!string.IsNullOrWhiteSpace(doc.Summary)) sb.Append("摘要：").AppendLine(doc.Summary);
        sb.AppendLine("=== 需求條目 ===");
        foreach (var i in doc.Items.Where(i => i.Category != RequirementCategory.OutOfScope && i.MoscowPriority != MoscowPriority.Wont).OrderBy(i => i.SortOrder).Take(120))
        {
            sb.Append(i.ItemCode).Append(" [").Append(i.Category).Append('/').Append(i.MoscowPriority).Append("] ").Append(i.Title);
            var desc = i.Description.Length > 300 ? i.Description[..300] : i.Description;
            sb.Append("：").AppendLine(desc.Replace('\n', ' '));
        }
        var oos = doc.Items.Where(i => i.Category == RequirementCategory.OutOfScope).Select(i => i.Title).ToList();
        if (oos.Count > 0) sb.Append("不在範圍內（不要畫出）：").AppendLine(string.Join("、", oos));
    }
}
