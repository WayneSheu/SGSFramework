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
/// 我的通知：鈴鐺未讀摘要、通知中心查詢與標記已讀。所有端點僅需登入（[AuthenticatedOnly]），
/// 一律以權杖中的使用者識別碼過濾，無法讀寫他人通知。已讀狀態會經 SignalR 同步至同一使用者的其他分頁。
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/notifications")]
[ControllerTitle("我的通知", Icon = "fa-solid fa-bell", Order = 1, Description = "個人站內通知查詢與已讀管理")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class NotificationsController(INotificationInboxService inbox) : ControllerBase
{
    /// <summary>未讀數與最新未讀通知（鈴鐺下拉清單）</summary>
    [HttpGet("unread-summary")]
    [Function("NtfGetUnreadSummary", "未讀通知摘要", Icon = "fa-solid fa-bell", Order = 1, Description = "取得自己的未讀數與最新未讀通知")]
    [AuthenticatedOnly]
    [ProducesResponseType(typeof(UnreadSummaryDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetUnreadSummary(CancellationToken cancellationToken = default)
    {
        if (CurrentUserId() is not { } userId) return Unauthorized();
        return Ok(await inbox.GetUnreadSummaryAsync(userId, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>通知中心查詢（分頁）</summary>
    [HttpPost("search")]
    [Function("NtfSearchNotifications", "通知中心", Icon = "fa-solid fa-inbox", Order = 2, Description = "查詢自己的通知（分頁、未讀、分類、關鍵字）")]
    [AuthenticatedOnly]
    [ProducesResponseType(typeof(NotificationPage), StatusCodes.Status200OK)]
    public async Task<IActionResult> Search([FromBody] NotificationSearchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (CurrentUserId() is not { } userId) return Unauthorized();
        return Ok(await inbox.SearchAsync(userId, request, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>標記單筆已讀</summary>
    [HttpPost("{id:long}/read")]
    [Function("NtfMarkNotificationRead", "標記已讀", Icon = "fa-solid fa-check", Order = 3, Description = "將自己的通知標記為已讀")]
    [AuthenticatedOnly]
    [ProducesResponseType(typeof(MarkReadResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> MarkRead(long id, CancellationToken cancellationToken = default)
    {
        if (CurrentUserId() is not { } userId) return Unauthorized();
        return Ok(await inbox.MarkReadAsync(userId, [id], cancellationToken).ConfigureAwait(false));
    }

    /// <summary>批次標記已讀（一次最多 200 筆）</summary>
    [HttpPost("read")]
    [Function("NtfMarkNotificationsRead", "批次標記已讀", Icon = "fa-solid fa-check-double", Order = 4, Description = "將多筆自己的通知標記為已讀")]
    [AuthenticatedOnly]
    [ProducesResponseType(typeof(MarkReadResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> MarkManyRead([FromBody] MarkReadRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (CurrentUserId() is not { } userId) return Unauthorized();
        return Ok(await inbox.MarkReadAsync(userId, request.Ids ?? [], cancellationToken).ConfigureAwait(false));
    }

    /// <summary>全部標記已讀</summary>
    [HttpPost("read-all")]
    [Function("NtfMarkAllNotificationsRead", "全部標記已讀", Icon = "fa-solid fa-check-double", Order = 5, Description = "將自己的所有未讀通知標記為已讀")]
    [AuthenticatedOnly]
    [ProducesResponseType(typeof(MarkReadResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> MarkAllRead(CancellationToken cancellationToken = default)
    {
        if (CurrentUserId() is not { } userId) return Unauthorized();
        return Ok(await inbox.MarkAllReadAsync(userId, cancellationToken).ConfigureAwait(false));
    }

    private string? CurrentUserId()
    {
        var id = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return string.IsNullOrWhiteSpace(id) ? null : id;
    }
}
