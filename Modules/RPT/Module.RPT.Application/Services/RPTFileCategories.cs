using SGSFramework.Core.FileManagement;

namespace SGS.Modules.RPT.Application.Services;

/// <summary>報告模組宣告自己的檔案分類（正式報告 PDF：地端機密、加密、禁止通用 API，須經報告授權）</summary>
public sealed class RPTFileCategories : IFileCategoryContributor
{
    public string ModuleName => "RPT";

    public IReadOnlyCollection<FileCategoryDefinition> GetCategories() =>
    [
        new(ReportService.ReportFileCategory, "reports", [".pdf"], 52428800),
    ];
}
