using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using SGSFramework.ApiInfrastructure.DTOs;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Controllers.Base;
using SGSFramework.Identity.Abstractions;
using SGSFramework.Identity.DTOs;

namespace SGSFramework.ApiInfrastructure.Controllers.V1;

/// <summary>
/// 系統功能與控制器中繼資料管理控制器
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/function-managements")]
[ControllerTitle("系統功能管理", Icon = "fa-solid fa-gears", Order = 22, Description = "提供查詢與管理系統註冊之所有 Controller 與 Function 中繼資料清單與狀態維護")]
[RequiresPermission("SYSTEM.FUNCTIONMANAGEMENT.READ", "系統功能管理")]
[Produces(MediaTypeNames.Application.Json)]
[Consumes(MediaTypeNames.Application.Json)]
public sealed class FunctionManagementController : ApiControllerBase
{
    private readonly IControllerMetadataService _controllerMetadataService;
    private readonly IOrphanFunctionService _orphanFunctionService;
    private readonly ILogger<FunctionManagementController> _logger;

    public FunctionManagementController(
        IControllerMetadataService controllerMetadataService,
        IOrphanFunctionService orphanFunctionService,
        ILogger<FunctionManagementController> logger)
    {
        ArgumentNullException.ThrowIfNull(controllerMetadataService);
        ArgumentNullException.ThrowIfNull(orphanFunctionService);
        ArgumentNullException.ThrowIfNull(logger);

        _controllerMetadataService = controllerMetadataService;
        _orphanFunctionService = orphanFunctionService;
        _logger = logger;
    }

    /// <summary>
    /// 預覽孤兒功能 (程式碼已移除、資料庫仍殘留的功能中繼資料)，唯讀不異動資料
    /// </summary>
    [HttpGet("orphans")]
    [Function("GetOrphanFunctions", "預覽孤兒功能", Icon = "fa-solid fa-ghost", Order = 10, Description = "列出程式碼已移除但資料庫仍殘留的功能中繼資料 (唯讀預覽)。")]
    [RequiresPermission("SYSTEM.FUNCTIONMANAGEMENT.PURGEORPHANS", "清除孤兒功能")]
    [EndpointSummary("預覽孤兒功能")]
    [ProducesResponseType(typeof(IReadOnlyList<OrphanFunctionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetOrphanFunctions(CancellationToken cancellationToken = default)
    {
        try
        {
            return Ok(await _orphanFunctionService.GetOrphansAsync(cancellationToken));
        }
        catch (OperationCanceledException)
        {
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "預覽孤兒功能時發生非預期錯誤。");
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "預覽孤兒功能時發生系統異常，請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 清除指定的孤兒功能 (含其選單頁面節點，以及已卸載模組因此清空的區塊 / 群組 / 領域標題)；不刪除權限定義、角色授權與權限位元
    /// </summary>
    [HttpPost("orphans/purge")]
    [Function("PurgeOrphanFunctions", "清除孤兒功能", Icon = "fa-solid fa-broom", Order = 11, Description = "刪除管理者確認的孤兒功能中繼資料與其選單頁面節點，並寫入稽核紀錄。")]
    [RequiresPermission("SYSTEM.FUNCTIONMANAGEMENT.PURGEORPHANS", "清除孤兒功能")]
    [EndpointSummary("清除孤兒功能")]
    [ProducesResponseType(typeof(OrphanPurgeResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> PurgeOrphanFunctions(
        [FromBody] PurgeOrphanFunctionsRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var result = await _orphanFunctionService.PurgeAsync(
                request.Ids,
                HttpContext.Connection.RemoteIpAddress?.ToString(),
                cancellationToken);
            return Ok(result);
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "清除孤兒功能之請求內容無效。");
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "無效的請求參數",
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
            _logger.LogError(ex, "清除孤兒功能時發生非預期錯誤。");
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "清除孤兒功能時發生系統異常，請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 取得系統所有功能中繼資料清單
    /// </summary>
    /// <param name="cancellationToken">非同步取消權牌</param>
    /// <returns>控制器與功能中繼資料清單集合</returns>
    [HttpGet]
    [Function("GetAllFunctionMetadatas", "系統功能管理", Icon = "fa-solid fa-list", Order = 1, Description = "取得系統所有 Controller 與 Function 中繼資料清單", IsMenu = true, Path = "/sgsframework.system/functionmanagement")]
    [RequiresPermission("SYSTEM.FUNCTIONMANAGEMENT.READ")]
    [EndpointSummary("系統功能管理")]
    [EndpointDescription("取得系統內所有已加載的功能相關資料。")]
    [ProducesResponseType(typeof(IEnumerable<ControllerMetadataDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetAllFunctionMetadatas(CancellationToken cancellationToken = default)
    {
        try
        {
            // 管理頁面需列出已停用功能，才能重新啟用
            var metadatas = await _controllerMetadataService.GetAllControllerMetadatasAsync(includeInactive: true, cancellationToken);
            int recordCount = metadatas is ICollection<ControllerMetadataDto> coll ? coll.Count : metadatas.Count();

            _logger.LogInformation("成功查詢系統功能中繼資料列表，總筆數: {Count}", recordCount);
            return Ok(metadatas);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("查詢功能中繼資料列表之請求已被使用者取消。");
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "查詢功能中繼資料列表時發生非預期異常。");
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "查詢功能中繼資料列表時發生系統異常，請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 變更指定功能之停用/啟用狀態
    /// </summary>
    /// <param name="id">功能識別碼 (Guid)</param>
    /// <param name="request">狀態更新請求內容</param>
    /// <param name="cancellationToken">非同步取消權牌</param>
    /// <returns>更新後的功能中繼資料</returns>
    [HttpPatch("functions/{id:guid}/status")]
    [Function("UpdateFunctionStatus", "更新功能狀態", Icon = "fa-solid fa-toggle-on", Order = 2, Description = "指定系統功能動態停用或啟用。")]
    [RequiresPermission("SYSTEM.FUNCTIONMANAGEMENT.UPDATESTATUS","更新功能狀態")]
    [EndpointSummary("更新功能狀態")]
    [EndpointDescription("指定系統功能停用或啟用。")]
    [ProducesResponseType(typeof(ControllerMetadataDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> UpdateFunctionStatus(
        [FromRoute] Guid id,
        [FromBody] UpdateFunctionStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (id == Guid.Empty)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "無效的請求參數",
                Detail = "功能識別碼 (id) 不可為空 Guid。",
                Instance = HttpContext.Request.Path
            });
        }

        try
        {
            var change = new FunctionStatusChange(
                request.IsActive,
                request.Reason,
                request.Notice,
                request.ExpectedRestoreAt,
                HttpContext.Connection.RemoteIpAddress?.ToString());

            var updatedMetadata = await _controllerMetadataService.UpdateFunctionStatusAsync(id, change, cancellationToken);

            _logger.LogInformation("功能狀態成功變更。ID: {Id}, IsActive: {IsActive}", id, request.IsActive);
            return Ok(updatedMetadata);
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "變更功能狀態之請求內容無效。ID: {Id}", id);
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "無效的請求參數",
                Detail = ex.Message,
                Instance = HttpContext.Request.Path
            });
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "拒絕變更受保護功能之狀態。ID: {Id}", id);
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "不允許的操作",
                Detail = ex.Message,
                Instance = HttpContext.Request.Path
            });
        }
        catch (KeyNotFoundException ex)
        {
            _logger.LogWarning(ex, "欲更新狀態的功能項目不存在。ID: {Id}", id);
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
            _logger.LogWarning("變更功能狀態之請求已被使用者取消。ID: {Id}", id);
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "更新功能狀態時發生非預期錯誤。ID: {Id}", id);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "變更功能啟用狀態時發生系統異常，請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 編輯指定功能之顯示欄位 (名稱 / 說明 / 排序 / 圖示)
    /// </summary>
    /// <param name="id">功能識別碼 (Guid)</param>
    /// <param name="request">編輯內容</param>
    /// <param name="cancellationToken">非同步取消權牌</param>
    /// <returns>更新後的功能中繼資料</returns>
    [HttpPut("functions/{id:guid}")]
    [Function("UpdateFunctionMetadata", "編輯功能資訊", Icon = "fa-solid fa-pen-to-square", Order = 5, Description = "編輯系統功能的名稱、說明、排序與圖示；編輯後不會被啟動同步覆蓋。")]
    [RequiresPermission("SYSTEM.FUNCTIONMANAGEMENT.UPDATE", "編輯功能資訊")]
    [EndpointSummary("編輯功能資訊")]
    [EndpointDescription("編輯系統功能的名稱、說明、排序與圖示。")]
    [ProducesResponseType(typeof(ControllerMetadataDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> UpdateFunctionMetadata(
        [FromRoute] Guid id,
        [FromBody] UpdateFunctionMetadataRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (id == Guid.Empty)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "無效的請求參數",
                Detail = "功能識別碼 (id) 不可為空 Guid。",
                Instance = HttpContext.Request.Path
            });
        }

        try
        {
            var change = new FunctionMetadataChange(
                request.DisplayName,
                request.Description,
                request.DisplayOrder,
                request.Icon,
                request.IsMenu,
                HttpContext.Connection.RemoteIpAddress?.ToString());

            var updated = await _controllerMetadataService.UpdateFunctionMetadataAsync(id, change, cancellationToken);
            return Ok(updated);
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "編輯功能資訊之請求內容無效。ID: {Id}", id);
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "無效的請求參數",
                Detail = ex.Message,
                Instance = HttpContext.Request.Path
            });
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "拒絕編輯受保護功能之選單設定。ID: {Id}", id);
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "不允許的操作",
                Detail = ex.Message,
                Instance = HttpContext.Request.Path
            });
        }
        catch (KeyNotFoundException ex)
        {
            _logger.LogWarning(ex, "欲編輯的功能項目不存在。ID: {Id}", id);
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
            _logger.LogError(ex, "編輯功能資訊時發生非預期錯誤。ID: {Id}", id);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "編輯功能資訊時發生系統異常，請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 編輯模組層級顯示欄位 (名稱 / 排序)；僅影響顯示，不改變權限歸屬
    /// </summary>
    [HttpPut("modules/{moduleName}")]
    [Function("UpdateModuleGroup", "編輯模組顯示", Icon = "fa-solid fa-cubes", Order = 6, Description = "編輯功能管理中模組的顯示名稱與排序；不改變權限歸屬。")]
    [RequiresPermission("SYSTEM.FUNCTIONMANAGEMENT.UPDATE", "編輯功能資訊")]
    [EndpointSummary("編輯模組顯示")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> UpdateModuleGroup(
        [FromRoute] string moduleName,
        [FromBody] UpdateModuleGroupRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteGroupChangeAsync("編輯模組顯示", moduleName, () =>
            _controllerMetadataService.UpdateModuleGroupAsync(
                moduleName,
                new ModuleGroupChange(request.Title, request.DisplayOrder, HttpContext.Connection.RemoteIpAddress?.ToString()),
                cancellationToken));
    }

    /// <summary>
    /// 編輯 Controller 層級顯示欄位 (名稱 / 圖示 / 排序 / 顯示用父模組)；僅影響顯示，不改變權限歸屬
    /// </summary>
    [HttpPut("modules/{moduleName}/controllers/{controllerName}")]
    [Function("UpdateControllerGroup", "編輯 Controller 顯示", Icon = "fa-solid fa-puzzle-piece", Order = 7, Description = "編輯功能管理中 Controller 的顯示名稱、圖示、排序與顯示用父模組；不改變權限歸屬。")]
    [RequiresPermission("SYSTEM.FUNCTIONMANAGEMENT.UPDATE", "編輯功能資訊")]
    [EndpointSummary("編輯 Controller 顯示")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> UpdateControllerGroup(
        [FromRoute] string moduleName,
        [FromRoute] string controllerName,
        [FromBody] UpdateControllerGroupRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteGroupChangeAsync("編輯 Controller 顯示", $"{moduleName}/{controllerName}", () =>
            _controllerMetadataService.UpdateControllerGroupAsync(
                moduleName,
                controllerName,
                new ControllerGroupChange(request.Title, request.Icon, request.DisplayOrder, request.TargetModuleName, request.IsMenu, HttpContext.Connection.RemoteIpAddress?.ToString()),
                cancellationToken));
    }

    /// <summary>
    /// 批次變更 Controller 下所有功能的停用/啟用狀態
    /// </summary>
    [HttpPatch("modules/{moduleName}/controllers/{controllerName}/status")]
    [Function("UpdateControllerStatus", "更新 Controller 狀態", Icon = "fa-solid fa-toggle-on", Order = 9, Description = "批次停用或啟用 Controller 下所有功能。")]
    [RequiresPermission("SYSTEM.FUNCTIONMANAGEMENT.UPDATESTATUS", "更新功能狀態")]
    [EndpointSummary("更新 Controller 狀態")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> UpdateControllerStatus(
        [FromRoute] string moduleName,
        [FromRoute] string controllerName,
        [FromBody] UpdateFunctionStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteGroupChangeAsync("更新 Controller 狀態", $"{moduleName}/{controllerName}", () =>
            _controllerMetadataService.UpdateControllerStatusAsync(
                moduleName,
                controllerName,
                new FunctionStatusChange(request.IsActive, request.Reason, request.Notice, request.ExpectedRestoreAt, HttpContext.Connection.RemoteIpAddress?.ToString()),
                cancellationToken));
    }

    /// <summary>
    /// 將功能改掛顯示於其他 Controller 之下；僅影響顯示，不改變權限歸屬
    /// </summary>
    [HttpPut("functions/{id:guid}/group")]
    [Function("UpdateFunctionGroup", "改掛功能", Icon = "fa-solid fa-arrow-right-arrow-left", Order = 8, Description = "將功能改掛顯示於其他 Controller 之下；不改變權限歸屬。")]
    [RequiresPermission("SYSTEM.FUNCTIONMANAGEMENT.UPDATE", "編輯功能資訊")]
    [EndpointSummary("改掛功能")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> UpdateFunctionGroup(
        [FromRoute] Guid id,
        [FromBody] UpdateFunctionGroupRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteGroupChangeAsync("改掛功能", id.ToString(), () =>
            _controllerMetadataService.UpdateFunctionGroupAsync(
                id,
                new FunctionGroupChange(request.TargetModuleName, request.TargetControllerName, HttpContext.Connection.RemoteIpAddress?.ToString()),
                cancellationToken));
    }

    /// <summary>
    /// 分組顯示編輯共用的例外對應 (400 / 404 / 499 / 500)
    /// </summary>
    private async Task<IActionResult> ExecuteGroupChangeAsync(string operation, string target, Func<Task> action)
    {
        try
        {
            await action();
            return NoContent();
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "{Operation}之請求內容無效。目標: {Target}", operation, target);
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "無效的請求參數",
                Detail = ex.Message,
                Instance = HttpContext.Request.Path
            });
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "{Operation}被拒絕（不允許的操作）。目標: {Target}", operation, target);
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "不允許的操作",
                Detail = ex.Message,
                Instance = HttpContext.Request.Path
            });
        }
        catch (KeyNotFoundException ex)
        {
            _logger.LogWarning(ex, "{Operation}的目標不存在。目標: {Target}", operation, target);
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
            _logger.LogError(ex, "{Operation}時發生非預期錯誤。目標: {Target}", operation, target);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = $"{operation}時發生系統異常，請聯繫系統管理員。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 取得指定功能之狀態異動歷程 (稽核用)
    /// </summary>
    /// <param name="id">功能識別碼 (Guid)</param>
    /// <param name="cancellationToken">非同步取消權牌</param>
    /// <returns>異動歷程 (新到舊)</returns>
    [HttpGet("functions/{id:guid}/status-logs")]
    [Function("GetFunctionStatusLogs", "功能異動紀錄", Icon = "fa-solid fa-clock-rotate-left", Order = 3, Description = "查詢指定功能之啟用 / 停用異動歷程 (操作者、時間、來源 IP、原因)")]
    [RequiresPermission("SYSTEM.FUNCTIONMANAGEMENT.READ")]
    [EndpointSummary("功能狀態異動歷程")]
    [ProducesResponseType(typeof(IReadOnlyList<FunctionStatusLogDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetFunctionStatusLogs([FromRoute] Guid id, CancellationToken cancellationToken = default)
    {
        var logs = await _controllerMetadataService.GetFunctionStatusLogsAsync(id, cancellationToken);
        return Ok(logs);
    }

    /// <summary>
    /// 取得目前停用中功能的系統公告 (所有已登入使用者皆可查看)
    /// </summary>
    /// <param name="cancellationToken">非同步取消權牌</param>
    /// <returns>停用功能公告清單</returns>
    [HttpGet("notices")]
    [Function("GetActiveNotices", "停用功能公告", Icon = "fa-solid fa-bullhorn", Order = 4, Description = "查詢目前停用中功能之系統公告")]
    [AuthenticatedOnly]
    [EndpointSummary("停用功能公告")]
    [ProducesResponseType(typeof(IReadOnlyList<FunctionNoticeDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetActiveNotices(CancellationToken cancellationToken = default)
    {
        var notices = await _controllerMetadataService.GetActiveNoticesAsync(cancellationToken);
        return Ok(notices);
    }
}
