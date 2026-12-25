using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.Entities.Controller;
using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.Identity.Abstractions;
using SGSFramework.Identity.DTOs;

namespace SGSFramework.Identity.Services
{
    /// <summary>
    /// 孤兒功能偵測與手動清除。
    /// 孤兒 = 中繼資料列已被同步軟停用 (IsActive=false、非管理者手動停用)，且其 Controller / Action 已不存在於目前載入的 MVC 動作中。
    /// 已卸載模組的殘留功能列亦視為孤兒（管理者確認清除後，重新部署需重新設定自訂名稱與授權）。
    /// 刻意不處理：核心模組、停用中的模組 (其列需保留以便重新啟用後自動復原)、管理者手動停用的列。
    /// </summary>
    public sealed class OrphanFunctionService(
        DbContext dbContext,
        IActionDescriptorCollectionProvider actionProvider,
        IMemoryCache cache,
        ICurrentUserService currentUserService,
        IPermissionChangeNotifier permissionChangeNotifier,
        IModuleStatusReader moduleStatusReader,
        TimeProvider timeProvider,
        ILogger<OrphanFunctionService> logger) : IOrphanFunctionService
    {
        private const string IndexActionName = "INDEX";
        private const string PurgeReason = "孤兒功能清除：程式碼已不存在，經管理者確認刪除中繼資料";

        private const string MenuContainerPurgeReason = "孤兒功能清除：模組已卸載，一併刪除空的選單容器";
        private const string MenuContainerAction = "MenuItem";

        // 與 DynamicControllerRepository<ControllerMetadata> 的快取鍵一致
        private const string RegistryCacheKey = "DynamicRegistry_ControllerMetadata";

        private readonly DbContext _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        private readonly IActionDescriptorCollectionProvider _actionProvider = actionProvider ?? throw new ArgumentNullException(nameof(actionProvider));
        private readonly IMemoryCache _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        private readonly ICurrentUserService _currentUserService = currentUserService ?? throw new ArgumentNullException(nameof(currentUserService));
        private readonly IPermissionChangeNotifier _notifier = permissionChangeNotifier ?? throw new ArgumentNullException(nameof(permissionChangeNotifier));
        private readonly IModuleStatusReader _moduleStatusReader = moduleStatusReader ?? throw new ArgumentNullException(nameof(moduleStatusReader));
        private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        private readonly ILogger<OrphanFunctionService> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        public async Task<IReadOnlyList<OrphanFunctionDto>> GetOrphansAsync(CancellationToken cancellationToken = default)
        {
            var orphans = await FindOrphansAsync(null, cancellationToken).ConfigureAwait(false);
            if (orphans.Count == 0)
            {
                return [];
            }

            var ids = orphans.Select(o => o.Id).ToList();
            var withNode = await _dbContext.Set<MenuItem>()
                .AsNoTracking()
                .Where(m => m.Type == MenuType.Page && m.ControllerId != null && ids.Contains(m.ControllerId.Value))
                .Select(m => m.ControllerId!.Value)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            var nodeSet = withNode.ToHashSet();

            return orphans
                .OrderBy(o => o.ModuleName, StringComparer.Ordinal)
                .ThenBy(o => o.ControllerName, StringComparer.Ordinal)
                .ThenBy(o => o.ActionName, StringComparer.Ordinal)
                .Select(o => new OrphanFunctionDto
                {
                    Id = o.Id,
                    ModuleName = o.ModuleName,
                    ModuleTitle = o.ModuleTitle,
                    ControllerName = o.ControllerName,
                    ActionName = o.ActionName,
                    DisplayName = o.DisplayName,
                    PermissionKey = o.PermissionKey,
                    HasMenuNode = nodeSet.Contains(o.Id)
                })
                .ToList();
        }

        public async Task<OrphanPurgeResultDto> PurgeAsync(IReadOnlyCollection<Guid> ids, string? clientIp, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(ids);

            var requested = ids.Where(i => i != Guid.Empty).Distinct().ToList();
            if (requested.Count == 0)
            {
                throw new ArgumentException("請至少選擇一筆要清除的功能。", nameof(ids));
            }

            if (requested.Count > IOrphanFunctionService.MaxPurgeBatchSize)
            {
                throw new ArgumentException($"單次最多清除 {IOrphanFunctionService.MaxPurgeBatchSize} 筆。", nameof(ids));
            }

            // 伺服器端重新判定，不信任用戶端預覽結果
            var orphans = await FindOrphansAsync(requested, cancellationToken).ConfigureAwait(false);
            var skipped = requested.Except(orphans.Select(o => o.Id)).ToList();

            var orphanIds = orphans.Select(o => o.Id).ToList();
            var menuNodes = orphanIds.Count == 0
                ? []
                : await _dbContext.Set<MenuItem>()
                    .Where(m => m.Type == MenuType.Page && m.ControllerId != null && orphanIds.Contains(m.ControllerId.Value))
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);

            // 選單節點下若仍有子節點 (ParentId 為 Restrict)，不刪除該功能，避免破壞選單樹
            var nodeIds = menuNodes.Select(n => n.Id).ToList();
            var parentsWithChildren = nodeIds.Count == 0
                ? []
                : (await _dbContext.Set<MenuItem>()
                    .AsNoTracking()
                    .Where(m => m.ParentId != null && nodeIds.Contains(m.ParentId.Value))
                    .Select(m => m.ParentId!.Value)
                    .Distinct()
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false)).ToHashSet();

            var blockedControllerIds = menuNodes
                .Where(n => parentsWithChildren.Contains(n.Id))
                .Select(n => n.ControllerId!.Value)
                .ToHashSet();

            var toDelete = orphans.Where(o => !blockedControllerIds.Contains(o.Id)).ToList();
            skipped.AddRange(blockedControllerIds);

            var deleteIds = toDelete.Select(o => o.Id).ToHashSet();
            var nodesToDelete = menuNodes.Where(n => deleteIds.Contains(n.ControllerId!.Value)).ToList();

            if (toDelete.Count == 0)
            {
                return new OrphanPurgeResultDto { SkippedIds = skipped };
            }

            // 已卸載模組的區塊 / 群組在頁面清除後只剩空殼，一併刪除；重新安裝時由選單種子重新建立
            var installedModules = await _moduleStatusReader.GetInstalledModuleNamesAsync(cancellationToken).ConfigureAwait(false);
            var purgedModules = toDelete
                .Select(o => o.ModuleName)
                .Where(m => MenuTreeFilter.IsUninstalledPlugin(m, installedModules))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            List<MenuItem> containers = [];
            if (purgedModules.Count > 0)
            {
                var allNodes = await _dbContext.Set<MenuItem>().ToListAsync(cancellationToken).ConfigureAwait(false);
                containers = MenuTreeFilter.FindEmptiedContainers(allNodes, nodesToDelete.Select(n => n.Id).ToHashSet(), purgedModules);
                nodesToDelete.AddRange(containers);
            }

            var now = _timeProvider.GetUtcNow();
            _ = Guid.TryParse(_currentUserService.UserId, out var actorId);
            Guid? actor = actorId == Guid.Empty ? null : actorId;

            foreach (var item in toDelete)
            {
                _dbContext.Set<FunctionStatusLog>().Add(new FunctionStatusLog
                {
                    ControllerMetadataId = item.Id,
                    ControllerName = item.ControllerName,
                    ActionName = item.ActionName,
                    DisplayName = item.DisplayName,
                    PermissionKey = item.PermissionKey,
                    IsActive = false,
                    Reason = PurgeReason,
                    ActorUserId = actor,
                    ActorName = _currentUserService.UserName,
                    ClientIp = clientIp,
                    CreatedAt = now
                });
            }

            foreach (var container in containers)
            {
                _dbContext.Set<FunctionStatusLog>().Add(new FunctionStatusLog
                {
                    ControllerMetadataId = container.Id,
                    ControllerName = container.Key,
                    ActionName = MenuContainerAction,
                    DisplayName = container.DisplayName,
                    PermissionKey = string.Empty,
                    IsActive = false,
                    Reason = MenuContainerPurgeReason,
                    ActorUserId = actor,
                    ActorName = _currentUserService.UserName,
                    ClientIp = clientIp,
                    CreatedAt = now
                });
            }

            // 偵測階段使用 AsNoTracking；刪除前重新以追蹤方式載入，避免與同一 DbContext 內已追蹤的同鍵實體衝突
            var trackedRows = await _dbContext.Set<ControllerMetadata>()
                .Where(m => deleteIds.Contains(m.Id))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            _dbContext.Set<MenuItem>().RemoveRange(nodesToDelete);
            _dbContext.Set<ControllerMetadata>().RemoveRange(trackedRows);

            // 單一 SaveChanges 即為單一資料庫交易：稽核紀錄、選單節點與功能列一併成功或一併失敗
            try
            {
                await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException ex)
            {
                _logger.LogError(ex, "清除孤兒功能時資料庫更新失敗。筆數: {Count}", toDelete.Count);
                throw;
            }

            _cache.Remove(FunctionStatusRules.DisabledFunctionsCacheKey);
            _cache.Remove(FunctionStatusRules.PermissionTreeCacheKey);
            _cache.Remove(RegistryCacheKey);
            _cache.Remove($"{RegistryCacheKey}_AllActive");

            await _notifier.BroadcastAsync(ControllerMetadataService.FunctionStatusChangedReason, cancellationToken).ConfigureAwait(false);

            var remainingKeys = (await _dbContext.Set<ControllerMetadata>()
                .AsNoTracking()
                .Select(m => m.PermissionKey)
                .Distinct()
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false)).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var unreferenced = toDelete
                .Select(o => o.PermissionKey)
                .Where(k => !string.IsNullOrWhiteSpace(k) && !remainingKeys.Contains(k))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.Ordinal)
                .ToList();

            _logger.LogWarning(
                "孤兒功能已清除。功能列: {Functions}, 選單節點: {MenuNodes}, 略過: {Skipped}, 操作者: {Actor}, 來源 IP: {ClientIp}, 無參照權限鍵: {Keys}",
                toDelete.Count, nodesToDelete.Count, skipped.Count, _currentUserService.UserName ?? "Unknown", clientIp, string.Join(',', unreferenced));

            return new OrphanPurgeResultDto
            {
                DeletedFunctions = toDelete.Count,
                DeletedMenuNodes = nodesToDelete.Count,
                SkippedIds = skipped,
                UnreferencedPermissionKeys = unreferenced
            };
        }

        /// <summary>
        /// 找出孤兒列；<paramref name="onlyIds"/> 不為 null 時僅檢視指定識別碼
        /// </summary>
        private async Task<List<ControllerMetadata>> FindOrphansAsync(IReadOnlyCollection<Guid>? onlyIds, CancellationToken cancellationToken)
        {
            var controllers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var actions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var descriptor in _actionProvider.ActionDescriptors.Items.OfType<ControllerActionDescriptor>())
            {
                var controllerName = descriptor.ControllerTypeInfo.Name;
                controllers.Add(controllerName);
                // 與掃描器一致：以實際方法名稱 (含 Async 後綴) 比對，而非 MVC 去除後綴的動作名稱
                actions.Add(FunctionStatusRules.BuildKey(controllerName, descriptor.MethodInfo.Name));
            }

            // 若 MVC 動作清單為空 (尚未載入完成)，一律不判定任何孤兒，避免誤刪全部
            if (controllers.Count == 0)
            {
                _logger.LogWarning("MVC 動作清單為空，略過孤兒功能偵測。");
                return [];
            }

            var inactiveModules = await _moduleStatusReader.GetInactiveModuleNamesAsync(cancellationToken).ConfigureAwait(false);
            var removedModules = FunctionStatusRules.GetRemovedModuleNames();

            var query = _dbContext.Set<ControllerMetadata>()
                .AsNoTracking()
                .Where(m => !m.IsActive && !m.IsManuallyDisabled);

            if (onlyIds is not null)
            {
                var idList = onlyIds.ToList();
                query = query.Where(m => idList.Contains(m.Id));
            }

            var candidates = await query.ToListAsync(cancellationToken).ConfigureAwait(false);

            // 已卸載的模組：模組資料列與 plugins 檔案皆已移除，其功能列僅剩軟停用的殘留。
            // 管理者於「孤兒功能」明確確認後可一併清除，因此不要求程式碼不存在
            // （卸載後 MVC 動作清單可能尚未重新整理；編譯進主程式的模組重啟後會自動重新註冊）。
            bool IsRemovedModule(ControllerMetadata m) =>
                removedModules.Contains(m.ModuleName, StringComparer.OrdinalIgnoreCase);

            return candidates
                .Where(m => !FunctionStatusRules.IsProtectedModule(m.ModuleName))
                // GetInactiveModuleNamesAsync 將已卸載的模組一併視同停用，故須先排除，否則要等重新啟動後才能清除
                .Where(m => IsRemovedModule(m) || !inactiveModules.Contains(m.ModuleName))
                .Where(m => !FunctionStatusRules.IsProtected(m.ControllerName))
                .Where(m => IsRemovedModule(m)
                    || (string.Equals(m.ActionName, IndexActionName, StringComparison.OrdinalIgnoreCase)
                        ? !controllers.Contains(m.ControllerName)
                        : !actions.Contains(FunctionStatusRules.BuildKey(m.ControllerName, m.ActionName))))
                .ToList();
        }
    }
}
