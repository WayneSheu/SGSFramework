using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Infrastructure.Dbcontexts;
using SGS.Modules.REQ.Infrastructure.Entities;
using SGSFramework.Core.FileManagement;

namespace SGS.Modules.REQ.Application.Services;

public sealed record ReqFileResult(byte[] Content, string FileName);

/// <summary>
/// 基準 PDF 與澄清確認單匯出。基準 PDF 首次產生後存入 FMS（req-baseline-pdf，加密），之後直接取用同一份，確保每次下載內容一致；
/// FMS 未安裝時仍即時產生回傳（不存檔）。每次匯出寫稽核。
/// </summary>
public sealed class ReqExportService(
    REQDbContext db,
    RequirementReviewService reviews,
    RequirementDocumentService documents,
    IFileManagementService files,
    ReqAuditWriter audit,
    TimeProvider clock,
    ILogger<ReqExportService> logger)
{
    public async Task<ReqResult<ReqFileResult>> GetBaselinePdfAsync(ReqCaller caller, Guid baselineId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var got = await reviews.GetBaselineAsync(caller, baselineId, ct).ConfigureAwait(false);
        if (got.Value is not { } baseline) return got.Error ?? ReqError.NotFound();
        var fileName = $"{baseline.DocumentNo}_baseline_v{baseline.Header.BaselineVersion}.pdf";

        byte[]? content = null;
        if (baseline.Header.AttachmentPdfFileId is { } fileId)
        {
            var download = await files.OpenDownloadAsync(fileId, FileAccessScope.Internal, ct).ConfigureAwait(false);
            if (download?.Content is { } stream)
            {
                await using (stream.ConfigureAwait(false))
                {
                    using var ms = new MemoryStream();
                    await stream.CopyToAsync(ms, ct).ConfigureAwait(false);
                    content = ms.ToArray();
                }
            }
        }

        if (content is null)
        {
            content = ReqPdfRenderer.RenderBaseline(baseline);
            try
            {
                using var ms = new MemoryStream(content, writable: false);
                var meta = await files.UploadAsync(new FileUploadRequest(ms, fileName, ReqFileCategories.BaselinePdfCategory,
                    ReqFileCategories.ReferenceType, baseline.Header.RequirementDocId.ToString("D")), FileAccessScope.Internal, ct).ConfigureAwait(false);
                var entity = await db.Baselines.FirstAsync(b => b.Id == baselineId, ct).ConfigureAwait(false);
                entity.AttachmentPdfFileId = meta.Id;
            }
            catch (FileRejectedException ex)
            {
                // FMS 未安裝或拒收：仍回傳即時產生的 PDF
                logger.LogWarning("REQ baseline PDF not stored: Baseline={BaselineId} Status={Status}", baselineId, ex.StatusCode);
            }
        }

        audit.Add(baseline.Header.RequirementDocId, RequirementAuditAction.Export, caller.Name, caller.TraceId, afterHash: baseline.Header.Sha256Hash,
            detail: new { kind = "baseline_pdf", baseline_id = baselineId, version = baseline.Header.BaselineVersion });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return ReqResult<ReqFileResult>.Success(new ReqFileResult(content, fileName));
    }

    public async Task<ReqResult<ReqFileResult>> GetChecklistPdfAsync(ReqCaller caller, Guid documentId, bool openOnly, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var got = await documents.GetAsync(caller, documentId, ct).ConfigureAwait(false);
        if (got.Value is not { } doc) return got.Error ?? ReqError.NotFound();
        var content = ReqPdfRenderer.RenderChecklist(doc, openOnly, clock.GetUtcNow());
        audit.Add(documentId, RequirementAuditAction.Export, caller.Name, caller.TraceId,
            detail: new { kind = "checklist_pdf", open_only = openOnly, questions = doc.Clarifications.Count });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return ReqResult<ReqFileResult>.Success(new ReqFileResult(content, $"{doc.DocumentNo}_clarification_checklist.pdf"));
    }
}
