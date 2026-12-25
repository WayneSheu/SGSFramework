using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using SGS.Modules.ORG.Application.Reports.Dtos;

namespace SGS.Modules.ORG.Application.Reports.Generators
{
    /// <summary>
    /// ME 實驗室報表範例：單份報告摘要 PDF（一頁）。內容為範例資料，用來示範「逐筆下載」與下載稽核。
    /// 字型：Noto Sans TC 可被子集化（PDF 僅數百 KB），微軟正黑體（TTC）整檔嵌入（十幾 MB），只作後備。
    /// </summary>
    public static class MeReportPdfGenerator
    {
        private const string PrimaryFontFamily = "Noto Sans TC";
        private const string FallbackFontFamily = "Microsoft JhengHei";

        public static string StatusText(string status) => status switch
        {
            "Draft" => "草稿",
            "Reviewing" => "審核中",
            "Published" => "已發行",
            _ => status
        };

        public static byte[] Generate(MeReportItemDto report, string operatorName, string generatedAt)
        {
            ArgumentNullException.ThrowIfNull(report);

            return Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.Margin(1.5f, Unit.Centimetre);
                    page.DefaultTextStyle(x => x.FontFamily(PrimaryFontFamily).Fallback(y => y.FontFamily(FallbackFontFamily)).FontSize(10));

                    page.Header().Column(col =>
                    {
                        col.Item().Text(report.Title).FontSize(16).SemiBold();
                        col.Item().PaddingTop(2).Text($"報告編號：{report.ReportNo}").FontColor(Colors.Grey.Darken1);
                    });

                    page.Content().PaddingVertical(14).Column(col =>
                    {
                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(c =>
                            {
                                c.ConstantColumn(110);
                                c.RelativeColumn();
                            });

                            void Row(string label, string value)
                            {
                                table.Cell().Background(Colors.Grey.Lighten3).Padding(6).Text(label).SemiBold();
                                table.Cell().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten1).Padding(6).Text(value);
                            }

                            Row("報告類別", $"{report.CategoryName}（{report.CategoryCode}）");
                            Row("實驗室", report.LabCode);
                            Row("狀態", StatusText(report.Status));
                            Row("報告日期", report.ReportDate.ToString("yyyy-MM-dd"));
                            Row("承辦人", report.Analyst);
                        });

                        col.Item().PaddingTop(18).Text("本份報告為 ME 實驗室報表範例資料，僅供展示動態規則與下載流程，內容不具實際檢測效力。")
                            .FontColor(Colors.Grey.Darken1).FontSize(9);
                    });

                    page.Footer().Row(row =>
                    {
                        row.RelativeItem().Text($"下載者：{operatorName}　{generatedAt}").FontSize(8).FontColor(Colors.Grey.Darken1);
                        row.RelativeItem().AlignRight().Text(text =>
                        {
                            text.DefaultTextStyle(x => x.FontSize(8).FontColor(Colors.Grey.Darken1));
                            text.Span("第 "); text.CurrentPageNumber(); text.Span(" 頁 / 共 "); text.TotalPages(); text.Span(" 頁");
                        });
                    });
                });
            }).GeneratePdf();
        }
    }
}
