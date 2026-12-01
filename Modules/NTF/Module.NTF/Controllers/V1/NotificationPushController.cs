using System.Net.Mime;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.NTF.Application.Contracts;
using SGS.Modules.NTF.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;

namespace SGS.Modules.NTF.Controllers.V1;

/// <summary>
/// 我的 Web Push 訂閱：取得 VAPID 公鑰、登記 / 解除瀏覽器訂閱、發送測試推播。所有端點僅需登入（[AuthenticatedOnly]）。
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/notifications/push")]
[ControllerTitle("桌面推播", Icon = "fa-solid fa-desktop", Order = 3, Description = "瀏覽器 Web Push 訂閱管理")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class NotificationPushController(IPushSubscriptionService subscriptions) : ControllerBase
{
    /// <summary>Web Push 是否啟用與 VAPID 公鑰（applicationServerKey）</summary>
    [HttpGet("config")]
    [Function("NtfGetPushConfig", "推播設定", Icon = "fa-solid fa-key", Order = 1, Description = "取得 Web Push 是否啟用與 VAPID 公鑰")]
    [AuthenticatedOnly]
    [ProducesResponseType(typeof(PushConfigDto), StatusCodes.Status200OK)]
    public IActionResult GetConfig() => Ok(subscriptions.GetConfig());

    /// <summary>登記（或更新）目前瀏覽器的推播訂閱</summary>
    [HttpPost("subscriptions")]
    [Function("NtfSubscribePush", "登記推播訂閱", Icon = "fa-solid fa-bell", Order = 2, Description = "登記目前瀏覽器的 Web Push 訂閱")]
    [AuthenticatedOnly]
    [ProducesResponseType(typeof(PushSubscribeResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Subscribe([FromBody] PushSubscribeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (CurrentUserId() is not { } userId) return Unauthorized();

        var result = await subscriptions.SubscribeAsync(userId, request, Request.Headers.UserAgent.ToString(), cancellationToken).ConfigureAwait(false);
        return result.Success
            ? Ok(result)
            : Problem(statusCode: StatusCodes.Status400BadRequest, title: "無法登記推播訂閱", detail: result.Error);
    }

    /// <summary>解除目前瀏覽器的推播訂閱（登出或關閉桌面通知時呼叫）</summary>
    [HttpPost("subscriptions/remove")]
    [Function("NtfUnsubscribePush", "解除推播訂閱", Icon = "fa-solid fa-bell-slash", Order = 3, Description = "解除目前瀏覽器的 Web Push 訂閱")]
    [AuthenticatedOnly]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Unsubscribe([FromBody] PushUnsubscribeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await subscriptions.UnsubscribeAsync(request.Endpoint, cancellationToken).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>發一則測試推播到自己所有已登記的裝置</summary>
    [HttpPost("test")]
    [Function("NtfTestPush", "測試推播", Icon = "fa-solid fa-vial", Order = 4, Description = "以 Web Push 發送測試推播給自己")]
    [AuthenticatedOnly]
    [ProducesResponseType(typeof(PushTestResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> SendTest(CancellationToken cancellationToken = default)
    {
        if (CurrentUserId() is not { } userId) return Unauthorized();
        return Ok(await subscriptions.SendTestAsync(userId, cancellationToken).ConfigureAwait(false));
    }

    private string? CurrentUserId()
    {
        var id = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return string.IsNullOrWhiteSpace(id) ? null : id;
    }
}
