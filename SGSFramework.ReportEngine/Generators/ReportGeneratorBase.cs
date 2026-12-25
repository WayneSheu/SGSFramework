using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using SGSFramework.ReportEngine.Abstractions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SGSFramework.ReportEngine.Generators
{
    public abstract class ReportGeneratorBase<TReportData> where TReportData : IReportData
    {
        private TReportData? _reportData;

        /// <summary>已設定的報表資料；尚未呼叫 <see cref="SetReportData"/> 時拋出例外。</summary>
        protected TReportData ReportData => _reportData ?? throw new InvalidOperationException("尚未設定報表資料。");

        /// <summary>報表預設中文字型（可子集化，檔案小）。部署主機需安裝 Noto Sans TC，否則退回後備字型。</summary>
        protected const string PrimaryFontFamily = "Noto Sans TC";

        /// <summary>後備字型：主機沒有主要字型時使用（整檔嵌入，PDF 會很大）。</summary>
        protected const string FallbackFontFamily = "Microsoft JhengHei";

        // 通用顏色定義
        protected static readonly string Color_Grid_Grey = "#BFBFBF";
        protected static readonly string Color_Text_White = "#FFFFFF";

        public void SetReportData(TReportData data) => _reportData = data;

        public byte[] GeneratePdf()
        {
            _ = ReportData; // 驗證已設定報表資料

            //QuestPDF.Settings.License = LicenseType.Community;

            return Document.Create(container =>
            {
                container.Page(page =>
                {
                    // 由子類別決定紙張方向
                    ConfigurePage(page);

                    // 統一的頁首 (可被子類別 override)
                    page.Header().Element(ComposeHeader);

                    // 抽象方法：由子類別實作核心內容
                    page.Content().PaddingVertical(5).Element(ComposeContent);

                    // 統一的頁尾
                    page.Footer().AlignCenter().Text(text =>
                    {
                        text.Span("第 "); text.CurrentPageNumber(); text.Span(" 頁 / 共 "); text.TotalPages(); text.Span(" 頁");
                    });
                });
            }).GeneratePdf();
        }

        // 預設配置，子類別可視需求覆寫
        protected virtual void ConfigurePage(PageDescriptor page)
        {
            page.Size(PageSizes.A4);
            page.Margin(0.5f, Unit.Centimetre);
            // Noto Sans TC 會被子集化嵌入（PDF 僅數十 KB）；微軟正黑體為 TTC，會整檔嵌入（單份約 14～22 MB），僅作後備
            page.DefaultTextStyle(x => x.FontFamily(PrimaryFontFamily).Fallback(y => y.FontFamily(FallbackFontFamily)).FontSize(8));
        }

        protected virtual void ComposeHeader(IContainer container)
        {
            container.Row(row =>
            {
                row.RelativeItem().Text(ReportData.ReportTitle).FontSize(16).SemiBold();
                row.RelativeItem().AlignRight().Text($"{ReportData.QueryDate} | 查詢人: {ReportData.OperatorName}");
            });
        }

        // 子類別必須實作的核心內容
        protected abstract void ComposeContent(IContainer container);
    
    }
}
