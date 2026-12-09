using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;

namespace SGS.Modules.DFM.Controllers.V1;

/// <summary>報告版型：管理者為表單上傳 Excel（.xlsx）範本，匯出填寫紀錄時依範本版面輸出報告。</summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/dfm")]
[ControllerTitle("報告版型", Icon = "fa-solid fa-file-excel", Order = 7, Description = "動態表單 Excel 報告版型維護")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class ReportTemplatesController(ReportTemplateService reports) : DfmControllerBase
{
    /// <summary>列出表單的報告版型（含佔位符與 Schema 比對提示）</summary>
    [HttpGet("forms/{formId:guid}/report-templates")]
    [Function("DfmListReportTemplates", "檢視報告版型", Order = 1, Description = "列出表單的報告版型")]
    [RequiresPermission(FormRead, "檢視動態表單定義")]
    [ProducesResponseType(typeof(IReadOnlyList<ReportTemplateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ReportTemplateDto>>> List(Guid formId, [FromQuery] bool includeDisabled = false, CancellationToken ct = default) =>
        FromResult(await reports.ListAsync(formId, includeDisabled, ct).ConfigureAwait(false));

    /// <summary>匯出報告可選用的版型（啟用中；只含名稱）——填寫紀錄頁據此決定「Excel 報告」按鈕是否可用</summary>
    [HttpGet("forms/{formId:guid}/report-templates/available")]
    [Function("DfmAvailableReportTemplates", "可用報告版型", Order = 7, Description = "匯出報告時可選用的版型名稱清單")]
    [RequiresPermission(SubmissionExport, "匯出動態表單填寫紀錄")]
    [ProducesResponseType(typeof(IReadOnlyList<ReportTemplateOptionDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ReportTemplateOptionDto>>> Available(Guid formId, CancellationToken ct = default) =>
        Ok(await reports.AvailableAsync(formId, ct).ConfigureAwait(false));

    /// <summary>可用佔位符對照（依目前發佈版 Schema）</summary>
    [HttpGet("forms/{formId:guid}/report-placeholders")]
    [Function("DfmReportPlaceholders", "報告版型佔位符", Order = 2, Description = "取得可用佔位符對照")]
    [RequiresPermission(FormRead, "檢視動態表單定義")]
    [ProducesResponseType(typeof(IReadOnlyList<ReportPlaceholderDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ReportPlaceholderDto>>> Placeholders(Guid formId, CancellationToken ct = default) =>
        FromResult(await reports.PlaceholdersAsync(formId, ct).ConfigureAwait(false));

    /// <summary>上傳報告版型（.xlsx，2 MB 以內，不可含巨集或外部連結）</summary>
    [HttpPost("forms/{formId:guid}/report-templates")]
    [RequestSizeLimit(3 * 1024 * 1024)]
    [Function("DfmUploadReportTemplate", "上傳報告版型", Order = 3, Description = "為表單上傳 Excel 報告版型", IsMenu = false)]
    [RequiresPermission(ReportManage, "維護動態表單報告版型", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(ReportTemplateDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ReportTemplateDto>> Upload(Guid formId, IFormFile? file, [FromForm] string? name, CancellationToken ct = default)
    {
        if (file is null || file.Length == 0) return ProblemFrom(DfmErrors.Validation("請選擇要上傳的檔案。"));
        if (file.Length > ReportTemplateRenderer.MaxTemplateBytes) return ProblemFrom(DfmErrors.Validation("範本不可超過 2 MB。", "DFM.REPORT_TEMPLATE_INVALID"));

        var actor = await ActorAsync(ct).ConfigureAwait(false);
        await using var stream = file.OpenReadStream();
        using var buffer = new MemoryStream((int)file.Length);
        await stream.CopyToAsync(buffer, ct).ConfigureAwait(false);
        return FromResult(await reports.UploadAsync(formId, name, file.FileName, buffer.ToArray(), actor, ct).ConfigureAwait(false));
    }

    /// <summary>修改報告版型（名稱、啟用、預設）</summary>
    [HttpPut("report-templates/{id:guid}")]
    [Function("DfmUpdateReportTemplate", "修改報告版型", Order = 4, Description = "修改報告版型名稱、啟用與預設")]
    [RequiresPermission(ReportManage, "維護動態表單報告版型", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(ReportTemplateDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ReportTemplateDto>> Update(Guid id, [FromBody] ReportTemplateUpdateRequest request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await reports.UpdateAsync(id, request, actor, ct).ConfigureAwait(false));
    }

    /// <summary>刪除報告版型</summary>
    [HttpDelete("report-templates/{id:guid}")]
    [Function("DfmDeleteReportTemplate", "刪除報告版型", Order = 5, Description = "刪除報告版型")]
    [RequiresPermission(ReportManage, "維護動態表單報告版型", ActionCategory.Administrative)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> Delete(Guid id, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        var result = await reports.DeleteAsync(id, actor, ct).ConfigureAwait(false);
        return result.IsSuccess ? NoContent() : ProblemFrom(result.Error);
    }

    /// <summary>下載範本原檔</summary>
    [HttpGet("report-templates/{id:guid}/download")]
    [Function("DfmDownloadReportTemplate", "下載報告版型", Order = 6, Description = "下載報告版型原檔")]
    [RequiresPermission(FormRead, "檢視動態表單定義")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    public async Task<ActionResult> Download(Guid id, CancellationToken ct = default)
    {
        var result = await reports.DownloadAsync(id, ct).ConfigureAwait(false);
        return result.IsSuccess
            ? File(result.Value.Content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", result.Value.FileName)
            : ProblemFrom(result.Error);
    }
}
