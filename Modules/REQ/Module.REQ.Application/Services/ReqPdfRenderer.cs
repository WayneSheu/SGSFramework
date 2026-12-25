using System.Text.Json;
using System.Text.Json.Nodes;
using QuestPDF;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Application.Rules;

namespace SGS.Modules.REQ.Application.Services;

/// <summary>
/// REQ PDF（QuestPDF，A4）：
/// <list type="bullet">
/// <item>凍結基準 PDF：一律由基準的 Canonical 內容產生（不是由目前文件），頁尾印 SHA-256，附會簽軌跡。</item>
/// <item>客戶澄清確認單：每題列出 A／B／C 方案與勾選框、預設報價假設，供客戶書面簽回。</item>
/// </list>
/// 字型 Noto Sans TC（子集化），微軟正黑體為後備。
/// </summary>
public static class ReqPdfRenderer
{
    private const string FontFamily = "Noto Sans TC";
    private const string FallbackFontFamily = "Microsoft JhengHei";
    private static readonly TimeSpan Taipei = TimeSpan.FromHours(8);
    private static readonly string Accent = Colors.Blue.Darken3;
    private static readonly string Grid = Colors.Grey.Lighten2;

    static ReqPdfRenderer()
    {
        Settings.CheckIfAllTextGlyphsAreAvailable = false;
    }

    public static byte[] RenderBaseline(BaselineDto baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        var payload = JsonNode.Parse(baseline.CanonicalPayloadJson) as JsonObject ?? [];
        var approvals = JsonSerializer.Deserialize<List<BaselineApproval>>(baseline.ApprovalsJson, ReqJson.Options) ?? [];
        var h = baseline.Header;
        var frozenAt = h.FrozenAtUtc.ToOffset(Taipei).ToString("yyyy-MM-dd HH:mm");

        return Document.Create(container => container.Page(page =>
        {
            Setup(page);
            page.Header().Column(col =>
            {
                col.Item().Text("需求基準（凍結版）").FontSize(20).Bold().FontColor(Accent);
                col.Item().PaddingTop(4).Text($"{baseline.DocumentNo}　{baseline.Title}").FontSize(12).SemiBold();
                col.Item().Text($"基準版本 v{h.BaselineVersion}（文件修訂 {h.DocumentRevision}）　凍結時間 {frozenAt}（台灣時間）　凍結者 {h.FrozenBy}")
                    .FontSize(9).FontColor(Colors.Grey.Darken1);
                col.Item().PaddingTop(6).LineHorizontal(1).LineColor(Accent);
            });

            page.Content().PaddingVertical(10).Column(col =>
            {
                col.Spacing(10);
                if (Str(payload, "customer") is { } customer) col.Item().Text($"客戶：{customer}");
                if (Str(payload, "summary") is { } summary)
                {
                    Section(col, "一、需求摘要");
                    col.Item().Text(summary);
                }

                Section(col, "二、六大架構維度");
                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(c => { c.RelativeColumn(2); c.RelativeColumn(1); c.RelativeColumn(3); c.RelativeColumn(2); });
                    table.Header(hd => { Head(hd.Cell(), "維度"); Head(hd.Cell(), "狀態"); Head(hd.Cell(), "內容"); Head(hd.Cell(), "來源"); });
                    var dims = payload["dimensions"] as JsonObject;
                    foreach (var def in DimensionCatalog.Dimensions)
                    {
                        var d = dims?[def.Key] as JsonObject;
                        var values = (d?["values"] as JsonArray)?.Select(v => v?.GetValue<string>() ?? string.Empty)
                            .Select(code => def.Options.FirstOrDefault(o => o.Code == code)?.Label ?? code).ToList() ?? [];
                        Cell(table, def.Label);
                        Cell(table, StateText(Str(d, "state")));
                        Cell(table, values.Count == 0 ? "—" : string.Join("、", values));
                        Cell(table, Str(d, "source_ref") ?? "—");
                    }
                });

                Section(col, "三、需求條目");
                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(c => { c.ConstantColumn(58); c.ConstantColumn(44); c.RelativeColumn(5); c.ConstantColumn(34); c.ConstantColumn(56); });
                    table.Header(hd => { Head(hd.Cell(), "編號"); Head(hd.Cell(), "優先"); Head(hd.Cell(), "需求"); Head(hd.Cell(), "模糊"); Head(hd.Cell(), "PERT 人天"); });
                    foreach (var item in (payload["items"] as JsonArray ?? []).OfType<JsonObject>())
                    {
                        Cell(table, Str(item, "item_code") ?? string.Empty);
                        Cell(table, Str(item, "moscow") ?? string.Empty);
                        table.Cell().BorderBottom(0.5f).BorderColor(Grid).Padding(3).Column(c =>
                        {
                            c.Item().Text(Str(item, "title") ?? string.Empty).SemiBold();
                            c.Item().Text(Str(item, "description") ?? string.Empty).FontSize(8.5f);
                            if (Str(item, "source_ref") is { } src) c.Item().Text($"來源：{src}").FontSize(7.5f).FontColor(Colors.Grey.Darken1);
                        });
                        Cell(table, item["ambiguity_score"]?.ToString() ?? string.Empty);
                        var pert = item["pert"] as JsonObject;
                        Cell(table, pert is null ? "—" : $"{pert["o"]}/{pert["m"]}/{pert["p"]}");
                    }
                });

                var clarifications = (payload["clarifications"] as JsonArray ?? []).OfType<JsonObject>().ToList();
                if (clarifications.Count > 0)
                {
                    Section(col, "四、澄清決議與報價假設");
                    foreach (var c in clarifications)
                    {
                        col.Item().Column(cc =>
                        {
                            cc.Item().Text($"【{TargetText(c)}】{Str(c, "question")}").SemiBold();
                            var selected = Str(c, "selected_option");
                            var reply = Str(c, "client_reply");
                            var decision = selected is null ? null : $"選擇方案 {selected.ToUpperInvariant()}：{Str(c["options"]?[selected] as JsonObject, "title")}";
                            cc.Item().Text($"決議：{decision ?? (Str(c, "status") == "AcceptedAsAssumption" ? "以預設報價假設接受" : "—")}");
                            if (reply is not null) cc.Item().Text($"客戶回覆：{reply}").FontSize(8.5f);
                            cc.Item().Text($"報價假設：{Str(c, "default_quote_assumption")}").FontSize(8.5f).FontColor(Colors.Grey.Darken2);
                        });
                    }
                }

                Section(col, "五、會簽紀錄");
                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(c => { c.RelativeColumn(2); c.RelativeColumn(2); c.RelativeColumn(2); c.RelativeColumn(4); });
                    table.Header(hd => { Head(hd.Cell(), "角色"); Head(hd.Cell(), "簽核人"); Head(hd.Cell(), "時間"); Head(hd.Cell(), "意見"); });
                    foreach (var a in approvals)
                    {
                        Cell(table, RoleText(a.Role));
                        Cell(table, a.UserName);
                        Cell(table, a.DecidedAtUtc?.ToOffset(Taipei).ToString("yyyy-MM-dd HH:mm") ?? "—");
                        Cell(table, a.Comment ?? string.Empty);
                    }
                });
            });

            page.Footer().Column(col =>
            {
                col.Item().LineHorizontal(0.5f).LineColor(Grid);
                col.Item().PaddingTop(3).Text($"SHA-256：{h.Sha256Hash}").FontSize(7.5f).FontColor(Colors.Grey.Darken2);
                col.Item().Row(row =>
                {
                    row.RelativeItem().Text("本文件內容以 Canonical JSON 計算雜湊，可於系統「驗章」重算比對。").FontSize(7).FontColor(Colors.Grey.Darken1);
                    row.ConstantItem(80).AlignRight().Text(t =>
                    {
                        t.DefaultTextStyle(s => s.FontSize(8));
                        t.CurrentPageNumber();
                        t.Span(" / ");
                        t.TotalPages();
                    });
                });
            });
        })).GeneratePdf();
    }

    /// <summary>客戶澄清確認單：只列尚未決議（Open）或全部題目（<paramref name="openOnly"/>）。</summary>
    public static byte[] RenderChecklist(DocumentDto doc, bool openOnly, DateTimeOffset generatedAt)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var questions = doc.Clarifications.Where(c => !openOnly || c.ResolutionStatus == Infrastructure.Entities.ClarificationStatus.Open).ToList();

        return Document.Create(container => container.Page(page =>
        {
            Setup(page);
            page.Header().Column(col =>
            {
                col.Item().Text("需求澄清確認單").FontSize(20).Bold().FontColor(Accent);
                col.Item().PaddingTop(4).Text($"{doc.DocumentNo}　{doc.Title}").FontSize(12).SemiBold();
                col.Item().Text($"客戶：{doc.CustomerName ?? "＿＿＿＿＿＿"}　產出時間：{generatedAt.ToOffset(Taipei):yyyy-MM-dd HH:mm}（台灣時間）")
                    .FontSize(9).FontColor(Colors.Grey.Darken1);
                col.Item().PaddingTop(4).Text("請於每題勾選一個方案或填寫說明；未回覆的題目將依「預設報價假設」估算報價範圍。").FontSize(9);
                col.Item().PaddingTop(6).LineHorizontal(1).LineColor(Accent);
            });

            page.Content().PaddingVertical(10).Column(col =>
            {
                col.Spacing(12);
                if (questions.Count == 0) col.Item().Text("目前沒有待確認的問題。");
                var n = 0;
                foreach (var q in questions)
                {
                    n++;
                    col.Item().ShowEntire().Border(0.5f).BorderColor(Grid).Padding(8).Column(c =>
                    {
                        c.Spacing(4);
                        c.Item().Text($"Q{n}【{(q.ItemCode ?? DimensionCatalog.Find(q.TargetDimension)?.Label ?? q.TargetDimension)}】{q.QuestionText}").SemiBold();
                        Option(c, "A", "嚴格合規", q.Options.A, q.SelectedOption == "a");
                        Option(c, "B", "簡便作業", q.Options.B, q.SelectedOption == "b");
                        Option(c, "C", "建議折衷", q.Options.C, q.SelectedOption == "c");
                        c.Item().Text($"☐ 其他說明：{q.ClientReply ?? "＿＿＿＿＿＿＿＿＿＿＿＿＿＿＿＿＿＿＿＿"}").FontSize(9);
                        c.Item().Text($"預設報價假設：{q.DefaultQuoteAssumption}").FontSize(8.5f).FontColor(Colors.Grey.Darken2);
                    });
                }

                col.Item().PaddingTop(16).Row(row =>
                {
                    row.RelativeItem().Text("客戶簽章：＿＿＿＿＿＿＿＿＿＿");
                    row.RelativeItem().Text("日期：＿＿＿＿年＿＿月＿＿日");
                });
            });

            page.Footer().AlignRight().Text(t =>
            {
                t.DefaultTextStyle(s => s.FontSize(8));
                t.CurrentPageNumber();
                t.Span(" / ");
                t.TotalPages();
            });
        })).GeneratePdf();
    }

    private static void Option(ColumnDescriptor c, string code, string label, ScenarioOption o, bool selected)
    {
        c.Item().Text(t =>
        {
            t.Span($"{(selected ? "☑" : "☐")} 方案 {code}（{label}）：").SemiBold();
            t.Span(o.Title);
            if (!string.IsNullOrWhiteSpace(o.Detail)) t.Span($"　{o.Detail}").FontSize(8.5f);
            if (!string.IsNullOrWhiteSpace(o.Risk)) t.Span($"　風險：{o.Risk}").FontSize(8.5f).FontColor(Colors.Red.Darken2);
        });
    }

    private static void Setup(PageDescriptor page)
    {
        page.Size(PageSizes.A4);
        page.Margin(1.8f, Unit.Centimetre);
        page.DefaultTextStyle(x => x.FontFamily(FontFamily).Fallback(y => y.FontFamily(FallbackFontFamily)).FontSize(9.5f).FontColor(Colors.Grey.Darken4));
    }

    private static void Section(ColumnDescriptor col, string title) =>
        col.Item().PaddingTop(4).Text(title).FontSize(12).Bold().FontColor(Accent);

    private static void Head(IContainer cell, string text) =>
        cell.Background(Colors.Grey.Lighten3).Padding(3).Text(text).SemiBold().FontSize(9);

    private static void Cell(TableDescriptor table, string text) =>
        table.Cell().BorderBottom(0.5f).BorderColor(Grid).Padding(3).Text(text).FontSize(9);

    private static string? Str(JsonObject? node, string key) =>
        node?[key] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;

    private static string StateText(string? state) => state switch
    {
        "Confirmed" => "已確認",
        "Ambiguous" => "模糊",
        _ => "未提及"
    };

    private static string RoleText(string role) => role switch
    {
        "ProjectManager" => "PM",
        "Architect" => "架構師",
        "Engineering" => "研發代表",
        _ => role
    };

    private static string TargetText(JsonObject c) =>
        Str(c, "item_code") ?? DimensionCatalog.Find(Str(c, "target") ?? string.Empty)?.Label ?? Str(c, "target") ?? string.Empty;
}
