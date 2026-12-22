using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;

namespace SGS.Modules.REQ.Controllers.V1;

/// <summary>Mermaid 圖表與 HTML 原型：AI 產生、自我修正、人工編修。</summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/req")]
[ControllerTitle("需求圖表與原型", Icon = "fa-solid fa-diagram-project", Order = 4, Description = "AI 產生 Mermaid 圖與 HTML 原型")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class ArtifactsController(ReqArtifactService artifacts, ReqInteractiveJobService jobs) : ReqControllerBase
{
    private const string Read = "REQ.DOC.READ";
    private const string Edit = "REQ.DOC.EDIT";
    private const string AiRun = "REQ.AI.RUN";

    /// <summary>文件的產出物清單</summary>
    [HttpGet("documents/{id:guid}/artifacts")]
    [RequiresPermission(Read, "檢視需求文件")]
    [ProducesResponseType(typeof(IReadOnlyList<ArtifactListDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<ArtifactListDto>>> List(Guid id, CancellationToken ct = default) =>
        FromResult(await artifacts.ListAsync(await CallerAsync(ct).ConfigureAwait(false), id, ct).ConfigureAwait(false));

    /// <summary>產出物內容</summary>
    [HttpGet("artifacts/{artifactId:guid}")]
    [RequiresPermission(Read, "檢視需求文件")]
    [ProducesResponseType(typeof(ArtifactDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ArtifactDto>> Get(Guid artifactId, CancellationToken ct = default) =>
        FromResult(await artifacts.GetAsync(await CallerAsync(ct).ConfigureAwait(false), artifactId, ct).ConfigureAwait(false));

    /// <summary>以地端 LLM 產生 Mermaid 圖或 HTML 原型（非同步，回 202；成果以 ai-jobs/{id} 的 resultId 取得）</summary>
    [HttpPost("documents/{id:guid}/artifacts")]
    [RequestSizeLimit(16 * 1024)]
    [Function("GenerateRequirementArtifact", "產生圖表／原型", Order = 1, Description = "AI 產生 Mermaid 圖或 HTML 原型")]
    [RequiresPermission(AiRun, "執行 AI 需求萃取", ActionCategory.Operational)]
    [ProducesResponseType(typeof(AiJobDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<AiJobDto>> Generate(Guid id, [FromBody] GenerateArtifactRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken ct = default) =>
        AcceptedJob(await jobs.SubmitArtifactAsync(await CallerAsync(ct).ConfigureAwait(false), id, request, idempotencyKey, ct).ConfigureAwait(false));

    /// <summary>mermaid.parse 失敗時由 LLM 自我修正（上限 3 次；非同步，回 202）</summary>
    [HttpPost("artifacts/{artifactId:guid}/self-correction")]
    [RequestSizeLimit(16 * 1024)]
    [RequiresPermission(AiRun, "執行 AI 需求萃取", ActionCategory.Operational)]
    [ProducesResponseType(typeof(AiJobDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<AiJobDto>> SelfCorrect(Guid artifactId, [FromBody] SelfCorrectRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken ct = default) =>
        AcceptedJob(await jobs.SubmitSelfCorrectAsync(await CallerAsync(ct).ConfigureAwait(false), artifactId, request, idempotencyKey, ct).ConfigureAwait(false));

    /// <summary>手動編修 Mermaid 原始碼</summary>
    [HttpPut("artifacts/{artifactId:guid}")]
    [RequestSizeLimit(64 * 1024)]
    [RequiresPermission(Edit, "編輯需求文件", ActionCategory.Operational)]
    [ProducesResponseType(typeof(ArtifactDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ArtifactDto>> Update(Guid artifactId, [FromBody] UpdateArtifactRequest request, CancellationToken ct = default) =>
        FromResult(await artifacts.UpdateAsync(await CallerAsync(ct).ConfigureAwait(false), artifactId, request, ct).ConfigureAwait(false));

    /// <summary>刪除產出物</summary>
    [HttpDelete("artifacts/{artifactId:guid}")]
    [RequiresPermission(Edit, "編輯需求文件", ActionCategory.Operational)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> Delete(Guid artifactId, CancellationToken ct = default)
    {
        var result = await artifacts.DeleteAsync(await CallerAsync(ct).ConfigureAwait(false), artifactId, ct).ConfigureAwait(false);
        return result.IsSuccess ? NoContent() : ProblemFrom(result.Error ?? ReqError.NotFound());
    }
}
