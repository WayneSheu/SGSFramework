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
/// 表單填寫：伺服器端以發佈版 Schema 重算公式、清除隱藏欄位、驗證、檢查資料來源後才寫入；
/// 不具 READ_ALL 權限者只能看到自己的紀錄。
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/dfm/submissions")]
[ControllerTitle("填寫紀錄", Icon = "fa-solid fa-list-check", Order = 3, Description = "動態表單填寫與紀錄")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class SubmissionsController(SubmissionService submissions, SubmissionExportService exports) : DfmControllerBase
{
    /// <summary>查詢填寫紀錄</summary>
    [HttpPost("search")]
    [Function("DfmSearchSubmissions", "填寫紀錄", Icon = "fa-solid fa-list-check", Order = 4, Description = "查詢動態表單填寫紀錄", IsMenu = true, Path = "/sgs.modules.dfm/submissions")]
    [RequiresPermission(SubmissionRead, "檢視動態表單填寫紀錄")]
    [ProducesResponseType(typeof(DfmPage<SubmissionListItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<DfmPage<SubmissionListItemDto>>> Search([FromBody] SubmissionSearchRequest? request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return Ok(await submissions.SearchAsync(request ?? new SubmissionSearchRequest(), actor, ct).ConfigureAwait(false));
    }

    /// <summary>
    /// 查詢全部填寫紀錄（含他人）。同時使 <c>DFM.SUBMISSION.READ_ALL</c> 登錄至權限樹以便授予角色；
    /// 具此權限者在一般查詢、檢視、附件下載與匯出也會看到他人紀錄。
    /// </summary>
    [HttpPost("all/search")]
    [Function("DfmSearchAllSubmissions", "查詢全部填寫紀錄", Order = 11, Description = "查詢所有人的動態表單填寫紀錄")]
    [RequiresPermission(SubmissionReadAll, "檢視全部動態表單填寫紀錄")]
    [ProducesResponseType(typeof(DfmPage<SubmissionListItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<DfmPage<SubmissionListItemDto>>> SearchAll([FromBody] SubmissionSearchRequest? request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        var query = (request ?? new SubmissionSearchRequest()) with { MineOnly = false };
        return Ok(await submissions.SearchAsync(query, actor, ct).ConfigureAwait(false));
    }

    /// <summary>開始填寫：取得表單目前發佈版 Schema 與初始資料</summary>
    [HttpGet("new/{formId:guid}")]
    [Function("DfmNewSubmission", "開始填寫", Order = 1, Description = "取得發佈版 Schema 與預設值")]
    [RequiresPermission(SubmissionFill, "填寫動態表單", ActionCategory.Operational)]
    [ProducesResponseType(typeof(NewSubmissionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<NewSubmissionDto>> New(Guid formId, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await submissions.NewAsync(formId, actor, ct).ConfigureAwait(false));
    }

    /// <summary>預檢（不寫入）：伺服器重算、非同步規則與資料來源檢查</summary>
    [HttpPost("precheck")]
    [Function("DfmPrecheckSubmission", "預檢填寫內容", Order = 2, Description = "送出前於伺服器端驗證")]
    [RequiresPermission(SubmissionFill, "填寫動態表單", ActionCategory.Operational)]
    [ProducesResponseType(typeof(PrecheckResultDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<PrecheckResultDto>> Precheck([FromBody] SaveSubmissionRequest request, [FromQuery] Guid? submissionId, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await submissions.PrecheckAsync(request, submissionId, actor, ct).ConfigureAwait(false));
    }

    /// <summary>新增填寫（submit=false 存草稿；true 直接送出）</summary>
    [HttpPost]
    [Function("DfmCreateSubmission", "新增填寫", Order = 3, Description = "儲存草稿或送出表單")]
    [RequiresPermission(SubmissionFill, "填寫動態表單", ActionCategory.Operational)]
    [ProducesResponseType(typeof(SubmissionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<SubmissionDto>> Create([FromBody] SaveSubmissionRequest request, [FromQuery] bool submit = false, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await submissions.CreateAsync(request, submit, actor, ct).ConfigureAwait(false));
    }

    /// <summary>修改自己的草稿（submit=true 同時送出）</summary>
    [HttpPut("{id:guid}")]
    [Function("DfmUpdateSubmission", "修改填寫", Order = 4, Description = "修改草稿或送出")]
    [RequiresPermission(SubmissionFill, "填寫動態表單", ActionCategory.Operational)]
    [ProducesResponseType(typeof(SubmissionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<SubmissionDto>> Update(Guid id, [FromBody] SaveSubmissionRequest request, [FromQuery] bool submit = false, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await submissions.UpdateAsync(id, request, submit, actor, ct).ConfigureAwait(false));
    }

    /// <summary>取得填寫內容（含當時版本 Schema）</summary>
    [HttpGet("{id:guid}")]
    [Function("DfmGetSubmission", "檢視填寫", Order = 5, Description = "檢視填寫內容")]
    [RequiresPermission(SubmissionRead, "檢視動態表單填寫紀錄")]
    [ProducesResponseType(typeof(SubmissionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<SubmissionDto>> Get(Guid id, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await submissions.GetAsync(id, actor, ct).ConfigureAwait(false));
    }

    /// <summary>填寫歷程（每次儲存／送出／作廢的異動欄位）</summary>
    [HttpGet("{id:guid}/history")]
    [Function("DfmSubmissionHistory", "填寫歷程", Order = 6, Description = "檢視填寫異動紀錄")]
    [RequiresPermission(SubmissionRead, "檢視動態表單填寫紀錄")]
    [ProducesResponseType(typeof(IReadOnlyList<SubmissionHistoryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<SubmissionHistoryDto>>> History(Guid id, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await submissions.HistoryAsync(id, actor, ct).ConfigureAwait(false));
    }

    /// <summary>作廢已送出的紀錄（須填理由）</summary>
    [HttpPost("{id:guid}/void")]
    [Function("DfmVoidSubmission", "作廢填寫", Order = 7, Description = "作廢已送出的填寫紀錄")]
    [RequiresPermission(SubmissionVoid, "作廢動態表單填寫紀錄", ActionCategory.Critical)]
    [ProducesResponseType(typeof(SubmissionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<SubmissionDto>> Void(Guid id, [FromBody] VoidSubmissionRequest request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await submissions.VoidAsync(id, request, actor, ct).ConfigureAwait(false));
    }

    /// <summary>刪除自己的草稿</summary>
    [HttpDelete("{id:guid}")]
    [Function("DfmDeleteSubmissionDraft", "刪除填寫草稿", Order = 8, Description = "刪除自己尚未送出的草稿")]
    [RequiresPermission(SubmissionFill, "填寫動態表單", ActionCategory.Operational)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> DeleteDraft(Guid id, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return NoContentFrom(await submissions.DeleteDraftAsync(id, actor, ct).ConfigureAwait(false));
    }

    /// <summary>匯出單筆填寫紀錄（目前支援 pdf）</summary>
    [HttpGet("{id:guid}/export/{format}")]
    [Function("DfmExportSubmissionPdf", "匯出填寫紀錄 PDF", Order = 9, Description = "匯出單筆填寫紀錄為 PDF")]
    [RequiresPermission(SubmissionExport, "匯出動態表單填寫紀錄")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    public async Task<ActionResult> ExportOne(Guid id, string format, CancellationToken ct = default)
    {
        if (!string.Equals(format, "pdf", StringComparison.OrdinalIgnoreCase))
            return ProblemFrom(DfmErrors.Validation("不支援的匯出格式。"));
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        var result = await exports.PdfAsync(id, actor, ct).ConfigureAwait(false);
        return result.IsSuccess ? File(result.Value.Content, result.Value.ContentType, result.Value.FileName) : ProblemFrom(result.Error);
    }

    /// <summary>以報告版型匯出單筆紀錄（Excel）；未指定 templateId 時使用該表單的預設版型。templateVersion 指定版型版本，asOfSubmission=true 則重現紀錄送出當時生效的版本（預設最新版）</summary>
    [HttpGet("{id:guid}/report")]
    [Function("DfmExportSubmissionReport", "匯出填寫紀錄報告", Order = 11, Description = "以報告版型把單筆填寫紀錄匯出為 Excel")]
    [RequiresPermission(SubmissionExport, "匯出動態表單填寫紀錄")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    public async Task<ActionResult> ExportReport(Guid id, [FromQuery] Guid? templateId = null, [FromQuery] int? templateVersion = null, [FromQuery] bool asOfSubmission = false, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        var result = await exports.ReportBySelectionAsync(id, new ReportSelection(templateId, templateVersion, asOfSubmission), actor, ct).ConfigureAwait(false);
        return result.IsSuccess ? File(result.Value.Content, result.Value.ContentType, result.Value.FileName) : ProblemFrom(result.Error);
    }

    /// <summary>依查詢條件匯出 Excel（須指定表單；主表 + 每個明細子表一張工作表）</summary>
    [HttpPost("export/excel")]
    [Function("DfmExportSubmissionsExcel", "匯出填寫紀錄 Excel", Order = 10, Description = "依條件匯出填寫紀錄為 Excel")]
    [RequiresPermission(SubmissionExport, "匯出動態表單填寫紀錄")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    public async Task<ActionResult> ExportExcel([FromBody] SubmissionSearchRequest request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        var result = await exports.ExcelAsync(request, actor, ct).ConfigureAwait(false);
        return result.IsSuccess ? File(result.Value.Content, result.Value.ContentType, result.Value.FileName) : ProblemFrom(result.Error);
    }
}
