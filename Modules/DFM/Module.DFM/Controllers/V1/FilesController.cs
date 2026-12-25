using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;

namespace SGS.Modules.DFM.Controllers.V1;

/// <summary>
/// 表單附件 / 簽名：上傳至檔案管理（FMS，加密儲存），下載時依所屬填寫紀錄的存取權判斷；
/// 未連結到紀錄的檔案僅上傳者本人可下載。FMS 未安裝時回 502。
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/dfm/files")]
[ControllerTitle("表單附件", Icon = "fa-solid fa-paperclip", Order = 7, Description = "動態表單附件與簽名")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class FilesController(DfmFileService files) : DfmControllerBase
{
    /// <summary>上傳附件或簽名（kind = attachment / signature）</summary>
    [HttpPost("{kind}")]
    [RequestSizeLimit(DfmFileService.MaxAttachmentBytes + 1_048_576)]
    [RequestFormLimits(MultipartBodyLengthLimit = DfmFileService.MaxAttachmentBytes + 1_048_576)]
    [Function("DfmUploadFile", "上傳表單附件", Order = 1, Description = "上傳附件或簽名圖檔")]
    [RequiresPermission(SubmissionFill, "填寫動態表單", ActionCategory.Operational)]
    [ProducesResponseType(typeof(DfmUploadedFileDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DfmUploadedFileDto>> Upload(string kind, IFormFile? file, CancellationToken ct = default)
    {
        if (file is null || file.Length == 0) return ProblemFrom(DfmErrors.Validation("請選擇要上傳的檔案。"));
        var max = string.Equals(kind, "signature", StringComparison.OrdinalIgnoreCase) ? DfmFileService.MaxSignatureBytes : DfmFileService.MaxAttachmentBytes;
        if (file.Length > max) return ProblemFrom(DfmErrors.Validation($"檔案不可超過 {max / 1024 / 1024} MB。"));

        var actor = await ActorAsync(ct).ConfigureAwait(false);
        await using var stream = file.OpenReadStream();
        return FromResult(await files.UploadAsync(kind, stream, file.FileName, actor, ct).ConfigureAwait(false));
    }

    /// <summary>下載附件或簽名</summary>
    [HttpGet("{fileId:guid}")]
    [Function("DfmDownloadFile", "下載表單附件", Order = 2, Description = "下載附件或簽名圖檔")]
    [RequiresPermission(SubmissionRead, "檢視動態表單填寫紀錄")]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK)]
    public async Task<ActionResult> Download(Guid fileId, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        var result = await files.OpenAsync(fileId, actor, ct).ConfigureAwait(false);
        if (result.IsFailure) return ProblemFrom(result.Error);
        var d = result.Value;
        Response.Headers.CacheControl = "private, no-store";
        return File(d.Content!, d.Metadata.ContentType, d.Metadata.OriginalFileName);
    }
}
