using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Configurations.Management;
using SGSFramework.Core.Controllers.Base;
using SGSFramework.Core.Paginations;

namespace SGSFramework.ApiInfrastructure.Controllers.V1;

/// <summary>
/// 配置管理控制器（集中管理主系統與外掛模組參數；遮蔽型參數不回傳明文或密文）
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/system-configurations")]
[ControllerTitle("配置管理", Icon = "fa-solid fa-gears", Order = 26, Description = "集中檢視與維護主系統與外掛模組的配置參數")]
[RequiresPermission("SYSTEM.SYSTEMCONFIGURATIONS.READ", "配置管理")]
[Produces(MediaTypeNames.Application.Json)]
[Consumes(MediaTypeNames.Application.Json)]
public sealed class SystemConfigurationsController : ApiControllerBase
{
    private readonly ISystemConfigurationQueryService _query;
    private readonly ISystemConfigurationUpdateService _update;
    private readonly ILogger<SystemConfigurationsController> _logger;

    public SystemConfigurationsController(
        ISystemConfigurationQueryService query,
        ISystemConfigurationUpdateService update,
        ILogger<SystemConfigurationsController> logger)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(logger);

        _query = query;
        _update = update;
        _logger = logger;
    }

    /// <summary>
    /// 分頁查詢配置參數
    /// </summary>
    [HttpPost("search")]
    [Function("SearchSystemConfigurations", "配置管理", Icon = "fa-solid fa-gears", Order = 1, Description = "檢視與維護主系統與外掛模組的配置參數", IsMenu = true, Path = "/sgsframework.system/systemconfigurations")]
    [RequiresPermission("SYSTEM.SYSTEMCONFIGURATIONS.READ")]
    [EndpointSummary("查詢配置參數")]
    [EndpointDescription("以 Request Body 傳遞範圍、模組、分類、關鍵字與分頁參數（每頁上限 100）。遮蔽型參數僅回傳遮罩符號與 hasValue，不含明文或密文。")]
    [ProducesResponseType(typeof(PagedResult<ConfigItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [RequestSizeLimit(16 * 1024)]
    public async Task<IActionResult> Search([FromBody] ConfigSearchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Ok(await _query.SearchAsync(request, cancellationToken));
    }

    /// <summary>
    /// 取得單筆配置參數
    /// </summary>
    [HttpGet("{id:guid}")]
    [Function("GetSystemConfiguration", "取得配置參數", Icon = "fa-solid fa-magnifying-glass", Order = 2, Description = "取得單筆配置參數")]
    [RequiresPermission("SYSTEM.SYSTEMCONFIGURATIONS.READ")]
    [EndpointSummary("取得配置參數")]
    [ProducesResponseType(typeof(ConfigItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken = default)
    {
        var item = await _query.GetAsync(id, cancellationToken);
        return item is null ? Problem(StatusCodes.Status404NotFound, "找不到配置參數", "找不到指定的配置參數。") : Ok(item);
    }

    /// <summary>
    /// 取得有配置參數的模組代碼清單（供篩選）
    /// </summary>
    [HttpGet("modules")]
    [Function("GetSystemConfigurationModules", "配置模組清單", Icon = "fa-solid fa-list", Order = 3, Description = "取得有配置參數的模組代碼")]
    [RequiresPermission("SYSTEM.SYSTEMCONFIGURATIONS.READ")]
    [EndpointSummary("取得配置模組清單")]
    [ProducesResponseType(typeof(IReadOnlyList<string>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetModules(CancellationToken cancellationToken = default)
        => Ok(await _query.GetModuleCodesAsync(cancellationToken));

    /// <summary>
    /// 更新配置參數值
    /// </summary>
    [HttpPut("{id:guid}")]
    [Function("UpdateSystemConfiguration", "更新配置參數", Icon = "fa-solid fa-pen", Order = 4, Description = "更新配置參數值")]
    [RequiresPermission("SYSTEM.SYSTEMCONFIGURATIONS.UPDATE", "更新配置參數")]
    [EndpointSummary("更新配置參數")]
    [EndpointDescription("需帶 expectedVersion（樂觀鎖）。遮蔽型參數若回傳遮罩符號代表未修改，保留原密文。唯讀或部署階段參數不可修改。Startup 階段參數儲存後需重載 / 重啟才生效。")]
    [ProducesResponseType(typeof(ConfigItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [RequestSizeLimit(64 * 1024)]
    public async Task<IActionResult> UpdateValue(Guid id, [FromBody] ConfigUpdateRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var updated = await _update.UpdateAsync(id, request, HttpContext.Connection.RemoteIpAddress?.ToString(), cancellationToken);
            return Ok(updated);
        }
        catch (ConfigurationNotFoundException ex)
        {
            return Problem(StatusCodes.Status404NotFound, "找不到配置參數", ex.Message);
        }
        catch (ConfigurationReadOnlyException ex)
        {
            return Problem(StatusCodes.Status422UnprocessableEntity, "參數為唯讀", ex.Message);
        }
        catch (ConfigurationConflictException ex)
        {
            _logger.LogInformation("配置參數 {ConfigId} 版本衝突，目前版本 {CurrentVersion}。", id, ex.CurrentVersion);
            var problem = new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "版本衝突",
                Detail = ex.Message,
                Instance = HttpContext.Request.Path
            };
            problem.Extensions["currentVersion"] = ex.CurrentVersion;
            return Conflict(problem);
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "更新配置參數之請求內容無效。");
            return Problem(StatusCodes.Status400BadRequest, "無效的請求參數", ex.Message);
        }
    }

    private ObjectResult Problem(int status, string title, string detail) => new(new ProblemDetails
    {
        Status = status,
        Title = title,
        Detail = detail,
        Instance = HttpContext.Request.Path
    })
    { StatusCode = status };
}
