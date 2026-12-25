using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using SGSFramework.Core.Ai;
using SGS.Modules.REQ.Application.Contracts;

namespace SGS.Modules.REQ.Controllers.V1;

/// <summary>REQ 控制器共用：呼叫者身分、ReqResult → RFC 9457 ProblemDetails（含 code、traceId）。</summary>
public abstract class ReqControllerBase : ControllerBase
{
    /// <summary>全域檢視權：可看所有需求文件（審查者、PMO）；其餘只看自己建立的。</summary>
    public const string AdminPermission = "REQ.DOC.ADMIN";

    protected Guid CurrentUserId =>
        Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : Guid.Empty;

    protected string Actor =>
        User.Identity?.Name ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "未知使用者";

    protected string TraceId => Activity.Current?.TraceId.ToString() ?? HttpContext.TraceIdentifier;

    protected async Task<ReqCaller> CallerAsync(CancellationToken ct)
    {
        var viewAll = await HttpContext.RequestServices.GetRequiredService<SGSFramework.AuthTokenBucket.Abstractions.IPermissionAuthorizationService>()
            .HasPermissionAsync(User, AdminPermission, ct).ConfigureAwait(false);
        return new ReqCaller(CurrentUserId, Actor, viewAll, TraceId, HttpContext.GetVerifiedLabId());
    }

    /// <summary>非同步作業送出結果：成功回 202 + 作業內容（前端以 ai-jobs/{id} 輪詢），失敗回 ProblemDetails。</summary>
    protected ActionResult<AiJobDto> AcceptedJob(ReqResult<AiJobDto> result)
    {
        if (result is not { IsSuccess: true, Value: { } job }) return ProblemFrom(result.Error ?? ReqError.NotFound());
        Response.Headers.RetryAfter = "3";
        return AcceptedAtAction("GetJob", "AiExtractions", new { jobId = job.Id, version = "1" }, job);
    }

    protected ActionResult<T> FromResult<T>(ReqResult<T> result) =>
        result is { IsSuccess: true, Value: { } value } ? Ok(value) : ProblemFrom(result.Error ?? ReqError.NotFound());

    protected ObjectResult ProblemFrom(ReqError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var problem = new ProblemDetails
        {
            Type = $"https://httpstatuses.io/{error.Status}",
            Status = error.Status,
            Title = error.Title,
            Detail = error.Detail,
            Instance = HttpContext.Request.Path
        };
        problem.Extensions["code"] = error.Code;
        problem.Extensions["traceId"] = TraceId;
        problem.Extensions["timestamp"] = DateTime.UtcNow;
        return new ObjectResult(problem) { StatusCode = error.Status, ContentTypes = { "application/problem+json" } };
    }
}
