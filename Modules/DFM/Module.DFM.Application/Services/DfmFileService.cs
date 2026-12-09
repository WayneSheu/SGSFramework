using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Infrastructure.Dbcontexts;
using SGS.Modules.DFM.Infrastructure.Entities;
using SGSFramework.Core.Errors;
using SGSFramework.Core.FileManagement;
using SGSFramework.Core.Results;
using SGSFramework.DynamicForms.Engine;
using SGSFramework.DynamicForms.Logic;
using SGSFramework.DynamicForms.Schema;

namespace SGS.Modules.DFM.Application.Services;

/// <summary>DFM 宣告的 FMS 檔案分類（加密、僅經 DFM 授權存取，不開放通用端點）。</summary>
public sealed class DfmFileCategories : IFileCategoryContributor
{
    public string ModuleName => "DFM";

    public IReadOnlyCollection<FileCategoryDefinition> GetCategories() =>
    [
        new(DfmFileService.AttachmentCategory, "dfm-attachment",
            // 不含舊版二進位 Office（.doc/.xls/.ppt，可內嵌巨集），僅允許 OpenXML 格式
            [".pdf", ".docx", ".xlsx", ".pptx", ".txt", ".csv", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".zip"],
            DfmFileService.MaxAttachmentBytes),
        new(DfmFileService.SignatureCategory, "dfm-signature", [".png"], DfmFileService.MaxSignatureBytes),
    ];
}

/// <summary>表單中引用的一個檔案（欄位路徑、元件類型、檔案 Id）。</summary>
public sealed record DfmFileRef(string Path, string FieldKey, FieldComponent Component, Guid FileId);

/// <summary>
/// 表單附件 / 簽名 × 檔案管理（FMS）。
/// 流程：使用者先上傳（ReferenceType=DfmUpload、ReferenceId=上傳者）取得 FileId → 填入表單欄位 →
/// 存檔時驗證每個 FileId：已連結本紀錄、或為本人上傳且尚未連結、分類與欄位類型相符；
/// 連結到其他紀錄的檔案一律拒絕，避免以他人檔案 Id 取得下載權。
/// FMS 為選用模組：未安裝時上傳 / 下載回 DependencyFailure，表單中含檔案時存檔被拒。
/// </summary>
public sealed class DfmFileService(DFMDbContext db, IServiceProvider services, TimeProvider clock, ILogger<DfmFileService> logger, IDfmAuditor auditor)
{
    public const string AttachmentCategory = "dfm-attachment";
    public const string SignatureCategory = "dfm-signature";
    public const string UploadReferenceType = "DfmUpload";
    public const long MaxAttachmentBytes = 20L * 1024 * 1024;
    public const long MaxSignatureBytes = 1L * 1024 * 1024;

    private static Error FmsUnavailable => Error.DependencyFailure("DFM.FILE_SERVICE_UNAVAILABLE", "檔案管理模組未安裝或未啟用，無法處理附件。");

    private IFileManagementService? Files => services.GetService<IFileManagementService>();

    public static string? CategoryOf(string kind) => kind?.ToLowerInvariant() switch
    {
        "attachment" => AttachmentCategory,
        "signature" => SignatureCategory,
        _ => null,
    };

    private static string CategoryOf(FieldComponent component) =>
        component == FieldComponent.Signature ? SignatureCategory : AttachmentCategory;

    // ===================== 上傳 =====================

    public async Task<Result<DfmUploadedFileDto>> UploadAsync(string kind, Stream content, string fileName, DfmActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        var category = CategoryOf(kind);
        if (category is null) return Result.Failure<DfmUploadedFileDto>(DfmErrors.Validation("檔案類型不正確。"));
        if (string.IsNullOrWhiteSpace(fileName)) return Result.Failure<DfmUploadedFileDto>(DfmErrors.Validation("請選擇要上傳的檔案。"));
        if (Files is not { } files) return Result.Failure<DfmUploadedFileDto>(FmsUnavailable);

        // 簽名只接受真正的 PNG（內容檔頭驗證，不只看副檔名）：簽名會被解碼嵌入 PDF，不可讓任意位元組進入圖像解碼器
        MemoryStream? buffered = null;
        if (category == SignatureCategory)
        {
            buffered = new MemoryStream();
            await content.CopyToAsync(buffered, ct).ConfigureAwait(false);
            if (buffered.Length > MaxSignatureBytes) return Result.Failure<DfmUploadedFileDto>(DfmErrors.Validation("簽名檔案過大。"));
            if (!IsPng(buffered.GetBuffer().AsSpan(0, (int)buffered.Length)))
                return Result.Failure<DfmUploadedFileDto>(DfmErrors.Validation("簽名必須是 PNG 圖檔。"));
            buffered.Position = 0;
            content = buffered;
        }

        try
        {
            var stored = await files.UploadAsync(
                new FileUploadRequest(content, Path.GetFileName(fileName.Trim()), category, UploadReferenceType, actor.UserId),
                FileAccessScope.Internal, ct).ConfigureAwait(false);
            return Result.Success(new DfmUploadedFileDto(stored.Id, stored.OriginalFileName, stored.FileSize, stored.ContentType));
        }
        catch (FileRejectedException ex)
        {
            return Result.Failure<DfmUploadedFileDto>(MapRejected(ex));
        }
    }

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>是否為 PNG（檔頭 8 位元組簽章）。</summary>
    public static bool IsPng(ReadOnlySpan<byte> bytes) => bytes.Length > PngSignature.Length && bytes[..PngSignature.Length].SequenceEqual(PngSignature);

    // ===================== 下載 =====================

    /// <summary>開啟檔案：可存取其所屬填寫紀錄者，或本人上傳但尚未連結的檔案；其餘一律 NotFound（不洩漏存在與否）。</summary>
    public async Task<Result<FileDownload>> OpenAsync(Guid fileId, DfmActor actor, CancellationToken ct)
    {
        if (Files is not { } files) return Result.Failure<FileDownload>(FmsUnavailable);
        var notFound = Result.Failure<FileDownload>(Error.NotFound("DFM.FILE_NOT_FOUND", "檔案不存在。"));

        var link = await db.SubmissionFiles.AsNoTracking().FirstOrDefaultAsync(f => f.FileId == fileId, ct).ConfigureAwait(false);
        if (link is not null)
        {
            var owner = await db.Submissions.AsNoTracking().Where(s => s.Id == link.SubmissionId)
                .Select(s => s.OwnerId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (owner is null || (!string.Equals(owner, actor.UserId, StringComparison.Ordinal) && !actor.CanReadAllSubmissions))
            {
                auditor.Record(DfmAuditActions.FileDownload, false, actor, "下載被拒：檔案 {FileId}（無權存取所屬紀錄）", fileId);
                return notFound;
            }
        }
        else
        {
            var meta = await files.GetAsync(fileId, false, FileAccessScope.Internal, ct).ConfigureAwait(false);
            if (meta is null || !IsOwnUnlinkedUpload(meta, actor))
            {
                auditor.Record(DfmAuditActions.FileDownload, false, actor, "下載被拒：檔案 {FileId}（不存在或非本人上傳）", fileId);
                return notFound;
            }
        }

        try
        {
            var download = await files.OpenDownloadAsync(fileId, FileAccessScope.Internal, ct).ConfigureAwait(false);
            if (download?.Content is null) return notFound;
            auditor.Record(DfmAuditActions.FileDownload, true, actor, "下載檔案 {FileId}（{Category}）", fileId, download.Metadata.Category);
            return Result.Success(download);
        }
        catch (FileRejectedException ex)
        {
            return Result.Failure<FileDownload>(MapRejected(ex));
        }
    }

    /// <summary>匯出用：讀取檔案內容（呼叫端已確認紀錄存取權）。失敗回 null。</summary>
    public async Task<byte[]?> ReadBytesAsync(Guid fileId, long maxBytes, CancellationToken ct)
    {
        if (Files is not { } files) return null;
        try
        {
            var download = await files.OpenDownloadAsync(fileId, FileAccessScope.Internal, ct).ConfigureAwait(false);
            if (download?.Content is not { } stream || download.Metadata.FileSize > maxBytes) return null;
            await using (stream.ConfigureAwait(false))
            {
                using var ms = new MemoryStream();
                await stream.CopyToAsync(ms, ct).ConfigureAwait(false);
                return ms.ToArray();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "[DFM] 讀取檔案 {FileId} 失敗。", fileId);
            return null;
        }
    }

    public async Task<IReadOnlyDictionary<Guid, FormSubmissionFile>> LinksAsync(Guid submissionId, CancellationToken ct) =>
        await db.SubmissionFiles.AsNoTracking().Where(f => f.SubmissionId == submissionId)
            .ToDictionaryAsync(f => f.FileId, ct).ConfigureAwait(false);

    // ===================== 存檔時驗證與連結 =====================

    /// <summary>自表單資料收集所有附件 / 簽名參照（含明細子表）；非 GUID 的值記為欄位錯誤。</summary>
    public static List<DfmFileRef> CollectRefs(FormSchema schema, JsonObject data, Dictionary<string, List<string>> errors)
    {
        var refs = new List<DfmFileRef>();
        foreach (var field in schema.AllFields())
        {
            if (field.Component == FieldComponent.Repeater)
            {
                if (data[field.Key] is not JsonArray rows || field.Columns is null) continue;
                for (int i = 0; i < rows.Count; i++)
                {
                    if (rows[i] is not JsonObject row) continue;
                    foreach (var col in field.Columns.Where(IsFileField))
                        Collect(FormPaths.Cell(field.Key, i, col.Key), col, row[col.Key], refs, errors);
                }
            }
            else if (IsFileField(field))
            {
                Collect(field.Key, field, data[field.Key], refs, errors);
            }
        }
        return refs;
    }

    private static bool IsFileField(FormFieldBase f) => f.Component is FieldComponent.FileUpload or FieldComponent.Signature;

    private static void Collect(string path, FormFieldBase field, JsonNode? value, List<DfmFileRef> refs, Dictionary<string, List<string>> errors)
    {
        IEnumerable<JsonNode?> items = value switch
        {
            null => [],
            JsonArray arr => arr,
            _ => new JsonNode?[] { value },
        };
        foreach (var item in items)
        {
            var text = item is null ? string.Empty : JsonLogic.ToText(item).Trim();
            if (text.Length == 0) continue;
            if (Guid.TryParse(text, out var id)) refs.Add(new DfmFileRef(path, field.Key, field.Component, id));
            else AddError(errors, path, $"{field.Label} 的檔案參照格式錯誤。");
        }
    }

    /// <summary>
    /// 驗證參照的檔案皆可被此紀錄使用。回傳錯誤（欄位路徑 → 訊息）；無錯誤時回傳空字典。
    /// 檔案中繼資料會寫入 <paramref name="metadata"/> 供後續建立連結。
    /// </summary>
    public async Task<Result<Dictionary<string, List<string>>>> ValidateAsync(
        Guid? submissionId, IReadOnlyList<DfmFileRef> refs, DfmActor actor, Dictionary<Guid, FileMetadataDto> metadata, CancellationToken ct)
    {
        var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (refs.Count == 0) return Result.Success(errors);

        var dup = refs.GroupBy(r => r.FileId).Where(g => g.Count() > 1).SelectMany(g => g.Skip(1));
        foreach (var r in dup) AddError(errors, r.Path, "同一個檔案不可重複引用。");

        var ids = refs.Select(r => r.FileId).Distinct().ToList();
        var links = await db.SubmissionFiles.AsNoTracking().Where(f => ids.Contains(f.FileId))
            .Select(f => new { f.FileId, f.SubmissionId }).ToListAsync(ct).ConfigureAwait(false);
        var linkedTo = links.ToDictionary(l => l.FileId, l => l.SubmissionId);

        var unlinked = refs.Where(r => !linkedTo.ContainsKey(r.FileId)).ToList();
        IFileManagementService? files = null;
        if (unlinked.Count > 0 && (files = Files) is null) return Result.Failure<Dictionary<string, List<string>>>(FmsUnavailable);

        foreach (var r in refs.DistinctBy(r => r.FileId))
        {
            if (linkedTo.TryGetValue(r.FileId, out var owner))
            {
                if (submissionId is null || owner != submissionId.Value) AddError(errors, r.Path, "檔案已屬於其他填寫紀錄，請重新上傳。");
                continue;
            }

            var meta = await files!.GetAsync(r.FileId, false, FileAccessScope.Internal, ct).ConfigureAwait(false);
            if (meta is null || !IsOwnUnlinkedUpload(meta, actor))
            {
                AddError(errors, r.Path, "檔案不存在或不是您上傳的檔案，請重新上傳。");
                continue;
            }
            if (!string.Equals(meta.Category, CategoryOf(r.Component), StringComparison.OrdinalIgnoreCase))
            {
                AddError(errors, r.Path, r.Component == FieldComponent.Signature ? "簽名欄位只接受簽名圖檔。" : "附件欄位不接受簽名圖檔。");
                continue;
            }
            metadata[r.FileId] = meta;
        }
        return Result.Success(errors);
    }

    /// <summary>
    /// 同步本紀錄的檔案連結（加入 DbContext，與紀錄同一次 SaveChanges 提交）；
    /// 回傳不再被引用、應於存檔成功後自 FMS 移除的檔案 Id。
    /// </summary>
    public async Task<IReadOnlyList<Guid>> SyncLinksAsync(Guid submissionId, IReadOnlyList<DfmFileRef> refs,
        IReadOnlyDictionary<Guid, FileMetadataDto> metadata, CancellationToken ct)
    {
        var existing = await db.SubmissionFiles.Where(f => f.SubmissionId == submissionId).ToListAsync(ct).ConfigureAwait(false);
        var wanted = refs.DistinctBy(r => r.FileId).ToDictionary(r => r.FileId);
        var removed = new List<Guid>();
        foreach (var link in existing.Where(l => !wanted.ContainsKey(l.FileId)))
        {
            db.SubmissionFiles.Remove(link);
            removed.Add(link.FileId);
        }

        var now = clock.GetUtcNow();
        foreach (var r in wanted.Values.Where(r => existing.All(l => l.FileId != r.FileId)))
        {
            if (!metadata.TryGetValue(r.FileId, out var meta)) continue;
            db.SubmissionFiles.Add(new FormSubmissionFile
            {
                SubmissionId = submissionId,
                FileId = r.FileId,
                FieldKey = r.FieldKey,
                FileName = Truncate(meta.OriginalFileName, 260),
                ContentType = Truncate(meta.ContentType, 128),
                FileSize = meta.FileSize,
                CreatedAtUtc = now,
            });
        }
        return removed;
    }

    /// <summary>存檔成功後移除不再引用的檔案（盡力而為，失敗僅記錄）。</summary>
    public async Task DeleteQuietlyAsync(IEnumerable<Guid> fileIds)
    {
        if (Files is not { } files) return;
        foreach (var id in fileIds)
        {
            try
            {
                await files.DeleteAsync(id, FileAccessScope.Internal, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "[DFM] 移除不再引用的檔案 {FileId} 失敗。", id);
            }
        }
    }

    // ===================== 內部 =====================

    private static bool IsOwnUnlinkedUpload(FileMetadataDto meta, DfmActor actor) =>
        !meta.IsDeleted
        && string.Equals(meta.ReferenceType, UploadReferenceType, StringComparison.Ordinal)
        && string.Equals(meta.ReferenceId, actor.UserId, StringComparison.Ordinal)
        && (string.Equals(meta.Category, AttachmentCategory, StringComparison.OrdinalIgnoreCase)
            || string.Equals(meta.Category, SignatureCategory, StringComparison.OrdinalIgnoreCase));

    private static void AddError(Dictionary<string, List<string>> errors, string path, string message)
    {
        if (!errors.TryGetValue(path, out var list)) errors[path] = list = [];
        if (!list.Contains(message)) list.Add(message);
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    private static Error MapRejected(FileRejectedException ex) => ex.StatusCode switch
    {
        503 => Error.DependencyFailure("DFM.FILE_SERVICE_UNAVAILABLE", ex.Message),
        413 or 415 => Error.Unprocessable("DFM.FILE_REJECTED", ex.Message),
        403 => Error.Forbidden("DFM.FILE_REJECTED", ex.Message),
        _ => Error.Validation("DFM.FILE_REJECTED", ex.Message),
    };
}
