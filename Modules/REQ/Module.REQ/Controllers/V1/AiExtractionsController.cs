using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;

namespace SGS.Modules.REQ.Controllers.V1;

/// <summary>AI 萃取：來源（RFP 上傳／MTG 會議）、送出非同步萃取作業（202 + Idempotency-Key）與作業狀態。</summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/req")]
[ControllerTitle("AI 需求萃取", Icon = "fa-solid fa-wand-magic-sparkles", Order = 2, Description = "從訪談逐字稿或 RFP 萃取六大維度、需求條目與澄清題")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class AiExtractionsController(ReqAiJobService jobs) : ReqControllerBase
{
    private const long MaxUploadBytes = 30L * 1024 * 1024;

    /// <summary>可作為來源的會議（依 MTG 可見範圍）</summary>
    [HttpPost("meeting-sources/search")]
    [Function("SearchRequirementMeetingSources", "查詢會議來源", Order = 1, Description = "列出可萃取需求的會議逐字稿")]
    [RequiresPermission("REQ.AI.RUN", "執行 AI 需求萃取", ActionCategory.Operational)]
    [ProducesResponseType(typeof(IReadOnlyList<MeetingSourceDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<MeetingSourceDto>>> SearchMeetings([FromBody] MeetingSourceSearchRequest? request, CancellationToken ct = default) =>
        Ok(await jobs.SearchMeetingsAsync(await CallerAsync(ct).ConfigureAwait(false), request?.Keyword, ct).ConfigureAwait(false));

    /// <summary>上傳 RFP（PDF／DOCX／TXT）</summary>
    [HttpPost("documents/{id:guid}/source-files")]
    [RequestSizeLimit(MaxUploadBytes + 1_048_576)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUploadBytes + 1_048_576)]
    [Function("UploadRequirementSource", "上傳 RFP", Order = 2, Description = "上傳需求來源文件")]
    [RequiresPermission("REQ.DOC.EDIT", "編輯需求文件", ActionCategory.Operational)]
    [ProducesResponseType(typeof(UploadedSourceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    public async Task<ActionResult<UploadedSourceDto>> Upload(Guid id, IFormFile? file, CancellationToken ct = default)
    {
        if (file is null || file.Length == 0) return ProblemFrom(ReqError.Validation("請選擇要上傳的檔案。"));
        if (file.Length > MaxUploadBytes) return ProblemFrom(ReqError.Validation($"檔案不可超過 {MaxUploadBytes / 1024 / 1024} MB。"));
        await using var stream = file.OpenReadStream();
        return FromResult(await jobs.UploadSourceAsync(await CallerAsync(ct).ConfigureAwait(false), id, stream, file.FileName, ct).ConfigureAwait(false));
    }

    /// <summary>送出 AI 萃取（非同步，回 202；相同 Idempotency-Key 回傳原作業）</summary>
    [HttpPost("documents/{id:guid}/ai-extractions")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    [Function("StartRequirementExtraction", "執行 AI 萃取", Order = 3, Description = "以地端 LLM 萃取需求草稿")]
    [RequiresPermission("REQ.AI.RUN", "執行 AI 需求萃取", ActionCategory.Operational)]
    [ProducesResponseType(typeof(AiJobDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<AiJobDto>> StartExtraction(Guid id, [FromBody] ExtractionRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken ct = default)
    {
        var result = await jobs.StartExtractionAsync(await CallerAsync(ct).ConfigureAwait(false), id, request, idempotencyKey, ct).ConfigureAwait(false);
        if (result is not { IsSuccess: true, Value: { } job }) return ProblemFrom(result.Error ?? ReqError.NotFound());
        if (result.Error is null && job.Status is Infrastructure.Entities.AiJobStatus.Queued or Infrastructure.Entities.AiJobStatus.Running)
            Response.Headers.RetryAfter = "5";
        return AcceptedAtAction(nameof(GetJob), new { jobId = job.Id, version = "1" }, job);
    }

    /// <summary>AI 作業狀態</summary>
    [HttpGet("ai-jobs/{jobId:guid}")]
    [Function("GetRequirementAiJob", "AI 作業狀態", Order = 4, Description = "查詢 AI 作業進度")]
    [RequiresPermission("REQ.DOC.READ", "檢視需求文件")]
    [ProducesResponseType(typeof(AiJobDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<AiJobDto>> GetJob(Guid jobId, CancellationToken ct = default) =>
        FromResult(await jobs.GetJobAsync(await CallerAsync(ct).ConfigureAwait(false), jobId, ct).ConfigureAwait(false));

    /// <summary>需求文件的 AI 作業紀錄</summary>
    [HttpGet("documents/{id:guid}/ai-jobs")]
    [Function("ListRequirementAiJobs", "AI 作業紀錄", Order = 5, Description = "需求文件的 AI 作業紀錄")]
    [RequiresPermission("REQ.DOC.READ", "檢視需求文件")]
    [ProducesResponseType(typeof(IReadOnlyList<AiJobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AiJobDto>>> ListJobs(Guid id, CancellationToken ct = default) =>
        Ok(await jobs.ListJobsAsync(await CallerAsync(ct).ConfigureAwait(false), id, ct).ConfigureAwait(false));
}

/// <summary>會議來源查詢條件。</summary>
public sealed record MeetingSourceSearchRequest(string? Keyword);
