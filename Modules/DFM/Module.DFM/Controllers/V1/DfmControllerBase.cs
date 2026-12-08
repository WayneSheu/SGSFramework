using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.DFM.Application.Contracts;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;

namespace SGS.Modules.DFM.Controllers.V1;

/// <summary>
/// DFM 控制器共用：建立 <see cref="DfmActor"/>（Claims + 權限檢查）、Result → ProblemDetails 映射。
/// 不沿用 Core ApiControllerBase.Problem：該實作會把 Forbidden 等錯誤一律轉成 500。
/// </summary>
public abstract class DfmControllerBase : ControllerBase
{
    public const string FormRead = "DFM.FORM.READ";
    public const string FormManage = "DFM.FORM.MANAGE";
    public const string FormApprove = "DFM.FORM.APPROVE";
    public const string SubmissionFill = "DFM.SUBMISSION.FILL";
    public const string SubmissionRead = "DFM.SUBMISSION.READ";
    public const string SubmissionReadAll = "DFM.SUBMISSION.READ_ALL";
    public const string SubmissionVoid = "DFM.SUBMISSION.VOID";
    public const string SubmissionExport = "DFM.SUBMISSION.EXPORT";
    public const string LookupManage = "DFM.LOOKUP.MANAGE";
    public const string TemplateManage = "DFM.TEMPLATE.MANAGE";
    public const string UploadPurge = "DFM.UPLOAD.PURGE";

    /// <summary>依目前使用者 Claims 與權限建立操作者。</summary>
    protected async Task<DfmActor> ActorAsync(CancellationToken ct)
    {
        var auth = HttpContext.RequestServices.GetRequiredService<IPermissionAuthorizationService>();
        var readAll = await auth.HasPermissionAsync(User, SubmissionReadAll, ct).ConfigureAwait(false);
        var canVoid = await auth.HasPermissionAsync(User, SubmissionVoid, ct).ConfigureAwait(false);
        var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? string.Empty;
        var name = User.Identity?.Name ?? userId;
        var roles = User.FindAll(ClaimTypes.Role).Select(c => c.Value)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new DfmActor(userId, name, roles, readAll, canVoid);
    }

    protected ActionResult<T> FromResult<T>(Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : ProblemFrom(result.Error);

    protected ActionResult NoContentFrom(Result<bool> result) =>
        result.IsSuccess ? NoContent() : ProblemFrom(result.Error);

    protected ObjectResult ProblemFrom(Error error)
    {
        var status = StatusOf(error.Type);
        ProblemDetails problem;
        if (error is ValidationError validation)
        {
            // 欄位層級錯誤：Code 為欄位路徑（例如 amount、items[0].qty、_form）
            var fields = validation.Errors
                .GroupBy(e => e.Code, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Select(e => e.Message).ToArray(), StringComparer.Ordinal);
            problem = new ValidationProblemDetails(fields) { Title = "表單驗證失敗。" };
            status = StatusCodes.Status400BadRequest;
        }
        else
        {
            problem = new ProblemDetails { Title = error.Message };
        }

        problem.Status = status;
        problem.Instance = HttpContext.Request.Path;
        problem.Extensions["code"] = error.Code;
        problem.Extensions["traceId"] = HttpContext.TraceIdentifier;
        return StatusCode(status, problem);
    }

    internal static int StatusOf(ErrorType type) => type switch
    {
        ErrorType.Validation => StatusCodes.Status400BadRequest,
        ErrorType.NotFound => StatusCodes.Status404NotFound,
        ErrorType.Conflict => StatusCodes.Status409Conflict,
        ErrorType.Unauthorized => StatusCodes.Status401Unauthorized,
        ErrorType.Forbidden => StatusCodes.Status403Forbidden,
        ErrorType.Unprocessable => StatusCodes.Status422UnprocessableEntity,
        ErrorType.DependencyFailure => StatusCodes.Status502BadGateway,
        ErrorType.Unexpected => StatusCodes.Status500InternalServerError,
        _ => StatusCodes.Status400BadRequest
    };
}
