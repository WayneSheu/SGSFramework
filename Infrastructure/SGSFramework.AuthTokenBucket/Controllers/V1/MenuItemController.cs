namespace SGSFramework.AuthTokenBucket.Controllers.V1;

using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.AuthTokenBucket.Commands.MenuItems;
using SGSFramework.AuthTokenBucket.Models;
using SGSFramework.AuthTokenBucket.Queries.Menuitems;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Menus;
using SGSFramework.Core.Controllers.Base;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;
using System;
using System.Collections.Generic;
using System.Net.Mime;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// 選單管理控制器 (提供選單樹狀查詢、動態維護、節點移動與種子手動同步)
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/menu-items")]
[ControllerTitle("選單管理", Icon = "fa-solid fa-bars-staggered", Order = 90, Description = "維護系統三層動態導覽選單 (Section -> Group -> Page) 與權限綁定")]
[RequiresPermission("SYSTEM.MENU.READ", "選單管理")]
[Produces(MediaTypeNames.Application.Json)]
[Consumes(MediaTypeNames.Application.Json)]
public class MenuItemController : ApiControllerBase
{
    private readonly ILogger<MenuItemController> _logger;
    private readonly IMediator _mediator;
    private readonly IMenuSeedService _menuSeedService;
    private readonly Microsoft.Extensions.Caching.Memory.IMemoryCache _memoryCache;

    public MenuItemController(
        ILogger<MenuItemController> logger,
        IMediator mediator,
        IMenuSeedService menuSeedService,
        Microsoft.Extensions.Caching.Memory.IMemoryCache memoryCache)
    {
        _memoryCache = memoryCache ?? throw new ArgumentNullException(nameof(memoryCache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _mediator = mediator ?? throw new ArgumentNullException(nameof(mediator));
        _menuSeedService = menuSeedService ?? throw new ArgumentNullException(nameof(menuSeedService));
    }

    /// <summary>
    /// 取得當前登入使用者權限內之渲染選單樹 (Vue / Blazor 導覽列用)
    /// </summary>
    [HttpGet("user-tree")]
    [AuthenticatedOnly]
    [Function("GetUserMenuTree", "使用者動態選單", Icon = "fa-solid fa-sitemap", Order = 1, Description = "依據當前使用者權限過濾後回傳選單樹")]
    [EndpointSummary("使用者動態選單")]
    [EndpointDescription("依據當前使用者權限過濾後回傳選單樹。")]
    [ProducesResponseType(typeof(Result<List<MenuItemDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetUserMenuTree(CancellationToken cancellationToken)
    {
        try
        {
            var query = new GetUserMenuTreeQuery();
            var result = await _mediator.Send(query, cancellationToken);
            return HandleResult(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "取得使用者動態選單時發生未預期例外。");
            return StatusCode(StatusCodes.Status500InternalServerError, "內部伺服器發生錯誤。");
        }
    }

    /// <summary>
    /// 說明目前登入者的選單為何沒有任何項目（僅於 user-tree 回傳空樹時由前端呼叫）
    /// </summary>
    [HttpGet("user-tree/empty-reason")]
    [AuthenticatedOnly]
    [Function("GetEmptyMenuReason", "選單為空原因", Order = 9, Description = "說明目前登入者的選單為何沒有任何項目")]
    [EndpointSummary("選單為空原因")]
    [EndpointDescription("說明目前登入者的選單為何沒有任何項目，例如缺少稽核指派或角色不適用於目前實驗室。")]
    [ProducesResponseType(typeof(EmptyMenuReasonDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetEmptyMenuReason(CancellationToken cancellationToken) =>
        HandleResult(await _mediator.Send(new GetEmptyMenuReasonQuery(), cancellationToken));

    /// <summary>
    /// 取得完整選單樹結構 (後台選單管理維護用)
    /// </summary>
    [HttpGet("tree")]
    [Function("GetFullMenuTree", "選單管理", Icon = "fa-solid fa-tree", Order = 2, Description = "取得包含未啟用/隱藏節點之完整選單階層樹", IsMenu = true, Path = "/system/menu-management")]
    [RequiresPermission("SYSTEM.MENU.READ")]

    [EndpointSummary("選單管理")]
    [EndpointDescription("取得包含未啟用/隱藏節點之完整選單階層樹。")]
    [ProducesResponseType(typeof(Result<List<MenuItemDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetFullMenuTree(CancellationToken cancellationToken)
    {
        try
        {
            var query = new GetFullMenuTreeQuery();
            var result = await _mediator.Send(query, cancellationToken);
            return HandleResult(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "取得完整選單管理樹時發生未預期例外。");
            return StatusCode(StatusCodes.Status500InternalServerError, "內部伺服器發生錯誤。");
        }
    }

    /// <summary>
    /// 依據識別碼取得單一選單節點詳細資料
    /// </summary>
    [HttpGet("{id:guid}")]
    [Function("GetMenuItemById", "選單明細", Icon = "fa-solid fa-circle-info", Order = 3,Description ="依據識別碼取得單一選單節點詳細資料。")]
    [RequiresPermission("SYSTEM.MENU.READ")]
    
    [EndpointSummary("選單明細")]
    [EndpointDescription("依據識別碼取得單一選單節點詳細資料。")]
    [ProducesResponseType(typeof(Result<MenuItemDetailDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetMenuItemById([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        if (id == Guid.Empty)
        {
            return BadRequest(Result.Failure<MenuItemDetailDto>(
                Error.Validation("MENU_INVALID_ID", "選單節點識別碼不可為空。")));
        }

        try
        {
            var query = new GetMenuItemByIdQuery(id);
            var result = await _mediator.Send(query, cancellationToken);
            return HandleResult(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "讀取選單節點時發生例外, ID: {Id}", id);
            return StatusCode(StatusCodes.Status500InternalServerError, "內部伺服器發生錯誤。");
        }
    }

    /// <summary>
    /// 手動新增自訂選單節點
    /// </summary>
    [HttpPost]
    [Function("CreateMenuItem", "新增選單", Icon = "fa-solid fa-plus", Order = 4, Description = "新增自訂選單節點。")]
    [RequiresPermission("SYSTEM.MENU.CREATE","新增選單")]

    [EndpointSummary("新增選單")]
    [EndpointDescription("新增自訂選單節點。")]
    [ProducesResponseType(typeof(Result<Guid>), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreateMenuItem([FromBody] CreateMenuItemCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        try
        {
            var result = await _mediator.Send(command, cancellationToken);
            if (result.IsSuccess)
            {
                _logger.LogInformation("成功建立選單節點: Key={Key}, Title={Title}", command.Key, command.Title);
            }
            return HandleResult(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "新增選單節點時發生例外, Key: {Key}", command.Key);
            return StatusCode(StatusCodes.Status500InternalServerError, "內部伺服器發生錯誤。");
        }
    }

    /// <summary>
    /// 編輯選單節點屬性
    /// </summary>
    [HttpPut("{id:guid}")]
    [Function("UpdateMenuItem", "編輯選單", Icon = "fa-solid fa-pen-to-square", Order = 5,Description = "編輯選單節點屬性。")]
    [RequiresPermission("SYSTEM.MENU.UPDATE", "編輯選單")]

    [EndpointSummary("編輯選單")]
    [EndpointDescription("編輯選單節點屬性。")]
    [ProducesResponseType(typeof(Result<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UpdateMenuItem(
        [FromRoute] Guid id,
        [FromBody] UpdateMenuItemRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (id == Guid.Empty)
        {
            return BadRequest(Result.Failure<bool>(
                Error.Validation("MENU_INVALID_ID", "選單節點識別碼不可為空。")));
        }

        try
        {
            var command = new UpdateMenuItemCommand(
                id,
                request.ParentId,
                request.Key,
                request.Title,
                request.Path,
                request.Component,
                request.Icon,
                request.Order,
                request.Type,
                request.ModuleName,
                request.PermissionKey,
                request.IsActive,
                request.IsVisible,
                request.BlazorPath);

            var result = await _mediator.Send(command, cancellationToken);
            return HandleResult(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "更新選單節點時發生例外, ID: {Id}", id);
            return StatusCode(StatusCodes.Status500InternalServerError, "內部伺服器發生錯誤。");
        }
    }

    /// <summary>
    /// 調整選單節點階層 (變更 ParentId 與排序)
    /// </summary>
    [HttpPatch("{id:guid}/move")]
    [Function("MoveMenuItem", "調整選單節點", Icon = "fa-solid fa-arrows-up-down-left-right", Order = 6, Description = "調整選單節點階層 (變更 ParentId 與排序)。")]

    [EndpointSummary("調整選單節點")]
    [EndpointDescription("調整選單節點階層 (變更 ParentId 與排序)。")]
    [RequiresPermission("SYSTEM.MENU.UPDATE", "編輯選單")]
    [ProducesResponseType(typeof(Result<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> MoveMenuItem(
        [FromRoute] Guid id,
        [FromBody] MoveMenuItemRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (id == Guid.Empty)
        {
            return BadRequest(Result.Failure<bool>(
                Error.Validation("MENU_INVALID_ID", "選單節點識別碼不可為空。")));
        }

        try
        {
            var command = new MoveMenuItemCommand(id, request.TargetParentId, request.NewOrder);
            var result = await _mediator.Send(command, cancellationToken);
            return HandleResult(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "移動選單節點時發生例外, ID: {Id}", id);
            return StatusCode(StatusCodes.Status500InternalServerError, "內部伺服器發生錯誤。");
        }
    }

    /// <summary>
    /// 刪除選單節點 (若包含子節點則拒絕刪除)
    /// </summary>
    [HttpDelete("{id:guid}")]
    [Function("DeleteMenuItem", "刪除選單節點", Icon = "fa-solid fa-trash", Order = 7, Description = "刪除選單節點 (若包含子節點則拒絕刪除)。")]
    [RequiresPermission("SYSTEM.MENU.DELETE", "刪除選單節點")]

    [EndpointSummary("刪除選單節點")]
    [EndpointDescription("刪除選單節點 (若包含子節點則拒絕刪除)。由功能產生的頁面會一併移出選單，同步、重啟或重建選單皆不會補回；可於系統功能管理重新開啟「作為選單頁面」。")]
    [ProducesResponseType(typeof(Result<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> DeleteMenuItem([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        if (id == Guid.Empty)
        {
            return BadRequest(Result.Failure<bool>(
                Error.Validation("MENU_INVALID_ID", "選單節點識別碼不可為空。")));
        }

        try
        {
            var command = new DeleteMenuItemCommand(id);
            var result = await _mediator.Send(command, cancellationToken);
            return HandleResult(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "刪除選單節點時發生例外, ID: {Id}", id);
            return StatusCode(StatusCodes.Status500InternalServerError, "內部伺服器發生錯誤。");
        }
    }

    /// <summary>
    /// 手動觸發從 API Attributes 自動同步選單種子 (Non-destructive)
    /// </summary>
    [HttpPost("sync-seed")]
    [Function("SyncMenuSeed", "手動同步選單", Icon = "fa-solid fa-rotate", Order = 8, Description = "手動觸發從 API Attributes 自動同步選單種子 (Non-destructive)。")]
    [RequiresPermission("SYSTEM.MENU.SYNCSEED", "手動同步選單")]
    [EndpointSummary("手動同步選單")]
    [EndpointDescription("手動觸發從 API Attributes 自動同步選單種子 (Non-destructive)。")]
    [ProducesResponseType(typeof(Result<bool>), StatusCodes.Status200OK)]
    public async Task<IActionResult> SyncMenuSeed(CancellationToken cancellationToken)
    {
        try
        {
            _logger.LogInformation("收到手動觸發選單種子同步請求。");
            await _menuSeedService.SeedAndSyncMenusAsync(cancellationToken);
            return Ok(Result.Success(true));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "執行手動選單種子同步時發生例外。");
            return StatusCode(StatusCodes.Status500InternalServerError, "內部伺服器發生錯誤。");
        }
    }

    /// <summary>
    /// 重建選單：備份後依 Attribute 重新種子 (領域類別 → 模組 → 區塊 → 頁面)，並還原管理者的自訂內容
    /// </summary>
    [HttpPost("rebuild")]
    [Function("RebuildMenu", "重建選單", Icon = "fa-solid fa-arrows-rotate", Order = 9, Description = "備份後依 Attribute 重新建立選單，並還原管理者的自訂欄位與手動新增的節點；未自訂的節點會恢復預設值。")]
    [RequiresPermission("SYSTEM.MENU.REBUILD", "重建選單")]
    [EndpointSummary("重建選單")]
    [EndpointDescription("備份現有選單 (JSON) 後依 [Module] Domain、[ControllerTitle]、[Function] 重新種子，並還原自訂欄位、手動新增的節點與 Vue 路由。必須帶 confirm=true。")]
    [ProducesResponseType(typeof(Result<string>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RebuildMenu([FromQuery] bool confirm = false, CancellationToken cancellationToken = default)
    {
        if (!confirm)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "需要確認",
                Detail = "此操作會重新建立全部選單節點（管理者的自訂內容會還原，未自訂的節點恢復預設值；現有選單會先備份成 JSON）。請加上 confirm=true 後再送出。",
                Instance = HttpContext.Request.Path
            });
        }

        try
        {
            _logger.LogWarning("收到清空重建選單請求（已確認）。");
            var backupPath = await _menuSeedService.RebuildMenusAsync(cancellationToken);

            // 權限樹的模組 / 功能排序與標題取自選單，重建後需重算
            _memoryCache.Remove(SGSFramework.Core.Abstractions.Entities.Controller.FunctionStatusRules.PermissionTreeCacheKey);

            return Ok(Result.Success(backupPath ?? string.Empty));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "清空重建選單時發生例外，交易已回復，現有選單未被刪除。");
            return StatusCode(StatusCodes.Status500InternalServerError, "重建選單失敗，現有選單未被變更。");
        }
    }
}
