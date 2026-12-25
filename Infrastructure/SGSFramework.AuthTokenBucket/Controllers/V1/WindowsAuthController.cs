using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using SGSFramework.AuthTokenBucket.Controllers.V1.DTOs;
using SGSFramework.AuthTokenBucket.Controllers.V1.DTOs.Logins;
using SGSFramework.AuthTokenBucket.Controllers.V1.DTOs.RefreshTokens;
using SGSFramework.AuthTokenBucket.Models;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Controllers.Base;

namespace SGSFramework.AuthTokenBucket.Controllers.V1;

/// <summary>
/// 地端 Windows 網域整合驗證控制器（獨立拆離以避免 AuthController 的預設 JWT 與 [RequiresPermission] 衝突，並消除 ASP0026）
/// </summary>
[ApiController]
[Authorize(AuthenticationSchemes = "Windows")]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/auth")]
[ControllerTitle("身分驗證", Icon = "fa-solid fa-user-lock", Order = 10, Description = "提供內部網路 Windows 網域無感單一登入服務")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class WindowsAuthController(
    UserManager<ApplicationUser> userManager,
    TokenBucketEngine<ApplicationUser> tokenEngine,
    ILogger<WindowsAuthController> logger) : ApiControllerBase
{
    private readonly UserManager<ApplicationUser> _userManager = userManager ?? throw new ArgumentNullException(nameof(userManager));
    private readonly TokenBucketEngine<ApplicationUser> _tokenEngine = tokenEngine ?? throw new ArgumentNullException(nameof(tokenEngine));
    private readonly ILogger<WindowsAuthController> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    /// <summary>
    /// 地端 Windows 網域單一登入
    /// </summary>
    [HttpGet("adlogin")]
    [Function("WindowsLogin", "網域AD登入", Icon = "fa-solid fa-windows", Order = 2, Description = "內部網路 Windows 網域無感單一登入端點")]
    [EndpointSummary("網域AD登入")]
    [EndpointDescription("""
        內部網路的 Windows 網域單一登入（Windows 整合驗證）：以目前電腦的網域身分無感登入，簽發工作階段憑證。

        - 由 Windows 驗證取得網域帳號（例如 `DOMAIN\user`），取 `user` 部分對應系統使用者。
        - **使用者不存在時會自動建立**（Email 預設為 `{帳號}@company.com`，Email 視為已確認）。
        - 已停用 / 待啟用 / 鎖定中的帳號回 401。
        - 請求標頭 `X-Device-Id`：裝置識別碼。同一裝置已有有效工作階段時重用並續期，否則新簽發。
        - 只回傳憑證，**不含**選單與實驗室資料；取得選單請於登入後呼叫「切換實驗室」。

        **錯誤**
        - 401：未通過 Windows 網域認證，或帳號狀態不允許登入。
        - 400：無法解析網域帳號名稱，或憑證簽發失敗。
        - 500：自動建立使用者失敗，或其他未預期錯誤。
        """)]
    [ProducesResponseType(typeof(WindowsLoginResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> WindowsLogin()
    {
        try
        {
            var userIdentity = HttpContext.User.Identity;
            if (userIdentity is null || !userIdentity.IsAuthenticated)
            {
                return BuildProblem(StatusCodes.Status401Unauthorized, "認證失敗", "未通過 Windows 網域認證。");
            }

            string? domainAccount = userIdentity.Name;
            if (string.IsNullOrWhiteSpace(domainAccount))
            {
                return BuildProblem(StatusCodes.Status400BadRequest, "請求無效", "無法解析有效的網域帳號名稱。");
            }

            string ssoUserName = domainAccount.Contains('\\') ? domainAccount.Split('\\')[1] : domainAccount;

            var user = await _userManager.FindByNameAsync(ssoUserName) ?? await _userManager.FindByNameAsync(domainAccount);
            if (user is null)
            {
                user = new ApplicationUser
                {
                    UserName = ssoUserName,
                    Email = $"{ssoUserName.ToLowerInvariant()}@company.com",
                    EmailConfirmed = true,
                    LockoutEnabled = false
                };

                var createResult = await _userManager.CreateAsync(user);
                if (!createResult.Succeeded)
                {
                    return BuildProblem(
                        StatusCodes.Status500InternalServerError,
                        "使用者撥備失敗",
                        string.Join("; ", createResult.Errors.Select(e => e.Description)));
                }
            }

            // 網域帳號同樣受系統帳號狀態管控（停用 / 鎖定中不得登入）
            if (await AuthController.EvaluateLoginBlockReasonAsync(_userManager, user).ConfigureAwait(false) is { } blockReason)
            {
                return BuildProblem(StatusCodes.Status401Unauthorized, "身分驗證失敗", blockReason);
            }

            string deviceId = Request.Headers["X-Device-Id"].FirstOrDefault() ?? "LOCAL-DEV-PC";
            string deviceName = Request.Headers["User-Agent"].FirstOrDefault() ?? "Chrome on Windows (Scalar Client)";
            string clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";

            UserRefreshToken? existingSession = await _tokenEngine.GetActiveSessionAsync(user.Id.ToString(), deviceId);
            TokenResult? tokenResult = existingSession is not null
                ? await _tokenEngine.RefreshSessionAsync(user, deviceId, existingSession.TokenHash)
                : await _tokenEngine.IssueInitialSessionAsync(user, deviceId, deviceName, clientIp);

            // 沿用既有工作階段的 SSO 登入同樣記錄最後登入時間（新工作階段已於 IssueInitialSessionAsync 記錄）
            if (existingSession is not null && !string.IsNullOrEmpty(tokenResult?.AccessToken))
            {
                await _tokenEngine.RecordLoginAsync(user);
            }

            if (tokenResult is null || string.IsNullOrEmpty(tokenResult.AccessToken))
            {
                return BuildProblem(StatusCodes.Status400BadRequest, "簽發失敗", "認證水桶防禦熔斷：安全憑證簽發失敗。");
            }

            return Ok(new WindowsLoginResponseDto
            {
                Message = "Windows 網域單一登入成功",
                Identity = domainAccount,
                SanitizedUserName = user.UserName,
                TokenData = tokenResult
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Windows AD 認證處理時發生異常。TraceId: {TraceId}", HttpContext.TraceIdentifier);
            return BuildProblem(
                StatusCodes.Status500InternalServerError,
                "伺服器內部錯誤",
                "處理網域單一登入時發生系統異常，請聯繫系統管理員。");
        }
    }

    private ObjectResult BuildProblem(int statusCode, string title, string detail)
    {
        var problem = new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail,
            Instance = HttpContext.Request.Path
        };
        problem.Extensions["traceId"] = HttpContext.TraceIdentifier;
        return StatusCode(statusCode, problem);
    }
}
