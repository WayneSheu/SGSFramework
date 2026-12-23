using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.DbContexts;
using SGSFramework.Core.Abstractions.Entities.Controller;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SGSFramework.AuthTokenBucket.Commands.MenuItems
{
    /// <summary>
    /// 更新選單項目之 Command
    /// </summary>
    /// <param name="Id">待更新之選單唯一識別碼 Primary Key</param>
    /// <param name="ParentId">父級選單識別碼 (Null 代表為頂層 Section 節點)</param>
    /// <param name="Key">節點識別 Key (例如: "ORG.LABORATORY.LIST")</param>
    /// <param name="Title">顯示名稱</param>
    /// <param name="Path">前端路由路徑 (僅 MenuType.Page 必須填寫)</param>
    /// <param name="Component">前端對應 Component 組件路徑 (適用於 Vue/Blazor 動態載入)</param>
    /// <param name="Icon">圖示類別 (如 FontAwesome: "fa-solid fa-gear")</param>
    /// <param name="Order">顯示排序 (同層級數字越小越靠前)</param>
    /// <param name="Type">選單類型 (Section, Group, Page)</param>
    /// <param name="ModuleName">模組識別碼 (例如: "System", "ORG")</param>
    /// <param name="PermissionKey">關聯權限鍵值</param>
    /// <param name="IsActive">是否啟用</param>
    /// <param name="IsVisible">是否顯示於導覽列</param>
    /// <param name="BlazorPath">Blazor 前端路由路徑（選填）：未提供（null）保留原值、空字串清除、有值則更新</param>
    public record UpdateMenuItemCommand(
        Guid Id,
        Guid? ParentId,
        string Key,
        string Title,
        string? Path,
        string? Component,
        string Icon,
        int Order,
        MenuType Type,
        string ModuleName,
        string? PermissionKey,
        bool IsActive,
        bool IsVisible,
        string? BlazorPath = null
    ) : IRequest<Result<bool>>;

    /// <summary>
    /// 處理 UpdateMenuItemCommand，負責驗證資料完整性、循環參照防止、選單內容更新與自訂欄位鎖定標記
    /// </summary>
    public class UpdateMenuItemCommandHandler : IRequestHandler<UpdateMenuItemCommand, Result<bool>>
    {
        private readonly ITokenDbContext _dbContext;
        private readonly IModuleStatusReader _moduleStatusReader;
        private readonly ILogger<UpdateMenuItemCommandHandler> _logger;
        private readonly IMemoryCache _cache;

        public UpdateMenuItemCommandHandler(
            ITokenDbContext dbContext,
            IModuleStatusReader moduleStatusReader,
            ILogger<UpdateMenuItemCommandHandler> logger,
            IMemoryCache cache)
        {
            _moduleStatusReader = moduleStatusReader ?? throw new ArgumentNullException(nameof(moduleStatusReader));
            _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        }

        public async Task<Result<bool>> Handle(UpdateMenuItemCommand request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);

            try
            {
                // 1. 檢查欲更新之選單項目是否存在
                var menuItem = await _dbContext.MenuItems
                    .FirstOrDefaultAsync(m => m.Id == request.Id, cancellationToken)
                    .ConfigureAwait(false);

                if (menuItem is null)
                {
                    _logger.LogWarning("更新選單失敗，找不到識別碼為 {MenuItemId} 的選單項目。", request.Id);
                    return Result.Failure<bool>(
                        Error.NotFound("MENU_ITEM_NOT_FOUND", $"找不到識別碼為 '{request.Id}' 的選單項目。"));
                }

                // 1.1 所屬模組已於「模組管理」停用時，鎖定節點狀態 (啟用 / 顯示)，避免繞過前端直接變更
                if ((menuItem.IsActive != request.IsActive || menuItem.IsVisible != request.IsVisible) &&
                    await IsModuleDisabledAsync(menuItem, cancellationToken).ConfigureAwait(false))
                {
                    _logger.LogWarning("拒絕變更選單 {MenuItemId} 狀態：所屬模組 {ModuleName} 已停用。", request.Id, menuItem.ModuleName);
                    return Result.Failure<bool>(
                        Error.Validation("MENU_MODULE_DISABLED", $"所屬模組 [{menuItem.ModuleName}] 已停用，無法變更此選單的狀態；請先至「模組管理」啟用模組。"));
                }

                // 2. 防範自引用與循環節點參照 (ParentId 不能指向自己)
                if (request.ParentId.HasValue && request.ParentId.Value == request.Id)
                {
                    _logger.LogWarning("更新選單失敗，不可將父級選單設為自身 ID: {MenuItemId}", request.Id);
                    return Result.Failure<bool>(
                        Error.Validation("INVALID_PARENT_ID", "父級選單不能設定為節點自身。"));
                }

                // 3. 檢查 Key 是否與其他選單重複 (排除自身)
                string trimmedKey = request.Key.Trim();
                bool isKeyDuplicated = await _dbContext.MenuItems
                    .AsNoTracking()
                    .AnyAsync(m => m.Key == trimmedKey && m.Id != request.Id, cancellationToken)
                    .ConfigureAwait(false);

                if (isKeyDuplicated)
                {
                    _logger.LogWarning("更新選單失敗，選單 Key '{Key}' 已被其他項目使用。", trimmedKey);
                    return Result.Failure<bool>(
                        Error.Conflict("MENU_KEY_DUPLICATED", $"選單識別碼 Key '{trimmedKey}' 已被其他選單項目使用。"));
                }

                // 4. 若有指定父級 ParentId，驗證該父級選單是否存在
                if (request.ParentId.HasValue)
                {
                    var parentType = await _dbContext.MenuItems
                        .AsNoTracking()
                        .Where(m => m.Id == request.ParentId.Value)
                        .Select(m => (MenuType?)m.Type)
                        .FirstOrDefaultAsync(cancellationToken)
                        .ConfigureAwait(false);

                    if (parentType is null)
                    {
                        _logger.LogWarning("更新選單失敗，找不到指定的父級選單 Id: {ParentId}", request.ParentId.Value);
                        return Result.Failure<bool>(
                            Error.NotFound("PARENT_MENU_NOT_FOUND", $"找不到識別碼為 '{request.ParentId.Value}' 的父級選單。"));
                    }

                    if (!MenuHierarchyRules.IsAllowedParent(request.Type, parentType))
                    {
                        return Result.Failure<bool>(
                            Error.Validation("INVALID_PARENT_TYPE", MenuHierarchyRules.Describe(request.Type)));
                    }
                }
                else if (!MenuHierarchyRules.IsAllowedParent(request.Type, null))
                {
                    return Result.Failure<bool>(
                        Error.Validation("INVALID_PARENT_TYPE", MenuHierarchyRules.Describe(request.Type)));
                }

                // 變更類型後，既有子節點仍須符合階層規則（例如標題下有區塊時不可改為群組）
                if (request.Type != menuItem.Type)
                {
                    var childTypes = await _dbContext.MenuItems
                        .AsNoTracking()
                        .Where(m => m.ParentId == request.Id)
                        .Select(m => m.Type)
                        .Distinct()
                        .ToListAsync(cancellationToken)
                        .ConfigureAwait(false);

                    var invalidChild = childTypes
                        .Where(t => !MenuHierarchyRules.IsAllowedParent(t, request.Type))
                        .Select(t => (MenuType?)t)
                        .FirstOrDefault();

                    if (invalidChild is { } childType)
                    {
                        return Result.Failure<bool>(
                            Error.Validation("INVALID_CHILD_TYPE", $"此節點下仍有子節點不可位於新類型之下：{MenuHierarchyRules.Describe(childType)}請先移出或刪除這些子節點。"));
                    }
                }

                if (MenuRouteRules.ValidateBlazorPath(request.BlazorPath) is { } routeError)
                {
                    return Result.Failure<bool>(Error.Validation("INVALID_BLAZOR_PATH", routeError));
                }

                // 5. 比對使用者實際修改的欄位，更新 Entity 並標記自訂鎖定
                string trimmedDisplayName = request.Title.Trim();
                string? trimmedRoute = request.Path?.Trim();
                string? trimmedComponent = request.Component?.Trim();
                string trimmedIcon = request.Icon?.Trim() ?? string.Empty;
                string trimmedModuleName = request.ModuleName.Trim();
                string? trimmedPermissionKey = string.IsNullOrWhiteSpace(request.PermissionKey)
                    ? null
                    : request.PermissionKey.Trim();

                var customizedFields = new List<string>();

                if (menuItem.ParentId != request.ParentId)
                {
                    menuItem.ParentId = request.ParentId;
                    customizedFields.Add(nameof(MenuItem.ParentId));
                }

                if (!string.Equals(menuItem.DisplayName, trimmedDisplayName, StringComparison.Ordinal))
                {
                    menuItem.DisplayName = trimmedDisplayName;
                    customizedFields.Add(nameof(MenuItem.DisplayName));
                }

                if (!string.Equals(menuItem.Route, trimmedRoute, StringComparison.Ordinal))
                {
                    menuItem.Route = trimmedRoute;
                    customizedFields.Add(nameof(MenuItem.Route));
                }

                string? blazorRoute = MenuRouteRules.ResolveBlazorRoute(menuItem.BlazorRoute, request.BlazorPath);
                if (!string.Equals(menuItem.BlazorRoute, blazorRoute, StringComparison.Ordinal))
                {
                    menuItem.BlazorRoute = blazorRoute;
                    customizedFields.Add(nameof(MenuItem.BlazorRoute));
                }

                if (!string.Equals(menuItem.Component, trimmedComponent, StringComparison.Ordinal))
                {
                    menuItem.Component = trimmedComponent;
                    customizedFields.Add(nameof(MenuItem.Component));
                }

                if (!string.Equals(menuItem.Icon, trimmedIcon, StringComparison.Ordinal))
                {
                    menuItem.Icon = trimmedIcon;
                    customizedFields.Add(nameof(MenuItem.Icon));
                }

                if (menuItem.DisplayOrder != request.Order)
                {
                    menuItem.DisplayOrder = request.Order;
                    customizedFields.Add(nameof(MenuItem.DisplayOrder));
                }

                if (menuItem.IsActive != request.IsActive)
                {
                    menuItem.IsActive = request.IsActive;
                    customizedFields.Add(nameof(MenuItem.IsActive));
                }

                if (menuItem.IsVisible != request.IsVisible)
                {
                    menuItem.IsVisible = request.IsVisible;
                    customizedFields.Add(nameof(MenuItem.IsVisible));
                }

                menuItem.Key = trimmedKey;
                menuItem.Type = request.Type;
                menuItem.ModuleName = trimmedModuleName;
                menuItem.PermissionKey = trimmedPermissionKey;

                if (customizedFields.Count > 0)
                {
                    menuItem.MarkFieldsAsCustomized(customizedFields);
                }

                // 6. 持久化異動至資料庫
                await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

                // 權限樹的模組 / 功能排序與標題取自選單，選單異動後需重建
                _cache.Remove(FunctionStatusRules.PermissionTreeCacheKey);

                _logger.LogInformation(
                    "成功更新選單項目，Id: {MenuItemId}, Key: {Key}, 自訂欄位: {CustomizedFields}",
                    menuItem.Id,
                    menuItem.Key,
                    string.Join(",", customizedFields));

                return Result.Success(true);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "更新選單項目時發生未預期例外，MenuItemId: {MenuItemId}", request.Id);
                return Result.Failure<bool>(
                    Error.Failure("UPDATE_MENU_ITEM_ERROR", "更新選單項目時發生內部系統錯誤。"));
            }
        }

        /// <summary>
        /// 節點所屬模組是否停用：依節點模組名稱或頁面對應功能所屬模組判斷 (與選單樹顯示一致)
        /// </summary>
        private async Task<bool> IsModuleDisabledAsync(MenuItem menuItem, CancellationToken cancellationToken)
        {
            var inactiveModules = await _moduleStatusReader.GetInactiveModuleNamesAsync(cancellationToken).ConfigureAwait(false);
            if (inactiveModules.Count == 0)
            {
                return false;
            }

            if (inactiveModules.Contains(menuItem.ModuleName))
            {
                return true;
            }

            if (!menuItem.ControllerId.HasValue)
            {
                return false;
            }

            var controllerModule = await _dbContext.Set<ControllerMetadata>()
                .AsNoTracking()
                .Where(c => c.Id == menuItem.ControllerId.Value)
                .Select(c => c.ModuleName)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

            return controllerModule is not null && inactiveModules.Contains(controllerModule);
        }
    }
}