using MiniExcelLibs;
using MiniExcelLibs.OpenXml;
using SGS.Modules.PMS.Application.Contracts;
using SGS.Modules.PMS.Application.Rules;
using SGS.Modules.PMS.Infrastructure.Entities;

namespace SGS.Modules.PMS.Application.Services;

/// <summary>
/// 甲方協力事項總表 Excel（MiniExcel）：每項一列，含燈號、遲延工作日、通知期限、負責人與甲方窗口，附篩選與凍結標題列。
/// 儲存格文字一律經 <see cref="GanttExcelExporter.Safe"/> 防止公式注入。
/// </summary>
public static class CoopItemsExcelExporter
{
    public static async Task<byte[]> BuildAsync(IReadOnlyList<CoopItemRowDto> rows, DateTimeOffset exportedAt, string exportedBy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var sheet = rows.Select(r => new Dictionary<string, object?>
        {
            ["合約編號"] = GanttExcelExporter.Safe(r.ContractNo),
            ["合約名稱"] = GanttExcelExporter.Safe(r.ContractTitle),
            ["客戶"] = GanttExcelExporter.Safe(r.CustomerName),
            ["協力事項"] = GanttExcelExporter.Safe(r.Title),
            ["類型"] = KindName(r.Kind),
            ["說明"] = GanttExcelExporter.Safe(r.Description),
            ["甲方應完成日"] = r.DueDate.ToString("yyyy-MM-dd"),
            ["狀態"] = StatusName(r),
            ["燈號"] = r.Status == CoopStatus.Pending ? StateName(r.State) : string.Empty,
            ["遲延工作日"] = r.Status == CoopStatus.Pending ? r.DelayWorkdays : 0,
            ["通知期限"] = r.Status == CoopStatus.Pending ? r.NoticeDeadline.ToString("yyyy-MM-dd") : string.Empty,
            ["已寄通知書"] = r.NoticeCount,
            ["甲方完成日"] = r.CompletedDate?.ToString("yyyy-MM-dd") ?? string.Empty,
            ["乙方負責人"] = GanttExcelExporter.Safe(r.OwnerName),
            ["甲方窗口"] = GanttExcelExporter.Safe(r.ClientContactName),
            ["甲方窗口 Email"] = GanttExcelExporter.Safe(r.ClientContactEmail)
        }).ToList();

        if (sheet.Count == 0) sheet.Add(new Dictionary<string, object?> { ["說明"] = "沒有符合條件的協力事項" });

        var info = new List<Dictionary<string, object?>>
        {
            new() { ["項目"] = "匯出者", ["內容"] = GanttExcelExporter.Safe(exportedBy) },
            new() { ["項目"] = "匯出時間（UTC+8）", ["內容"] = exportedAt.ToOffset(SlaCalculator.Offset).ToString("yyyy-MM-dd HH:mm") },
            new() { ["項目"] = "筆數", ["內容"] = rows.Count }
        };

        var configuration = new OpenXmlConfiguration { AutoFilter = true, FreezeRowCount = 1, FastMode = true, EnableAutoWidth = true, TableStyles = TableStyles.Default };
        using var stream = new MemoryStream();
        await stream.SaveAsAsync(new Dictionary<string, object> { ["協力事項"] = sheet, ["匯出資訊"] = info }, configuration: configuration, cancellationToken: ct).ConfigureAwait(false);
        return stream.ToArray();
    }

    internal static string KindName(CoopKind k) => k switch
    {
        CoopKind.DocSignoff => "文件簽認",
        CoopKind.Environment => "環境提供",
        CoopKind.ApiDoc => "API 文件",
        CoopKind.TestData => "測試資料",
        _ => "其他"
    };

    internal static string StateName(CoopState s) => s switch
    {
        CoopState.OnTrack => "進行中",
        CoopState.Done => "已結束",
        CoopState.LateNoticeDue => "逾期，待通知",
        CoopState.LateNoticeOverdue => "逾期，通知已超時",
        CoopState.LateNotified => "逾期，已通知",
        _ => string.Empty
    };

    internal static string StatusName(CoopItemRowDto r) => r.Status switch
    {
        CoopStatus.Pending => "待處理",
        CoopStatus.Completed => "已完成",
        _ => "已免除"
    };
}
