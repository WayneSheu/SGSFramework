using SGSFramework.Core.FileManagement;

namespace SGS.Modules.QTN.Application.Services;

/// <summary>報價管理模組（僅經報價模組授權存取） 宣告自己的檔案分類（FMS 併入組態；可由 Host appsettings 的 FileManagement:Categories 同代碼覆寫）</summary>
public sealed class QTNFileCategories : IFileCategoryContributor
{
    public string ModuleName => "QTN";

    public IReadOnlyCollection<FileCategoryDefinition> GetCategories() =>
    [
        // 報價附件：需求資料、折扣說明書、客戶簽回文件
        new(QuoteAttachmentService.FileCategory, "qtn-quotations",
            [".pdf", ".docx", ".doc", ".xlsx", ".xls", ".png", ".jpg", ".jpeg"], 20971520),
    ];
}
