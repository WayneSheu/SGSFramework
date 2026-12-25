using System.Net.Mime;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.NTF.Application.Contracts;
using SGS.Modules.NTF.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.UserNotifications;

namespace SGS.Modules.NTF.Controllers.V1;

/// <summary>
/// 通知管理：發布系統公告（全員或指定角色）、發送測試通知、清除過期通知（供排程以系統帳號 scope: ntf.cleanup 呼叫）。
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/notifications/admin")]
[ControllerTitle("通知管理", Icon = "fa-solid fa-bullhorn", Order = 2, Description = "系統公告發布、測試通知與過期清理")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class NotificationAdminController(
    IUserNotificationPublisher publisher,
    INotificationMaintenanceService maintenance) : ControllerBase
{
    /// <summary>發布系統公告</summary>
    [HttpPost("announcements")]
    [Function("NtfPublishAnnouncement", "發布公告", Icon = "fa-solid fa-bullhorn", Order = 1, Description = "對全體或指定角色發送站內公告通知", IsMenu = true, Path = "/sgs.modules.ntf/announcements")]
    [RequiresPermission("NTF.NOTIFICATION.SEND", "發布系統公告")]
    [ProducesResponseType(typeof(PublishResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> PublishAnnouncement([FromBody] AnnouncementRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Title))
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "標題為必填");

        var roles = (request.RoleNames ?? []).Where(r => !string.IsNullOrWhiteSpace(r)).ToList();
        if (!request.AllUsers && roles.Count == 0)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "請選擇發送對象", detail: "請勾選全體使用者或至少一個角色。");

        var severity = Enum.IsDefined(typeof(NotificationSeverity), request.Severity)
            ? (NotificationSeverity)request.Severity
            : NotificationSeverity.Info;

        var result = await publisher.PublishAsync(new UserNotificationRequest
        {
            AllUsers = request.AllUsers,
            RoleNames = roles,
            Category = NotificationCategories.Announcement,
            Severity = severity,
            Title = request.Title,
            Message = request.Message ?? string.Empty,
            Url = request.Url,
            SourceModule = "SGS.Modules.NTF",
            SourceRef = User.FindFirstValue(ClaimTypes.Name),
            Channels = request.SendEmail ? NotificationChannels.Default | NotificationChannels.Email : NotificationChannels.Default
        }, cancellationToken).ConfigureAwait(false);

        return Ok(new PublishResultDto(result.Recipients, result.Created, result.Skipped));
    }

    /// <summary>發送一則測試通知給自己（驗證即時推播與 Web Push）</summary>
    [HttpPost("test")]
    [Function("NtfSendTestNotification", "測試通知", Icon = "fa-solid fa-vial", Order = 2, Description = "發送一則測試通知給自己")]
    [RequiresPermission("NTF.NOTIFICATION.MANAGE", "發送測試通知")]
    [ProducesResponseType(typeof(PublishResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> SendTest(CancellationToken cancellationToken = default)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId)) return Unauthorized();

        var result = await publisher.PublishAsync(new UserNotificationRequest
        {
            UserIds = [userId],
            Category = NotificationCategories.System,
            Title = "測試通知",
            Message = "這是一則測試通知；若您在其他分頁或關閉瀏覽器時也收到，代表推播設定正常。",
            Url = "/sgs.modules.ntf/notifications",
            SourceModule = "SGS.Modules.NTF"
        }, cancellationToken).ConfigureAwait(false);

        return Ok(new PublishResultDto(result.Recipients, result.Created, result.Skipped));
    }

    /// <summary>清除過期通知（已讀逾 ReadRetentionDays、未讀逾 UnreadRetentionDays）</summary>
    [HttpPost("cleanup")]
    [Function("NtfCleanupNotifications", "清除過期通知", Icon = "fa-solid fa-broom", Order = 3, Description = "分批刪除超過保留天數的通知")]
    [RequiresSystemScope("ntf.cleanup", Description = "清除過期通知", AllowUsers = true)]
    [RequiresPermission("NTF.NOTIFICATION.MANAGE", "清除過期通知")]
    [ProducesResponseType(typeof(NotificationCleanupResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> Cleanup(CancellationToken cancellationToken = default) =>
        Ok(await maintenance.CleanupAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// 產生一組新的 VAPID 金鑰（不儲存）。請將結果設定到環境變數或 claudesettings.json 後重新啟動 API；
    /// 更換金鑰後既有訂閱將失效（推播服務回應 401/403，達失敗上限後自動清除），使用者需重新開啟桌面通知。
    /// </summary>
    [HttpPost("push/vapid-keys")]
    [Function("NtfGenerateVapidKeys", "產生 VAPID 金鑰", Icon = "fa-solid fa-key", Order = 4, Description = "產生一組新的 Web Push VAPID 金鑰（不儲存）")]
    [RequiresPermission("NTF.NOTIFICATION.MANAGE", "產生 VAPID 金鑰")]
    [ProducesResponseType(typeof(VapidKeyPairDto), StatusCodes.Status200OK)]
    public IActionResult GenerateVapidKeys()
    {
        var (publicKey, privateKey) = SGS.Modules.NTF.Application.WebPush.WebPushCrypto.GenerateVapidKeys();
        Response.Headers.CacheControl = "no-store";
        return Ok(new VapidKeyPairDto(publicKey, privateKey,
            "設定 Notification:WebPush:PublicKey / PrivateKey / Subject（環境變數 Notification__WebPush__PrivateKey 或 claudesettings.json），PrivateKey 不得提交版控。"));
    }
}
