using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.ORG.Contracts.Queries;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.AuthTokenBucket.Configurations;
using SGSFramework.AuthTokenBucket.Controllers.V1.DTOs;
using SGSFramework.AuthTokenBucket.Controllers.V1.DTOs.Logins;
using SGSFramework.AuthTokenBucket.Controllers.V1.DTOs.RefreshTokens;
using SGSFramework.AuthTokenBucket.Models;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Abstractions.Logings;
using SGSFramework.Core.Abstractions.Permissions;
using SGSFramework.Core.Controllers.Base;
using SGSFramework.Core.DTOs;
using SGSFramework.Core.HttpAuditProviders;
using System.Net.Mime;
using System.Security.Claims;


namespace SGSFramework.AuthTokenBucket.Controllers.V1;

/// <summary>
/// 身分驗證與 Token 管理控制器
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/auth")]
[ControllerTitle("身分驗證", Icon = "fa-solid fa-user-lock", Order = 10, Description = "提供帳密登入、AD SSO 登入、Token 輪轉刷新、動態選單與實驗室上下文切換服務")]
[RequiresPermission("SYSTEM.AUTH.READ", "身分驗證")]
[Produces(MediaTypeNames.Application.Json)]
[Consumes(MediaTypeNames.Application.Json)]
public sealed class AuthController(
    UserManager<ApplicationUser> userManager,
    TokenManager tokenManager,
    ITokenStorageProvider storageProvider,
    IUserRefreshTokenRepository tokenRepository,
    TokenBucketEngine<ApplicationUser> tokenEngine,
    IOptions<AuthTokenBucketOptions> options,
    ILogger<AuthController> logger,
    IAuditProvider auditProvider,
    ISecurityLogger securityLogger,
    IUserRuntimeScopeService runtimeScopeService,
    ISender mediator) : ApiControllerBase
{
    private readonly UserManager<ApplicationUser> _userManager = userManager ?? throw new ArgumentNullException(nameof(userManager));
    private readonly TokenManager _tokenManager = tokenManager ?? throw new ArgumentNullException(nameof(tokenManager));
    private readonly ITokenStorageProvider _storageProvider = storageProvider ?? throw new ArgumentNullException(nameof(storageProvider));
    private readonly IUserRefreshTokenRepository _tokenRepository = tokenRepository ?? throw new ArgumentNullException(nameof(tokenRepository));
    private readonly TokenBucketEngine<ApplicationUser> _tokenEngine = tokenEngine ?? throw new ArgumentNullException(nameof(tokenEngine));
    private readonly AuthTokenBucketOptions _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
    private readonly ILogger<AuthController> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly IAuditProvider _auditProvider = auditProvider ?? throw new ArgumentNullException(nameof(auditProvider));
    private readonly ISecurityLogger _securityLogger = securityLogger ?? throw new ArgumentNullException(nameof(securityLogger));
    private readonly IUserRuntimeScopeService _runtimeScopeService = runtimeScopeService ?? throw new ArgumentNullException(nameof(runtimeScopeService));
    private readonly ISender _mediator = mediator ?? throw new ArgumentNullException(nameof(mediator));

    /// <summary>   
    /// 標準帳密登入
    /// </summary>
    // ==========================================
    // 5. AuthController.cs 中 LoginAsync 方法的優化實作
    // ==========================================
    [HttpPost("login")]
    [AllowAnonymous]
    [Function("Login", "帳密登入", Icon = "fa-solid fa-right-to-bracket", Order = 1, Description = "使用系統標準帳密登入")]
    [EndpointSummary("帳密登入")]
    [EndpointDescription("使用系統標準帳密登入。")]
    [ProducesResponseType(typeof(LoginResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status423Locked)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> LoginAsync(
        [FromBody] LoginRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if ((string.IsNullOrWhiteSpace(request.NameOrEmail) && string.IsNullOrWhiteSpace(request.EmployeeNo)) || string.IsNullOrWhiteSpace(request.Password))
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "無效的請求數據",
                Detail = "帳號/Email與員工編號不可同時為空，且密碼為必填項。",
                Instance = HttpContext.Request.Path
            });
        }

        string clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
        string deviceId = Request.Headers["X-Device-Id"].FirstOrDefault() ?? "UNKNOWN-DEVICE";
        string deviceName = Request.Headers["User-Agent"].FirstOrDefault() ?? "Generic Browser";

        string? targetRequestedLabId = !string.IsNullOrWhiteSpace(request.RequestedLabId)
            ? request.RequestedLabId
            : Request.Headers["X-Lab-Id"].FirstOrDefault();

        try
        {
            ApplicationUser? user = null;

            // 支援透過 EmployeeNo 或 NameOrEmail 進行身分尋找
            if (!string.IsNullOrWhiteSpace(request.EmployeeNo))
            {
                user = await _userManager.Users
                    .FirstOrDefaultAsync(u => u.EmployeeNo == request.EmployeeNo, cancellationToken)
                    .ConfigureAwait(false);
            }
            else if (!string.IsNullOrWhiteSpace(request.NameOrEmail))
            {
                user = await _userManager.FindByNameAsync(request.NameOrEmail)
                       ?? await _userManager.FindByEmailAsync(request.NameOrEmail)
                       ?? await _userManager.Users.FirstOrDefaultAsync(u => u.EmployeeNo == request.NameOrEmail, cancellationToken);
            }

            if (user is null || !await _userManager.CheckPasswordAsync(user, request.Password))
            {
                if (user is not null) await _userManager.AccessFailedAsync(user);
                return BuildUnauthorizedResult("帳號、員工編號或密碼錯誤。");
            }

            // 密碼正確後才檢查帳號狀態（避免帳號列舉）：停用 / 待啟用 / 鎖定中的帳號不得登入
            if (await GetLoginBlockReasonAsync(user) is { } blockReason)
            {
                _securityLogger.LogSecurity(
                    eventCode: "SEC-403-LOGIN-BLOCKED",
                    eventCategory: "Auth.Login",
                    userId: user.Id.ToString(),
                    clientIp: clientIp,
                    messageTemplate: "帳號狀態不允許登入。帳號: {UserName}, 員工編號: {EmployeeNo}, 原因: {Reason}",
                    user.UserName ?? string.Empty,
                    user.EmployeeNo ?? string.Empty,
                    blockReason
                );
                return BuildUnauthorizedResult(blockReason);
            }

            await _userManager.ResetAccessFailedCountAsync(user);

            // 初始化使用者的實驗室上下文與動態選單
            var runtimeProfile = await _runtimeScopeService.InitializeUserScopeAsync(
                user.Id.ToString(),
                targetRequestedLabId,
                cancellationToken);

            var accessibleLabsResult = await _mediator.Send(new GetAccessibleLaboratoriesQuery(user.Id.ToString()), cancellationToken);
            var flatLabs = accessibleLabsResult.IsSuccess ? accessibleLabsResult.Value : [];
            var groupedLabs = AccessibleLabGroupDto.CreateGroupedList(flatLabs);

            var tokenResult = await _tokenEngine.IssueInitialSessionAsync(user, deviceId, deviceName, clientIp);

            _securityLogger.LogSecurity(
                eventCode: "SEC-200-LOGIN-SUCCESS",
                eventCategory: "Auth.Login",
                userId: user.Id.ToString(),
                clientIp: clientIp,
                messageTemplate: "使用者登入成功。帳號: {Email}, 員工編號: {EmployeeNo}, 鎖定實驗室: {LabId}",
                user.Email ?? string.Empty,
                user.EmployeeNo ?? string.Empty,
                runtimeProfile.TenantLabId
            );

            return Ok(new LoginResponseDto
            {
                TokenData = tokenResult,
                Menus = runtimeProfile.Menus,
                DeviceId = deviceId,
                TenantLabId = runtimeProfile.TenantLabId.ToString(),
                GroupedLabs = groupedLabs,
                Message = "登入成功"
            });
        }
        catch (LabScopeUnavailableException ex)
        {
            _logger.LogError(ex, "[Login-LabScopeUnavailable] 登入阻斷：無法取得實驗室清單（系統錯誤，非權限問題）。RequestedLabId: {LabId}", targetRequestedLabId);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ProblemDetails
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Title = "實驗室清單暫時無法取得",
                Detail = "系統無法取得您的實驗室清單（這不是權限問題），請稍後再試；若持續發生請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "[Login-Forbidden] 登入阻斷：無實驗室存取權限。RequestedLabId: {LabId}", targetRequestedLabId);
            return StatusCode(StatusCodes.Status403Forbidden, new ProblemDetails
            {
                Status = StatusCodes.Status403Forbidden,
                Title = "無實驗室權限",
                Detail = ex.Message,
                Instance = HttpContext.Request.Path
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "登入處理時發生系統例外。");
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "系統發生非預期錯誤，請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }
    }


    /// <summary>
    /// 驗證雙因子登入 (2FA)
    /// </summary>
    [AllowAnonymous]
    [HttpPost("verify-2fa")]
    [Function("VerifyTwoFactor", "雙因子驗證登入", Icon = "fa-solid fa-key", Order = 4, Description = "驗證使用者雙因子驗證碼 (2FA) 並簽發正式工作階段憑證")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    [EndpointSummary("驗證雙因子登入 (2FA)")]
    [EndpointDescription("驗證使用者雙因子驗證碼 (2FA) 並簽發正式工作階段憑證。")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> VerifyTwoFactor([FromBody] TwoFactorVerificationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        string deviceId = Request.Headers["X-Device-Id"].FirstOrDefault() ?? "UNKNOWN-DEVICE";
        string deviceName = Request.Headers["User-Agent"].FirstOrDefault() ?? "Generic Browser";
        string clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";

        try
        {
            var user = await _userManager.FindByEmailAsync(request.Email) ?? await _userManager.FindByNameAsync(request.Email);
            if (user == null)
            {
                return Unauthorized(new ProblemDetails
                {
                    Status = StatusCodes.Status401Unauthorized,
                    Title = "認證失敗",
                    Detail = "找不到對應的使用者資訊。",
                    Instance = HttpContext.Request.Path
                });
            }

            var isValid = await _userManager.VerifyTwoFactorTokenAsync(user, "Email", request.Code);
            if (!isValid)
            {
                await _userManager.AccessFailedAsync(user);

                _securityLogger.LogSecurity(
                    eventCode: "SEC-401-2FA-FAILED",
                    eventCategory: "UserManagement.Verify2FA",
                    userId: user.Id.ToString(),
                    clientIp: clientIp,
                    messageTemplate: "雙因子驗證失敗。帳號: {Email}, 裝置: {DeviceId}",
                    user.Email ?? string.Empty,
                    deviceId
                );

                return Unauthorized(new ProblemDetails
                {
                    Status = StatusCodes.Status401Unauthorized,
                    Title = "驗證碼無效",
                    Detail = "雙因子驗證碼不正確或已逾期。",
                    Instance = HttpContext.Request.Path
                });
            }

            await _userManager.ResetAccessFailedCountAsync(user);

            var tokenResult = await _tokenEngine.IssueInitialSessionAsync(user, deviceId, deviceName, clientIp);

            _securityLogger.LogSecurity(
                eventCode: "SEC-200-2FA-SUCCESS",
                eventCategory: "UserManagement.Verify2FA",
                userId: user.Id.ToString(),
                clientIp: clientIp,
                messageTemplate: "雙因子認證成功並簽發憑證。帳號: {Email}, 裝置: {DeviceId}",
                user.Email ?? string.Empty,
                deviceId
            );

            return Ok(new { message = "雙因子認證成功", tokenData = tokenResult });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "2FA 驗證端點發生未預期異常。");
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "二次驗證處理期間發生系統異常，請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 地端 Windows 網域單一登入
    /// </summary>
    [HttpGet("adlogin")]
    [AllowAnonymous]
    [Authorize(AuthenticationSchemes = "Windows")]
    [Function("WindowsLogin", "網域AD登入", Icon = "fa-solid fa-windows", Order = 2, Description = "內部網路 Windows 網域無感單一登入端點")]
    [EndpointSummary("網域AD登入")]
    [EndpointDescription("使用Windows 網域登入。")]
    [ProducesResponseType(StatusCodes.Status200OK)]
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
                return Unauthorized(new ProblemDetails
                {
                    Status = StatusCodes.Status401Unauthorized,
                    Title = "認證失敗",
                    Detail = "未通過 Windows 網域認證。",
                    Instance = HttpContext.Request.Path
                });
            }

            string? domainAccount = userIdentity.Name;
            if (string.IsNullOrWhiteSpace(domainAccount))
            {
                return BadRequest(new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "請求無效",
                    Detail = "無法解析有效的網域帳號名稱。",
                    Instance = HttpContext.Request.Path
                });
            }

            string ssoUserName = domainAccount.Contains('\\') ? domainAccount.Split('\\')[1] : domainAccount;

            var user = await _userManager.FindByNameAsync(ssoUserName) ?? await _userManager.FindByNameAsync(domainAccount);
            if (user is null)
            {
                user = new ApplicationUser
                {
                    UserName = ssoUserName,
                    Email = $"{ssoUserName.ToLower()}@company.com",
                    EmailConfirmed = true,
                    LockoutEnabled = false
                };

                var createResult = await _userManager.CreateAsync(user);
                if (!createResult.Succeeded)
                {
                    return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
                    {
                        Status = StatusCodes.Status500InternalServerError,
                        Title = "使用者撥備失敗",
                        Detail = string.Join("; ", createResult.Errors.Select(e => e.Description)),
                        Instance = HttpContext.Request.Path
                    });
                }
            }

            // 網域帳號同樣受系統帳號狀態管控（停用 / 鎖定中不得登入）
            if (await GetLoginBlockReasonAsync(user) is { } blockReason)
            {
                return BuildUnauthorizedResult(blockReason);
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
                return BadRequest(new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "簽發失敗",
                    Detail = "認證水桶防禦熔斷：安全憑證簽發失敗。",
                    Instance = HttpContext.Request.Path
                });
            }

            return Ok(new
            {
                Message = "Windows 網域單一登入成功",
                Identity = domainAccount,
                SanitizedUserName = user.UserName,
                TokenData = tokenResult
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Windows AD 認證處理時發生異常。");
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = ex.Message,
                Instance = HttpContext.Request.Path
            });
        }
    }


    /// <summary>   
    /// 登入動態表單
    /// </summary>
    [HttpPost("login-dfms")]
    [Function("LoginDFMS", "登入動態表單系統", Icon = "fa-solid fa-right-to-bracket", Order = 1, Description = "使用者可以登入動態表單系統。")]
    [EndpointSummary("登入動態表單系統")]
    [EndpointDescription("使用者可以登入動態表單系統。")]
    [RequiresPermission("SYSTEM.AUTH.LOGINDFMS", "登入動態表單系統")]
    [ProducesResponseType(typeof(LoginResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status423Locked)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> LoginDFMSAsync(
        CancellationToken cancellationToken = default)
    {
 

        return Ok();

    }

    /// <summary>
    /// 雙向權限票據高併發輪轉刷新
    /// </summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    [Function("RefreshToken", "權杖(Token)刷新", Icon = "fa-solid fa-arrows-rotate", Order = 3, Description = "雙向權限票據高併發輪轉刷新")]
    [EndpointSummary("權杖(Token)刷新")]
    [EndpointDescription("雙向權限票據高併發輪轉刷新端點。")]
    [ProducesResponseType(typeof(TokenResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> RefreshTokenAsync(
        [FromBody] RefreshTokenRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var principal = _tokenManager.GetPrincipalFromExpiredToken(request.AccessToken);
            if (principal is null)
            {
                return BadRequest(new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "請求票據無效",
                    Detail = "無效的存取記號 (Invalid Access Token)。",
                    Instance = HttpContext.Request.Path,
                    Extensions = { ["code"] = "TOKEN_INVALID" } // 前端依此顯示對應的登入逾時文案
                });
            }

            string userId = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? string.Empty;
            var user = await _userManager.FindByIdAsync(userId);
            if (user is null)
            {
                return Unauthorized(new ProblemDetails
                {
                    Status = StatusCodes.Status401Unauthorized,
                    Title = "使用者無效",
                    Detail = "使用者不存在或已被刪除。",
                    Instance = HttpContext.Request.Path,
                    Extensions = { ["code"] = "USER_INVALID" }
                });
            }

            string deviceId = Request.Headers["X-Device-Id"].FirstOrDefault() ?? "UNKNOWN-DEVICE";
            var tokenResult = await _tokenEngine.RefreshSessionAsync(user, deviceId, request.RefreshToken);

            return Ok(tokenResult);
        }
        catch (Microsoft.IdentityModel.Tokens.SecurityTokenException ex) when (ex.Message == "TOKEN_REPLAY_ATTACK_DETECTED")
        {
            _securityLogger.LogSecurity(
                eventCode: "SEC-401-TOKEN_REPLAY_ATTACK_DETECTED",
                eventCategory: "Auth.TokenRefresh",
                userId: UserInfo.UserId ?? "Unknown",
                clientIp: UserInfo.ClientIp ?? "0.0.0.0",
                messageTemplate: "偵測到 Token 重放攻擊熔斷！用戶識別碼: {UserId}, 來源IP: {ClientIp}",
                UserInfo.UserId ?? "Unknown",
                UserInfo.ClientIp ?? "0.0.0.0"
            );

            return StatusCode(StatusCodes.Status401Unauthorized, new ProblemDetails
            {
                Status = StatusCodes.Status401Unauthorized,
                Title = "資安威脅熔斷",
                Detail = "憑證異常，檢測到潛在的重放安全威脅，已強制終止所有連線。",
                Instance = HttpContext.Request.Path,
                Extensions = { ["code"] = "TOKEN_REPLAY" }
            });
        }
        catch (Microsoft.IdentityModel.Tokens.SecurityTokenException ex) when (ex.Message == "ACCOUNT_FROZEN_OR_INVALID_SESSION")
        {
            _securityLogger.LogSecurity(
                eventCode: "SEC-401-INVALID-SESSION",
                eventCategory: "Auth.TokenRefresh",
                userId: UserInfo.UserId ?? "Unknown",
                clientIp: UserInfo.ClientIp ?? "0.0.0.0",
                messageTemplate: "帳號已凍結或工作階段無效。用戶識別碼: {UserId}, 來源IP: {ClientIp}",
                UserInfo.UserId ?? "Unknown",
                UserInfo.ClientIp ?? "0.0.0.0"
            );

            // 依失效原因回傳可辨識的代碼，前端據此顯示對應的登入逾時文案（無法判斷時維持 SESSION_INVALID）
            var (code, detail) = (ex as Models.SessionRefreshRejectedException)?.Reason switch
            {
                Models.SessionEndReason.LoggedOut => ("SESSION_LOGGED_OUT", "此裝置的工作階段已被登出。"),
                Models.SessionEndReason.EvictedByDeviceLimit => ("SESSION_EVICTED", "已超過可同時登入的裝置數量，此裝置的工作階段被較新的登入取代。"),
                Models.SessionEndReason.RevokedRemotely => ("SESSION_REVOKED", "此裝置的工作階段已被使用者或管理員撤銷。"),
                Models.SessionEndReason.AccountLocked => ("ACCOUNT_LOCKED", "帳戶已被安全鎖定，所有工作階段已失效。"),
                Models.SessionEndReason.ReplayDetected => ("TOKEN_REPLAY", "憑證異常，先前偵測到潛在的重放安全威脅，此工作階段已被終止。"),
                Models.SessionEndReason.Expired => ("SESSION_EXPIRED", "已有一段時間沒有使用系統，工作階段已到期。"),
                Models.SessionEndReason.NotFound =>("SESSION_NOT_FOUND", "找不到此裝置的登入紀錄，可能是密碼或帳號狀態剛被變更，或工作階段已被清理。"),
                _ => ("SESSION_INVALID", "工作階段已失效或帳戶已被鎖定。")
            };

            return StatusCode(StatusCodes.Status401Unauthorized, new ProblemDetails
            {
                Status = StatusCodes.Status401Unauthorized,
                Title = "工作階段失效",
                Detail = detail,
                Instance = HttpContext.Request.Path,
                Extensions = { ["code"] = code }
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "刷新 Token 時發生核心異常。");
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "刷新 Token 時發生核心異常。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 獲取線上即時活動用戶數觀測
    /// </summary>
    [HttpGet("online-count")]
    [Function("GetOnlineUserCount", "線上人數統計", Icon = "fa-solid fa-users", Order = 4, Description = "獲取線上即時活動用戶數觀測端點", IsMenu = false)]
    [RequiresPermission("SYSTEM.AUTH.GETONLINEUSERCOUNT", "線上人數統計")]
    [EndpointSummary("線上人數統計")]
    [EndpointDescription("獲取線上即時活動用戶數觀測端點端點。")]
    [ProducesResponseType(typeof(OnlineUserCountResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetOnlineUserCountAsync(
        [FromQuery] OnlineUserCountQueryDto query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        int finalWindow = query.WindowMinutes ?? (_options.AccessTokenExpirationMinutes + 2);

        if (finalWindow is <= 0 or > 1440)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "參數超出範圍",
                Detail = "活動觀測時間視窗必須介於 1 到 1440 分鐘之間。",
                Instance = HttpContext.Request.Path
            });
        }

        try
        {
            int activeUsers = await _tokenRepository.GetActiveOnlineUserCountAsync(finalWindow, cancellationToken);

            return Ok(new OnlineUserCountResponseDto
            {
                ActiveOnlineUsers = activeUsers,
                ObservationWindowMinutes = finalWindow,
                IsUsingDefaultConfigWindow = !query.WindowMinutes.HasValue,
                CalculatedAtUtc = DateTime.UtcNow
            });
        }
        catch (InvalidOperationException ex)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "系統操作無效",
                Detail = ex.Message,
                Instance = HttpContext.Request.Path
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "獲取線上人數統計時發生未知錯誤。");
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "內部資料統計異常",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 切換作用中的實驗室上下文
    /// </summary>
    [HttpPost("switch-context")]
    [AuthenticatedOnly]
    [Function("SwitchContext", "切換實驗室", Icon = "fa-solid fa-right-left", Order = 5, Description = "切換作用中的實驗室上下文")]
    [EndpointSummary("切換實驗室")]
    [EndpointDescription("切換作用中的實驗室上下文端點。")]
    [ProducesResponseType(typeof(SwitchLabResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> SwitchContextAsync(
        [FromBody] SwitchLabRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        string? userId = ResolveUserIdFromContextOrHeader();
        if (string.IsNullOrEmpty(userId))
        {
            return BuildUnauthorizedResult("無法識別當前使用者的身份上下文。");
        }

        try
        {
            var result = await _runtimeScopeService.SwitchLaboratoryWithFallbackAsync(userId, request.TargetLabId, cancellationToken);
            return Ok(result);
        }
        catch (LabScopeUnavailableException ex)
        {
            _logger.LogError(ex, "[SwitchContext-LabScopeUnavailable] 使用者 {UserId} 切換實驗室失敗：無法取得實驗室清單（系統錯誤，非權限問題）。", userId);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ProblemDetails
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Title = "實驗室清單暫時無法取得",
                Detail = "系統無法取得您的實驗室清單（這不是權限問題），請稍後再試；若持續發生請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "[SwitchContext-Forbidden] 使用者 {UserId} 切換實驗室失敗：完全缺乏可用權限。", userId);

            return StatusCode(StatusCodes.Status403Forbidden, new ProblemDetails
            {
                Status = StatusCodes.Status403Forbidden,
                Title = "權限不足",
                Detail = ex.Message,
                Instance = HttpContext.Request.Path
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "切換實驗室上下文時發生未預期異常。UserId: {UserId}, TargetLabId: {LabId}", userId, request.TargetLabId);

            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "切換實驗室上下文失敗。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 取得當前使用者可切換的實驗室清單（主要 / 兼任），供頂部實驗室切換器使用
    /// </summary>
    [HttpGet("my-labs")]
    [AuthenticatedOnly]
    [Function("GetMyLaboratories", "我的實驗室", Icon = "fa-solid fa-flask", Order = 6, Description = "取得當前使用者可切換的實驗室清單")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyLabsAsync(CancellationToken cancellationToken = default)
    {
        string? userId = ResolveUserIdFromContextOrHeader();
        if (string.IsNullOrEmpty(userId))
        {
            return BuildUnauthorizedResult("無法識別當前使用者的身份上下文。");
        }

        List<AccessibleLabDto>? labs;
        try
        {
            labs = await _runtimeScopeService.GetAccessibleLabsAsync(userId, cancellationToken).ConfigureAwait(false);
        }
        catch (LabScopeUnavailableException)
        {
            // 已於服務層記錄詳細錯誤；回 503，不可回空清單，否則前端會誤以為使用者沒有任何實驗室
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ProblemDetails
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Title = "實驗室清單暫時無法取得",
                Detail = "系統無法取得您的實驗室清單（這不是權限問題），請稍後再試；若持續發生請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }

        return Ok((labs ?? [])
            .OrderByDescending(l => l.IsPrimary)
            .ThenBy(l => l.ParentLabCode)
            .ThenBy(l => l.LabCode)
            .Select(l => new
            {
                l.TenantLabId,
                l.LabCode,
                l.LabName,
                l.IsPrimary,
                l.AssignmentType,
                l.EffectiveDate,
                l.ExpiryDate,
                l.ParentLabCode,
                l.IsAuditAssignment,
                l.AccessFrom,
                l.AccessUntil
            }));
    }

    /// <summary>
    /// 取得當前使用者所有已登入的裝置與工作階段清單
    /// </summary>
    [HttpGet("sessions")]
    [Function("GetActiveSessions", "線上裝置列表", Icon = "fa-solid fa-laptop-code", Order = 8, Description = "獲取當前使用者所有已登入的裝置與 Session 清單")]
    [RequiresPermission("SYSTEM.AUTH.GETACTIVESESSIONS", "線上裝置列表")]
    [EndpointSummary("線上裝置列表")]
    [EndpointDescription("獲取當前使用者所有已登入的裝置與 Session 清單端點。")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetActiveSessionsAsync(CancellationToken cancellationToken = default)
    {
        string? userId = ResolveUserIdFromContextOrHeader();
        if (string.IsNullOrEmpty(userId))
        {
            return BuildUnauthorizedResult("未授權存取。");
        }

        string currentDeviceId = Request.Headers["X-Device-Id"].FirstOrDefault() ?? "UNKNOWN-DEVICE";

        try
        {
            var sessions = await _tokenRepository.GetActiveSessionsAsync(userId, cancellationToken);

            var sessionDtos = sessions.Select(s => new
            {
                s.DeviceId,
                s.DeviceName,
                s.ClientIp,
                s.CreatedAt,
                s.LastActiveAt,
                IsCurrent = string.Equals(s.DeviceId, currentDeviceId, StringComparison.OrdinalIgnoreCase)
            });

            return Ok(sessionDtos);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "獲取使用者的所有裝置工作階段清單時發生異常。UserId: {UserId}", userId);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "無法獲取裝置清單。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 工作階段心跳檢查（前端每 60 秒呼叫，使閒置裝置在被撤銷後也能自動登出）
    /// </summary>
    /// <remarks>
    /// 標記 [AllowAnonymous] 以略過控制器層級的權限要求，讓所有已登入使用者皆可呼叫；
    /// JWT 驗證（含 OnTokenValidated 工作階段檢查）仍會執行，未通過時於此回傳 401。
    /// 本端點不刷新、不延長任何憑證效期。
    /// Access Token 僅「過期」時（閒置超過效期），改以忽略效期的簽章驗證解析身分後直接查詢工作階段，
    /// 以區分「工作階段已撤銷（401）」與「僅需續約（204）」，避免閒置使用者被誤登出。
    /// </remarks>
    [HttpGet("session-status")]
    [AllowAnonymous]
    [Function("SessionStatus", "工作階段心跳", Icon = "fa-solid fa-heart-pulse", Order = 9, Description = "檢查當前裝置工作階段是否仍有效")]
    [EndpointSummary("工作階段心跳")]
    [EndpointDescription("檢查當前裝置的工作階段是否仍有效；已撤銷或憑證無效時回傳 401。")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetSessionStatusAsync(
        [FromServices] ISessionValidator sessionValidator,
        CancellationToken cancellationToken = default)
    {
        // 1. Token 有效：OnTokenValidated 已確認工作階段存在
        if (User.Identity?.IsAuthenticated == true)
        {
            return NoContent();
        }

        // 2. Token 無效：可能僅過期，也可能被撤銷 / 竄改，需進一步判斷
        string? authHeader = Request.Headers.Authorization.FirstOrDefault();
        if (string.IsNullOrEmpty(authHeader) || !authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return BuildUnauthorizedResult("未提供身分憑證。");
        }

        // GetPrincipalFromExpiredToken 仍驗證簽章，僅忽略效期，竄改的 Token 會回傳 null
        var principal = _tokenManager.GetPrincipalFromExpiredToken(authHeader["Bearer ".Length..].Trim());
        string? userId = principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? principal?.FindFirst("sub")?.Value;
        string? deviceId = principal?.FindFirst("device_id")?.Value;

        if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(deviceId) ||
            !await sessionValidator.IsSessionActiveAsync(userId, deviceId, cancellationToken))
        {
            return BuildUnauthorizedResult("工作階段已撤銷或憑證無效，請重新登入。");
        }

        // 工作階段仍有效，僅 Access Token 過期：交由使用者下次操作時正常續約
        return NoContent();
    }

    /// <summary>
    /// 單一裝置登出
    /// </summary>
    [HttpPost("logout")]
    [AllowAnonymous] // 允許過期或未認證請求進入，由內部自行解析 Token
    [Function("Logout", "單一裝置登出", Icon = "fa-solid fa-right-from-bracket", Order = 6, Description = "終止當前裝置的工作階段與 Refresh Token")]
    [EndpointSummary("單一裝置登出")]
    [EndpointDescription("終止當前登入裝置的工作階段與Refresh Token。")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> LogoutAsync(CancellationToken cancellationToken = default)
    {
        string? userId = ResolveUserIdFromContextOrHeader();

        if (string.IsNullOrEmpty(userId))
        {
            _logger.LogWarning("[Logout] 無法從請求中解析有效的 UserId，直接回應成功以利前端進行本地清理。");
            return Ok(new MessageResponseDto { Message = "憑證無效或已過期，已完成前端登出清理。" });
        }

        string deviceId = Request.Headers["X-Device-Id"].FirstOrDefault() ?? "UNKNOWN-DEVICE";
        string clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "0.0.0.0";

        try
        {
            // 撤銷當前裝置的工作階段與 Refresh Token
            await _tokenRepository.RevokeSessionAsync(userId, deviceId, cancellationToken);

            _securityLogger.LogSecurity(
                eventCode: "SEC-200-LOGOUT-SINGLE",
                eventCategory: "Auth.Logout",
                userId: userId,
                clientIp: clientIp,
                messageTemplate: "使用者在裝置 {DeviceId} 上執行單一登出成功。用戶識別碼: {UserId}",
                deviceId,
                userId
            );

            return Ok(new MessageResponseDto { Message = "單一裝置登出成功。" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "單一裝置登出時發生異常。UserId: {UserId}, DeviceId: {DeviceId}", userId, deviceId);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "登出程序執行失敗。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 所有裝置登出
    /// </summary>
    [HttpPost("logout-all")]
    [AllowAnonymous] // 允許過期或未認證請求進入，由內部自行解析 Token
    [Function("LogoutAll", "所有裝置登出", Icon = "fa-solid fa-power-off", Order = 7, Description = "強制終止該使用者所有裝置的有效 Token 與工作階段")]
    [EndpointSummary("所有裝置登出")]
    [EndpointDescription("強制終止該使用者所有裝置的有效 Token 與工作階段。")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> LogoutAllAsync(CancellationToken cancellationToken = default)
    {
        string? userId = ResolveUserIdFromContextOrHeader();

        if (string.IsNullOrEmpty(userId))
        {
            _logger.LogWarning("[LogoutAll] 無法從請求中解析有效的 UserId，直接回應成功以利前端進行本地清理。");
            return Ok(new MessageResponseDto { Message = "憑證無效或已過期，已完成前端全裝置登出清理。" });
        }

        string clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "0.0.0.0";

        try
        {
            await _tokenRepository.RevokeAllUserSessionsAsync(userId, cancellationToken);

            _securityLogger.LogSecurity(
                eventCode: "SEC-200-LOGOUT-ALL",
                eventCategory: "Auth.Logout",
                userId: userId,
                clientIp: clientIp,
                messageTemplate: "使用者強制終止所有裝置工作階段。用戶識別碼: {UserId}",
                userId
            );

            return Ok(new MessageResponseDto { Message = "已成功登出所有裝置。" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "所有裝置登出時發生異常。UserId: {UserId}", userId);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "全裝置登出程序執行失敗。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 從 Context 或 Request Header 安全解析當前使用者的識別碼
    /// </summary>
    private string? ResolveUserIdFromContextOrHeader()
    {
        // 1. 優先嘗試從已通過管道驗證的 ClaimsPrincipal 讀取
        if (User.Identity?.IsAuthenticated == true)
        {
            string? authenticatedUserId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                                        ?? User.FindFirst("sub")?.Value;
            if (!string.IsNullOrEmpty(authenticatedUserId))
            {
                return authenticatedUserId;
            }
        }

        // 2. 若為 [AllowAnonymous] 或 Token 已過期，手動從 Authorization Header 提取（保持簽章驗證，僅忽略 Expiry）
        string? authHeader = Request.Headers.Authorization.FirstOrDefault();
        if (!string.IsNullOrEmpty(authHeader) && authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            string token = authHeader["Bearer ".Length..].Trim();
            if (!string.IsNullOrEmpty(token))
            {
                var principal = _tokenManager.GetPrincipalFromExpiredToken(token);
                return principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value
                    ?? principal?.FindFirst("sub")?.Value;
            }
        }

        return null;
    }

    /// <summary>
    /// 建立未授權的回應結果
    /// </summary>
    /// <summary>
    /// 依帳號狀態判斷是否禁止登入；允許登入時回傳 null
    /// </summary>
    private async Task<string?> GetLoginBlockReasonAsync(ApplicationUser user)
    {
        if (user.IsDeleted)
        {
            return "帳號不存在或已停用。";
        }

        if (await _userManager.IsLockedOutAsync(user) || user.Status == UserStatus.Locked)
        {
            return "帳號已被鎖定，請稍後再試或聯絡系統管理員。";
        }

        return user.Status switch
        {
            UserStatus.Disabled => "帳號已停用，請聯絡系統管理員。",
            UserStatus.Pending => "帳號尚待啟用，請聯絡系統管理員。",
            _ => null
        };
    }

    private UnauthorizedObjectResult BuildUnauthorizedResult(string detailMessage)
    {
        return Unauthorized(new ProblemDetails
        {
            Status = StatusCodes.Status401Unauthorized,
            Title = "身分驗證失敗",
            Detail = detailMessage,
            Instance = HttpContext.Request.Path
        });
    }
}