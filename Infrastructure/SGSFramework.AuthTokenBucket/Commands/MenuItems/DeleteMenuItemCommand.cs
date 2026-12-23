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

namespace SGSFramework.AuthTokenBucket.Commands.MenuItems
{
    /// <summary>
    /// 刪除選單項目之 Command
    /// </summary>
    /// <param name="Id">待刪除之選單唯一識別碼 Primary Key</param>
    public record DeleteMenuItemCommand(Guid Id) : IRequest<Result<bool>>;


    /// <summary>
    /// 處理 DeleteMenuItemCommand，負責驗證選單存在性、子節點依附狀態並執行安全刪除。
    /// 由種子產生的節點會一併關閉來源功能的選單入口設定，避免選單同步、重啟或重建後又被補回。
    /// </summary>
    public class DeleteMenuItemCommandHandler : IRequestHandler<DeleteMenuItemCommand, Result<bool>>
    {
        private readonly ITokenDbContext _dbContext;
        private readonly ILogger<DeleteMenuItemCommandHandler> _logger;
        private readonly IMemoryCache _cache;

        public DeleteMenuItemCommandHandler(
            ITokenDbContext dbContext,
            ILogger<DeleteMenuItemCommandHandler> logger,
            IMemoryCache cache)
        {
            _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        }

        public async Task<Result<bool>> Handle(DeleteMenuItemCommand request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);

            try
            {
                // 1. 檢查待刪除之選單項目是否存在
                var menuItem = await _dbContext.MenuItems
                    .FirstOrDefaultAsync(m => m.Id == request.Id, cancellationToken)
                    .ConfigureAwait(false);

                if (menuItem == null)
                {
                    _logger.LogWarning("刪除選單失敗，找不到識別碼為 {MenuItemId} 的選單項目。", request.Id);
                    return Result.Failure<bool>(
                        Error.NotFound("MENU_ITEM_NOT_FOUND", $"找不到識別碼為 '{request.Id}' 的選單項目。"));
                }

                // 2. 檢查是否存在下屬子節點 (保護樹狀結構完整性，禁止直接孤立子節點)
                bool hasChildren = await _dbContext.MenuItems
                    .AsNoTracking()
                    .AnyAsync(m => m.ParentId == request.Id, cancellationToken)
                    .ConfigureAwait(false);

                if (hasChildren)
                {
                    _logger.LogWarning("刪除選單失敗，選單項目 {MenuItemId} 尚包含子選單節點。", request.Id);
                    return Result.Failure<bool>(
                        Error.Validation("HAS_CHILD_NODES", "該選單項目下尚包含其他子選單，請先移除或轉移子選單後再行刪除。"));
                }

                // 3. 關閉來源的選單入口設定：種子只為 IsMenu = true 的功能 / Controller 產生節點
                var retired = await RetireMenuSourcesAsync(menuItem, cancellationToken).ConfigureAwait(false);
                if (retired is null)
                {
                    _logger.LogWarning("刪除選單失敗，選單項目 {MenuItemId} 為「系統功能管理」的入口。", request.Id);
                    return Result.Failure<bool>(
                        Error.Validation("MENU_ITEM_PROTECTED", "「系統功能管理」是還原選單入口的地方，不可刪除。"));
                }

                // 4. 移除 Entity 並持久化異動（與步驟 3 同一次存檔）
                _dbContext.MenuItems.Remove(menuItem);
                await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                // 權限樹的模組 / 功能排序與標題取自選單，選單異動後需重建
                _cache.Remove(SGSFramework.Core.Abstractions.Entities.Controller.FunctionStatusRules.PermissionTreeCacheKey);

                _logger.LogInformation("成功刪除選單項目，Id: {MenuItemId}, Key: {Key}, 移出選單的功能: {Functions}", menuItem.Id, menuItem.Key, retired);

                return Result.Success(true);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "刪除選單項目時發生未預期例外，MenuItemId: {MenuItemId}", request.Id);
                return Result.Failure<bool>(
                    Error.Failure("DELETE_MENU_ITEM_ERROR", "刪除選單項目時發生內部系統錯誤。"));
            }
        }

        /// <summary>
        /// 關閉會重新產生此節點的選單入口設定（尚未存檔）。頁面對應功能的 IsMenu，群組對應 Controller 的選單群組設定。
        /// </summary>
        /// <returns>已移出選單的功能名稱；節點屬於受保護的「系統功能管理」時回傳 null</returns>
        private async Task<IReadOnlyList<string>?> RetireMenuSourcesAsync(MenuItem node, CancellationToken cancellationToken)
        {
            if (node.Type == MenuType.Group)
            {
                var overrides = await _dbContext.Set<FunctionGroupOverride>()
                    .Where(o => o.Level == FunctionGroupLevel.Controller && o.IsMenu)
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);
                var sources = overrides
                    .Where(o => string.Equals(node.Key, MenuPlacementRules.GroupKey(
                        string.IsNullOrWhiteSpace(o.ModuleName) ? "System" : o.ModuleName, o.ControllerName), StringComparison.OrdinalIgnoreCase))
                    .ToList();
                sources.ForEach(o => o.IsMenu = false);
                return sources.Select(o => o.ControllerName).ToList();
            }

            if (node.Type != MenuType.Page) return [];

            var entries = await _dbContext.Set<ControllerMetadata>()
                .Where(m => m.IsMenu)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            // 共用同一權限鍵的功能代表同一頁，須全部關閉，否則其他功能會再產生此頁
            var functions = entries.Where(m => MenuPlacementRules.IsSourceOf(m, node)).ToList();
            if (functions.Any(m => FunctionStatusRules.IsProtected(m.ControllerName))) return null;

            foreach (var function in functions)
            {
                function.IsMenu = false;
                // 標記為已自訂：啟動時的功能掃描才不會以 [Function(IsMenu = true)] 蓋回
                function.IsCustomized = true;
            }

            return functions.Select(m => $"{m.ControllerName}.{m.ActionName}").ToList();
        }
    }


}
