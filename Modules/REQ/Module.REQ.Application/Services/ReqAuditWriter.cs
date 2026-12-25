using System.Text.Json;
using SGS.Modules.REQ.Infrastructure.Dbcontexts;
using SGS.Modules.REQ.Infrastructure.Entities;
using SGSFramework.Core.FileManagement;

namespace SGS.Modules.REQ.Application.Services;

/// <summary>
/// 需求稽核軌跡（Append-only；資料表另有 trigger 擋 UPDATE/DELETE）。只加入 ChangeTracker，由呼叫端與業務異動同一次 SaveChanges 提交，
/// 確保「有異動必有稽核」。Detail 只放結構化摘要，不放 Prompt 或原文。
/// </summary>
public sealed class ReqAuditWriter(REQDbContext db, TimeProvider clock)
{
    public const int MaxDetailChars = 8000;

    public void Add(Guid documentId, RequirementAuditAction action, string actor, string? traceId,
        string? beforeHash = null, string? afterHash = null, object? detail = null)
    {
        string? json = null;
        if (detail is not null)
        {
            json = detail as string ?? JsonSerializer.Serialize(detail, Rules.ReqJson.Options);
            if (json.Length > MaxDetailChars) json = json[..MaxDetailChars];
        }

        db.AuditHistories.Add(new RequirementAuditHistory
        {
            RequirementDocId = documentId,
            Action = action,
            Actor = Truncate(actor, 100),
            BeforeHash = beforeHash,
            AfterHash = afterHash,
            SnapshotDiffJson = json,
            TraceId = traceId is null ? null : Truncate(traceId, 64),
            OccurredAtUtc = clock.GetUtcNow()
        });
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}

/// <summary>REQ 檔案分類：RFP 原始檔（萃取用）與凍結基準 PDF。</summary>
public sealed class ReqFileCategories : IFileCategoryContributor
{
    public const string RfpCategory = "req-rfp";
    public const string BaselinePdfCategory = "req-baseline-pdf";
    public const string ReferenceType = "ReqDocument";
    public const string UploadReferenceType = "ReqUpload";

    public string ModuleName => "REQ";

    public IReadOnlyCollection<FileCategoryDefinition> GetCategories() =>
    [
        // .md 不在 FMS 簽章白名單內，RFP 一律以 pdf/docx/txt 上傳；Markdown 可直接貼上文字
        new(RfpCategory, "req-rfp", [".pdf", ".docx", ".txt"], 30L * 1024 * 1024),
        new(BaselinePdfCategory, "req-baseline-pdf", [".pdf"], 20L * 1024 * 1024),
    ];
}
