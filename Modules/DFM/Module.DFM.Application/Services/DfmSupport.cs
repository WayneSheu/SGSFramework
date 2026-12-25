using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SGS.Modules.DFM.Infrastructure.Dbcontexts;
using SGS.Modules.DFM.Infrastructure.Entities;
using SGSFramework.Core.Errors;
using SGSFramework.DynamicForms;
using SGSFramework.DynamicForms.Schema;

namespace SGS.Modules.DFM.Application.Services;

/// <summary>DFM 組態（appsettings 區段 Dfm）。</summary>
public sealed class DfmOptions
{
    public const string Section = "Dfm";

    /// <summary>表單版本發佈是否須經他人核准（Maker-Checker）；預設啟用。</summary>
    public bool RequireApproval { get; set; } = true;

    /// <summary>BuilderJson 大小上限（位元組）。</summary>
    public int MaxBuilderBytes { get; set; } = 1_048_576;

    /// <summary>填寫資料 JSON 大小上限（位元組）。</summary>
    public int MaxDataBytes { get; set; } = 2_097_152;

    /// <summary>每位使用者在同一張表單可同時保有的草稿數上限（防止無限建立草稿撐大資料庫）。</summary>
    public int MaxDraftsPerForm { get; set; } = 20;

    /// <summary>Excel 匯出筆數上限（防止單一請求耗盡記憶體）。</summary>
    public int MaxExportRows { get; set; } = 5_000;

    /// <summary>Excel 匯出的填寫資料 JSON 總字元數上限；超過須縮小查詢條件。</summary>
    public long MaxExportDataChars { get; set; } = 50_000_000;

    /// <summary>
    /// 未連結上傳的保留小時數：上傳後超過此時間仍未存入任何填寫紀錄的附件 / 簽名，由排程自檔案管理刪除。
    /// 須大於使用者合理的填寫時間（草稿可跨日續填）；0 = 不自動清除。
    /// </summary>
    public int OrphanUploadRetentionHours { get; set; } = 24;
}

/// <summary>DFM 錯誤代碼。</summary>
public static class DfmErrors
{
    public static Error FormNotFound => Error.NotFound("DFM.FORM_NOT_FOUND", "表單不存在。");
    public static Error VersionNotFound => Error.NotFound("DFM.VERSION_NOT_FOUND", "表單版本不存在。");
    public static Error SubmissionNotFound => Error.NotFound("DFM.SUBMISSION_NOT_FOUND", "填寫紀錄不存在。");
    public static Error TemplateNotFound => Error.NotFound("DFM.TEMPLATE_NOT_FOUND", "範本不存在。");
    public static Error Concurrency => Error.Conflict("DFM.CONCURRENCY", "資料已被其他人修改，請重新載入後再試。");
    public static Error Forbidden(string message) => Error.Forbidden("DFM.FORBIDDEN", message);
    public static Error Validation(string message, string code = "DFM.VALIDATION_FAILED") => Error.Validation(code, message);

    /// <summary>欄位層級驗證錯誤（Code 為欄位路徑），由 DfmControllerBase 轉為 ValidationProblemDetails。</summary>
    public static ValidationError Fields(IEnumerable<KeyValuePair<string, List<string>>> errors) =>
        ValidationError.FromErrors(errors.SelectMany(kv => kv.Value.Select(m => Error.Validation(kv.Key, m))).ToList());
}

/// <summary>
/// 已發佈 Schema 快取：版本發佈後內容不可變，因此以 VersionId 為鍵即可，不需失效機制
/// （多節點部署亦無一致性問題）。
/// </summary>
public sealed class DfmSchemaCache(IMemoryCache cache)
{
    public async Task<FormSchema?> GetAsync(DFMDbContext db, Guid versionId, CancellationToken ct)
    {
        var key = $"dfm:schema:{versionId:N}";
        if (cache.TryGetValue(key, out FormSchema? cached)) return cached;

        var row = await db.FormVersions.AsNoTracking()
            .Where(v => v.Id == versionId && (v.Status == FormVersionStatus.Published || v.Status == FormVersionStatus.Archived))
            .Select(v => new { v.SchemaJson })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (row?.SchemaJson is null) return null;

        var schema = DynamicFormJson.DeserializeSchema(row.SchemaJson);
        cache.Set(key, schema, new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromHours(12), Size = 1 });
        return schema;
    }

    public static string Hash(string json) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
}
