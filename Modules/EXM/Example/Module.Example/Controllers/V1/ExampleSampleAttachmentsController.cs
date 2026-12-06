using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using SGS.Modules.Example.Application.Auditing;
using SGS.Modules.Example.Application.Features.Samples.Commands;
using SGS.Modules.Example.Application.Features.Samples.Dtos;
using SGS.Modules.Example.Application.Features.Samples.Queries;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;
using SGSFramework.Core.Controllers.Base;
using SGSFramework.Core.Paginations;
using System.Net.Mime;

namespace SGS.Modules.Example.Controllers.V1
{
    /// <summary>
    /// 範例附件：分頁列表、上傳、下載。檔案本體交由檔案管理（FMS）加密儲存，模組只保存業務關聯。
    /// 上傳以 MultipartReader 串流直通 FMS（伺服器無本機落地）；下載經 API 串流代理，不暴露儲存位置。
    /// 注意：本 Controller 不使用類別層級 [Consumes(JSON)]，因為上傳端點為 multipart/form-data。
    /// </summary>
    [ApiController]
    [Authorize]
    [ApiVersion("1")]
    [Route("api/v{version:apiVersion}/example/samples/{sampleId:int}/attachments")]
    [ControllerTitle("API範例 範例附件", Icon = "fa-solid fa-paperclip", Order = 2, Description = "範例附件的列表、上傳、下載與刪除")]
    [RequiresPermission("Example.SAMPLE.READ")]
    [Produces(MediaTypeNames.Application.Json)]
    public sealed class ExampleSampleAttachmentsController(IMediator mediator, ISampleOperationAuditor auditor) : ApiControllerBase
    {
        /// <summary>單檔上限 20MB（需與 FMS 分類 MaxFileSizeBytes 一致）加 multipart 開銷。</summary>
        private const long MaxUploadBytes = 22L * 1024 * 1024;

        private const string ContentSha256Header = "X-Content-SHA256";

        /// <summary>分頁查詢範例附件</summary>
        [HttpPost("search")]
        [Consumes(MediaTypeNames.Application.Json)]
        [Function("SearchSampleAttachments", "查詢範例附件", Icon = "fa-solid fa-paperclip", Order = 1, Description = "分頁查詢範例附件")]
        [RequiresPermission("Example.SAMPLE.READ", "查詢範例", ActionCategory.Basic)]
        [EndpointSummary("分頁查詢範例附件")]
        [ProducesResponseType(typeof(PagedResult<SampleAttachmentDto>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> Search(
            [FromRoute] int sampleId, [FromBody] SampleAttachmentSearchRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            var result = await mediator.Send(new SearchSampleAttachmentsQuery(sampleId, request), cancellationToken).ConfigureAwait(false);
            return HandleResult(result);
        }

        /// <summary>上傳範例附件（multipart/form-data，檔案欄位一個）</summary>
        [HttpPost]
        [DisableFormValueModelBinding]
        [Consumes("multipart/form-data")]
        [RequestSizeLimit(MaxUploadBytes)]
        [Function("UploadSampleAttachment", "上傳範例附件", Icon = "fa-solid fa-upload", Order = 2, Description = "上傳附件至 FMS（加密儲存）")]
        [RequiresPermission("Example.SAMPLE.UPLOAD", "上傳範例附件", ActionCategory.Operational)]
        [EndpointSummary("上傳範例附件")]
        [ProducesResponseType(typeof(SampleAttachmentDto), StatusCodes.Status201Created)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> Upload(
            [FromRoute] int sampleId,
            [FromHeader(Name = ContentSha256Header)] string? contentSha256,
            CancellationToken cancellationToken)
        {
            if (!MediaTypeHeaderValue.TryParse(Request.ContentType, out var mediaType) ||
                !mediaType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
            {
                return Problem("請以 multipart/form-data 上傳檔案。", statusCode: StatusCodes.Status415UnsupportedMediaType);
            }

            var boundary = HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value;
            if (string.IsNullOrWhiteSpace(boundary))
            {
                return Problem("multipart 邊界 (boundary) 不正確。", statusCode: StatusCodes.Status400BadRequest);
            }

            try
            {
                var reader = new MultipartReader(boundary, Request.Body);
                MultipartSection? section;
                while ((section = await reader.ReadNextSectionAsync(cancellationToken).ConfigureAwait(false)) is not null)
                {
                    if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                        || !disposition.IsFileDisposition())
                    {
                        continue;
                    }

                    var fileName = disposition.FileNameStar.HasValue ? disposition.FileNameStar.Value : disposition.FileName.Value;
                    var command = new UploadSampleAttachmentCommand(
                        sampleId,
                        section.Body,
                        fileName ?? string.Empty,
                        string.IsNullOrWhiteSpace(contentSha256) ? null : contentSha256.Trim());

                    var result = await mediator.Send(command, cancellationToken).ConfigureAwait(false);
                    // 操作稽核：成功與被拒絕的上傳都留下軌跡（記錄檔名，不記錄檔案內容）
                    auditor.Record(SampleAuditActions.AttachmentUpload, result.IsSuccess, sampleId, result.IsSuccess ? result.Value.Id : null,
                        result.IsSuccess ? fileName : $"{fileName}：{result.Error.Code}");
                    if (!result.IsSuccess)
                    {
                        return HandleResult(result);
                    }

                    return Created($"/api/v1/example/samples/{sampleId}/attachments/{result.Value!.Id}", result.Value);
                }

                return Problem("請選擇要上傳的檔案。", statusCode: StatusCodes.Status400BadRequest);
            }
            catch (InvalidDataException ex)
            {
                return Problem($"multipart 內容格式不正確：{ex.Message}", statusCode: StatusCodes.Status400BadRequest);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
        }

        /// <summary>刪除範例附件（軟刪除；FMS 檔案虛擬刪除，保留期滿後清除）</summary>
        [HttpDelete("{attachmentId:guid}")]
        [Function("DeleteSampleAttachment", "刪除範例附件", Icon = "fa-solid fa-trash", Order = 4, Description = "軟刪除附件並通知 FMS 刪除檔案")]
        [RequiresPermission("Example.SAMPLE.DELETE_ATTACHMENT", "刪除範例附件", ActionCategory.Critical)]
        [EndpointSummary("刪除範例附件")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> DeleteAttachment(
            [FromRoute] int sampleId, [FromRoute] Guid attachmentId, CancellationToken cancellationToken)
        {
            var result = await mediator.Send(new DeleteSampleAttachmentCommand(sampleId, attachmentId, CurrentUserId), cancellationToken).ConfigureAwait(false);
            auditor.Record(SampleAuditActions.AttachmentDelete, result.IsSuccess, sampleId, attachmentId, result.IsSuccess ? null : result.Error.Code);
            return result.IsSuccess ? NoContent() : HandleResult(result);
        }

        /// <summary>下載範例附件原檔（FMS 記憶體內串流解密）</summary>
        [HttpGet("{attachmentId:guid}/content")]
        [Produces(MediaTypeNames.Application.Octet)]
        [Function("DownloadSampleAttachment", "下載範例附件", Icon = "fa-solid fa-download", Order = 3, Description = "下載附件原檔")]
        [RequiresPermission("Example.SAMPLE.DOWNLOAD", "下載範例附件", ActionCategory.Operational)]
        [EndpointSummary("下載範例附件")]
        [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> Download(
            [FromRoute] int sampleId, [FromRoute] Guid attachmentId, CancellationToken cancellationToken)
        {
            var result = await mediator.Send(new DownloadSampleAttachmentQuery(sampleId, attachmentId), cancellationToken).ConfigureAwait(false);
            auditor.Record(SampleAuditActions.AttachmentDownload, result.IsSuccess, sampleId, attachmentId, result.IsSuccess ? result.Value.Metadata.OriginalFileName : result.Error.Code);
            if (!result.IsSuccess)
            {
                return HandleResult(result);
            }

            var download = result.Value!;

            // 檔案不可被快取，並阻止瀏覽器將內容當作網頁解析執行
            Response.Headers.CacheControl = "private, no-store";
            Response.Headers.XContentTypeOptions = "nosniff";
            Response.Headers["Access-Control-Expose-Headers"] = "Content-Disposition";
            Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";

            // FileStreamResult 於回應完成後 Dispose 串流
            return File(download.Content!, download.Metadata.ContentType, download.Metadata.OriginalFileName);
        }
    }
}
