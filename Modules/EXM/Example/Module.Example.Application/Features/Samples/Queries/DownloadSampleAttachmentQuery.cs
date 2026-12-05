using MediatR;
using Microsoft.EntityFrameworkCore;
using SGS.Modules.Example.Application.Features.Samples.Commands;
using SGS.Modules.Example.Infrastructure.Dbcontexts;
using SGSFramework.Core.Errors;
using SGSFramework.Core.FileManagement;
using SGSFramework.Core.Results;

namespace SGS.Modules.Example.Application.Features.Samples.Queries
{
    /// <summary>下載範例附件（回傳 FMS 解密串流，呼叫端須 Dispose）</summary>
    public sealed record DownloadSampleAttachmentQuery(int SampleId, Guid AttachmentId) : IRequest<Result<FileDownload>>;

    public sealed class DownloadSampleAttachmentQueryHandler(ExampleDbContext db, IFileManagementService files)
        : IRequestHandler<DownloadSampleAttachmentQuery, Result<FileDownload>>
    {
        public async Task<Result<FileDownload>> Handle(DownloadSampleAttachmentQuery request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);

            // 同時比對 SampleId 與 AttachmentId，避免以他人資料的附件識別碼越權下載
            var attachment = await db.SampleAttachments.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == request.AttachmentId && x.SampleId == request.SampleId, cancellationToken)
                .ConfigureAwait(false);
            if (attachment is null)
            {
                return Error.NotFound("Example_ATTACHMENT_NOT_FOUND", "附件不存在。");
            }

            try
            {
                var download = await files.OpenDownloadAsync(attachment.FileId, FileAccessScope.Internal, cancellationToken).ConfigureAwait(false);
                if (download is null)
                {
                    return Error.NotFound("Example_ATTACHMENT_FILE_MISSING", "檔案不存在或已被清除。");
                }

                if (download.Content is null)
                {
                    // 範例一律經 API 串流代理，不接受預簽名網址導向（避免繞過模組授權）
                    return Error.Conflict("Example_FILE_REJECTED", "此檔案不支援經本模組下載，請檢查 FMS 分類設定（應為 LocalPrivate）。");
                }

                return download;
            }
            catch (FileRejectedException ex)
            {
                return UploadSampleAttachmentCommandHandler.MapRejected(ex);
            }
        }
    }
}
