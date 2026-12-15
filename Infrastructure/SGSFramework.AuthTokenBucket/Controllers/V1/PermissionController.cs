using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.AuthTokenBucket.Filters;
// ==========================================
// 檔案路徑: Presentation/SGSFramework.AuthTokenBucket/Controllers/v1/PermissionController.cs
// 架構層級: Presentation Layer (Controller Implementation)
// ==========================================

#nullable enable

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.AuthTokenBucket.Controllers.V1.DTOs;
using SGSFramework.AuthTokenBucket.Controllers.V1.DTOs.PermissionAudits;
using SGSFramework.AuthTokenBucket.Controllers.V1.DTOs.PermissionTree;
using SGSFramework.AuthTokenBucket.Controllers.V1.DTOs.PermissionUsers;
using SGSFramework.AuthTokenBucket.Controllers.V1.DTOs.RolePermissions;
using SGSFramework.AuthTokenBucket.Controllers.V1.DTOs.UserLabPermissions;
using SGSFramework.AuthTokenBucket.Controllers.V1.DTOs.UserPermissions;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Abstractions.Permissions.Repositories;
using SGSFramework.Core.Controllers.Base;
using System.Diagnostics;
using System.Net.Mime;
using System.Security.Claims;

namespace SGSFramework.AuthTokenBucket.Controllers.V1;

/// <summary>
/// 權限管理控制器
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/permissions")]
[ControllerTitle("權限管理", Icon = "fa-solid fa-shield-halved", Order = 20, Description = "提供系統權限樹狀圖查詢、角色權限矩陣讀取與更新服務")]
[RequiresPermission("SYSTEM.PERMISSION.READ", "權限管理")]
[Produces(MediaTypeNames.Application.Json)]
[Consumes(MediaTypeNames.Application.Json)]
public sealed class PermissionController : ApiControllerBase
{
    private readonly IMemoryCache _memoryCache;
    private readonly IPermissionManagementService _permissionService;
    private readonly IPermissionBitmaskService _bitmaskService;
    private readonly RoleManager<ApplicationRole> _roleManager;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IUserPermissionRepository _userPermissionRepository;
    private readonly IUserLabPermissionAssignmentService _labPermissionAssignmentService;
    private readonly ILogger<PermissionController> _logger;

    private readonly IModuleStatusReader _moduleStatusReader;

    public PermissionController(
        IMemoryCache memoryCache,
        IPermissionManagementService permissionService,
        IPermissionBitmaskService bitmaskService,
        RoleManager<ApplicationRole> roleManager,
        UserManager<ApplicationUser> userManager,
        IUserPermissionRepository userPermissionRepository,
        IUserLabPermissionAssignmentService labPermissionAssignmentService,
        IModuleStatusReader moduleStatusReader,
        ILogger<PermissionController> logger)
    {
        _moduleStatusReader = moduleStatusReader ?? throw new ArgumentNullException(nameof(moduleStatusReader));
        _memoryCache = memoryCache ?? throw new ArgumentNullException(nameof(memoryCache));
        _permissionService = permissionService ?? throw new ArgumentNullException(nameof(permissionService));
        _bitmaskService = bitmaskService ?? throw new ArgumentNullException(nameof(bitmaskService));
        _roleManager = roleManager ?? throw new ArgumentNullException(nameof(roleManager));
        _userManager = userManager ?? throw new ArgumentNullException(nameof(userManager));
        _userPermissionRepository = userPermissionRepository ?? throw new ArgumentNullException(nameof(userPermissionRepository));
        _labPermissionAssignmentService= labPermissionAssignmentService ?? throw new ArgumentNullException(nameof(labPermissionAssignmentService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }


    private const string PermissionTreeCacheKey = SGSFramework.Core.Abstractions.Entities.Controller.FunctionStatusRules.PermissionTreeCacheKey;

    /// <summary>
    /// 定期權限覆核（選單入口）：置於「權限管理」群組下；覆核活動的實際作業由 access-reviews API 處理。
    /// 此端點僅提供選單節點的歸屬與頁面路徑，不回傳業務資料。
    /// </summary>
    [HttpGet("access-review-entry")]
    [Function("AccessReviewEntry", "定期權限覆核", Icon = "fa-solid fa-user-check", Order = 20,
        Description = "定期檢視使用者的角色指派並回收不需要的權限", IsMenu = true, Path = "/sgsframework.system/accessreview")]
    [RequiresPermission("SYSTEM.ACCESSREVIEW.READ", "檢視權限覆核")]
    [EndpointSummary("定期權限覆核")]
    [EndpointDescription("選單入口，實際覆核作業請使用 api/v1/access-reviews。")]
    public IActionResult AccessReviewEntry() => Ok(new { Path = "/sgsframework.system/accessreview" });

    /// <summary>
    /// 同步權限元數據並回傳 DTO 投影資料清單
    /// </summary>
    [HttpPost("metadata/sync")]
    [Function("SyncPermissionMetadata", "同步權限元數據", Icon = "fa-solid fa-sitemap", Order = 1, Description = "同步權限元數據並回傳 DTO 投影資料清單", IsMenu = false)]
    [RequiresPermission("SYSTEM.PERMISSION.READ", "權限管理")]
    [EndpointSummary("同步權限元數據")]
    [EndpointDescription("同步權限元數據並回傳 DTO 投影資料清單")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> SyncPermissionMetadata(CancellationToken cancellationToken = default)
    {
        try
        {
            var syncedMetadataList = await _permissionService.SyncPermissionMetadataAsync(cancellationToken).ConfigureAwait(false);
            int affectedCount = syncedMetadataList.Count;

            _memoryCache.Remove(PermissionTreeCacheKey);
            _logger.LogInformation("手動觸發同步 PermissionMetadata 成功，影響筆數: {Count}", affectedCount);

            return Ok(new
            {
                success = true,
                message = $"權限元數據同步成功，共更新 {affectedCount} 筆資料。",
                count = affectedCount,
                data = syncedMetadataList
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "同步 PermissionMetadata 時發生未預期異常。");
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "同步權限元數據失敗。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 取得完整系統與動態模組權限清單 (階層式：Module -> Function -> ReadPermission / ActionPermissions)
    /// </summary>
    [HttpGet("tree")]
    [Function("GetPermissionTree", "系統權限清單", Icon = "fa-solid fa-sitemap", Order = 1, Description = "取得完整系統與動態模組權限清單", IsMenu = true)]
    [ProducesResponseType(typeof(List<PermissionModuleDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    [RequiresPermission("SYSTEM.PERMISSION.READ")]
    [EndpointSummary("系統權限清單")]
    [EndpointDescription("取得完整系統與動態模組權限清單 (階層式：Section(領域類) -> Module(選單群組) -> Function(選單頁面，附子群組 GroupTitle) -> Actions；排序與標題與側邊選單一致)")]
    public async Task<IActionResult> GetPermissionTree([FromQuery] string? view = null, CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();

        try
        {
            // 兩種分組檢視共用同一個快取項目：控制器 / 選單異動時只需清除一個 Key
            var treeSet = await _memoryCache.GetOrCreateAsync(PermissionTreeCacheKey, async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
                entry.Priority = CacheItemPriority.High;

                _logger.LogInformation("[PermissionController] 重新載入系統權限樹狀結構至記憶體快取。");
                return await _permissionService.GetPermissionTreeSetAsync(cancellationToken).ConfigureAwait(false);
            }).ConfigureAwait(false);

            // view=menu：依選單群組分組（與側邊選單同結構）；預設依程式模組分組
            var isMenuView = string.Equals(view, "menu", StringComparison.OrdinalIgnoreCase);
            var tree = isMenuView ? treeSet?.Menu : treeSet?.Legacy;

            // 模組檢視（系統權限清單、實驗室功能範圍）隱藏「從未安裝或已卸載」模組殘留的歷史權限資料列；
            // 選單檢視（角色 / 使用者指派）維持完整，避免儲存時誤動既有的權限綁定。資料列本身不刪除（位元位置需保持穩定）。
            if (!isMenuView && tree is not null)
            {
                var installed = await _moduleStatusReader.GetInstalledModuleNamesAsync(cancellationToken).ConfigureAwait(false);
                tree = tree.Where(m => installed.Contains(m.ModuleName)).ToList();
            }

            // 模組 / 功能停用狀態於讀取時套用 (快取內容不含此狀態)，停用 / 啟用後立即反映；以複製避免改動共用快取物件
            var inactiveModules = await _moduleStatusReader.GetInactiveModuleNamesAsync(cancellationToken).ConfigureAwait(false);
            var disabledKeys = await _moduleStatusReader.GetDisabledPermissionKeysAsync(inactiveModules, cancellationToken).ConfigureAwait(false);
            var response = (tree ?? new List<PermissionModuleDto>())
                .Select(m =>
                {
                    // 選單檢視的節點可含多個模組的功能：停用狀態逐功能以其實際模組判斷；節點僅在全部功能的模組都停用時視為停用
                    bool FunctionActive(PermissionFunctionDto f) =>
                        !inactiveModules.Contains(string.IsNullOrEmpty(f.ModuleName) ? m.ModuleName : f.ModuleName);
                    var moduleActive = m.Functions.Count == 0
                        ? !inactiveModules.Contains(m.ModuleName)
                        : m.Functions.Any(FunctionActive);
                    return new PermissionModuleDto
                    {
                        ModuleName = m.ModuleName,
                        ModuleTitle = m.ModuleTitle,
                        SectionTitle = m.SectionTitle,
                        MenuItemCount = m.MenuItemCount,
                        Description = m.Description,
                        IsModuleActive = moduleActive,
                        Functions = m.Functions.Select(f => new PermissionFunctionDto
                        {
                            ModuleName = f.ModuleName,
                            FunctionName = f.FunctionName,
                            FunctionTitle = f.FunctionTitle,
                            GroupTitle = f.GroupTitle,
                            GroupItemCount = f.GroupItemCount,
                            Description = f.Description,
                            ReadPermission = f.ReadPermission is null ? null : WithStatus(f.ReadPermission, FunctionActive(f), disabledKeys),
                            ActionPermissions = f.ActionPermissions.Select(a => WithStatus(a, FunctionActive(f), disabledKeys)).ToList()
                        }).ToList()
                    };
                })
                .ToList();

            stopwatch.Stop();
            _logger.LogDebug("[PermissionController] 取得權限樹狀結構耗時: {ElapsedMilliseconds} ms", stopwatch.ElapsedMilliseconds);

            return Ok(response);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("[PermissionController] 取得權限樹狀結構作業已取消。");
            throw;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "[PermissionController] 取得權限樹狀結構時發生未預期異常。耗時: {ElapsedMilliseconds} ms", stopwatch.ElapsedMilliseconds);

            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "無法取得權限樹狀結構。",
                Instance = HttpContext.Request.Path
            });
        }
    }


    /// <summary>
    /// 複製權限項並標示停用狀態：所屬模組停用，或使用此鍵值的系統功能全部停用
    /// </summary>
    private static PermissionActionDto WithStatus(PermissionActionDto source, bool moduleActive, IReadOnlyDictionary<string, string> disabledKeys)
    {
        string? reason = !moduleActive
            ? "所屬模組已停用"
            : disabledKeys.TryGetValue(source.PermissionKey, out var r) ? r : null;

        return new PermissionActionDto
        {
            PermissionKey = source.PermissionKey,
            PermissionTitle = source.PermissionTitle,
            ActionName = source.ActionName,
            ActionTitle = source.ActionTitle,
            Description = source.Description,
            BitPosition = source.BitPosition,
            IsCustomized = source.IsCustomized,
            IsDisabled = reason is not null,
            DisabledReason = reason
        };
    }

    /// <summary>
    /// 編輯單一權限項的顯示名稱與說明 (重啟後保留)
    /// </summary>
    [HttpPut("metadata")]
    [Function("UpdatePermissionMetadata", "編輯權限資訊", Icon = "fa-solid fa-pen-to-square", Order = 21, Description = "編輯權限項的顯示名稱與說明；編輯後不會被啟動同步覆蓋。", IsMenu = false)]
    [RequiresPermission("SYSTEM.PERMISSION.UPDATE", "編輯權限資訊")]
    [EndpointSummary("編輯權限資訊")]
    [EndpointDescription("編輯權限項的顯示名稱與說明。")]
    [ProducesResponseType(typeof(PermissionActionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> UpdatePermissionMetadata(
        [FromBody] UpdatePermissionMetadataRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var updated = await _permissionService.UpdatePermissionMetadataAsync(
                request.PermissionKey,
                request.ControllerName,
                request.PermissionTitle,
                request.Description,
                cancellationToken).ConfigureAwait(false);

            // 清除權限樹快取，使變更立即反映在清單與其他使用權限樹的畫面
            _memoryCache.Remove(PermissionTreeCacheKey);

            _logger.LogWarning("權限資訊已編輯。權限: {PermissionKey}, 控制器: {Controller}, 新權限標題: {Title}, 新說明: {Description}, 操作者: {Actor}, 來源 IP: {ClientIp}",
                request.PermissionKey, request.ControllerName, updated.PermissionTitle, updated.Description,
                User.Identity?.Name ?? "Unknown", HttpContext.Connection.RemoteIpAddress?.ToString());

            return Ok(updated);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "無效的請求參數",
                Detail = ex.Message,
                Instance = HttpContext.Request.Path
            });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "資源不存在",
                Detail = ex.Message,
                Instance = HttpContext.Request.Path
            });
        }
        catch (OperationCanceledException)
        {
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "編輯權限資訊時發生非預期錯誤。權限: {PermissionKey}", request.PermissionKey);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "編輯權限資訊時發生系統異常，請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 取得指定角色的權限設定清單
    /// </summary>
    [HttpGet("role/{roleId}")]
    [Function("GetRolePermissions", "角色權限清單", Icon = "fa-solid fa-user-shield", Order = 2, Description = "取得指定角色的全域權限設定清單與 Bitmask 映射矩陣", IsMenu = false)]
    [RequiresPermission("SYSTEM.PERMISSION.READ")]
    [EndpointSummary("角色全域權限清單")]
    [EndpointDescription("取得指定角色的全域權限設定清單與 Bitmask 映射矩陣。")]
    [ProducesResponseType(typeof(RolePermissionMatrixDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<RolePermissionMatrixDto>> GetRolePermissions(
        [FromRoute] string roleId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(roleId);

        try
        {
            var result = await _permissionService.GetRoleGlobalPermissionsAsync(roleId, cancellationToken);
            if (result == null)
            {
                return NotFound(new ProblemDetails
                {
                    Status = StatusCodes.Status404NotFound,
                    Title = "資源不存在",
                    Detail = $"找不到指定 RoleId: {roleId} 的權限配置資訊。",
                    Instance = HttpContext.Request.Path
                });
            }

            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "取得角色 {RoleId} 的全域權限配置時發生異常。", roleId);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "無法取得角色權限資料。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 更新指定角色的全域權限 (Global Permissions)
    /// </summary>
    [HttpPost("role/global/update")]
    [Function("UpdateRoleGlobalPermissions", "更新角色全域權限", Icon = "fa-solid fa-user-gear", Order = 3, Description = "更新指定角色的全域 Bitmask 權限配置", IsMenu = false)]
    [RequiresPermission("SYSTEM.PERMISSION.ASSIGN_ROLE", "角色的全域權限")]
    [EndpointSummary("更新角色全域權限")]
    [EndpointDescription("更新指定角色的全域權限關聯配置與 Bitmask 設定")]
    [ProducesResponseType(typeof(UpdateRoleGlobalPermissionsCommandResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> UpdateRoleGlobalPermissions(
        [FromBody] UpdateRoleGlobalPermissionsRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        
        if (string.IsNullOrWhiteSpace(request.RoleId))
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "請求參數無效",
                Detail = "RoleId 不得為空。",
                Instance = HttpContext.Request.Path
            });
        }

        try
        {
            // 自動從 HttpContext Claims 中安全地讀取當前操作者 UserId
            string? currentUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);

            // 雙重審批：此端點不再直接套用，而是建立變更申請（含 SoD 檢查）；核准後才生效
            var governance = HttpContext.RequestServices.GetRequiredService<IRoleGovernanceService>();
            var result = await governance.SubmitRolePermissionChangeAsync(request, request.Reason, cancellationToken).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                var problem = new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = result.Violations is { Count: > 0 } ? "違反職能分立規則" : "全域權限更新失敗",
                    Detail = result.Message,
                    Instance = HttpContext.Request.Path
                };
                if (result.Violations is { Count: > 0 }) problem.Extensions["sodViolations"] = result.Violations;
                return BadRequest(problem);
            }

            _logger.LogInformation("角色 {RoleId} 權限變更：{Message}，操作者: {OperatorId}。", request.RoleId, result.Message, currentUserId ?? "System");

            // 202：已建立待審申請；200：未啟用雙重審批，已直接套用
            return result.AppliedImmediately
                ? Ok(new { Succeeded = true, result.Message, Status = "Applied" })
                : Accepted(new { Succeeded = true, result.Message, Status = "PendingApproval", result.RequestId });
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("更新角色 {RoleId} 的全域權限作業已取消。", request.RoleId);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "更新角色 {RoleId} 全域權限時發生未預期異常。", request.RoleId);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "更新角色全域權限程序執行失敗。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 取得指定使用者的所有權限總覽 (包含從 User_Global_Permissions Bitmask 解碼之直接權限)
    /// </summary>
    [HttpGet("user/{userId:guid}/audit-permissions")]
    [RequiresMemberScope]
    [Function("GetUserAllPermissions", "檢視使用者權限", Icon = "fa-solid fa-user-shield", Order = 4, Description = "取得指定使用者的直接權限與透過角色繼承的有效權限總覽，供資安稽核使用。", IsMenu = false)]
    [RequiresPermission("SYSTEM.PERMISSION.READ")]
    [EndpointSummary("檢視使用者權限")]
    [EndpointDescription("取得指定使用者的直接權限與透過角色繼承的有效權限總覽，供資安稽核與彈出對話框回顯使用。")]
    [ProducesResponseType(typeof(UserAuditPermissionsResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetUserAllPermissions(
        [FromRoute] Guid userId,
        [FromQuery] Guid? tenantLabId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _permissionService.GetUserAllPermissionsAsync(
                userId.ToString(),
                tenantLabId,
                cancellationToken).ConfigureAwait(false);

            if (response == null)
            {
                return BadRequest(new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "使用者不存在",
                    Detail = $"找不到識別碼為 '{userId}' 的使用者。",
                    Instance = HttpContext.Request.Path
                });
            }

            return Ok(response);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("查詢使用者權限稽核資料作業已取消。UserId: {UserId}", userId);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "查詢使用者權限稽核資料時發生異常。UserId: {UserId}", userId);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "查詢使用者權限稽核資料時發生系統異常，請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }
    }


    /// <summary>
    /// 取得指定角色的所有成員與權限總覽
    /// </summary>
    [HttpGet("role/{roleId}/audit")]
    [Function("GetRoleMemberPermissions", "檢視角色的成員與權限", Icon = "fa-solid fa-users-gear", Order = 5, Description = "取得指定角色的所屬成員清單與對應權限配置，供資安稽核使用。", IsMenu = false)]
    [RequiresPermission("SYSTEM.PERMISSION.READ")]
    [EndpointSummary("檢視角色的成員與權限")]
    [EndpointDescription("取得指定角色的所屬成員清單與對應權限配置，供資安稽核使用。")]
    [ProducesResponseType(typeof(RoleAuditDetailsResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetRoleMemberPermissions(
        [FromRoute] string roleId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(roleId);

        try
        {
            var rolePermissions = await _permissionService.GetRoleGlobalPermissionsAsync(roleId, cancellationToken);
            if (rolePermissions == null)
            {
                return NotFound(new ProblemDetails
                {
                    Status = StatusCodes.Status404NotFound,
                    Title = "資源不存在",
                    Detail = $"找不到指定 RoleId: {roleId} 的權限配置資訊。",
                    Instance = HttpContext.Request.Path
                });
            }

            string targetRoleName = rolePermissions.RoleName ?? roleId;
            var members = new List<RoleMemberDto>();

            var users = await _userManager.Users.ToListAsync(cancellationToken);
            foreach (var user in users)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var userRoles = await _userManager.GetRolesAsync(user);

                if (userRoles.Contains(targetRoleName, StringComparer.OrdinalIgnoreCase) || userRoles.Contains(roleId))
                {
                    members.Add(new RoleMemberDto
                    {
                        UserId = user.Id.ToString(),
                        Username = user.UserName ?? string.Empty,
                        Email = user.Email ?? string.Empty
                    });
                }
            }

            var response = new RoleAuditDetailsResponseDto
            {
                RoleId = roleId,
                RoleName = targetRoleName,
                Members = members,
                Permissions = rolePermissions
            };

            return Ok(response);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "查詢角色 {RoleId} 的稽核成員與權限時發生異常。", roleId);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "查詢角色稽核資料時發生系統異常，請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 指派/更新指定使用者的直接 API 權限清單
    /// </summary>
    [HttpPut("user/{userId:guid}/permissions")]
    [RequiresMemberScope]
    [DenyRuleWrite("DirectPermissions")]
    [EnforceGrantCeiling(GrantKind.DirectPermissions)]
    [Function("AssignUserPermissions", "指派使用者權限", Icon = "fa-solid fa-key", Order = 6, Description = "更新指定使用者的直接 API 權限", IsMenu = false)]
    [RequiresPermission("SYSTEM.PERMISSION.ASSIGN_USER", "使用者直接權限")]
    [EndpointSummary("指派使用者權限")]
    [EndpointDescription("更新指定使用者的直接 API 權限。")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> AssignUserPermissions(
        [FromRoute] Guid userId,
        [FromQuery] Guid? tenantLabId,
        [FromBody] AssignUserPermissionsRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var result = await _permissionService.AssignUserPermissionsAsync(
                userId.ToString(),
                tenantLabId,
                request,
                cancellationToken).ConfigureAwait(false);

            if (!result.Succeeded)
            {
                return BadRequest(new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "權限指派失敗",
                    Detail = result.Message,
                    Instance = HttpContext.Request.Path
                });
            }

            return Ok(new { message = result.Message });
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("指派使用者權限作業已取消。UserId: {UserId}", userId);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "更新使用者直接權限時發生未預期異常。UserId: {UserId}", userId);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "更新使用者直接權限時發生系統異常，請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 取得指定使用者在特定實驗室中的專屬模組權限記錄
    /// </summary>
    [HttpGet("user/{userId:guid}/labs/{labId:int}")]
    [RequiresMemberScope]
    [Function("GetUserLabPermissions", "取得使用者實驗室權限", Icon = "fa-solid fa-flask-vial", Order = 7, Description = "取得指定使用者在特定實驗室中的專屬 Bitmask 權限記錄", IsMenu = false)]
    [RequiresPermission("SYSTEM.PERMISSION.READ")]
    [ProducesResponseType(typeof(List<UserLabPermissionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetUserLabPermissions(
        [FromRoute] Guid userId,
        [FromRoute] int labId,
        CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty || labId <= 0)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "請求參數無效",
                Detail = "使用者 ID 或實驗室 ID 格式錯誤。",
                Instance = HttpContext.Request.Path
            });
        }

        try
        {
            // 透過服務取得該使用者在該實驗室的權限清單 (回傳包含 ControllerOrModuleKey 與 Bitmask 的 DTO 集合)
            var permissions = await _labPermissionAssignmentService.GetLabPermissionsAsync(userId, labId, cancellationToken)
                .ConfigureAwait(false);

            return Ok(permissions ?? new List<UserLabPermissionDto>());
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("取得使用者實驗室權限作業已取消。UserId: {UserId}, LabId: {LabId}", userId, labId);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "取得使用者 [{UserId}] 在實驗室 [{LabId}] 的專屬權限時發生異常。", userId, labId);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "無法取得實驗室專屬權限資料。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 指派或更新指定使用者在特定實驗室（主區域/兼任）的專屬模組權限
    /// </summary>
    [HttpPut("user/{userId:guid}/lab-permissions")]
    [RequiresMemberScope]
    [DenyRuleWrite("DirectPermissions")]
    [EnforceGrantCeiling(GrantKind.LabPermission)]
    [Function("UserAssignLablorityPermission", "指派使用者實驗室權限", Icon = "fa-solid fa-flask-vial", Order = 8, Description = "更新指定使用者在特定實驗室中的模組專屬 Bitmask 權限", IsMenu = false)]
    [RequiresPermission("SYSTEM.PERMISSION.ASSIGN_USER", "實驗室專屬權限")]
    [EndpointSummary("指派使用者實驗室權限")]
    [EndpointDescription("依據使用者與實驗室對應關係（主實驗室或兼任實驗室），動態驗證並更新其模組專屬 Bitmask 權限。")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> UserAssignLablorityPermission(
        [FromRoute] Guid userId,
        [FromBody] AssignUserLabPermissionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.LabId <= 0)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "請求參數無效",
                Detail = "實驗室 ID (LabId) 必須大於 0。",
                Instance = HttpContext.Request.Path
            });
        }

        if (string.IsNullOrWhiteSpace(request.ControllerOrModuleKey))
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "請求參數無效",
                Detail = "模組或控制器鍵值 (ControllerOrModuleKey) 不得為空。",
                Instance = HttpContext.Request.Path
            });
        }

        try
        {
            // 安全取得當前操作者 ID (若無則預設為 System)
            string operatorId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "System";

            // 呼叫先前優化之權限指派服務（內部已整合兼任/主實驗室策略過濾）
            await _labPermissionAssignmentService.AssignOrUpdateLabPermissionAsync(
                userId,
                request.LabId,
                request.ControllerOrModuleKey,
                request.Bitmask,
                operatorId,
                cancellationToken).ConfigureAwait(false);

            _logger.LogInformation("成功更新使用者 [{UserId}] 在實驗室 [{LabId}] 的模組 [{Module}] 權限，操作者: {OperatorId}",
                userId, request.LabId, request.ControllerOrModuleKey, operatorId);

            return Ok(new
            {
                success = true,
                message = $"已成功更新使用者在實驗室 [{request.LabId}] 的專屬權限配置。"
            });
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "指派使用者實驗室權限參數驗證失敗。UserId: {UserId}", userId);
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "請求參數無效",
                Detail = ex.Message,
                Instance = HttpContext.Request.Path
            });
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "指派使用者實驗室權限業務邏輯驗證失敗。UserId: {UserId}, LabId: {LabId}", userId, request.LabId);
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "權限指派拒絕",
                Detail = ex.Message,
                Instance = HttpContext.Request.Path
            });
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("指派使用者實驗室權限作業已取消。UserId: {UserId}, LabId: {LabId}", userId, request.LabId);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "更新使用者實驗室專屬權限時發生未預期異常。UserId: {UserId}, LabId: {LabId}", userId, request.LabId);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "更新使用者實驗室專屬權限時發生系統異常，請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 取得具備指定權限代碼 (PermissionKey) 的使用者清單
    /// </summary>
    [HttpGet("users/by-permission")]
    [Function("GetUsersByPermissionKey", "特定權限使用者清單", Icon = "fa-solid fa-users", Order = 7, Description = "取得擁有指定 PermissionKey 的所有使用者清單", IsMenu = true, Path = "/sgsframework.system/permissionusers")]
    [RequiresPermission("SYSTEM.PERMISSION.Audit", "特定權限的使用者清單")]
    [EndpointSummary("取得具備特定權限的使用者清單")]
    [EndpointDescription("透過 PermissionKey (例如: SYSTEM.AUTH.LOGINDFMS) 查詢擁有該權限的所有使用者資訊。")]
    [ProducesResponseType(typeof(PermissionUsersMasterDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetUsersByPermissionKey(
        [FromQuery] string permissionKey,
        [FromQuery] Guid? tenantLabId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(permissionKey))
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Validation.General",
                Detail = "發生一項或多項驗證錯誤。",
                Instance = HttpContext.Request.Path,
                Extensions =
                {
                    ["errors"] = new[]
                    {
                        new { field = "permissionKey", message = "The permissionKey field is required." }
                    }
                }
            });
        }

        try
        {
            // 在 Controller 內部組裝 DTO 呼叫 Service 
            var result = await _permissionService.GetUsersByPermissionKeyAsync(
                permissionKey,
                tenantLabId,
                cancellationToken).ConfigureAwait(false);

            return Ok(result);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("查詢權限 [{PermissionKey}] 使用者清單作業已取消。", permissionKey);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "查詢具備權限 [{PermissionKey}] 的使用者清單時發生異常。", permissionKey);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "查詢具備特定權限的使用者清單時發生異常，請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }
    }



}