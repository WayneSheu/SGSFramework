using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;

namespace SGS.Modules.REQ.Controllers.V1;

/// <summary>審查與基準治理：送審、撤回、內建三方會簽、重新開啟、基準查詢、驗章與 PDF。</summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/req")]
[ControllerTitle("需求基準", Icon = "fa-solid fa-file-signature", Order = 3, Description = "三方會簽、SHA-256 基準凍結與驗章")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class ReviewsController(RequirementReviewService reviews, ReqExportService exports) : ReqControllerBase
{
    private const string Read = "REQ.DOC.READ";
    private const string Edit = "REQ.DOC.EDIT";
    private const string BaselineRead = "REQ.BASELINE.READ";
    private const string Freeze = "REQ.BASELINE.FREEZE";

    /// <summary>審查狀態（送審雜湊、目前雜湊、會簽人與簽核紀錄）</summary>
    [HttpGet("documents/{id:guid}/review")]
    [Function("GetRequirementReview", "審查狀態", Order = 1, Description = "送審雜湊與會簽進度")]
    [RequiresPermission(Read, "檢視需求文件")]
    [ProducesResponseType(typeof(ReviewStatusDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ReviewStatusDto>> Status(Guid id, CancellationToken ct = default) =>
        FromResult(await reviews.GetStatusAsync(await CallerAsync(ct).ConfigureAwait(false), id, ct).ConfigureAwait(false));

    /// <summary>送審（鎖定 SHA-256；系統配置啟用時走工作流程）</summary>
    [HttpPost("documents/{id:guid}/review")]
    [Function("SubmitRequirementReview", "需求送審", Order = 2, Description = "送出三方會簽")]
    [RequiresPermission(Edit, "編輯需求文件", ActionCategory.Operational)]
    [ProducesResponseType(typeof(ReviewStatusDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ReviewStatusDto>> Submit(Guid id, [FromBody] SubmitReviewRequest request, CancellationToken ct = default) =>
        FromResult(await reviews.SubmitAsync(await CallerAsync(ct).ConfigureAwait(false), id, request, ct).ConfigureAwait(false));

    /// <summary>撤回送審</summary>
    [HttpPost("documents/{id:guid}/review/withdrawal")]
    [Function("WithdrawRequirementReview", "撤回送審", Order = 3, Description = "撤回審查中的需求文件")]
    [RequiresPermission(Edit, "編輯需求文件", ActionCategory.Operational)]
    [ProducesResponseType(typeof(ReviewStatusDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ReviewStatusDto>> Withdraw(Guid id, [FromBody] WithdrawRequest? request, CancellationToken ct = default) =>
        FromResult(await reviews.WithdrawAsync(await CallerAsync(ct).ConfigureAwait(false), id, request ?? new WithdrawRequest(null), ct).ConfigureAwait(false));

    /// <summary>內建會簽（PM／架構師／研發代表；送審人不得簽、一人一角色）</summary>
    [HttpPost("documents/{id:guid}/signoffs")]
    [Function("SignRequirementBaseline", "需求會簽", Order = 4, Description = "核准或駁回需求基準")]
    [RequiresPermission(Freeze, "會簽並凍結需求基準", ActionCategory.Critical)]
    [ProducesResponseType(typeof(ReviewStatusDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ReviewStatusDto>> Sign(Guid id, [FromBody] SignoffRequest request, CancellationToken ct = default) =>
        FromResult(await reviews.SignAsync(await CallerAsync(ct).ConfigureAwait(false), id, request, ct).ConfigureAwait(false));

    /// <summary>重新開啟已凍結文件（修訂版 +1，原基準保留至新版凍結）</summary>
    [HttpPost("documents/{id:guid}/reopening")]
    [Function("ReopenRequirementDocument", "重新開啟需求", Order = 5, Description = "以新修訂版修改已凍結的需求")]
    [RequiresPermission(Edit, "編輯需求文件", ActionCategory.Operational)]
    [ProducesResponseType(typeof(ReviewStatusDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ReviewStatusDto>> Reopen(Guid id, [FromBody] WithdrawRequest request, CancellationToken ct = default) =>
        FromResult(await reviews.ReopenAsync(await CallerAsync(ct).ConfigureAwait(false), id, request, ct).ConfigureAwait(false));

    /// <summary>客戶澄清確認單 PDF（A4，A／B／C 勾選）</summary>
    [HttpGet("documents/{id:guid}/clarification-checklist")]
    [Function("ExportRequirementChecklist", "澄清確認單", Order = 6, Description = "下載客戶澄清確認單 PDF")]
    [RequiresPermission(Read, "檢視需求文件")]
    [Produces(MediaTypeNames.Application.Pdf)]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    public async Task<ActionResult> Checklist(Guid id, [FromQuery] bool openOnly = true, CancellationToken ct = default)
    {
        var result = await exports.GetChecklistPdfAsync(await CallerAsync(ct).ConfigureAwait(false), id, openOnly, ct).ConfigureAwait(false);
        return result.Value is { } file ? File(file.Content, MediaTypeNames.Application.Pdf, file.FileName) : ProblemFrom(result.Error ?? ReqError.NotFound());
    }

    /// <summary>文件的基準版本清單</summary>
    [HttpGet("documents/{id:guid}/baselines")]
    [Function("ListRequirementBaselines", "需求基準清單", Order = 10, Description = "列出已凍結的基準版本")]
    [RequiresPermission(BaselineRead, "檢視需求基準")]
    [ProducesResponseType(typeof(IReadOnlyList<BaselineListDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<BaselineListDto>>> Baselines(Guid id, CancellationToken ct = default) =>
        Ok(await reviews.ListBaselinesAsync(await CallerAsync(ct).ConfigureAwait(false), id, ct).ConfigureAwait(false));

    /// <summary>取得基準（Canonical 內容與會簽紀錄）</summary>
    [HttpGet("baselines/{baselineId:guid}")]
    [Function("GetRequirementBaseline", "取得需求基準", Order = 11, Description = "基準內容與雜湊")]
    [RequiresPermission(BaselineRead, "檢視需求基準")]
    [ProducesResponseType(typeof(BaselineDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<BaselineDto>> Baseline(Guid baselineId, CancellationToken ct = default) =>
        FromResult(await reviews.GetBaselineAsync(await CallerAsync(ct).ConfigureAwait(false), baselineId, ct).ConfigureAwait(false));

    /// <summary>驗章：重算 SHA-256 比對</summary>
    [HttpPost("baselines/{baselineId:guid}/verification")]
    [Function("VerifyRequirementBaseline", "基準驗章", Order = 12, Description = "重算凍結內容雜湊並比對")]
    [RequiresPermission(BaselineRead, "檢視需求基準")]
    [ProducesResponseType(typeof(VerifyResultDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<VerifyResultDto>> Verify(Guid baselineId, CancellationToken ct = default) =>
        FromResult(await reviews.VerifyAsync(await CallerAsync(ct).ConfigureAwait(false), baselineId, ct).ConfigureAwait(false));

    /// <summary>下載基準 PDF（含 SHA-256 與會簽軌跡）</summary>
    [HttpGet("baselines/{baselineId:guid}/pdf")]
    [Function("ExportRequirementBaselinePdf", "下載基準 PDF", Order = 13, Description = "下載凍結基準 PDF")]
    [RequiresPermission(BaselineRead, "檢視需求基準")]
    [Produces(MediaTypeNames.Application.Pdf)]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    public async Task<ActionResult> BaselinePdf(Guid baselineId, CancellationToken ct = default)
    {
        var result = await exports.GetBaselinePdfAsync(await CallerAsync(ct).ConfigureAwait(false), baselineId, ct).ConfigureAwait(false);
        return result.Value is { } file ? File(file.Content, MediaTypeNames.Application.Pdf, file.FileName) : ProblemFrom(result.Error ?? ReqError.NotFound());
    }
}
