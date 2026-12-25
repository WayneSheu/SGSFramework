using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SGS.Modules.Example.Application.Features.Samples.Dtos;
using SGS.Modules.Example.Infrastructure.Dbcontexts;
using SGS.Modules.Example.Infrastructure.Entities;
using SGSFramework.Core.Errors;
using SGSFramework.Core.FileManagement;
using SGSFramework.Core.Results;

namespace SGS.Modules.Example.Application.Features.Samples.Commands
{
    /// <summary>上傳範例附件指令</summary>
    /// <param name="SampleId">所屬範例識別碼（取自路由）</param>
    /// <param name="Content">檔案串流（由 Controller 以 MultipartReader 直接傳入，全程不落地本機）</param>
    /// <param name="FileName">原始檔名</param>
    /// <param name="ExpectedSha256">用戶端計算的原始內容 SHA-256（選填；提供時 FMS 會比對傳輸完整性）</param>
    public sealed record UploadSampleAttachmentCommand(int SampleId, Stream Content, string FileName, string? ExpectedSha256)
        : IRequest<Result<SampleAttachmentDto>>;

    /// <summary>
    /// 上傳範例附件指令處理器：先交給 FMS 驗證、加密並儲存，再寫入業務關聯。
    /// 若業務關聯寫入失敗，回補刪除 FMS 檔案，避免產生孤兒檔案。
    /// </summary>
    public sealed class UploadSampleAttachmentCommandHandler(
        ExampleDbContext db,
        IFileManagementService files,
        ILogger<UploadSampleAttachmentCommandHandler> logger)
        : IRequestHandler<UploadSampleAttachmentCommand, Result<SampleAttachmentDto>>
    {
        /// <summary>FMS 儲存分類代碼；需於 Host 組態 FileManagement:Categories 設定（見範本 fms-category-fragment.json）。</summary>
        public const string FileCategory = "example-sample";

        /// <summary>FMS 關聯的業務實體類型</summary>
        public const string ReferenceType = "ExampleSample";

        /// <summary>每個範例最多附件數（示範業務上限）</summary>
        public const int MaxAttachmentsPerSample = 20;

        public async Task<Result<SampleAttachmentDto>> Handle(UploadSampleAttachmentCommand request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(request.Content);

            if (string.IsNullOrWhiteSpace(request.FileName))
            {
                return Error.Validation("Example_ATTACHMENT_FILE_REQUIRED", "請選擇要上傳的檔案。");
            }

            var sampleExists = await db.Samples.AsNoTracking().AnyAsync(x => x.Id == request.SampleId, cancellationToken).ConfigureAwait(false);
            if (!sampleExists)
            {
                return Error.NotFound("Example_SAMPLE_NOT_FOUND", $"找不到 ID 為 {request.SampleId} 的資料。");
            }

            var count = await db.SampleAttachments.CountAsync(x => x.SampleId == request.SampleId, cancellationToken).ConfigureAwait(false);
            if (count >= MaxAttachmentsPerSample)
            {
                return Error.Validation("Example_ATTACHMENT_LIMIT", $"每筆資料最多 {MaxAttachmentsPerSample} 個附件。");
            }

            // 僅保留檔名本身，避免路徑字元
            var cleanName = Path.GetFileName(request.FileName.Trim());

            FileMetadataDto stored;
            try
            {
                stored = await files.UploadAsync(
                    new FileUploadRequest(request.Content, cleanName, FileCategory, ReferenceType, request.SampleId.ToString(), request.ExpectedSha256),
                    FileAccessScope.Internal,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (FileRejectedException ex)
            {
                return MapRejected(ex);
            }

            try
            {
                var attachment = SampleAttachmentEntity.Create(
                    request.SampleId, stored.Id, cleanName, stored.ContentType, stored.FileSize, stored.Sha256);
                db.SampleAttachments.Add(attachment);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

                return SampleAttachmentMapper.ToDto(attachment);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                db.ChangeTracker.Clear();
                await CompensateAsync(stored.Id).ConfigureAwait(false);
                throw;
            }
        }

        private async Task CompensateAsync(Guid fileId)
        {
            try
            {
                await files.DeleteAsync(fileId, FileAccessScope.Internal, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "[Example] 附件紀錄寫入失敗，且回收 FMS 檔案 {FileId} 失敗，請維運清理孤兒檔案。", fileId);
            }
        }

        /// <summary>將 FMS 拒絕原因對應為標準 Error（503＝檔案管理未安裝或不可用）。</summary>
        public static Error MapRejected(FileRejectedException ex) => ex.StatusCode switch
        {
            503 => Error.DependencyFailure("Example_FILE_SERVICE_UNAVAILABLE", ex.Message),
            403 => Error.Forbidden("Example_FILE_REJECTED", ex.Message),
            _ => Error.Validation("Example_FILE_REJECTED", ex.Message)
        };
    }
}
