using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.AuthTokenBucket.Services.Strategies;
using SGSFramework.Core.Abstractions.DbContexts;
using SGSFramework.Core.Abstractions.Entities.Controller;
using SGSFramework.Core.Abstractions.Permissions.Entities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SGSFramework.AuthTokenBucket.Services;

/// <summary>
/// 動態選單自動掃描與資料庫種子同步服務
/// 專注於將包含 IsMenu=true 標記之 API 自動轉換為選單階層結構：
/// Label(領域類別，取自 [assembly: Module] 的 Domain) -> Section(模組，[Module] 的 Title / Icon / Order)
/// -> Group(區塊，[ControllerTitle]) -> Page(頁面，[Function] IsMenu = true)。
/// IsMenu = false 的 [Function] 為頁面下的「操作」權限，不產生選單節點[cite: 3, 10]。
/// </summary>
/// <typeparam name="TDbContext">資料庫上下文型別，需實作 ITokenDbContext[cite: 3, 10]。</typeparam>
public class MenuSeedService<TDbContext> : IMenuSeedService
    where TDbContext : DbContext, ITokenDbContext
{
    /// <summary>未宣告 Domain 的模組所歸屬的預設領域類別[cite: 3, 10]</summary>
    private const string DefaultDomain = "其他領域類";
    private const int DefaultDomainOrder = 99;

    private readonly TDbContext _dbContext;
    private readonly ILogger<MenuSeedService<TDbContext>> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly IMenuSyncOverwriteStrategy _overwriteStrategy;

    public MenuSeedService(
        TDbContext dbContext,
        ILogger<MenuSeedService<TDbContext>> logger,
        TimeProvider? timeProvider = null,
        IMenuSyncOverwriteStrategy? overwriteStrategy = null)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _overwriteStrategy = overwriteStrategy ?? new DefaultMenuSyncOverwriteStrategy();
    }

    /// <summary>
    /// 依自訂覆寫策略嘗試更新單一屬性；若欄位已被使用者自訂則跳過覆寫。
    /// </summary>
    private static bool TrySetProperty<T>(
        MenuItem item,
        string fieldName,
        T currentValue,
        T newValue,
        Action<T> setter,
        IMenuSyncOverwriteStrategy strategy,
        ref bool isModified)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(setter);
        ArgumentNullException.ThrowIfNull(strategy);

        if (EqualityComparer<T>.Default.Equals(currentValue, newValue))
        {
            return false;
        }

        if (!strategy.CanOverwriteField(item, fieldName))
        {
            return false;
        }

        setter(newValue);
        isModified = true;
        return true;
    }

    /// <summary>
    /// 確保「領域類別」標題節點存在（Key = LBL_{領域類別名稱}，位於最上層）。
    /// 既有節點不覆寫，保留管理者在選單維護的調整[cite: 3, 10]。
    /// </summary>
    private MenuItem EnsureLabel(List<MenuItem> items, string? domain, int domainOrder, ref bool isModified)
    {
        string title = string.IsNullOrWhiteSpace(domain) ? DefaultDomain : domain.Trim();
        int order = string.IsNullOrWhiteSpace(domain) ? DefaultDomainOrder : domainOrder;
        string key = $"LBL_{title}";

        var label = items.FirstOrDefault(m => m.Key == key);
        if (label != null)
        {
            return label;
        }

        label = new MenuItem
        {
            Id = Guid.NewGuid(),
            Key = key,
            DisplayName = title,
            Icon = "fa-solid fa-folder",
            DisplayOrder = order,
            Type = MenuType.Label,
            ModuleName = "System",
            IsActive = true,
            IsVisible = true,
            IsCustomized = false
        };

        _dbContext.Set<MenuItem>().Add(label);
        items.Add(label);
        isModified = true;
        return label;
    }

    /// <summary>
    /// 確保模組 Section 節點存在並掛在領域類別之下。
    /// 新建時圖示 / 排序取自 [Module]；既有節點不覆寫名稱與排序，僅在尚未有父節點且未被自訂鎖定時補掛到領域類別[cite: 3, 10]。
    /// </summary>
    private MenuItem EnsureModuleSection(
        List<MenuItem> items,
        string moduleName,
        string? moduleTitle,
        string? domain,
        int domainOrder,
        string? moduleIcon,
        int moduleOrder,
        ref bool isModified)
    {
        string sectionKey = $"SEC_{moduleName.ToUpperInvariant()}";
        var section = items.FirstOrDefault(m => m.Key == sectionKey);

        if (section == null)
        {
            var label = EnsureLabel(items, domain, domainOrder, ref isModified);
            section = new MenuItem
            {
                Id = Guid.NewGuid(),
                ParentId = label.Id,
                Key = sectionKey,
                DisplayName = string.IsNullOrWhiteSpace(moduleTitle) ? moduleName : moduleTitle,
                Icon = string.IsNullOrWhiteSpace(moduleIcon) ? "fa-solid fa-folder" : moduleIcon,
                DisplayOrder = moduleOrder,
                Type = MenuType.Section,
                ModuleName = moduleName,
                IsActive = true,
                IsVisible = true,
                IsCustomized = false
            };

            _dbContext.Set<MenuItem>().Add(section);
            items.Add(section);
            isModified = true;
        }
        else if (!section.ParentId.HasValue && _overwriteStrategy.CanOverwriteField(section, nameof(MenuItem.ParentId)))
        {
            var label = EnsureLabel(items, domain, domainOrder, ref isModified);
            section.ParentId = label.Id;
            isModified = true;
            _logger.LogInformation("選單區塊 [{Key}] 已補掛到領域類別 [{Label}]。", section.Key, label.DisplayName);
        }

        return section;
    }

    /// <inheritdoc />
    public async Task SyncFunctionMenuAsync(Guid controllerMetadataId, CancellationToken cancellationToken = default)
    {
        try
        {
            var meta = await _dbContext.Set<ControllerMetadata>()
                .AsNoTracking()
                .FirstOrDefaultAsync(m => m.Id == controllerMetadataId, cancellationToken)
                .ConfigureAwait(false);

            if (meta is null)
            {
                _logger.LogWarning("單一功能選單同步失敗，找不到功能中繼資料 {Id}。", controllerMetadataId);
                return;
            }

            var menuItems = await _dbContext.Set<MenuItem>().ToListAsync(cancellationToken).ConfigureAwait(false);

            string moduleName = string.IsNullOrWhiteSpace(meta.ModuleName) ? "System" : meta.ModuleName;
            string controllerName = meta.ControllerName;
            string fallbackKey = $"PAG_{controllerName.ToUpperInvariant()}_{meta.ActionName.ToUpperInvariant()}";
            string pageKey = string.IsNullOrWhiteSpace(meta.PermissionKey) ? fallbackKey : meta.PermissionKey;

            // 1. 先找「由此功能產生」的頁面節點（以 ControllerId 識別，最可靠）
            var pageNode = menuItems.FirstOrDefault(m => m.Type == MenuType.Page && m.ControllerId == meta.Id);

            // 2. 找不到時以 Key 查找；多個功能可能共用同一權限鍵時，避免非選單功能誤認領頁面節點
            if (pageNode == null)
            {
                var byKey = menuItems.FirstOrDefault(m => m.Key == pageKey);
                if (byKey != null && (byKey.ControllerId == meta.Id || (byKey.ControllerId == null && meta.IsMenu)))
                {
                    pageNode = byKey;
                }
                else if (byKey != null)
                {
                    pageKey = fallbackKey;
                    pageNode = menuItems.FirstOrDefault(m => m.Key == pageKey);
                }
            }

            bool isModified = false;

            if (meta.IsMenu)
            {
                // 1. Label(領域類別) → Section(模組)
                var sectionNode = EnsureModuleSection(
                    menuItems,
                    moduleName,
                    meta.ModuleTitle,
                    meta.ModuleDomain,
                    meta.ModuleDomainOrder,
                    meta.ModuleIcon,
                    meta.ModuleOrder,
                    ref isModified);

                // 2. Group
                string groupKey = $"GRP_{moduleName.ToUpperInvariant()}_{controllerName.ToUpperInvariant()}";
                var groupNode = menuItems.FirstOrDefault(m => m.Key == groupKey);
                if (groupNode == null)
                {
                    groupNode = new MenuItem
                    {
                        Id = Guid.NewGuid(),
                        ParentId = sectionNode.Id,
                        Key = groupKey,
                        DisplayName = string.IsNullOrWhiteSpace(meta.ControllerTitle) ? controllerName : meta.ControllerTitle,
                        Icon = string.IsNullOrWhiteSpace(meta.ControllerIcon) ? "fa-solid fa-layer-group" : meta.ControllerIcon,
                        DisplayOrder = meta.ControllerOrder,
                        Type = MenuType.Group,
                        ModuleName = moduleName,
                        IsActive = true,
                        IsVisible = true,
                        IsCustomized = false
                    };
                    _dbContext.Set<MenuItem>().Add(groupNode);
                    menuItems.Add(groupNode);
                    isModified = true;
                }
                else
                {
                    if (!groupNode.IsVisible)
                    {
                        TrySetProperty(groupNode, nameof(MenuItem.IsVisible), false, true, v => groupNode.IsVisible = v, _overwriteStrategy, ref isModified);
                    }

                    if (!groupNode.IsActive)
                    {
                        TrySetProperty(groupNode, nameof(MenuItem.IsActive), false, true, v => groupNode.IsActive = v, _overwriteStrategy, ref isModified);
                    }
                }

                // 3. Page
                if (pageNode == null)
                {
                    string defaultRoute = !string.IsNullOrWhiteSpace(meta.Path)
                        ? meta.Path
                        : $"/{moduleName.ToLowerInvariant()}/{controllerName.Replace("Controller", "", StringComparison.OrdinalIgnoreCase).ToLowerInvariant()}";

                    pageNode = new MenuItem
                    {
                        Id = Guid.NewGuid(),
                        ControllerId = meta.Id,
                        ParentId = groupNode.Id,
                        Key = pageKey,
                        DisplayName = string.IsNullOrWhiteSpace(meta.DisplayName) ? meta.ActionName : meta.DisplayName,
                        Icon = string.IsNullOrWhiteSpace(meta.Icon) ? "fa-solid fa-file" : meta.Icon,
                        Route = defaultRoute,
                        DisplayOrder = meta.DisplayOrder,
                        Type = MenuType.Page,
                        ModuleName = moduleName,
                        PermissionKey = meta.PermissionKey,
                        IsActive = true,
                        IsVisible = true,
                        IsCustomized = false
                    };
                    _dbContext.Set<MenuItem>().Add(pageNode);
                    isModified = true;
                    _logger.LogInformation("功能 [{Action}] 已加入選單，頁面節點 [{Key}]。", meta.ActionName, pageKey);
                }
                else
                {
                    if (!pageNode.IsVisible &&
                        TrySetProperty(pageNode, nameof(MenuItem.IsVisible), false, true, v => pageNode.IsVisible = v, _overwriteStrategy, ref isModified))
                    {
                        _logger.LogInformation("功能 [{Action}] 的選單頁面節點 [{Key}] 已恢復顯示。", meta.ActionName, pageKey);
                    }

                    if (!pageNode.IsActive)
                    {
                        TrySetProperty(pageNode, nameof(MenuItem.IsActive), false, true, v => pageNode.IsActive = v, _overwriteStrategy, ref isModified);
                    }
                }

                // 共用同一權限鍵、但已不是選單入口的功能所遺留的頁面節點：受自訂策略保護下隱藏
                if (!string.IsNullOrWhiteSpace(meta.PermissionKey))
                {
                    var nonMenuIds = (await _dbContext.Set<ControllerMetadata>()
                            .AsNoTracking()
                            .Where(m => !m.IsMenu && m.PermissionKey == meta.PermissionKey)
                            .Select(m => m.Id)
                            .ToListAsync(cancellationToken)
                            .ConfigureAwait(false))
                        .ToHashSet();

                    foreach (var stale in menuItems.Where(m =>
                                 m.Type == MenuType.Page && m.IsVisible && m.Id != pageNode.Id &&
                                 m.ControllerId.HasValue && m.ControllerId != meta.Id &&
                                 nonMenuIds.Contains(m.ControllerId.Value)).ToList())
                    {
                        if (TrySetProperty(stale, nameof(MenuItem.IsVisible), true, false, v => stale.IsVisible = v, _overwriteStrategy, ref isModified))
                        {
                            _logger.LogInformation("選單頁面節點 [{Key}] 的功能已不是選單入口，已隱藏。", stale.Key);
                        }
                    }
                }
            }
            else if (pageNode is { Type: MenuType.Page, IsVisible: true } && pageNode.ControllerId == meta.Id)
            {
                if (TrySetProperty(pageNode, nameof(MenuItem.IsVisible), true, false, v => pageNode.IsVisible = v, _overwriteStrategy, ref isModified))
                {
                    _logger.LogInformation("功能 [{Action}] 已移出選單，頁面節點 [{Key}] 已隱藏。", meta.ActionName, pageKey);
                }

                if (pageNode.ParentId.HasValue)
                {
                    var parentId = pageNode.ParentId.Value;
                    var group = menuItems.FirstOrDefault(m => m.Id == parentId);
                    if (group is { Type: MenuType.Group, IsVisible: true } &&
                        group.Key.StartsWith("GRP_", StringComparison.Ordinal) &&
                        !menuItems.Any(m => m.ParentId == parentId && m.IsVisible))
                    {
                        TrySetProperty(group, nameof(MenuItem.IsVisible), true, false, v => group.IsVisible = v, _overwriteStrategy, ref isModified);
                    }
                }
            }

            if (isModified)
            {
                await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "執行單一功能選單同步時發生未預期例外。功能識別碼: {Id}", controllerMetadataId);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task SyncControllerMenuAsync(
        string moduleName,
        string controllerName,
        bool isMenu,
        string? title,
        string? icon,
        int order,
        CancellationToken cancellationToken = default)
    {
        try
        {
            string module = string.IsNullOrWhiteSpace(moduleName) ? "System" : moduleName;
            string groupKey = $"GRP_{module.ToUpperInvariant()}_{controllerName.ToUpperInvariant()}";

            var menuItems = await _dbContext.Set<MenuItem>().ToListAsync(cancellationToken).ConfigureAwait(false);
            var groupNode = menuItems.FirstOrDefault(m => m.Key == groupKey);
            bool isModified = false;

            if (isMenu)
            {
                var sample = await _dbContext.Set<ControllerMetadata>()
                    .AsNoTracking()
                    .FirstOrDefaultAsync(m => m.ModuleName == moduleName && m.ControllerName == controllerName, cancellationToken)
                    .ConfigureAwait(false);

                if (sample is null)
                {
                    _logger.LogWarning("Controller 選單同步失敗，找不到中繼資料 {Module}/{Controller}。", moduleName, controllerName);
                    return;
                }

                var sectionNode = EnsureModuleSection(
                    menuItems,
                    module,
                    sample.ModuleTitle,
                    sample.ModuleDomain,
                    sample.ModuleDomainOrder,
                    sample.ModuleIcon,
                    sample.ModuleOrder,
                    ref isModified);

                string displayName = string.IsNullOrWhiteSpace(title) ? controllerName : title;
                string groupIcon = string.IsNullOrWhiteSpace(icon) ? "fa-solid fa-layer-group" : icon;

                if (groupNode == null)
                {
                    groupNode = new MenuItem
                    {
                        Id = Guid.NewGuid(),
                        ParentId = sectionNode.Id,
                        Key = groupKey,
                        DisplayName = displayName,
                        Icon = groupIcon,
                        DisplayOrder = order,
                        Type = MenuType.Group,
                        ModuleName = module,
                        IsActive = true,
                        IsVisible = true,
                        IsCustomized = false
                    };
                    _dbContext.Set<MenuItem>().Add(groupNode);
                    isModified = true;
                    _logger.LogInformation("Controller [{Controller}] 已加入選單，群組節點 [{Key}]。", controllerName, groupKey);
                }
                else
                {
                    if (!groupNode.IsVisible)
                    {
                        TrySetProperty(groupNode, nameof(MenuItem.IsVisible), false, true, v => groupNode.IsVisible = v, _overwriteStrategy, ref isModified);
                    }

                    if (!groupNode.IsActive)
                    {
                        TrySetProperty(groupNode, nameof(MenuItem.IsActive), false, true, v => groupNode.IsActive = v, _overwriteStrategy, ref isModified);
                    }

                    TrySetProperty(groupNode, nameof(MenuItem.DisplayName), groupNode.DisplayName, displayName, v => groupNode.DisplayName = v, _overwriteStrategy, ref isModified);
                    TrySetProperty(groupNode, nameof(MenuItem.Icon), groupNode.Icon, groupIcon, v => groupNode.Icon = v, _overwriteStrategy, ref isModified);
                    TrySetProperty(groupNode, nameof(MenuItem.DisplayOrder), groupNode.DisplayOrder, order, v => groupNode.DisplayOrder = v, _overwriteStrategy, ref isModified);
                }
            }
            else if (groupNode is { Type: MenuType.Group, IsVisible: true } &&
                     !menuItems.Any(m => m.ParentId == groupNode.Id && m.IsVisible))
            {
                if (TrySetProperty(groupNode, nameof(MenuItem.IsVisible), true, false, v => groupNode.IsVisible = v, _overwriteStrategy, ref isModified))
                {
                    _logger.LogInformation("Controller [{Controller}] 已移出選單，群組節點 [{Key}] 已隱藏。", controllerName, groupKey);
                }
            }

            if (isModified)
            {
                await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "執行 Controller 選單同步時發生未預期例外。Controller: {Module}/{Controller}", moduleName, controllerName);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task SeedAndSyncMenusAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var controllerMetadatas = await _dbContext.Set<ControllerMetadata>()
                .AsNoTracking()
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var permissionMetadatas = await _dbContext.Set<PermissionMetadata>()
                .AsNoTracking()
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var menuTargets = controllerMetadatas
                .Where(m => m.IsMenu)
                .ToList();

            if (!menuTargets.Any())
            {
                _logger.LogInformation("未偵測到任何標記為 IsMenu = true 的 API 節點，跳過選單同步。");
                await SyncMenuControllersAsync(controllerMetadatas, cancellationToken).ConfigureAwait(false);
                return;
            }

            var existingMenuItems = await _dbContext.Set<MenuItem>().ToListAsync(cancellationToken).ConfigureAwait(false);
            bool isModified = false;

            var processedPageKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var vacatedGroupIds = new HashSet<Guid>();
            var menuPageKeys = menuTargets.ToDictionary(m => m.Id, m => m.PermissionKey);

            var domainOrders = menuTargets
                .Where(m => !string.IsNullOrWhiteSpace(m.ModuleDomain))
                .GroupBy(m => m.ModuleDomain!.Trim())
                .ToDictionary(g => g.Key, g => g.Min(m => m.ModuleDomainOrder));

            var moduleGroups = menuTargets.GroupBy(m => string.IsNullOrWhiteSpace(m.ModuleName) ? "System" : m.ModuleName);

            foreach (var moduleGroup in moduleGroups)
            {
                string moduleName = moduleGroup.Key;

                string? domain = moduleGroup.Select(m => m.ModuleDomain).FirstOrDefault(d => !string.IsNullOrWhiteSpace(d))?.Trim();
                int domainOrder = domain != null && domainOrders.TryGetValue(domain, out var dOrder) ? dOrder : 0;
                var sectionNode = EnsureModuleSection(
                    existingMenuItems,
                    moduleName,
                    moduleGroup.Select(m => m.ModuleTitle).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t)),
                    domain,
                    domainOrder,
                    moduleGroup.Select(m => m.ModuleIcon).FirstOrDefault(i => !string.IsNullOrWhiteSpace(i)),
                    moduleGroup.Min(m => m.ModuleOrder),
                    ref isModified);

                var controllerGroups = moduleGroup.GroupBy(m => m.ControllerName);

                foreach (var ctrlGroup in controllerGroups)
                {
                    string controllerName = ctrlGroup.Key;
                    string groupKey = $"GRP_{moduleName.ToUpperInvariant()}_{controllerName.ToUpperInvariant()}";

                    var groupNode = existingMenuItems.FirstOrDefault(m => m.Key == groupKey);
                    if (groupNode == null)
                    {
                        var sampleMeta = ctrlGroup.First();
                        groupNode = new MenuItem
                        {
                            Id = Guid.NewGuid(),
                            ParentId = sectionNode.Id,
                            Key = groupKey,
                            DisplayName = string.IsNullOrWhiteSpace(sampleMeta.ControllerTitle) ? controllerName : sampleMeta.ControllerTitle,
                            Icon = string.IsNullOrWhiteSpace(sampleMeta.ControllerIcon) ? "fa-solid fa-layer-group" : sampleMeta.ControllerIcon,
                            DisplayOrder = sampleMeta.ControllerOrder,
                            Type = MenuType.Group,
                            ModuleName = moduleName,
                            IsActive = true,
                            IsVisible = true,
                            IsCustomized = false
                        };
                        _dbContext.Set<MenuItem>().Add(groupNode);
                        existingMenuItems.Add(groupNode);
                        isModified = true;
                    }

                    foreach (var meta in ctrlGroup)
                    {
                        string pageKey = string.IsNullOrWhiteSpace(meta.PermissionKey)
                            ? $"PAG_{controllerName.ToUpperInvariant()}_{meta.ActionName.ToUpperInvariant()}"
                            : meta.PermissionKey;

                        var pageNode = existingMenuItems.FirstOrDefault(m => m.Key == pageKey);
                        if (pageNode == null)
                        {
                            string defaultRoute = !string.IsNullOrWhiteSpace(meta.Path)
                                ? meta.Path
                                : $"/{moduleName.ToLowerInvariant()}/{controllerName.Replace("Controller", "", StringComparison.OrdinalIgnoreCase).ToLowerInvariant()}";

                            pageNode = new MenuItem
                            {
                                Id = Guid.NewGuid(),
                                ControllerId = meta.Id,
                                ParentId = groupNode.Id,
                                Key = pageKey,
                                DisplayName = string.IsNullOrWhiteSpace(meta.DisplayName) ? meta.ActionName : meta.DisplayName,
                                Icon = string.IsNullOrWhiteSpace(meta.Icon) ? "fa-solid fa-file" : meta.Icon,
                                Route = defaultRoute,
                                DisplayOrder = meta.DisplayOrder,
                                Type = MenuType.Page,
                                ModuleName = moduleName,
                                PermissionKey = meta.PermissionKey,
                                IsActive = true,
                                IsVisible = true,
                                IsCustomized = false
                            };
                            _dbContext.Set<MenuItem>().Add(pageNode);
                            existingMenuItems.Add(pageNode);
                            isModified = true;
                        }
                        else if (pageNode.ParentId != groupNode.Id &&
                                 !(pageNode.ControllerId.HasValue &&
                                   menuPageKeys.TryGetValue(pageNode.ControllerId.Value, out var ownerKey) &&
                                   string.Equals(ownerKey, pageKey, StringComparison.OrdinalIgnoreCase)) &&
                                 _overwriteStrategy.CanOverwriteField(pageNode, nameof(MenuItem.ParentId)) &&
                                 processedPageKeys.Add(pageKey))
                        {
                            if (pageNode.ParentId.HasValue)
                            {
                                vacatedGroupIds.Add(pageNode.ParentId.Value);
                            }

                            pageNode.ParentId = groupNode.Id;
                            pageNode.ControllerId = meta.Id;
                            TrySetProperty(pageNode, nameof(MenuItem.DisplayOrder), pageNode.DisplayOrder, meta.DisplayOrder, v => pageNode.DisplayOrder = v, _overwriteStrategy, ref isModified);
                            if (!string.IsNullOrWhiteSpace(meta.Path))
                            {
                                TrySetProperty(pageNode, nameof(MenuItem.Route), pageNode.Route, meta.Path, v => pageNode.Route = v, _overwriteStrategy, ref isModified);
                            }
                            if (!string.IsNullOrWhiteSpace(meta.DisplayName))
                            {
                                TrySetProperty(pageNode, nameof(MenuItem.DisplayName), pageNode.DisplayName, meta.DisplayName, v => pageNode.DisplayName = v, _overwriteStrategy, ref isModified);
                            }
                            if (!string.IsNullOrWhiteSpace(meta.Icon))
                            {
                                TrySetProperty(pageNode, nameof(MenuItem.Icon), pageNode.Icon, meta.Icon, v => pageNode.Icon = v, _overwriteStrategy, ref isModified);
                            }

                            isModified = true;
                            _logger.LogInformation("選單頁面 [{Key}] 已搬移至群組 [{Group}]。", pageKey, groupNode.DisplayName);
                            continue;
                        }
                        else if (!string.IsNullOrWhiteSpace(meta.Path) &&
                                 !string.Equals(pageNode.Route, meta.Path, StringComparison.OrdinalIgnoreCase))
                        {
                            if (TrySetProperty(pageNode, nameof(MenuItem.Route), pageNode.Route, meta.Path, v => pageNode.Route = v, _overwriteStrategy, ref isModified))
                            {
                                _logger.LogInformation("選單頁面 [{Key}] 路由由 {Old} 更新為 {New}。", pageKey, pageNode.Route, meta.Path);
                                if (!string.IsNullOrWhiteSpace(meta.DisplayName))
                                {
                                    TrySetProperty(pageNode, nameof(MenuItem.DisplayName), pageNode.DisplayName, meta.DisplayName, v => pageNode.DisplayName = v, _overwriteStrategy, ref isModified);
                                }
                                if (!string.IsNullOrWhiteSpace(meta.Icon))
                                {
                                    TrySetProperty(pageNode, nameof(MenuItem.Icon), pageNode.Icon, meta.Icon, v => pageNode.Icon = v, _overwriteStrategy, ref isModified);
                                }
                                pageNode.ControllerId = meta.Id;
                            }
                        }

                        processedPageKeys.Add(pageKey);
                    }
                }
            }

            var nonMenuControllerIds = controllerMetadatas.Where(m => !m.IsMenu).Select(m => m.Id).ToHashSet();

            foreach (var stale in existingMenuItems.Where(m => m.Type == MenuType.Page && m.ControllerId.HasValue && m.IsVisible &&
                                                              !processedPageKeys.Contains(m.Key) &&
                                                              nonMenuControllerIds.Contains(m.ControllerId!.Value)).ToList())
            {
                if (TrySetProperty(stale, nameof(MenuItem.IsVisible), true, false, v => stale.IsVisible = v, _overwriteStrategy, ref isModified))
                {
                    if (stale.ParentId.HasValue)
                    {
                        vacatedGroupIds.Add(stale.ParentId.Value);
                    }
                    _logger.LogInformation("選單頁面 [{Key}] 已不再是選單入口，已隱藏。", stale.Key);
                }
            }

            foreach (var groupId in vacatedGroupIds)
            {
                var group = existingMenuItems.FirstOrDefault(m => m.Id == groupId);
                if (group is { Type: MenuType.Group, IsVisible: true } &&
                    group.Key.StartsWith("GRP_", StringComparison.Ordinal) &&
                    !existingMenuItems.Any(m => m.ParentId == groupId && m.IsVisible))
                {
                    TrySetProperty(group, nameof(MenuItem.IsVisible), true, false, v => group.IsVisible = v, _overwriteStrategy, ref isModified);
                }
            }

            if (isModified)
            {
                await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                _logger.LogInformation("動態選單樹狀結構 (Label -> Section -> Group -> Page) 種子同步完成。");
            }

            foreach (var customized in menuTargets.Where(m => m.IsCustomized))
            {
                await SyncFunctionMenuAsync(customized.Id, cancellationToken).ConfigureAwait(false);
            }

            await SyncMenuControllersAsync(controllerMetadatas, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "執行動態選單 SeedAndSyncMenusAsync 時發生未預期例外。");
            throw;
        }
    }

    /// <summary>
    /// 管理者於「系統功能管理」設為選單群組（FunctionGroupOverride.IsMenu）的 Controller：
    /// 啟動同步 / 選單重建後逐一補建群組節點，避免重建後遺失[cite: 3, 10]。
    /// </summary>
    private async Task SyncMenuControllersAsync(List<ControllerMetadata> controllerMetadatas, CancellationToken cancellationToken)
    {
        var menuOverrides = await _dbContext.Set<FunctionGroupOverride>()
            .AsNoTracking()
            .Where(o => o.Level == FunctionGroupLevel.Controller && o.IsMenu)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var o in menuOverrides)
        {
            var sample = controllerMetadatas.FirstOrDefault(m => m.ModuleName == o.ModuleName && m.ControllerName == o.ControllerName);
            if (sample is null)
            {
                continue;
            }

            await SyncControllerMenuAsync(
                o.ModuleName,
                o.ControllerName,
                true,
                o.Title ?? sample.ControllerTitle,
                o.Icon ?? sample.ControllerIcon,
                o.DisplayOrder ?? sample.ControllerOrder,
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<string?> RebuildMenusAsync(CancellationToken cancellationToken = default)
    {
        string? backupPath = null;

        var strategy = _dbContext.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            var existing = await _dbContext.Set<MenuItem>().ToListAsync(cancellationToken).ConfigureAwait(false);
            if (existing.Count > 0)
            {
                backupPath = await WriteBackupAsync(existing, cancellationToken).ConfigureAwait(false);
                _logger.LogWarning("選單重建：已備份 {Count} 個選單節點至 {Path}，即將刪除全部節點。", existing.Count, backupPath);
            }

            var remaining = existing.ToList();
            while (remaining.Count > 0)
            {
                var parentIds = remaining.Where(m => m.ParentId.HasValue).Select(m => m.ParentId!.Value).ToHashSet();
                var leaves = remaining.Where(m => !parentIds.Contains(m.Id)).ToList();
                if (leaves.Count == 0)
                {
                    leaves = remaining.ToList();
                }

                _dbContext.Set<MenuItem>().RemoveRange(leaves);
                await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                remaining = remaining.Except(leaves).ToList();
            }

            await SeedAndSyncMenusAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }).ConfigureAwait(false);

        return backupPath;
    }

    private async Task<string> WriteBackupAsync(List<MenuItem> items, CancellationToken cancellationToken)
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "MenuBackups");
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory, $"menuitems-{_timeProvider.GetUtcNow():yyyyMMddHHmmss}.json");

        var rows = items
            .OrderBy(m => m.ParentId.HasValue ? 1 : 0)
            .ThenBy(m => m.DisplayOrder)
            .Select(m => new
            {
                m.Id,
                m.ParentId,
                m.ControllerId,
                m.Key,
                m.DisplayName,
                m.Icon,
                m.Route,
                m.Component,
                m.DisplayOrder,
                Type = m.Type.ToString(),
                m.ModuleName,
                m.PermissionKey,
                m.IsActive,
                m.IsVisible,
                m.IsCustomized,
                m.CustomizedFields
            });

        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(rows, options), new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        return file;
    }
}