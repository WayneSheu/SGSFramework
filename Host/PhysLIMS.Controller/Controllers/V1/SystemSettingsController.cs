using System.Net.Mime;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Controllers.Base;
using SGSFramework.Identity.Abstractions;
using SGSFramework.Identity.DTOs;

namespace SGSFramework.ApiInfrastructure.Controllers.V1;

/// <summary>
/// 系統配置管理控制器（外觀識別 Logo / 系統標題、Identity 密碼與帳號鎖定規則）
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/system-settings")]
[ControllerTitle("系統配置", Icon = "fa-solid fa-sliders", Order = 23, Description = "管理系統外觀識別（Logo、系統標題）與 Identity 密碼、帳號鎖定規則")]
[RequiresPermission("SYSTEM.SYSTEMSETTINGS.READ", "系統配置")]
[Produces(MediaTypeNames.Application.Json)]
[Consumes(MediaTypeNames.Application.Json)]
public sealed class SystemSettingsController : ApiControllerBase
{
    private readonly ISystemSettingsService _systemSettingsService;
    private readonly ILogger<SystemSettingsController> _logger;

    public SystemSettingsController(
        ISystemSettingsService systemSettingsService,
        ILogger<SystemSettingsController> logger)
    {
        ArgumentNullException.ThrowIfNull(systemSettingsService);
        ArgumentNullException.ThrowIfNull(logger);

        _systemSettingsService = systemSettingsService;
        _logger = logger;
    }

    /// <summary>
    /// 取得完整系統配置（含 Identity 預設規則）
    /// </summary>
    [HttpGet]
    [Function("GetSystemSettings", "系統配置", Icon = "fa-solid fa-sliders", Order = 1, Description = "檢視與維護系統外觀識別與 Identity 安全規則", IsMenu = true, Path = "/sgsframework.system/systemsettings")]
    [RequiresPermission("SYSTEM.SYSTEMSETTINGS.READ")]
    [EndpointSummary("取得系統配置")]
    [EndpointDescription("取得外觀識別、目前生效的 Identity 規則與預設規則。可用 category 指定類別（代碼請見 GET system-settings/categories；外掛模組類別僅在模組啟用時可用），未指定則回傳全部可用類別。")]
    [ProducesResponseType(typeof(SystemSettingsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetSettings([FromQuery] string? category = null, CancellationToken cancellationToken = default)
    {
        try
        {
            var settings = await _systemSettingsService.GetSettingsAsync(category, cancellationToken);
            return Ok(settings);
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "取得系統配置之類別參數無效。");
            return InvalidRequest(ex.Message);
        }
    }

    /// <summary>
    /// 取得外觀識別設定（登入頁未驗證即可讀取）
    /// </summary>
    [HttpGet("branding")]
    [AllowAnonymous]
    [Function("GetBranding", "外觀識別", Icon = "fa-solid fa-image", Order = 2, Description = "取得系統 Logo 與標題")]
    [EndpointSummary("取得外觀識別")]
    [EndpointDescription("取得系統 Logo 與標題，供登入頁與版面配置顯示。")]
    [ProducesResponseType(typeof(BrandingSettingsDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetBranding(CancellationToken cancellationToken = default)
    {
        var branding = await _systemSettingsService.GetBrandingAsync(cancellationToken);

        // 未驗證端點不揭露維護者資訊
        return Ok(new BrandingSettingsDto
        {
            SystemTitle = branding.SystemTitle,
            SystemSubtitle = branding.SystemSubtitle,
            LogoDataUrl = branding.LogoDataUrl,
            UpdatedAt = branding.UpdatedAt
        });
    }

    /// <summary>
    /// 更新外觀識別設定
    /// </summary>
    [HttpPut("branding")]
    [Function("UpdateBranding", "更新外觀識別", Icon = "fa-solid fa-pen", Order = 3, Description = "更新系統 Logo 與標題")]
    [RequiresPermission("SYSTEM.SYSTEMSETTINGS.UPDATE", "更新系統配置")]
    [EndpointSummary("更新外觀識別")]
    [EndpointDescription("更新系統 Logo（data URL，256 KB 以內）與標題，並即時通知所有線上使用者。")]
    [ProducesResponseType(typeof(BrandingSettingsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [RequestSizeLimit(1024 * 1024)]
    public async Task<IActionResult> UpdateBranding(
        [FromBody] BrandingSettingsDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var updated = await _systemSettingsService.UpdateBrandingAsync(request, ClientIp, cancellationToken);
            return Ok(updated);
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "更新外觀識別之請求內容無效。");
            return InvalidRequest(ex.Message);
        }
    }

    /// <summary>
    /// 更新 Identity 密碼與帳號鎖定規則
    /// </summary>
    [HttpPut("identity-policy")]
    [Function("UpdateIdentityPolicy", "更新密碼與鎖定規則", Icon = "fa-solid fa-shield-halved", Order = 4, Description = "更新密碼複雜度與登入失敗鎖定規則")]
    [RequiresPermission("SYSTEM.SYSTEMSETTINGS.UPDATE")]
    [EndpointSummary("更新密碼與鎖定規則")]
    [EndpointDescription("更新密碼複雜度與登入失敗鎖定規則，儲存後立即生效（既有密碼不受影響，於下次變更密碼時套用）。")]
    [ProducesResponseType(typeof(IdentityPolicySettingsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> UpdateIdentityPolicy(
        [FromBody] IdentityPolicySettingsDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var updated = await _systemSettingsService.UpdateIdentityPolicyAsync(request, ClientIp, cancellationToken);
            return Ok(updated);
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "更新 Identity 規則之請求內容無效。");
            return InvalidRequest(ex.Message);
        }
    }

    /// <summary>
    /// 更新角色權限審核設定（停用後權限變更不需審核）
    /// </summary>
    [HttpPut("role-governance")]
    [Function("UpdateRoleGovernance", "更新角色權限審核設定", Icon = "fa-solid fa-clipboard-check", Order = 6, Description = "啟用或停用角色權限變更的雙重審批；停用後權限變更直接生效")]
    [RequiresPermission("SYSTEM.SYSTEMSETTINGS.UPDATE")]
    [EndpointSummary("更新角色權限審核設定")]
    [EndpointDescription("啟用或停用角色權限變更的雙重審批；停用後權限變更與新建角色直接生效（仍檢查職能分立 SoD），儲存後立即生效。")]
    [ProducesResponseType(typeof(RoleGovernanceSettingsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> UpdateRoleGovernance(
        [FromBody] RoleGovernanceSettingsDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var updated = await _systemSettingsService.UpdateRoleGovernanceAsync(request, ClientIp, cancellationToken);
        return Ok(updated);
    }

    /// <summary>
    /// 更新職責分離審批設定（跨模組）
    /// </summary>
    [HttpPut("workflow-governance")]
    [Function("UpdateWorkflowGovernance", "職責分離審批設定（跨模組）", Icon = "fa-solid fa-file-signature", Order = 7, Description = "設定合約核決職責分離與 CR 變更單雙簽是否啟用")]
    [RequiresPermission("SYSTEM.SYSTEMSETTINGS.UPDATE")]
    [EndpointSummary("職責分離審批設定（跨模組）")]
    [EndpointDescription("設定是否落實職責分離、變更後儲存後立即生效。")]
    [ProducesResponseType(typeof(WorkflowGovernanceSettingsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> UpdateWorkflowGovernance(
        [FromBody] WorkflowGovernanceSettingsDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var updated = await _systemSettingsService.UpdateWorkflowGovernanceAsync(request, ClientIp, cancellationToken);
            return Ok(updated);
        }
        catch (ArgumentException ex)
        {
            // 所屬外掛模組全部不可用（未安裝 / 已停用 / 已卸載）時，此類別不可維護
            _logger.LogWarning(ex, "職責分離審批設定（跨模組）之請求無效。");
            return InvalidRequest(ex.Message);
        }
    }

    /// <summary>
    /// 更新健康檢查參數
    /// </summary>
    [HttpPut("health")]
    [Function("UpdateHealthSettings", "更新健康檢查參數", Icon = "fa-solid fa-heart-pulse", Order = 10, Description = "調整健康探針逾時、結果快取、匿名端點限流與停用探針")]
    [RequiresPermission("SYSTEM.SYSTEMSETTINGS.UPDATE")]
    [EndpointSummary("更新健康檢查參數")]
    [EndpointDescription("調整探針逾時（1~60 秒）、結果快取（0~60 秒）、匿名端點每來源 IP 每分鐘請求上限（10~6000）與停用探針清單，儲存後立即生效；與 appsettings 預設相同時回復為預設來源。")]
    [ProducesResponseType(typeof(HealthSettingsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> UpdateHealthSettings(
        [FromBody] HealthSettingsDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var updated = await _systemSettingsService.UpdateHealthAsync(request, ClientIp, cancellationToken);
            return Ok(updated);
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "更新健康檢查參數之請求內容無效。");
            return InvalidRequest(ex.Message);
        }
    }

    /// <summary>
    /// 取得系統配置異動歷程
    /// </summary>
    [HttpGet("change-logs")]
    [Function("GetSystemSettingChangeLogs", "系統配置異動紀錄", Icon = "fa-solid fa-clock-rotate-left", Order = 5, Description = "檢視系統配置異動歷程")]
    [RequiresPermission("SYSTEM.SYSTEMSETTINGS.READ")]
    [EndpointSummary("系統配置異動紀錄")]
    [EndpointDescription("取得系統配置異動歷程（新到舊，預設 100 筆）；可用 category 篩選單一配置類別。")]
    [ProducesResponseType(typeof(IReadOnlyList<SystemSettingChangeLogDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetChangeLogs(
        [FromQuery] int take = 100,
        [FromQuery] string? category = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var logs = await _systemSettingsService.GetChangeLogsAsync(take, category, cancellationToken);
            return Ok(logs);
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "取得系統配置異動紀錄之類別參數無效。");
            return InvalidRequest(ex.Message);
        }
    }

    /// <summary>
    /// 取得系統配置類別目錄（前端依此動態產生頁籤 / 設定項）
    /// </summary>
    [HttpGet("categories")]
    [AuthenticatedOnly]
    [Function("GetSystemSettingCategories", "系統配置類別目錄", Icon = "fa-solid fa-list", Order = 9, Description = "取得目前可用的配置類別、擁有模組與對應的 appsettings 區段")]
    [EndpointSummary("取得系統配置類別目錄")]
    [EndpointDescription("回傳目前可用的配置類別：代碼、名稱、擁有模組（null 為核心）、對應的 appsettings 區段、有效值來源（appsettings / database / appsettings+database）、是否可編輯、版本與不可用欄位。所屬外掛模組未安裝、已停用或已卸載的類別不會列出。前端以此決定要顯示哪些類別，再以 GET ?category=<code> 取得內容。")]
    [ProducesResponseType(typeof(SystemSettingCategoriesDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetCategories(CancellationToken cancellationToken = default)
        => Ok(await _systemSettingsService.GetCategoriesAsync(cancellationToken));

    /// <summary>
    /// 取得各配置類別的版本（供不使用 SignalR 的前端輕量輪詢）
    /// </summary>
    [HttpGet("versions")]
    [AuthenticatedOnly]
    [Function("GetSystemSettingVersions", "系統配置版本", Icon = "fa-solid fa-code-compare", Order = 8, Description = "取得各配置類別的版本，供前端偵測配置異動")]
    [EndpointSummary("取得系統配置版本")]
    [EndpointDescription("回傳目前可用的各配置類別（以類別目錄為準，所屬模組不可用者不列出）的版本與最後異動時間，不含配置內容。支援 ETag / If-None-Match：無異動時回應 304。前端偵測到某類別版本變動後，再以 GET ?category= 取得該類別內容。")]
    [ProducesResponseType(typeof(SystemSettingVersionsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status304NotModified)]
    public async Task<IActionResult> GetVersions(CancellationToken cancellationToken = default)
    {
        var versions = await _systemSettingsService.GetVersionsAsync(cancellationToken);

        // 以各類別版本與「不可用欄位」組成弱 ETag；排序後雜湊，確保相同內容得到相同值。
        // 納入不可用欄位，使外掛模組卸載 / 裝回（類別消失、欄位隱藏）時 ETag 也會改變，輪詢端一定能偵測。
        var canonical = string.Join('|', versions.Versions
            .OrderBy(v => v.Key, StringComparer.Ordinal)
            .Select(v => $"{v.Key}:{v.Value.Version}:{string.Join(',', v.Value.UnavailableFields.OrderBy(f => f, StringComparer.Ordinal))}"));
        var etag = $"W/\"{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))[..16]}\"";

        Response.Headers.ETag = etag;
        Response.Headers.CacheControl = "private, no-cache";

        if (Request.Headers.IfNoneMatch.Any(v => string.Equals(v, etag, StringComparison.Ordinal)))
        {
            return StatusCode(StatusCodes.Status304NotModified);
        }

        return Ok(versions);
    }

    private string? ClientIp => HttpContext.Connection.RemoteIpAddress?.ToString();

    private BadRequestObjectResult InvalidRequest(string detail) => BadRequest(new ProblemDetails
    {
        Status = StatusCodes.Status400BadRequest,
        Title = "無效的請求參數",
        Detail = detail,
        Instance = HttpContext.Request.Path
    });
}
