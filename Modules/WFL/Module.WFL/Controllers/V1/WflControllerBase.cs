using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.WFL.Application.Contracts;
using SGS.Modules.WFL.Application.Services;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;

namespace SGS.Modules.WFL.Controllers.V1;

/// <summary>
/// WFL 控制器共用：建立 <see cref="WflActor"/>（Claims + 權限檢查）、Result → ProblemDetails 映射。
/// 不沿用 Core ApiControllerBase.Problem：該實作會把 Forbidden 等錯誤一律轉成 500。
/// </summary>
[WflUnauthenticated]
public abstract class WflControllerBase : ControllerBase
{
    public const string ProcessAdmin = "WFL.PROCESS.ADMIN";
    public const string DefinitionManage = "WFL.DEFINITION.MANAGE";
    public const string DefinitionApprove = "WFL.DEFINITION.APPROVE";
    public const string OrgManage = "WFL.ORG.MANAGE";
    public const string DefinitionRead = "WFL.DEFINITION.READ";
    public const string ReportRead = "WFL.REPORT.READ";

    /// <summary>依目前使用者 Claims 與權限建立操作者（具 WFL.PROCESS.ADMIN 者為工作流管理者）。</summary>
    protected async Task<WflActor> ActorAsync(CancellationToken ct)
    {
        var auth = HttpContext.RequestServices.GetRequiredService<IPermissionAuthorizationService>();
        // 取不到使用者識別就拒絕（fail closed）
        var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrWhiteSpace(userId)) throw new UnauthorizedAccessException("缺少使用者識別。");
        // 時間軸與待辦顯示使用者全名（JWT 只有帳號名稱）
        var directory = HttpContext.RequestServices.GetRequiredService<IUserDirectory>();
        var names = await directory.GetDisplayNamesAsync([userId], ct).ConfigureAwait(false);
        var name = names.GetValueOrDefault(userId) ?? User.Identity?.Name ?? userId;
        var admin = await auth.HasPermissionAsync(User, ProcessAdmin, ct).ConfigureAwait(false);
        return new WflActor(userId, name, admin);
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

/// <summary>把 <see cref="UnauthorizedAccessException"/>（缺少使用者識別）轉為 401 ProblemDetails，而非 500。</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class WflUnauthenticatedAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        if (context.Exception is not UnauthorizedAccessException) return;
        var problem = new ProblemDetails { Title = "無法識別使用者，請重新登入。", Status = StatusCodes.Status401Unauthorized, Instance = context.HttpContext.Request.Path };
        problem.Extensions["code"] = "WFL.UNAUTHENTICATED";
        problem.Extensions["traceId"] = context.HttpContext.TraceIdentifier;
        context.Result = new ObjectResult(problem) { StatusCode = StatusCodes.Status401Unauthorized };
        context.ExceptionHandled = true;
    }
}
