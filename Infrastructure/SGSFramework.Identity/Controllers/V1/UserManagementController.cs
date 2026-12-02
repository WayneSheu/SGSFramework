using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.AuthTokenBucket.Filters;
// ==========================================
// 檔案路徑: src/Presentation/SGSFramework.Identity/Controllers/v1/UserManagementController.cs
// 架構層級: Presentation / API Controller Layer (Thin Controller with ResetPassword delegated to Service)
// ==========================================

#nullable enable

namespace SGSFramework.Identity.Controllers.V1;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Logings;
using SGSFramework.Core.Controllers.Base;
using SGSFramework.Core.Paginations;
using SGSFramework.Core.Results;
using SGSFramework.Identity.Abstractions;
using SGSFramework.Identity.Abstractions.Strategies;
using SGSFramework.Identity.DTOs;
using SGSFramework.Identity.DTOs.Strategies;
using SGSFramework.Identity.DTOs.Users;
using SGSFramework.Identity.Options;
using System;
using System.Collections.Generic;
using System.Net.Mime;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// 企業級使用者管理 API 控制器 (遵循 Clean Architecture 與 Result/Error 規範)
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/users")]
[ControllerTitle("使用者管理", Icon = "fa-solid fa-user-gear", Order = 10, Description = "提供使用者分頁查詢、帳號建立、資料更新、密碼重設與生命週期管理服務")]
[RequiresPermission("SYSTEM.USERMANAGEMENT.READ", "使用者管理")]
[Produces(MediaTypeNames.Application.Json)]
[Consumes(MediaTypeNames.Application.Json)]
public sealed class UserManagementController(
    IUserManagementService userService,
    IUserProvisioningStrategyFactory strategyFactory,
    IOptions<UserProvisioningOptions> provisioningOptions,
    ILogger<UserManagementController> logger) : ApiControllerBase
{
    private readonly IUserManagementService _userService = userService ?? throw new ArgumentNullException(nameof(userService));
    private readonly IUserProvisioningStrategyFactory _strategyFactory = strategyFactory ?? throw new ArgumentNullException(nameof(strategyFactory));
    private readonly UserProvisioningOptions _provisioningOptions = provisioningOptions?.Value ?? throw new ArgumentNullException(nameof(provisioningOptions));
    private readonly ILogger<UserManagementController> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    /// <summary>
    /// 取得系統所有使用者清單（含所屬角色，自動過濾已軟刪除項目）
    /// </summary>
    [HttpGet]
    [Obsolete("此說明會顯示在編譯警告中：本介面已過時，請改呼叫分頁版的 GetPagedUsers()。")]
    [Function("GetUsers", "查詢使用者列表", Icon = "fa-solid fa-users", Order = 9, Description = "取得系統所有有效使用者清單，包含帳號、Email、驗證狀態與所屬角色等資訊", IsMenu = true)]
    [RequiresPermission("SYSTEM.USERMANAGEMENT.READ")]
    [EndpointSummary("查詢使用者列表")]
    [EndpointDescription("取得系統所有有效使用者清單，包含帳號、Email、驗證狀態與所屬角色等資訊")]
    [ProducesResponseType(typeof(Result<List<UserDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetUsers(CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 植入標準 RFC 8594 過時與 Sunset 回應標頭
            Response.Headers.Append("Deprecation", "@1774915200"); // 2027-04-01 換算之 Unix Timestamp
            Response.Headers.Append("Sunset", "Thu, 01 Apr 2027 00:00:00 GMT"); // 預定正式退役日
            Response.Headers.Append("Link", "<https://api.enterprise.local/api/v1/users/paged>; rel=\"successor-version\""); // 指向新版分頁 API


            var result = await _userService.GetUsersAsync(cancellationToken).ConfigureAwait(false);
            return HandleResult(result);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("[UserManagementController] 查詢使用者列表作業已被用戶端取消 (Client Closed Request)。");
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[UserManagementController] 查詢使用者列表時發生系統異常。");
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "查詢使用者列表時發生系統異常，請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 批次取得使用者顯示名稱（僅姓名與帳號，不含 Email）。任何已登入使用者皆可呼叫，
    /// 讓沒有「使用者管理」檢視權限的人也能看到負責人、成員等欄位的姓名；一次最多 200 筆，不提供列舉整個使用者清單的能力。
    /// </summary>
    [HttpPost("names")]
    [AuthenticatedOnly]
    [Function("GetUserNames", "批次取得使用者名稱", Order = 10, Description = "依識別碼批次取得使用者顯示名稱（不含 Email），供各功能顯示姓名")]
    [EndpointSummary("批次取得使用者名稱")]
    [ProducesResponseType(typeof(Result<List<UserNameDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetUserNames([FromBody] UserNamesRequest request, CancellationToken cancellationToken = default)
    {
        if (request?.UserIds is null || request.UserIds.Count == 0)
            return BadRequest(new ProblemDetails { Status = StatusCodes.Status400BadRequest, Title = "Invalid Request", Detail = "請提供要查詢的使用者識別碼。" });
        if (request.UserIds.Count > 200)
            return BadRequest(new ProblemDetails { Status = StatusCodes.Status400BadRequest, Title = "Invalid Request", Detail = "一次最多查詢 200 位使用者。" });

        var result = await _userService.GetUserNamesAsync(request.UserIds, cancellationToken).ConfigureAwait(false);
        return HandleResult(result);
    }

    /// <summary>
    /// 分頁查詢使用者列表 (已優化狀態與詳細欄位對應)
    /// </summary>
    /// <summary>
    /// 分頁條件查詢使用者列表 (採用 POST 請求與 Request Body 傳遞複雜查詢與排序參數)
    /// </summary>
    [HttpPost("search")]
    [Function("GetPagedUsers", "分頁查詢使用者", Icon = "fa-solid fa-users", Order = 1, Description = "分頁取得系統使用者清單，支援關鍵字搜尋、條件過濾與進階排序", IsMenu = true)]
    [RequiresPermission("SYSTEM.USERMANAGEMENT.READ")]
    [EndpointSummary("分頁查詢使用者")]
    [EndpointDescription("分頁取得系統使用者清單，支援關鍵字搜尋、條件過濾與進階排序。")]
    [ProducesResponseType(typeof(Result<PagedResult<UserDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetPagedUsers(
        [FromBody] UserQueryParameters queryParameters,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(queryParameters);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var result = await _userService.GetPagedUsersAsync(queryParameters, cancellationToken).ConfigureAwait(false);
            return HandleResult(result);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("[UserManagementController] 查詢使用者分頁清單作業已被用戶端取消。");
            return StatusCode(499); // 499 Client Closed Request
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "分頁查詢使用者列表時發生未預期異常。");
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "查詢使用者分頁清單時發生系統異常。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 依據 ID 取得特定使用者詳細資料
    /// </summary>
    /// <summary>
    /// 依據 ID 取得特定使用者詳細資料
    /// </summary>
    [HttpGet("{id:guid}")]
    [Function("GetUserById", "取得使用者詳情", Icon = "fa-solid fa-user", Order = 2, Description = "依據唯一識別碼讀取特定使用者的詳細屬性")]
    [RequiresPermission("SYSTEM.USERMANAGEMENT.READ")]
    [EndpointSummary("取得使用者詳情")]
    [ProducesResponseType(typeof(Result<UserResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetUserById(
        [FromRoute] Guid id,
        CancellationToken cancellationToken = default)
    {
        if (id == Guid.Empty)
        {
            return BadRequest(new ProblemDetails { Status = StatusCodes.Status400BadRequest, Title = "無效的請求參數" });
        }

        var result = await _userService.GetUserByIdAsync(id, cancellationToken).ConfigureAwait(false);
        return HandleResult(result);
    }

    /// <summary>
    /// 建立新使用者帳號 (支援 FullName 與 EmployeeNo 寫入)
    /// </summary>
    [HttpPost("register")]
    [Function("Register", "建立使用者", Icon = "fa-solid fa-user-gear", Order = 3, Description = "透過指定的策略模式建立新使用者帳號(支援自訂帳號與 Email 雙重唯一性校驗)並指派真實姓名、員工編號與角色")]
    [RequiresPermission("SYSTEM.USERMANAGEMENT.CREATE", "建立使用者")]
    [EndpointSummary("建立使用者")]
    [EndpointDescription("透過指定的策略模式建立新使用者帳號，並完整寫入真實姓名與員工編號。")]
    [ProducesResponseType(typeof(Result<Guid>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Register(
         [FromBody] UserProvisioningRequest request,
         CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            if (!Enum.TryParse<UserProvisioningStrategyType>(_provisioningOptions.StrategyType, true, out var strategyType))
            {
                _logger.LogWarning("伺服器端設定的策略類型無效或無法識別: {StrategyType}", _provisioningOptions.StrategyType);
                return BadRequest(new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "無效的策略類型設定",
                    Detail = $"系統設定的策略類型 '{_provisioningOptions.StrategyType}' 不支援。",
                    Instance = HttpContext.Request.Path
                });
            }

            var strategy = _strategyFactory.GetStrategy(strategyType);

            int defaultLabId = 0;

            // 將請求中的 FullName 與 EmployeeNo 封裝至 ProvisioningContext 傳遞至底層策略與 Service 寫入 DB
            var context = new UserProvisioningContext(
                request.UserName,
                request.Email,
                request.Password,
                request.FullName,   // 真實姓名
                request.EmployeeNo, // 員工編號[cite: 4, 8]
                defaultLabId,
                request.TenantLabId ?? Guid.Empty,
                request.DefaultRole ?? string.Empty
            );

            var result = await strategy.ProvisionUserAsync(context, cancellationToken).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                return CreatedAtAction(nameof(GetUserById), new { id = result.Value }, result);
            }

            return HandleResult(result);
        }
        catch (KeyNotFoundException ex)
        {
            _logger.LogWarning(ex, "找不到對應的使用者配置策略實作: {StrategyType}", _provisioningOptions.StrategyType);
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "無效的策略類型",
                Detail = ex.Message,
                Instance = HttpContext.Request.Path
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "執行使用者配置策略時發生未預期異常。Username: {Username}", request.UserName);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "執行使用者配置策略時發生系統異常。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 確認使用者電子郵件
    /// </summary>
    [HttpPost("confirm-email")]
    [Function("ConfirmEmail", "確認電子郵件", Icon = "fa-solid fa-envelope-circle-check", Order = 11, Description = "透過驗證權杖確認使用者的電子郵件地址")]
    [AllowAnonymous]
    [EndpointSummary("確認電子郵件")]
    [EndpointDescription("透過驗證權杖確認使用者的電子郵件地址。")]
    [ProducesResponseType(typeof(Result<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> ConfirmEmail(
        [FromBody] ConfirmEmailRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            if (!Guid.TryParse(request.UserId, out var userId))
            {
                return BadRequest(new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "無效的請求參數",
                    Detail = "必須提供有效的使用者識別碼。",
                    Instance = HttpContext.Request.Path
                });
            }

            var result = await _userService.ConfirmEmailAsync(userId, request.Token, cancellationToken).ConfigureAwait(false);
            return HandleResult(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "確認電子郵件時發生未預期異常。UserId: {UserId}", request.UserId);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "確認電子郵件時發生系統異常。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 更新使用者基本資料與角色配置
    /// </summary>
    [HttpPut("{id:guid}")]
    [RequiresMemberScope]
    [Function("UpdateUser", "更新使用者", Icon = "fa-solid fa-user-pen", Order = 4, Description = "更新指定使用者的基本屬性及角色授權配置")]
    [RequiresPermission("SYSTEM.USERMANAGEMENT.UPDATE", "編輯使用者")]
    [EndpointSummary("更新使用者")]
    [EndpointDescription("更新指定使用者的基本屬性及角色授權配置。")]
    [ProducesResponseType(typeof(Result<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> UpdateUser(
        [FromRoute] Guid id,
        [FromBody] UpdateUserRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (id == Guid.Empty)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "無效的請求參數",
                Detail = "必須提供有效的使用者識別碼。",
                Instance = HttpContext.Request.Path
            });
        }

        try
        {
            var result = await _userService.UpdateUserAsync(id, request, cancellationToken).ConfigureAwait(false);
            return HandleResult(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "更新使用者資料時發生異常。UserId: {UserId}", id);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "更新使用者作業時發生系統異常。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 管理者強制重設使用者密碼
    /// </summary>
    [HttpPost("{id:guid}/reset-password")]
    [RequiresMemberScope]
    [Function("ResetPassword", "重設密碼", Icon = "fa-solid fa-key", Order = 5, Description = "管理員主動重設指定使用者的密碼並重置憑證")]
    [RequiresPermission("SYSTEM.USERMANAGEMENT.RESETPASSWORD", "重設密碼")]
    [EndpointSummary("重設密碼")]
    [EndpointDescription("管理員主動重設指定使用者的密碼並重置憑證。")]
    [ProducesResponseType(typeof(Result<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> ResetPassword(
        [FromRoute] Guid id,
        [FromBody] ResetPasswordRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        string clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var result = await _userService.ResetPasswordAsync(id, request, clientIp, cancellationToken).ConfigureAwait(false);
            return HandleResult(result);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("[UserManagementController] 重設使用者密碼作業已被用戶端取消。UserId: {UserId}", id);
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "重設使用者密碼端點發生未預期異常。UserId: {UserId}", id);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "重設密碼作業期間發生系統異常，請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    

    /// <summary>
    /// 刪除指定使用者
    /// </summary>
    [HttpDelete("{id:guid}")]
    [RequiresMemberScope]
    [Function("DeleteUser", "刪除使用者", Icon = "fa-solid fa-user-slash", Order = 7, Description = "刪除指定使用者帳號並清理相關關聯與權限")]
    [RequiresPermission("SYSTEM.USERMANAGEMENT.DELETE", "刪除使用者")]
    [EndpointSummary("刪除使用者")]
    [EndpointDescription("刪除指定使用者帳號並清理相關關聯與權限。")]
    [ProducesResponseType(typeof(Result<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> DeleteUser(
        [FromRoute] Guid id,
        CancellationToken cancellationToken = default)
    {
        if (id == Guid.Empty)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "無效的請求參數",
                Detail = "必須提供有效的使用者識別碼。",
                Instance = HttpContext.Request.Path
            });
        }

        try
        {
            var result = await _userService.DeleteUserAsync(id, cancellationToken).ConfigureAwait(false);
            return HandleResult(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "刪除使用者時發生異常。UserId: {UserId}", id);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "刪除使用者作業時發生系統異常。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 取得指定使用者的完整角色指派狀態 (包含未繫結角色)
    /// </summary>
    [HttpGet("{userId:guid}/roles")]
    [RequiresMemberScope]
    [Function("GetUserRoleAssignment", "查詢使用者角色設定", Icon = "fa-solid fa-user-tag", Order = 10, Description = "取得特定使用者包含已指派與未指派的全系統角色")]
    [RequiresPermission("SYSTEM.USERMANAGEMENT.READ")]
    [EndpointSummary("查詢使用者角色設定")]
    [EndpointDescription("取得特定使用者包含已指派與未指派的全系統角色。")]
    [ProducesResponseType(typeof(Result<UserRoleAssignmentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetUserRoleAssignment(
        [FromRoute] Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "無效的請求參數",
                Detail = "必須提供有效的使用者識別碼。",
                Instance = HttpContext.Request.Path
            });
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var result = await _userService.GetUserRoleAssignmentAsync(userId, cancellationToken).ConfigureAwait(false);
            return HandleResult(result);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("[UserManagementController] 查詢使用者角色狀態作業已被用戶端取消。UserId: {UserId}", userId);
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[UserManagementController] 查詢使用者角色狀態時發生異常。UserId: {UserId}", userId);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "讀取使用者角色設定時發生系統異常。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 忘記密碼 - 申請重設權限 (產生加密重設記號)
    /// </summary>
    [AllowAnonymous]
    [HttpPost("forgot-password")]
    [Function("ForgotPassword", "忘記密碼", Icon = "fa-solid fa-unlock-keyhole", Order = 5, Description = "發送密碼重設郵件與記號至使用者信箱")]
    [EndpointSummary("忘記密碼")]
    [EndpointDescription("發送密碼重設郵件與記號至使用者信箱。")]
    [ProducesResponseType(typeof(Result<ForgotPasswordResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> ForgotPassword(
        [FromBody] ForgotPasswordRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        string clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";

        try
        {
            // 前端未帶來源時，以瀏覽器 CORS Origin 標頭為準（服務層仍會以白名單驗證）
            if (string.IsNullOrWhiteSpace(request.ClientOrigin))
            {
                request.ClientOrigin = Request.Headers.Origin.FirstOrDefault();
            }

            var result = await _userService.ForgotPasswordAsync(request, clientIp, cancellationToken).ConfigureAwait(false);
            return HandleResult(result);
        }
        catch (Exception ex)
        {
            // 不記錄使用者輸入的帳號 / Email（個資）
            _logger.LogError(ex, "忘記密碼端點發生未預期異常。");
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "發送重設密碼請求時發生系統異常，請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 忘記密碼 - 以信件中的重設記號設定新密碼（匿名）
    /// </summary>
    [AllowAnonymous]
    [HttpPost("reset-password")]
    [Function("ResetPasswordByToken", "憑記號重設密碼", Icon = "fa-solid fa-unlock-keyhole", Order = 5, Description = "使用忘記密碼信件中的重設記號設定新密碼", IsMenu = false)]
    [EndpointSummary("憑記號重設密碼")]
    [EndpointDescription("使用忘記密碼信件中的重設記號設定新密碼，成功後作廢所有裝置工作階段。")]
    [ProducesResponseType(typeof(Result<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> ResetPasswordByToken(
        [FromBody] ResetPasswordRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        string clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";

        try
        {
            var result = await _userService.ResetPasswordWithTokenAsync(request, clientIp, cancellationToken).ConfigureAwait(false);
            return HandleResult(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "憑記號重設密碼端點發生未預期異常。");
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "重設密碼時發生系統異常，請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 管理者解鎖使用者（解除登入失敗鎖定 / 已鎖定狀態）
    /// </summary>
    [HttpPost("{id:guid}/unlock")]
    [RequiresMemberScope]
    [Function("UnlockUser", "解鎖使用者", Icon = "fa-solid fa-lock-open", Order = 6, Description = "管理員解除指定使用者的登入失敗鎖定或已鎖定狀態", IsMenu = false)]
    [RequiresPermission("SYSTEM.USERMANAGEMENT.UNLOCK", "解鎖使用者")]
    [EndpointSummary("解鎖使用者")]
    [EndpointDescription("管理員解除指定使用者的登入失敗鎖定或已鎖定狀態，並記錄於資安稽核。")]
    [ProducesResponseType(typeof(Result<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> UnlockUser(
        [FromRoute] Guid id,
        [FromBody] UnlockUserRequest? request,
        CancellationToken cancellationToken = default)
    {
        if (id == Guid.Empty)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "無效的請求參數",
                Detail = "必須提供有效的使用者識別碼。",
                Instance = HttpContext.Request.Path
            });
        }

        try
        {
            var result = await _userService.UnlockUserAsync(
                id, CurrentUserId, request?.Reason, CurrentClientIp, cancellationToken).ConfigureAwait(false);
            return HandleResult(result);
        }
        catch (OperationCanceledException)
        {
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "解鎖使用者時發生未預期異常。UserId: {UserId}", id);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "解鎖使用者作業時發生系統異常。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 變更密碼 (登入狀態情境：驗證舊密碼並換新密碼，強制執行登出聯防)
    /// </summary>
    [Authorize]
    [AuthenticatedOnly] // 任何已登入使用者皆可變更自己的密碼，不受控制器層級「使用者管理」權限限制
    [HttpPost("change-password")]
    [Function("ChangePassword", "變更密碼", Icon = "fa-solid fa-lock-rotate", Order = 7, Description = "使用者登入狀態下變更密碼，並觸發資安聯防註銷其他裝置 Session")]
    [EndpointSummary("變更密碼")]
    [EndpointDescription("使用者登入狀態下變更密碼，並觸發資安聯防註銷其他裝置 Session。")]
    [ProducesResponseType(typeof(Result<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> ChangePassword(
        [FromBody] ChangePasswordRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        string clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            string userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? string.Empty;
            if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId))
            {
                return Unauthorized(new ProblemDetails
                {
                    Status = StatusCodes.Status401Unauthorized,
                    Title = "未授權",
                    Detail = "無法識別目前的登入身分或識別碼格式無效。",
                    Instance = HttpContext.Request.Path
                });
            }

            var result = await _userService.ChangePasswordAsync(userId, request, clientIp, cancellationToken).ConfigureAwait(false);
            return HandleResult(result);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("[UserManagementController] 變更密碼作業已被用戶端取消。");
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "變更密碼端點發生未預期異常。");
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "變更密碼時發生系統異常，請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 指派或更新指定使用者的角色清單
    /// </summary>
    [HttpPut("{userId:guid}/roles")]
    [RequiresMemberScope]
    [DenyRuleWrite("Roles")]
    [EnforceGrantCeiling(GrantKind.Roles)]
    [Function("AssignUserRoles", "指派使用者角色", Icon = "fa-solid fa-user-tag", Order = 12, Description = "更新指定使用者的系統角色授權歸屬")]
    [RequiresPermission("SYSTEM.USERMANAGEMENT.UPDATE", "編輯使用者")]
    [EndpointSummary("指派使用者角色")]
    [EndpointDescription("針對單一指定使用者進行系統角色權限重新指派。")]
    [ProducesResponseType(typeof(Result<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> AssignUserRoles(
        [FromRoute] Guid userId,
        [FromBody] AssignUserRolesRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (userId == Guid.Empty)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "無效的請求參數",
                Detail = "必須提供有效的使用者識別碼。",
                Instance = HttpContext.Request.Path
            });
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var result = await _userService.AssignUserRolesAsync(userId, request, cancellationToken).ConfigureAwait(false);
            return HandleResult(result);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("[UserManagementController] 指派使用者角色作業已被用戶端取消。UserId: {UserId}", userId);
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "指派使用者角色時發生異常。UserId: {UserId}", userId);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "指派使用者角色作業時發生系統異常。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 變更使用者帳號狀態 (支援企業級 UserStatus 列舉與稽核原因)
    /// </summary>
    [HttpPatch("{id:guid}/status")]
    [RequiresMemberScope]
    [Function("ChangeUserStatus", "變更使用者狀態", Icon = "fa-solid fa-user-lock", Order = 6, Description = "精確變更指定使用者的系統存取狀態（如啟用、停用、鎖定等）")]
    [RequiresPermission("SYSTEM.USERMANAGEMENT.UPDATE", "編輯使用者")]
    [EndpointSummary("變更使用者狀態")]
    [EndpointDescription("精確變更指定使用者的系統存取狀態（如啟用、停用、鎖定等），並記錄異動原因。")]
    [ProducesResponseType(typeof(Result<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> ChangeUserStatus(
        [FromRoute] Guid id,
        [FromBody] UpdateUserStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (id == Guid.Empty)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "無效的請求參數",
                Detail = "必須提供有效的使用者識別碼。",
                Instance = HttpContext.Request.Path
            });
        }

        // 禁止管理員變更自身帳號狀態，避免誤將自己停用 / 鎖定
        if (string.Equals(CurrentUserId, id.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "不允許的操作",
                Detail = "無法變更自己的帳號狀態。",
                Instance = HttpContext.Request.Path
            });
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 呼叫底線 Service 執行狀態更新（傳入列舉整數或列舉本身、操作者 ID、原因與 Client IP）
            var result = await _userService.UpdateUserStatusAsync(
                id,
                (int)request.Status,
                CurrentUserId,
                request.Reason,
                CurrentClientIp,
                cancellationToken
            ).ConfigureAwait(false);

            return HandleResult(result);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("[UserManagementController] 變更使用者狀態作業已被用戶端取消。UserId: {UserId}", id);
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "變更使用者狀態時發生未預期異常。UserId: {UserId}, TargetStatus: {Status}", id, request.Status);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "變更使用者狀態作業時發生系統異常。",
                Instance = HttpContext.Request.Path
            });
        }
    }
}