using SGSFramework.Core.FileManagement;

namespace SGS.Modules.PMS.Application.Services;

/// <summary>專案管理模組（僅經 PMS 授權後存取） 宣告自己的檔案分類（FMS 併入組態；可由 Host appsettings 的 FileManagement:Categories 同代碼覆寫）</summary>
public sealed class PMSFileCategories : IFileCategoryContributor
{
    public string ModuleName => "PMS";

    public IReadOnlyCollection<FileCategoryDefinition> GetCategories() =>
    [
        // 交付物：FMS 簽章檢查支援的格式；單檔 50MB
        new(DeliverableFileService.FileCategory, "pms-deliverables",
            [".pdf", ".docx", ".xlsx", ".pptx", ".doc", ".xls", ".ppt", ".png", ".jpg", ".jpeg", ".gif", ".txt", ".csv"], 52428800),
        // 問題單 / UAT 附件（截圖、Log）：單檔 20MB
        new(TicketAttachmentService.FileCategory, "pms-issues",
            [".png", ".jpg", ".jpeg", ".gif", ".pdf", ".txt", ".csv", ".docx", ".xlsx", ".doc", ".xls"], 20971520),
        // 表單（月報、RCA、通知書）：僅 PDF
        new(MonthlyReportService.FileCategory, "pms-forms", [".pdf"], 20971520),
        // 合約附件（甲方草稿、用印正本）
        new(ContractAttachmentService.FileCategory, "pms-contracts", [".pdf", ".docx", ".doc"], 20971520),
    ];
}
