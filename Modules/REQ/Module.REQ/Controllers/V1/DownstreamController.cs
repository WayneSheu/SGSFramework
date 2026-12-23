using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;

namespace SGS.Modules.REQ.Controllers.V1;

/// <summary>下游整合：依凍結基準拆解工單推送 PMS、建立 QTN 報價草稿（經 Outbox 非同步執行）。</summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/req")]
[ControllerTitle("需求下游整合", Icon = "fa-solid fa-share-nodes", Order = 5, Description = "工單拆解、PMS 工單推送、QTN 報價草稿")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class DownstreamController(ReqDownstreamService downstream, ReqInteractiveJobService jobs, ReqLinkService links) : ReqControllerBase
{
    private const string Read = "REQ.DOC.READ";
    private const string AiRun = "REQ.AI.RUN";
    private const string Push = "REQ.PUSH.MANAGE";

    /// <summary>可關聯的 PMS 專案（只列本人為成員且進行中的專案，最多 50 筆；PMS 未安裝時為空清單）</summary>
    [HttpPost("project-options/search")]
    [RequestSizeLimit(4 * 1024)]
    [RequiresPermission(Read, "檢視需求文件")]
    [ProducesResponseType(typeof(IReadOnlyList<LinkOptionDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<LinkOptionDto>>> SearchProjects([FromBody] LinkOptionSearchRequest? request, CancellationToken ct = default) =>
        Ok(await links.SearchProjectsAsync(await CallerAsync(ct).ConfigureAwait(false), request?.Keyword, ct).ConfigureAwait(false));

    /// <summary>可關聯的 QTN 商機（只列本人為業務且進行中的商機，最多 50 筆；QTN 未安裝時為空清單）</summary>
    [HttpPost("opportunity-options/search")]
    [RequestSizeLimit(4 * 1024)]
    [RequiresPermission(Read, "檢視需求文件")]
    [ProducesResponseType(typeof(IReadOnlyList<LinkOptionDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<LinkOptionDto>>> SearchOpportunities([FromBody] LinkOptionSearchRequest? request, CancellationToken ct = default) =>
        Ok(await links.SearchOpportunitiesAsync(await CallerAsync(ct).ConfigureAwait(false), request?.Keyword, ct).ConfigureAwait(false));

    /// <summary>需求文件關聯的專案、商機名稱，以及開 CR 會使用的專案</summary>
    [HttpGet("documents/{id:guid}/links")]
    [RequiresPermission(Read, "檢視需求文件")]
    [ProducesResponseType(typeof(DocumentLinksDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DocumentLinksDto>> GetLinks(Guid id, CancellationToken ct = default) =>
        FromResult(await downstream.GetLinksAsync(await CallerAsync(ct).ConfigureAwait(false), id, ct).ConfigureAwait(false));

    /// <summary>生效基準與先前推送到該專案的版本差異、變更單狀態與是否可推送（projectId 省略時用關聯或最近推送的專案）</summary>
    [HttpGet("documents/{id:guid}/baseline-change")]
    [RequiresPermission(Read, "檢視需求文件")]
    [ProducesResponseType(typeof(BaselineChangeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<BaselineChangeDto>> GetBaselineChange(Guid id, [FromQuery] Guid? projectId = null, CancellationToken ct = default) =>
        FromResult(await downstream.GetBaselineChangeAsync(await CallerAsync(ct).ConfigureAwait(false), id, projectId, ct).ConfigureAwait(false));

    /// <summary>依基準差異於 PMS 開立一張需求變更單（同一版基準冪等；須為專案 PM）</summary>
    [HttpPost("documents/{id:guid}/baseline-change/change-request")]
    [RequestSizeLimit(4 * 1024)]
    [RequiresPermission(Push, "推送下游工單與報價", ActionCategory.Operational)]
    [ProducesResponseType(typeof(BaselineChangeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<BaselineChangeDto>> OpenBaselineChangeRequest(Guid id, [FromBody] OpenBaselineChangeRequest request, CancellationToken ct = default) =>
        FromResult(await downstream.OpenBaselineChangeRequestAsync(await CallerAsync(ct).ConfigureAwait(false), id, request, ct).ConfigureAwait(false));

    /// <summary>以 AI 依凍結基準拆解 INVEST 工單計畫（曾推送先前版本時只拆解差異；非同步，回 202；計畫 Id 以 ai-jobs/{id} 的 resultId 取得）</summary>
    [HttpPost("documents/{id:guid}/ticket-plans")]
    [RequestSizeLimit(4 * 1024)]
    [RequiresPermission(AiRun, "執行 AI 需求萃取", ActionCategory.Operational)]
    [ProducesResponseType(typeof(AiJobDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<AiJobDto>> GeneratePlan(Guid id, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        [FromQuery] Guid? projectId = null, CancellationToken ct = default) =>
        AcceptedJob(await jobs.SubmitTicketPlanAsync(await CallerAsync(ct).ConfigureAwait(false), id, idempotencyKey, ct, projectId).ConfigureAwait(false));

    /// <summary>工單計畫內容與驗證結果</summary>
    [HttpGet("ticket-plans/{artifactId:guid}")]
    [RequiresPermission(Read, "檢視需求文件")]
    [ProducesResponseType(typeof(TicketPlanDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TicketPlanDto>> GetPlan(Guid artifactId, CancellationToken ct = default) =>
        FromResult(await downstream.GetTicketPlanAsync(await CallerAsync(ct).ConfigureAwait(false), artifactId, ct).ConfigureAwait(false));

    /// <summary>人工修訂工單計畫</summary>
    [HttpPut("ticket-plans/{artifactId:guid}")]
    [RequestSizeLimit(512 * 1024)]
    [RequiresPermission(Push, "推送下游工單與報價", ActionCategory.Operational)]
    [ProducesResponseType(typeof(TicketPlanDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<TicketPlanDto>> UpdatePlan(Guid artifactId, [FromBody] UpdateTicketPlanRequest request, CancellationToken ct = default) =>
        FromResult(await downstream.UpdateTicketPlanAsync(await CallerAsync(ct).ConfigureAwait(false), artifactId, request, ct).ConfigureAwait(false));

    /// <summary>推送工單計畫至 PMS 專案（202，背景執行；下游以標記冪等）</summary>
    [HttpPost("documents/{id:guid}/pushes/pms-tasks")]
    [RequestSizeLimit(4 * 1024)]
    [RequiresPermission(Push, "推送下游工單與報價", ActionCategory.Operational)]
    [ProducesResponseType(typeof(PushDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<PushDto>> PushTickets(Guid id, [FromBody] PushTicketsRequest request, CancellationToken ct = default) =>
        AcceptedResult(await downstream.PushTicketsAsync(await CallerAsync(ct).ConfigureAwait(false), id, request, ct).ConfigureAwait(false));

    /// <summary>依凍結基準建立 QTN 報價草稿（202，背景執行；只建草稿不送審）</summary>
    [HttpPost("documents/{id:guid}/pushes/qtn-quote")]
    [RequestSizeLimit(4 * 1024)]
    [RequiresPermission(Push, "推送下游工單與報價", ActionCategory.Operational)]
    [ProducesResponseType(typeof(PushDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<PushDto>> PushQuote(Guid id, [FromBody] PushQuoteRequest request, CancellationToken ct = default) =>
        AcceptedResult(await downstream.PushQuoteAsync(await CallerAsync(ct).ConfigureAwait(false), id, request, ct).ConfigureAwait(false));

    /// <summary>推送紀錄</summary>
    [HttpGet("documents/{id:guid}/pushes")]
    [RequiresPermission(Read, "檢視需求文件")]
    [ProducesResponseType(typeof(IReadOnlyList<PushDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<PushDto>>> ListPushes(Guid id, CancellationToken ct = default) =>
        FromResult(await downstream.ListPushesAsync(await CallerAsync(ct).ConfigureAwait(false), id, ct).ConfigureAwait(false));

    private ActionResult<PushDto> AcceptedResult(ReqResult<PushDto> result) =>
        result.Value is { } p ? Accepted(p) : ProblemFrom(result.Error ?? ReqError.NotFound());
}

/// <summary>範疇蔓延偵測與處置（開 PMS CR 或忽略）。</summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/req")]
[ControllerTitle("範疇蔓延偵測", Icon = "fa-solid fa-magnifying-glass-chart", Order = 6, Description = "比對凍結基準，偵測範圍外與新需求，開立變更需求")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class ScopeChecksController(ReqScopeService scope, ReqInteractiveJobService jobs) : ReqControllerBase
{
    private const string Read = "REQ.DOC.READ";
    private const string Manage = "REQ.SCOPE.MANAGE";

    /// <summary>以貼上文字或 MTG 會議比對凍結基準（非同步，回 202；完成後以 scope-findings 讀取結果）</summary>
    [HttpPost("documents/{id:guid}/scope-checks")]
    [RequestSizeLimit(1024 * 1024)]
    [RequiresPermission(Manage, "範疇蔓延偵測與處置", ActionCategory.Operational)]
    [ProducesResponseType(typeof(AiJobDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<AiJobDto>> Check(Guid id, [FromBody] ScopeCheckRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken ct = default) =>
        AcceptedJob(await jobs.SubmitScopeCheckAsync(await CallerAsync(ct).ConfigureAwait(false), id, request, idempotencyKey, ct).ConfigureAwait(false));

    /// <summary>偵測結果清單</summary>
    [HttpGet("documents/{id:guid}/scope-findings")]
    [RequiresPermission(Read, "檢視需求文件")]
    [ProducesResponseType(typeof(IReadOnlyList<ScopeFindingDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ScopeFindingDto>>> List(Guid id, [FromQuery] bool pendingOnly = false, CancellationToken ct = default) =>
        FromResult(await scope.ListAsync(await CallerAsync(ct).ConfigureAwait(false), id, pendingOnly, ct).ConfigureAwait(false));

    /// <summary>於 PMS 開立變更需求（CR）</summary>
    [HttpPost("scope-findings/{findingId:guid}/change-request")]
    [RequestSizeLimit(1024)]
    [RequiresPermission(Manage, "範疇蔓延偵測與處置", ActionCategory.Operational)]
    [ProducesResponseType(typeof(ScopeFindingDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<ScopeFindingDto>> OpenCr(Guid findingId, CancellationToken ct = default) =>
        FromResult(await scope.OpenChangeRequestAsync(await CallerAsync(ct).ConfigureAwait(false), findingId, ct).ConfigureAwait(false));

    /// <summary>忽略偵測結果（需填理由）</summary>
    [HttpPost("scope-findings/{findingId:guid}/dismissal")]
    [RequestSizeLimit(4 * 1024)]
    [RequiresPermission(Manage, "範疇蔓延偵測與處置", ActionCategory.Operational)]
    [ProducesResponseType(typeof(ScopeFindingDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ScopeFindingDto>> Ignore(Guid findingId, [FromBody] DisposeFindingRequest request, CancellationToken ct = default) =>
        FromResult(await scope.IgnoreAsync(await CallerAsync(ct).ConfigureAwait(false), findingId, request, ct).ConfigureAwait(false));
}
