using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using SGS.Modules.MTG.Application.Contracts;
using SGS.Modules.MTG.Application.Services;
using SGSFramework.AuthTokenBucket.Abstractions;

namespace SGS.Modules.MTG.Controllers.V1;

/// <summary>
/// 以會議識別碼進入的端點（會議、逐字稿、紀要、音檔、待辦）共用的專案可見性檢查：
/// 會議關聯了 PMS 專案而目前使用者看不到該專案時，回 404（與不存在無法區分）。沒有關聯專案的會議不受影響。
/// 以 <c>[TypeFilter(typeof(MeetingAccessFilter))]</c> 掛在控制器上；路由參數取 <c>meetingId</c>，
/// 或在 <c>MeetingsController</c> 取 <c>id</c>（其他控制器的 id 是別種資源，不可誤判成會議）。
/// </summary>
public sealed class MeetingAccessFilter(MeetingAccessService access, IPermissionAuthorizationService permissions) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var meetingId = ResolveMeetingId(context);
        if (meetingId is { } id)
        {
            var user = context.HttpContext.User;
            var userId = Guid.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var u) ? u : Guid.Empty;
            var ct = context.HttpContext.RequestAborted;
            var viewAll = await permissions.HasPermissionAsync(user, "PMS.PROJECT.ADMIN", ct).ConfigureAwait(false);

            if (!await access.CanAccessAsync(id, new ProjectScope(userId, viewAll), ct).ConfigureAwait(false))
            {
                var problem = new ProblemDetails
                {
                    Status = StatusCodes.Status404NotFound,
                    Title = "找不到資料",
                    Detail = "找不到會議。",
                    Instance = context.HttpContext.Request.Path
                };
                problem.Extensions["code"] = "MTG_NOT_FOUND";
                problem.Extensions["traceId"] = context.HttpContext.TraceIdentifier;
                context.Result = new ObjectResult(problem) { StatusCode = StatusCodes.Status404NotFound };
                return;
            }
        }

        await next().ConfigureAwait(false);
    }

    private static Guid? ResolveMeetingId(ActionExecutingContext context)
    {
        var route = context.RouteData.Values;
        if (route.TryGetValue("meetingId", out var m) && Guid.TryParse(m?.ToString(), out var meetingId)) return meetingId;

        var controller = (context.ActionDescriptor as ControllerActionDescriptor)?.ControllerName;
        if (controller == "Meetings" && route.TryGetValue("id", out var i) && Guid.TryParse(i?.ToString(), out var id)) return id;
        return null;
    }
}
