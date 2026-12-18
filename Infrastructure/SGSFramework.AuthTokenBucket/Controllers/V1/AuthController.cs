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
    [EndpointDescription("""
    以帳號 / Email / 員工編號加密碼登入，簽發工作階段憑證，並回傳登入後鎖定的實驗室及其選單。

    **登入識別**
    - `nameOrEmail`（帳號、Email 或員工編號）與 `employeeNo` 擇一必填；兩者都提供時以 `employeeNo` 為準。`password` 必填。
    - 請求標頭 `X-Device-Id`：裝置識別碼，用於工作階段管理（未提供時視為 `UNKNOWN-DEVICE`）。

    **登入後鎖定的實驗室**
    - 以 `requestedLabId`（亦可由 `X-Lab-Id` 標頭提供，body 優先）指定；可填實驗室 Id、`tenantLabId` 或實驗室代碼。
    - 指定的實驗室不在可存取清單內、或未指定時，退回主要實驗室，再沒有則取清單第一間。
    - 回應 `tenantLabId` 為最後鎖定的實驗室；`groupedLabs` 為依上層（實驗室別）分組的可存取清單；`menus` 為該實驗室下的選單。

    **帳號狀態與安全**
    - 帳號不存在與密碼錯誤皆回 401（避免帳號列舉）；密碼錯誤會依系統配置（`IdentitySettings:Lockout` / 資料庫覆寫）累計失敗次數並於達上限時鎖定。
    - 密碼正確後才檢查帳號狀態：已刪除、已停用、待啟用、鎖定中的帳號回 401 並說明原因。登入成功會重置失敗次數。

    **錯誤**
    - 400：帳號 / 員工編號皆未提供，或未提供密碼。
    - 401：帳號或密碼錯誤、帳號已鎖定、帳號狀態不允許登入。
    - 403：帳號沒有任何可存取的實驗室。
    - 503：系統無法取得實驗室清單（資料庫 / 視圖查詢失敗，**不是權限問題**）。
    - 500：其他未預期錯誤。
    """)]
    [ProducesResponseType(typeof(LoginResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> LoginAsync(
        [FromBody] LoginRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if ((string.IsNullOrWhiteSpace(request.NameOrEmail) && string.IsNullOrWhiteSpace(request.EmployeeNo)) ||
            string.IsNullOrWhiteSpace(request.Password))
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
                var employeeNo = request.EmployeeNo.Trim();
                user = await _userManager.Users
                    .FirstOrDefaultAsync(u => u.EmployeeNo == employeeNo, cancellationToken)
                    .ConfigureAwait(false);
            }
            else if (!string.IsNullOrWhiteSpace(request.NameOrEmail))
            {
                var identifier = request.NameOrEmail.Trim();
                user = await _userManager.FindByNameAsync(identifier).ConfigureAwait(false)
                       ?? await _userManager.FindByEmailAsync(identifier).ConfigureAwait(false)
                       ?? await _userManager.Users
                           .FirstOrDefaultAsync(u => u.EmployeeNo == identifier, cancellationToken)
                           .ConfigureAwait(false);
            }

            if (user is null || !await _userManager.CheckPasswordAsync(user, request.Password).ConfigureAwait(false))
            {
                var userExists = user is not null;
                var failedCountBefore = 0;
                var wasLockedOut = false;
                var isLockedOut = false;
                var newlyLocked = false;
                var failedCount = 0;
                DateTimeOffset? lockoutEnd = null;

                if (user is not null)
                {
                    try
                    {
                        failedCountBefore = await _userManager.GetAccessFailedCountAsync(user).ConfigureAwait(false);
                        wasLockedOut = await _userManager.IsLockedOutAsync(user).ConfigureAwait(false);

                        // 依目前生效的 Identity Lockout 設定（appsettings + 系統配置動態覆寫）累加失敗次數與觸發鎖定
                        var accessFailedResult = await _userManager.AccessFailedAsync(user).ConfigureAwait(false);
                        if (!accessFailedResult.Succeeded)
                        {
                            _logger.LogWarning(
                                "[Login-AccessFailed] 累加登入失敗次數失敗。UserId: {UserId}, Errors: {Errors}",
                                user.Id,
                                string.Join("; ", accessFailedResult.Errors.Select(e => e.Description)));
                        }

                        failedCount = await _userManager.GetAccessFailedCountAsync(user).ConfigureAwait(false);
                        lockoutEnd = await _userManager.GetLockoutEndDateAsync(user).ConfigureAwait(false);
                        var isIdentityLocked = await _userManager.IsLockedOutAsync(user).ConfigureAwait(false);
                        var hasFutureLockoutEnd = lockoutEnd.HasValue && lockoutEnd.Value > DateTimeOffset.UtcNow;

                        // 避免 AccessFailedAsync 寫入 LockoutEnd 後同請求內 IsLockedOutAsync 短暫不同步
                        isLockedOut = isIdentityLocked || hasFutureLockoutEnd;
                        newlyLocked = !wasLockedOut && isLockedOut;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "[Login-LockoutError] 處理登入失敗次數與鎖定狀態時發生例外。UserId: {UserId}", user.Id);
                    }
                }

                var accountDisplay = userExists
                    ? $"'{user!.UserName}'"
                    : string.IsNullOrWhiteSpace(request.NameOrEmail)
                        ? "帳號不存在"
                        : $"'{request.NameOrEmail.Trim()}', 帳號不存在";

                var eventCode = isLockedOut
                    ? (newlyLocked ? "SEC-423-ACCOUNT-LOCKED" : "SEC-423-LOCKOUT-REJECTED")
                    : "SEC-401-LOGIN-FAILED";
                var userIdText = user?.Id.ToString() ?? string.Empty;

                // 獨立例外保護，避免安全稽核日誌寫入異常阻斷帳密驗證回應
                try
                {
                    _securityLogger.LogSecurity(
                        eventCode: eventCode,
                        eventCategory: "Auth.Login",
                        userId: userIdText,
                        clientIp: clientIp,
                        messageTemplate: "帳號或密碼驗證失敗。EventCode: {EventCode}, Severity: Warning, 帳號: {AccountDisplay}, 鎖定前失敗次數: {FailedCountBefore}, 失敗次數: {FailedCount}, 原鎖定: {WasLockedOut}, 鎖定中: {IsLockedOut}, 剛鎖定: {NewlyLocked}, 鎖定至: {LockoutEnd}",
                        eventCode,
                        accountDisplay,
                        failedCountBefore,
                        failedCount,
                        wasLockedOut,
                        isLockedOut,
                        newlyLocked,
                        lockoutEnd?.ToString("O") ?? "N/A"
                    );
                }
                catch (Exception logEx)
                {
                    _logger.LogError(
                        logEx,
                        "[Login-SecurityLogFailed] 寫入安全稽核日誌失敗。EventCode: {EventCode}, UserId: {UserId}, ClientIp: {ClientIp}",
                        eventCode,
                        userIdText,
                        clientIp);
                }

                if (isLockedOut)
                {
                    _logger.LogWarning(
                        "[Login-AccountLocked] 帳號鎖定事件。EventCode: {EventCode}, UserId: {UserId}, UserName: {UserName}, FailedCountBefore: {FailedCountBefore}, FailedCount: {FailedCount}, NewlyLocked: {NewlyLocked}, LockoutEnd: {LockoutEnd}, ClientIp: {ClientIp}",
                        eventCode,
                        userIdText,
                        user?.UserName ?? string.Empty,
                        failedCountBefore,
                        failedCount,
                        newlyLocked,
                        lockoutEnd,
                        clientIp);
                }

                return BuildUnauthorizedResult(
                    isLockedOut
                        ? "帳號或密碼錯誤次數已達上限，帳號已鎖定，請稍後再試或聯絡系統管理員。"
                        : "帳號或密碼錯誤。");
            }

            // 密碼正確後才檢查帳號狀態（避免帳號列舉）：已刪除 / 停用 / 待啟用 / 鎖定中的帳號不得登入
            if (await GetLoginBlockReasonAsync(user).ConfigureAwait(false) is { } blockReason)
            {
                var blockUserId = user.Id.ToString();
                try
                {
                    _securityLogger.LogSecurity(
                        eventCode: "SEC-403-LOGIN-BLOCKED",
                        eventCategory: "Auth.Login",
                        userId: blockUserId,
                        clientIp: clientIp,
                        messageTemplate: "帳號狀態不允許登入。帳號: {UserName}, 員工編號: {EmployeeNo}, 原因: {Reason}",
                        user.UserName ?? string.Empty,
                        user.EmployeeNo ?? string.Empty,
                        blockReason
                    );
                }
                catch (Exception logEx)
                {
                    _logger.LogError(
                        logEx,
                        "[Login-SecurityLogFailed] 寫入阻斷稽核日誌失敗。UserId: {UserId}, ClientIp: {ClientIp}",
                        blockUserId,
                        clientIp);
                }

                return BuildUnauthorizedResult(blockReason);
            }

            await _userManager.ResetAccessFailedCountAsync(user).ConfigureAwait(false);

            // 初始化使用者的實驗室上下文與動態選單
            var runtimeProfile = await _runtimeScopeService.InitializeUserScopeAsync(
                user.Id.ToString(),
                targetRequestedLabId,
                cancellationToken).ConfigureAwait(false);

            var accessibleLabsResult = await _mediator
                .Send(new GetAccessibleLaboratoriesQuery(user.Id.ToString()), cancellationToken)
                .ConfigureAwait(false);
            var flatLabs = accessibleLabsResult.IsSuccess ? accessibleLabsResult.Value : [];
            var groupedLabs = AccessibleLabGroupDto.CreateGroupedList(flatLabs);

            var tokenResult = await _tokenEngine
                .IssueInitialSessionAsync(user, deviceId, deviceName, clientIp)
                .ConfigureAwait(false);

            var successUserId = user.Id.ToString();
            try
            {
                _securityLogger.LogSecurity(
                    eventCode: "SEC-200-LOGIN-SUCCESS",
                    eventCategory: "Auth.Login",
                    userId: successUserId,
                    clientIp: clientIp,
                    messageTemplate: "使用者登入成功。帳號: {user.UserName}, 員工編號: {EmployeeNo}, 實驗室: {LabId}",
                    user.UserName ?? string.Empty,
                    user.EmployeeNo ?? string.Empty,
                    runtimeProfile.TenantLabId
                );
            }
            catch (Exception logEx)
            {
                _logger.LogError(
                    logEx,
                    "[Login-SecurityLogFailed] 寫入登入成功稽核日誌失敗。UserId: {UserId}, ClientIp: {ClientIp}",
                    successUserId,
                    clientIp);
            }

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
/// 安全稽核日誌層級映射輔助，確保 SEC-423 鎖定事件以 Warning 寫入
/// </summary>
public static class SecurityLogLevelResolver
{
    public static LogLevel Resolve(string? eventCode)
    {
        if (string.IsNullOrWhiteSpace(eventCode))
        {
            return LogLevel.Information;
        }

        if (eventCode.StartsWith("SEC-5", StringComparison.OrdinalIgnoreCase) ||
            eventCode.Contains("REPLAY", StringComparison.OrdinalIgnoreCase))
        {
            return LogLevel.Error;
        }

        if (eventCode.StartsWith("SEC-423", StringComparison.OrdinalIgnoreCase) ||
            eventCode.StartsWith("SEC-401", StringComparison.OrdinalIgnoreCase) ||
            eventCode.StartsWith("SEC-403", StringComparison.OrdinalIgnoreCase))
        {
            return LogLevel.Warning;
        }

        return LogLevel.Information;
    }
}



/// <summary>
/// 驗證雙因子登入 (2FA)
/// </summary>
[AllowAnonymous]
    [HttpPost("verify-2fa")]
    [Function("VerifyTwoFactor", "雙因子驗證登入", Icon = "fa-solid fa-key", Order = 4, Description = "驗證使用者雙因子驗證碼 (2FA) 並簽發正式工作階段憑證")]
    [EndpointSummary("驗證雙因子登入 (2FA)")]
    [EndpointDescription("""
        驗證使用者的雙因子（Email 驗證碼）並簽發正式工作階段憑證。

        - `email`（可填 Email 或帳號）與 `code`（驗證碼）皆必填。
        - 請求標頭 `X-Device-Id`：裝置識別碼（未提供時視為 `UNKNOWN-DEVICE`）。
        - 驗證碼不正確或已逾期時累計失敗次數並回 401；成功時重置失敗次數。
        - 成功只回傳憑證（`tokenData`），**不含**選單與實驗室資料；取得選單請於登入後呼叫「切換實驗室」。

        **錯誤**
        - 401：找不到使用者，或驗證碼不正確 / 已逾期。
        - 500：其他未預期錯誤。
        """)]
    [ProducesResponseType(typeof(TwoFactorLoginResponseDto), StatusCodes.Status200OK)]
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

            return Ok(new TwoFactorLoginResponseDto { Message = "雙因子認證成功", TokenData = tokenResult });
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
    [EndpointDescription("""
        登入動態表單系統（DFMS）的保留端點。

        > **目前尚未實作登入邏輯**：端點只檢查呼叫者具有 `SYSTEM.AUTH.LOGINDFMS` 權限，通過後固定回傳 `200` 與空內容，
        > 不簽發憑證、不回傳選單。實際登入請使用「帳密登入」（`POST /api/v1/auth/login`）。

        **錯誤**
        - 401：未登入或憑證無效。
        - 403：沒有 `SYSTEM.AUTH.LOGINDFMS` 權限。
        """)]
    [RequiresPermission("SYSTEM.AUTH.LOGINDFMS", "登入動態表單系統")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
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
    [EndpointDescription("""
        以 Access Token 與 Refresh Token 換發一組新憑證（Token Rotation）：Refresh Token 單次使用，換發後舊的立即失效。

        - `accessToken`：舊的 Access Token（**可已過期**）。只驗證簽章、忽略效期，用來辨識使用者與裝置。
        - `refreshToken`：目前持有的 Refresh Token。
        - 請求標頭 `X-Device-Id`：裝置識別碼，須與登入時相同，用於比對該裝置的工作階段。
        - 成功回傳新的 `accessToken`、`refreshToken` 與 Refresh Token 的絕對到期時間 `expiresAt`（前端據此判斷何時必須重新登入）。

        **錯誤**（401 皆帶 `code` 欄位，前端依此顯示對應的登入逾時文案）
        - 400：Access Token 無效（`TOKEN_INVALID`）。
        - 401 `USER_INVALID`：使用者不存在或已被刪除。
        - 401 `TOKEN_REPLAY`：偵測到 Refresh Token 重放（疑似被盜用），已強制終止該使用者所有連線。
        - 401 工作階段失效：`SESSION_LOGGED_OUT`（已登出）、`SESSION_EVICTED`（超過同時登入裝置數被新登入取代）、`SESSION_REVOKED`（被使用者或管理員撤銷）、`ACCOUNT_LOCKED`（帳號被鎖定）、`SESSION_EXPIRED`（閒置過久到期）、`SESSION_NOT_FOUND`（找不到此裝置紀錄）、`SESSION_INVALID`（其他無法判斷的失效）。
        - 500：其他未預期錯誤。
        """)]
    [ProducesResponseType(typeof(TokenResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> RefreshTokenAsync(
        [FromBody] RefreshTokenRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // 宣告於 try 外：此端點為匿名呼叫（UserInfo.UserId 恆為空），失敗日誌需靠過期 Access Token 解出的身分與裝置辨識是誰、哪台裝置
        string userId = string.Empty;
        string deviceId = Request.Headers["X-Device-Id"].FirstOrDefault() ?? "UNKNOWN-DEVICE";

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

            userId = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? string.Empty;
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

            var tokenResult = await _tokenEngine.RefreshSessionAsync(user, deviceId, request.RefreshToken);

            return Ok(tokenResult);
        }
        catch (Microsoft.IdentityModel.Tokens.SecurityTokenException ex) when (ex.Message == "TOKEN_REPLAY_ATTACK_DETECTED")
        {
            _securityLogger.LogSecurity(
                eventCode: "SEC-401-TOKEN_REPLAY_ATTACK_DETECTED",
                eventCategory: "Auth.TokenRefresh",
                userId: string.IsNullOrEmpty(userId) ? (UserInfo.UserId ?? "Unknown") : userId,
                clientIp: UserInfo.ClientIp ?? "0.0.0.0",
                messageTemplate: "偵測到 Token 重放攻擊熔斷！用戶識別碼: {UserId}, 裝置ID: {DeviceId}, 來源IP: {ClientIp}",
                string.IsNullOrEmpty(userId) ? (UserInfo.UserId ?? "Unknown") : userId,
                deviceId,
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
            var endReason = (ex as Models.SessionRefreshRejectedException)?.Reason;
            var loggedUserId = string.IsNullOrEmpty(userId) ? (UserInfo.UserId ?? "Unknown") : userId;

            _securityLogger.LogSecurity(
                eventCode: "SEC-401-INVALID-SESSION",
                eventCategory: "Auth.TokenRefresh",
                userId: loggedUserId,
                clientIp: UserInfo.ClientIp ?? "0.0.0.0",
                messageTemplate: "帳號已凍結或工作階段無效。用戶識別碼: {UserId}, 裝置ID: {DeviceId}, 失效原因: {Reason}, 來源IP: {ClientIp}",
                loggedUserId,
                deviceId,
                endReason?.ToString() ?? "Unclassified",
                UserInfo.ClientIp ?? "0.0.0.0"
            );

            // 依失效原因回傳可辨識的代碼，前端據此顯示對應的登入逾時文案（無法判斷時維持 SESSION_INVALID）
            var (code, detail) = endReason switch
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
    [EndpointDescription("""
        取得最近一段時間內有活動的線上使用者人數。

        - `windowMinutes`（選填）：觀測時間視窗，單位分鐘，須介於 1 ~ 1440。未提供時使用「Access Token 效期 + 2 分鐘」，並以 `isUsingDefaultConfigWindow = true` 標示。
        - 回應：`activeOnlineUsers`（人數）、`observationWindowMinutes`（實際使用的視窗）、`calculatedAtUtc`（計算時間，UTC）。
        - 需具備 `SYSTEM.AUTH.GETONLINEUSERCOUNT` 權限。

        **錯誤**
        - 400：`windowMinutes` 超出範圍。
        - 401：未登入。 403：沒有權限。
        - 500：統計失敗。
        """)]
    [ProducesResponseType(typeof(OnlineUserCountResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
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
    [EndpointDescription("""
        切換目前登入者作用中的實驗室，並回傳該實驗室下的選單與有效權限；切換後前端須以回傳的 profile 重新載入選單與權限。

        **目標實驗室判定**
        - `targetLabId` 在「可存取實驗室清單」內：直接切換，`isFallback = false`。
        - `targetLabId` 為空、不在清單內（含已到期 / 已撤銷 / 尚未開始的支援，以及已失效的稽核指派）：自動退回主要實驗室，回應 `isFallback = true` 並以 `warningMessage` 說明原因，不會報錯。
        - 可存取清單的組成與排序見「我的實驗室」（`GET /api/v1/auth/my-labs`）。

        **回應**
        - `profile`：切換後（或退回後）的使用者權限 Profile，含 `tenantLabId`、`labName`、`menus`（選單樹）、`permissions`（有效權限鍵）。
        - `isFallback` / `warningMessage`：是否觸發退回及其提示。

        **錯誤**
        - 401：無法識別目前使用者。
        - 403：使用者完全沒有任何可存取的實驗室（授權結果，不是系統錯誤）。
        - 503：系統無法取得實驗室清單（資料庫 / 視圖查詢失敗，**不是權限問題**），請稍後再試；詳細錯誤記錄於系統日誌。
        - 500：其他未預期錯誤。
        """)]
    [ProducesResponseType(typeof(SwitchLabResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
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
    [EndpointSummary("我的實驗室")]
    [EndpointDescription("""
        取得目前登入者可切換進入的實驗室清單，供頂部「切換實驗室」下拉使用。

        **排序**：主要實驗室在最前，其餘依上層（實驗室別）代碼、實驗室代碼排序。

        **清單包含**
        - 主要（`assignmentType = 0`）與兼任（`1`）歸屬。
        - 支援（`2`）：僅在支援期間內（`effectiveDate` ~ `expiryDate`，迄日含當天）出現；尚未開始、已到期或已撤銷者不會列出。
        - 稽核指派取得的實驗室：`isAuditAssignment = true`，期間為 `accessFrom` ~ `accessUntil`，且需持有稽核角色（失去稽核角色時暫停生效）。若該實驗室同時是歸屬實驗室，則不會重複列出，只在該項目補上 `accessFrom` / `accessUntil`。
        - 系統管理員：列出全部啟用中的組織（`assignmentType` 為 null）。

        **欄位說明**
        - `assignmentType`：0＝主要、1＝兼任、2＝支援；僅稽核指派與系統管理員清單為 null，請以 `isPrimary` / `isAuditAssignment` 判斷。
        - `tenantLabId`：切換實驗室（`POST /api/v1/auth/switch-context`）時作為 `targetLabId`。

        **錯誤**
        - 401：無法識別目前使用者。
        - 503：系統無法取得實驗室清單（資料庫 / 視圖查詢失敗，**不是「沒有任何實驗室」**；真的沒有實驗室時回 200 與空陣列）。
        """)]
    [ProducesResponseType(typeof(IEnumerable<MyLabItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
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
            .Select(l => new MyLabItemDto
            {
                TenantLabId = l.TenantLabId,
                LabCode = l.LabCode,
                LabName = l.LabName,
                IsPrimary = l.IsPrimary,
                AssignmentType = l.AssignmentType,
                EffectiveDate = l.EffectiveDate,
                ExpiryDate = l.ExpiryDate,
                ParentLabCode = l.ParentLabCode,
                IsAuditAssignment = l.IsAuditAssignment,
                AccessFrom = l.AccessFrom,
                AccessUntil = l.AccessUntil
            }));
    }

    /// <summary>
    /// 取得當前使用者所有已登入的裝置與工作階段清單
    /// </summary>
    [HttpGet("sessions")]
    [Function("GetActiveSessions", "線上裝置列表", Icon = "fa-solid fa-laptop-code", Order = 8, Description = "獲取當前使用者所有已登入的裝置與 Session 清單")]
    [RequiresPermission("SYSTEM.AUTH.GETACTIVESESSIONS", "線上裝置列表")]
    [EndpointSummary("線上裝置列表")]
    [EndpointDescription("""
        取得目前登入者所有仍有效的裝置工作階段（同一帳號在不同裝置的登入）。

        - 每筆含裝置識別碼 / 名稱、來源 IP、建立時間、最後活動時間。
        - `isCurrent`：是否為目前這個請求所屬的裝置，以請求標頭 `X-Device-Id` 比對（不分大小寫）。
        - 需具備 `SYSTEM.AUTH.GETACTIVESESSIONS` 權限。

        **錯誤**
        - 401：無法識別目前使用者。 403：沒有權限。
        - 500：取得清單失敗。
        """)]
    [ProducesResponseType(typeof(IEnumerable<ActiveSessionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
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

            var sessionDtos = sessions.Select(s => new ActiveSessionDto
            {
                DeviceId = s.DeviceId,
                DeviceName = s.DeviceName,
                ClientIp = s.ClientIp,
                CreatedAt = s.CreatedAt,
                LastActiveAt = s.LastActiveAt,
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
    [EndpointDescription("""
        工作階段心跳：前端約每 60 秒呼叫一次，讓閒置的裝置在工作階段被撤銷（登出、被管理員踢除等）後也能自動登出。

        - 標示為匿名可呼叫，以略過控制器層級的權限要求，所有已登入使用者皆可呼叫；JWT 驗證與工作階段檢查仍會執行。
        - **Access Token 有效**：回 `204`。
        - **Access Token 僅過期**（閒置超過效期）：以忽略效期的簽章驗證解析身分，再查詢工作階段；工作階段仍有效回 `204`（交由使用者下次操作正常續約，避免閒置使用者被誤登出），已撤銷回 `401`。
        - **未帶憑證、憑證遭竄改、或工作階段已撤銷**：回 `401`，訊息為「未提供身分憑證」或「工作階段已撤銷或憑證無效，請重新登入」。
        - 本端點**不會**刷新或延長任何憑證效期。
        """)]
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
    [EndpointDescription("""
        登出目前這個裝置：撤銷該裝置的工作階段與 Refresh Token（其他裝置不受影響）。

        - 以 `X-Device-Id` 標頭識別裝置；Access Token 即使已過期也能解析身分（只驗簽章）。
        - 無法從請求解析出使用者（憑證缺漏或無效）時**仍回 `200`**，訊息提示「已完成前端登出清理」，讓前端照常清除本地登入狀態。
        - 成功時寫入安全稽核紀錄。

        **錯誤**
        - 500：撤銷工作階段失敗。
        """)]
    [ProducesResponseType(typeof(MessageResponseDto), StatusCodes.Status200OK)]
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
    [EndpointDescription("""
        登出所有裝置：強制撤銷該使用者全部裝置的有效 Token 與工作階段（含目前裝置）。

        - 以 Access Token 辨識使用者（即使已過期也能解析，只驗簽章）。
        - 無法從請求解析出使用者時**仍回 `200`**，訊息提示「已完成前端全裝置登出清理」，讓前端照常清除本地登入狀態。
        - 成功時寫入安全稽核紀錄。

        **錯誤**
        - 500：撤銷工作階段失敗。
        """)]
    [ProducesResponseType(typeof(MessageResponseDto), StatusCodes.Status200OK)]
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

    private static string MaskIdentifier(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            return string.Empty;
        }

        var trimmed = identifier.Trim();
        if (trimmed.Length <= 2)
        {
            return new string('*', trimmed.Length);
        }

        return $"{trimmed[0]}***{trimmed[^1]}";
    }
}