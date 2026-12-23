namespace SGSFramework.AuthTokenBucket.Queries.Menuitems;

using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.Entities.Controller;
using SGSFramework.Core.Abstractions.DbContexts;
using SGSFramework.Core.Abstractions.Menus;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// 取得完整選單管理樹 (包含已停用與隱藏節點，不含未安裝模組的殘留節點，供後台選單管理維護使用) 之 Query
/// </summary>
public record GetFullMenuTreeQuery() : IRequest<Result<List<MenuItemDto>>>;

/// <summary>
/// 處理 GetFullMenuTreeQuery，負責讀取資料庫中所有選單節點並建構完整階層結構樹 (不受使用者權限或啟用狀態裁切)
/// </summary>
public class GetFullMenuTreeQueryHandler : IRequestHandler<GetFullMenuTreeQuery, Result<List<MenuItemDto>>>
{
    private readonly ITokenDbContext _dbContext;
    private readonly IModuleStatusReader _moduleStatusReader;
    private readonly ILogger<GetFullMenuTreeQueryHandler> _logger;

    public GetFullMenuTreeQueryHandler(
        ITokenDbContext dbContext,
        IModuleStatusReader moduleStatusReader,
        ILogger<GetFullMenuTreeQueryHandler> logger)
    {
        _moduleStatusReader = moduleStatusReader ?? throw new ArgumentNullException(nameof(moduleStatusReader));
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<Result<List<MenuItemDto>>> Handle(GetFullMenuTreeQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            // 1. 從資料庫讀取「所有」選單項目 (使用強型別 MenuItems 屬性，避免 CS1061)
            var allMenuItems = await _dbContext.MenuItems
                .AsNoTracking()
                .OrderBy(m => m.DisplayOrder)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            if (allMenuItems.Count == 0)
            {
                return Result.Success(new List<MenuItemDto>());
            }

            // 1.1 所屬模組已停用的節點：以節點模組名稱或頁面對應功能所屬模組判斷 (與使用者選單裁切一致)
            var inactiveModules = await _moduleStatusReader.GetInactiveModuleNamesAsync(cancellationToken).ConfigureAwait(false);
            var inactiveModuleControllerIds = new HashSet<Guid>();
            if (inactiveModules.Count > 0)
            {
                var moduleNames = inactiveModules.ToList();
                inactiveModuleControllerIds = (await _dbContext.Set<ControllerMetadata>()
                    .AsNoTracking()
                    .Where(c => moduleNames.Contains(c.ModuleName))
                    .Select(c => c.Id)
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false)).ToHashSet();
            }

            // 2. 對應為最新 MenuItemDto 屬性欄位之字典 (O(1) 節點索引)
            var menuDtoDict = allMenuItems.ToDictionary(
                m => m.Id,
                m => new MenuItemDto
                {
                    Id = m.Id,
                    ParentId = m.ParentId,
                    Key = m.Key,
                    Title = m.DisplayName,
                    Path = m.Route,
                    BlazorPath = m.BlazorRoute,
                    Component = m.Component,
                    Icon = m.Icon ?? string.Empty,
                    Order = m.DisplayOrder,
                    Type = m.Type,
                    ModuleName = m.ModuleName,
                    PermissionKey = m.PermissionKey,
                    IsActive = m.IsActive,
                    IsVisible = m.IsVisible,
                    IsModuleActive = !inactiveModules.Contains(m.ModuleName)
                        && !(m.ControllerId.HasValue && inactiveModuleControllerIds.Contains(m.ControllerId.Value)),
                    Children = []
                });

            // 3. 進行記憶體中樹狀階層組裝 (In-Memory Parent-Child Association)
            var rootNodes = new List<MenuItemDto>();

            foreach (var item in menuDtoDict.Values)
            {
                if (item.ParentId.HasValue && menuDtoDict.TryGetValue(item.ParentId.Value, out var parentNode))
                {
                    parentNode.Children.Add(item);
                }
                else
                {
                    // 無 ParentId 或找不到父級者作為頂層 Section 節點
                    rootNodes.Add(item);
                }
            }

            // 4. 遞迴進行各階層排序 (依 Order 升遞排序)
            List<MenuItemDto> SortTreeRecursively(IEnumerable<MenuItemDto> nodes)
            {
                var sortedList = nodes.OrderBy(n => n.Order).ToList();
                foreach (var node in sortedList)
                {
                    if (node.Children.Count > 0)
                    {
                        node.Children = SortTreeRecursively(node.Children);
                    }
                }
                return sortedList;
            }

            // 5. 未安裝（含已卸載）模組殘留的節點不列出；已停用的模組仍列出
            var installedModules = await _moduleStatusReader.GetInstalledModuleNamesAsync(cancellationToken).ConfigureAwait(false);
            var finalFullTree = SortTreeRecursively(MenuTreeFilter.KeepInstalled(rootNodes, installedModules));

            _logger.LogInformation("成功產生完整選單管理樹，資料庫共 {TotalCount} 個節點，頂層容器共 {RootCount} 個。",
                allMenuItems.Count, finalFullTree.Count);

            return Result.Success(finalFullTree);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "執行 GetFullMenuTreeQuery 時發生未預期例外。");
            return Result.Failure<List<MenuItemDto>>(
                Error.Failure("MENU_FULL_TREE_ERROR", "讀取完整選單管理樹時發生內部系統錯誤。"));
        }
    }
}