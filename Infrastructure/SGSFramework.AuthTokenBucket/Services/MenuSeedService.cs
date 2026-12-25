using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.AuthTokenBucket.Configurations;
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
/// 群組只有一頁或與模組同名時省略群組，頁面直接掛在 Section 之下（<see cref="SeedMenuOptions.FlattenSinglePageGroups"/>）。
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
    private readonly bool _flattenGroups;

    public MenuSeedService(
        TDbContext dbContext,
        ILogger<MenuSeedService<TDbContext>> logger,
        TimeProvider? timeProvider = null,
        IMenuSyncOverwriteStrategy? overwriteStrategy = null,
        IOptions<SeedMenuOptions>? options = null)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _overwriteStrategy = overwriteStrategy ?? new DefaultMenuSyncOverwriteStrategy();
        _flattenGroups = (options?.Value ?? new SeedMenuOptions()).FlattenSinglePageGroups;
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
    /// 以程式碼宣告的路徑更新頁面路由。[Function] 的 Path 為 Blazor 頁面路徑，因此寫入 <see cref="MenuItem.BlazorRoute"/>；
    /// <see cref="MenuItem.Route"/> 供 Vue 使用，只有空白或原本就與 Blazor 路由相同時才跟著更新，避免蓋掉 Vue 路由。
    /// </summary>
    /// <returns>Blazor 路由是否已變更</returns>
    private bool SyncPageRoute(MenuItem page, string? declaredPath, ref bool isModified)
    {
        if (string.IsNullOrWhiteSpace(declaredPath)) return false;

        string path = declaredPath.Trim();
        bool routeFollows = string.IsNullOrWhiteSpace(page.Route) ||
                            string.Equals(page.Route, page.BlazorRoute, StringComparison.OrdinalIgnoreCase);

        if (string.Equals(page.BlazorRoute, path, StringComparison.OrdinalIgnoreCase) ||
            !TrySetProperty(page, nameof(MenuItem.BlazorRoute), page.BlazorRoute, path, v => page.BlazorRoute = v, _overwriteStrategy, ref isModified))
        {
            return false;
        }

        if (routeFollows)
        {
            TrySetProperty(page, nameof(MenuItem.Route), page.Route, path, v => page.Route = v, _overwriteStrategy, ref isModified);
        }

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

    /// <summary>確保 Controller 的群組節點存在</summary>
    private MenuItem EnsureGroup(List<MenuItem> items, MenuItem section, string moduleName, ControllerMetadata sample, ref bool isModified)
    {
        string groupKey = MenuPlacementRules.GroupKey(moduleName, sample.ControllerName);
        var group = items.FirstOrDefault(m => m.Key == groupKey);
        if (group is not null) return group;

        group = new MenuItem
        {
            Id = Guid.NewGuid(),
            ParentId = section.Id,
            Key = groupKey,
            DisplayName = string.IsNullOrWhiteSpace(sample.ControllerTitle) ? sample.ControllerName : sample.ControllerTitle,
            Icon = string.IsNullOrWhiteSpace(sample.ControllerIcon) ? "fa-solid fa-layer-group" : sample.ControllerIcon,
            DisplayOrder = sample.ControllerOrder,
            Type = MenuType.Group,
            ModuleName = moduleName,
            IsActive = true,
            IsVisible = true,
            IsCustomized = false
        };
        _dbContext.Set<MenuItem>().Add(group);
        items.Add(group);
        isModified = true;
        return group;
    }

    /// <summary>
    /// 決定 Controller 的頁面應掛在群組或模組之下，並搬移仍位於自動位置的既有頁面：
    /// <list type="bullet">
    /// <item>不需群組：頁面由自動群組移至群組的上層，空群組隱藏</item>
    /// <item>需要群組（新增第二頁、管理者指定）：先前省略群組的頁面移回群組</item>
    /// </list>
    /// 管理者調整過的群組（已自訂、已隱藏、含其他 Controller 的頁面）與已自訂上層的頁面一律維持現狀。
    /// </summary>
    /// <param name="pages">此 Controller 的選單功能（IsMenu = true）</param>
    /// <param name="sample">提供群組名稱、圖示與排序的功能</param>
    /// <param name="retiredEntryIds">此 Controller 不作為選單入口的功能識別碼</param>
    /// <param name="forceGroup">是否強制保留群組</param>
    /// <returns>此 Controller 頁面的上層節點</returns>
    private MenuItem PlaceControllerPages(
        List<MenuItem> items,
        MenuItem section,
        string moduleName,
        ControllerMetadata sample,
        IReadOnlyCollection<ControllerMetadata> pages,
        IReadOnlySet<Guid> retiredEntryIds,
        bool forceGroup,
        ref bool isModified)
    {
        string groupKey = MenuPlacementRules.GroupKey(moduleName, sample.ControllerName);
        var group = items.FirstOrDefault(m => m.Key == groupKey);
        var pageKeys = MenuPlacementRules.OrderedPageKeys(pages);
        var pageIds = pages.Select(p => p.Id).ToHashSet();

        // 功能不再是選單入口、改由同權限鍵的另一功能代表同一頁時，頁面改綁定至該功能（位置與名稱不變）
        foreach (var page in pages)
        {
            var node = items.FirstOrDefault(m => m.Type == MenuType.Page && m.Key == MenuPlacementRules.PageKey(page));
            if (node?.ControllerId is { } ownerId && !pageIds.Contains(ownerId) && retiredEntryIds.Contains(ownerId) &&
                !(node.IsCustomized && string.IsNullOrWhiteSpace(node.CustomizedFields)))
            {
                node.ControllerId = page.Id;
                isModified = true;
            }
        }

        bool IsOwnPage(MenuItem m) => m.Type == MenuType.Page &&
            (m.ControllerId is { } id ? pageIds.Contains(id) : pageKeys.Contains(m.Key, StringComparer.OrdinalIgnoreCase));

        bool groupVisible = group is { IsVisible: true, IsActive: true };
        var children = group is null ? [] : items.Where(m => m.ParentId == group.Id).ToList();
        bool groupMaintained = group is not null &&
            (group.IsCustomized ||
             (!groupVisible && children.Any(m => m.IsVisible)) ||
             children.Any(m => IsOwnPage(m) ? !_overwriteStrategy.CanOverwriteField(m, nameof(MenuItem.ParentId)) : m.IsVisible));

        if (!forceGroup && _flattenGroups && !groupMaintained && !MenuPlacementRules.RequiresGroup(pages))
        {
            if (group is null) return section;

            // 沿用群組目前的上層與排序，管理者搬移過的位置不變
            var parent = items.FirstOrDefault(m => m.Id == group.ParentId) ?? section;
            foreach (var page in children.Where(IsOwnPage))
            {
                page.ParentId = parent.Id;
                TrySetProperty(page, nameof(MenuItem.DisplayOrder), page.DisplayOrder, FlattenedOrder(group.DisplayOrder, pageKeys, page.Key),
                    v => page.DisplayOrder = v, _overwriteStrategy, ref isModified);
                isModified = true;
                _logger.LogInformation("選單群組 [{Group}] 不需獨立層級，頁面 [{Key}] 已移至 [{Parent}]。", group.DisplayName, page.Key, parent.DisplayName);
            }

            if (groupVisible && !items.Any(m => m.ParentId == group.Id && m.IsVisible))
            {
                TrySetProperty(group, nameof(MenuItem.IsVisible), true, false, v => group.IsVisible = v, _overwriteStrategy, ref isModified);
            }

            return parent;
        }

        // 只有「群組先前被省略」才移回頁面；群組仍顯示中代表頁面位置由管理者決定
        bool wasFlattened = group is null || (!group.IsVisible && !group.IsCustomized && !children.Any(m => m.IsVisible));
        bool hasNewPage = pageKeys.Any(key => items.FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase)) is not { } node ||
                                              (!node.IsVisible && _overwriteStrategy.CanOverwriteField(node, nameof(MenuItem.IsVisible))));
        group = EnsureGroup(items, section, moduleName, sample, ref isModified);
        if (!wasFlattened || !(forceGroup || (_flattenGroups && hasNewPage))) return group;

        TrySetProperty(group, nameof(MenuItem.IsVisible), group.IsVisible, true, v => group.IsVisible = v, _overwriteStrategy, ref isModified);
        foreach (var page in items.Where(m => m.ParentId == group.ParentId && IsOwnPage(m) &&
                                              _overwriteStrategy.CanOverwriteField(m, nameof(MenuItem.ParentId))).ToList())
        {
            page.ParentId = group.Id;
            var meta = pages.FirstOrDefault(p => p.Id == page.ControllerId) ??
                       pages.First(p => string.Equals(MenuPlacementRules.PageKey(p), page.Key, StringComparison.OrdinalIgnoreCase));
            TrySetProperty(page, nameof(MenuItem.DisplayOrder), page.DisplayOrder, meta.DisplayOrder, v => page.DisplayOrder = v, _overwriteStrategy, ref isModified);
            isModified = true;
            _logger.LogInformation("選單頁面 [{Key}] 已移回群組 [{Group}]。", page.Key, group.DisplayName);
        }

        return group;
    }

    /// <summary>
    /// 放棄本次新建、但沒有任何子節點的標題 / 區塊 / 群組：頁面都已移到別處時，
    /// 管理者刪除的空節點不應因同步而重新出現。
    /// </summary>
    private void DiscardEmptyNewContainers()
    {
        var nodes = _dbContext.Set<MenuItem>().Local;
        while (nodes.FirstOrDefault(m => m.Type != MenuType.Page && _dbContext.Entry(m).State == EntityState.Added &&
                                         !nodes.Any(c => c.ParentId == m.Id)) is { } empty)
        {
            _dbContext.Entry(empty).State = EntityState.Detached;
        }
    }

    /// <summary>省略群組後的頁面排序：以群組排序為基準，同一 Controller 的多個頁面依序遞增</summary>
    private static int FlattenedOrder(int groupOrder, IReadOnlyList<string> pageKeys, string pageKey)
    {
        for (int i = 0; i < pageKeys.Count; i++)
        {
            if (string.Equals(pageKeys[i], pageKey, StringComparison.OrdinalIgnoreCase)) return groupOrder + i;
        }

        return groupOrder + pageKeys.Count;
    }

    /// <summary>頁面的預設排序：掛在群組之下時取自 [Function]，省略群組時取自 [ControllerTitle]</summary>
    private static int DefaultPageOrder(MenuItem parent, ControllerMetadata meta, string pageKey, IReadOnlyCollection<ControllerMetadata> pages) =>
        parent.Type == MenuType.Group
            ? meta.DisplayOrder
            : FlattenedOrder(meta.ControllerOrder, MenuPlacementRules.OrderedPageKeys(pages), pageKey);

    /// <summary>載入 Controller 的選單功能與是否由管理者指定為群組，供單一功能 / Controller 同步使用</summary>
    private async Task<(List<ControllerMetadata> Pages, HashSet<Guid> RetiredEntryIds, bool ForceGroup)> LoadControllerMenuAsync(
        string moduleName, string controllerName, CancellationToken cancellationToken)
    {
        var functions = await _dbContext.Set<ControllerMetadata>()
            .AsNoTracking()
            .Where(m => m.ModuleName == moduleName && m.ControllerName == controllerName)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        bool forceGroup = await _dbContext.Set<FunctionGroupOverride>()
            .AsNoTracking()
            .AnyAsync(o => o.Level == FunctionGroupLevel.Controller && o.IsMenu && o.ModuleName == moduleName && o.ControllerName == controllerName, cancellationToken)
            .ConfigureAwait(false);

        return (functions.Where(m => m.IsMenu).ToList(), functions.Where(m => !m.IsMenu).Select(m => m.Id).ToHashSet(), forceGroup);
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
            string fallbackKey = MenuPlacementRules.FallbackPageKey(meta);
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
            var (controllerPages, retiredEntryIds, forceGroup) = await LoadControllerMenuAsync(meta.ModuleName, controllerName, cancellationToken).ConfigureAwait(false);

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

                // 2. Group（只有一頁或與模組同名時省略，上層即為 Section）
                var parentNode = PlaceControllerPages(menuItems, sectionNode, moduleName, meta, controllerPages, retiredEntryIds, forceGroup, ref isModified);
                if (parentNode is { Type: MenuType.Group } groupNode)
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
                        ParentId = parentNode.Id,
                        Key = pageKey,
                        DisplayName = string.IsNullOrWhiteSpace(meta.DisplayName) ? meta.ActionName : meta.DisplayName,
                        Icon = string.IsNullOrWhiteSpace(meta.Icon) ? "fa-solid fa-file" : meta.Icon,
                        Route = defaultRoute,
                        BlazorRoute = defaultRoute,
                        DisplayOrder = DefaultPageOrder(parentNode, meta, pageKey, controllerPages),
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
                        group.Key.StartsWith(MenuPlacementRules.GroupKeyPrefix, StringComparison.Ordinal) &&
                        !menuItems.Any(m => m.ParentId == parentId && m.IsVisible))
                    {
                        TrySetProperty(group, nameof(MenuItem.IsVisible), true, false, v => group.IsVisible = v, _overwriteStrategy, ref isModified);
                    }
                }

                // 移出後群組可能只剩一頁
                if (controllerPages.Count > 0 && menuItems.FirstOrDefault(m => m.Key == $"SEC_{moduleName.ToUpperInvariant()}") is { } section)
                {
                    PlaceControllerPages(menuItems, section, moduleName, meta, controllerPages, retiredEntryIds, forceGroup, ref isModified);
                }
            }

            if (isModified)
            {
                DiscardEmptyNewContainers();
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
            string groupKey = MenuPlacementRules.GroupKey(module, controllerName);

            var menuItems = await _dbContext.Set<MenuItem>().ToListAsync(cancellationToken).ConfigureAwait(false);
            var groupNode = menuItems.FirstOrDefault(m => m.Key == groupKey);
            bool isModified = false;
            var (controllerPages, retiredEntryIds, _) = await LoadControllerMenuAsync(moduleName, controllerName, cancellationToken).ConfigureAwait(false);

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

                groupNode = PlaceControllerPages(menuItems, sectionNode, module, sample, controllerPages, retiredEntryIds, forceGroup: true, ref isModified);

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
            else if (groupNode is { Type: MenuType.Group, IsVisible: true } &&
                     !menuItems.Any(m => m.ParentId == groupNode.Id && m.IsVisible))
            {
                if (TrySetProperty(groupNode, nameof(MenuItem.IsVisible), true, false, v => groupNode.IsVisible = v, _overwriteStrategy, ref isModified))
                {
                    _logger.LogInformation("Controller [{Controller}] 已移出選單，群組節點 [{Key}] 已隱藏。", controllerName, groupKey);
                }
            }
            else if (groupNode is not null && controllerPages.Count > 0 &&
                     menuItems.FirstOrDefault(m => m.Key == $"SEC_{module.ToUpperInvariant()}") is { } section)
            {
                PlaceControllerPages(menuItems, section, module, controllerPages[0], controllerPages, retiredEntryIds, forceGroup: false, ref isModified);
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
    public Task SeedAndSyncMenusAsync(CancellationToken cancellationToken = default) =>
        SeedAndSyncMenusAsync(new HashSet<string>(), cancellationToken);

    /// <param name="keepGroupKeys">即使只有一頁也必須產生的群組（重建選單時，管理者自訂過的群組）</param>
    private async Task SeedAndSyncMenusAsync(IReadOnlySet<string> keepGroupKeys, CancellationToken cancellationToken)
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

            var retiredEntryIds = controllerMetadatas.Where(m => !m.IsMenu).Select(m => m.Id).ToHashSet();
            var forcedGroups = (await _dbContext.Set<FunctionGroupOverride>()
                    .AsNoTracking()
                    .Where(o => o.Level == FunctionGroupLevel.Controller && o.IsMenu)
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false))
                .Select(o => MenuPlacementRules.GroupKey(string.IsNullOrWhiteSpace(o.ModuleName) ? "System" : o.ModuleName, o.ControllerName))
                .Concat(keepGroupKeys)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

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
                    var controllerPages = ctrlGroup.ToList();
                    var parentNode = PlaceControllerPages(
                        existingMenuItems,
                        sectionNode,
                        moduleName,
                        controllerPages[0],
                        controllerPages,
                        retiredEntryIds,
                        forcedGroups.Contains(MenuPlacementRules.GroupKey(moduleName, controllerName)),
                        ref isModified);

                    foreach (var meta in controllerPages)
                    {
                        string pageKey = MenuPlacementRules.PageKey(meta);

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
                                ParentId = parentNode.Id,
                                Key = pageKey,
                                DisplayName = string.IsNullOrWhiteSpace(meta.DisplayName) ? meta.ActionName : meta.DisplayName,
                                Icon = string.IsNullOrWhiteSpace(meta.Icon) ? "fa-solid fa-file" : meta.Icon,
                                Route = defaultRoute,
                                BlazorRoute = defaultRoute,
                                DisplayOrder = DefaultPageOrder(parentNode, meta, pageKey, controllerPages),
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
                        else if (pageNode.ParentId != parentNode.Id &&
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

                            pageNode.ParentId = parentNode.Id;
                            pageNode.ControllerId = meta.Id;
                            TrySetProperty(pageNode, nameof(MenuItem.DisplayOrder), pageNode.DisplayOrder, DefaultPageOrder(parentNode, meta, pageKey, controllerPages), v => pageNode.DisplayOrder = v, _overwriteStrategy, ref isModified);
                            SyncPageRoute(pageNode, meta.Path, ref isModified);
                            if (!string.IsNullOrWhiteSpace(meta.DisplayName))
                            {
                                TrySetProperty(pageNode, nameof(MenuItem.DisplayName), pageNode.DisplayName, meta.DisplayName, v => pageNode.DisplayName = v, _overwriteStrategy, ref isModified);
                            }
                            if (!string.IsNullOrWhiteSpace(meta.Icon))
                            {
                                TrySetProperty(pageNode, nameof(MenuItem.Icon), pageNode.Icon, meta.Icon, v => pageNode.Icon = v, _overwriteStrategy, ref isModified);
                            }

                            isModified = true;
                            _logger.LogInformation("選單頁面 [{Key}] 已搬移至 [{Parent}]。", pageKey, parentNode.DisplayName);
                            continue;
                        }
                        else
                        {
                            string? previousRoute = pageNode.BlazorRoute;
                            // 首次補填（原本空白）不代表頁面換了路徑，不更新名稱與圖示
                            if (SyncPageRoute(pageNode, meta.Path, ref isModified) && !string.IsNullOrWhiteSpace(previousRoute))
                            {
                                _logger.LogInformation("選單頁面 [{Key}] Blazor 路由由 {Old} 更新為 {New}。", pageKey, previousRoute, meta.Path);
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

            foreach (var stale in existingMenuItems.Where(m => m.Type == MenuType.Page && m.ControllerId.HasValue && m.IsVisible &&
                                                              !processedPageKeys.Contains(m.Key) &&
                                                              retiredEntryIds.Contains(m.ControllerId!.Value)).ToList())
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
                    group.Key.StartsWith(MenuPlacementRules.GroupKeyPrefix, StringComparison.Ordinal) &&
                    !existingMenuItems.Any(m => m.ParentId == groupId && m.IsVisible))
                {
                    TrySetProperty(group, nameof(MenuItem.IsVisible), true, false, v => group.IsVisible = v, _overwriteStrategy, ref isModified);
                }
            }

            if (isModified)
            {
                DiscardEmptyNewContainers();
                await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                _logger.LogInformation("動態選單樹狀結構 (Label -> Section -> [Group] -> Page) 種子同步完成。");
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
            // 執行策略重試時，先清除前一次嘗試殘留的追蹤狀態
            _dbContext.ChangeTracker.Clear();
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            // 不追蹤的快照：刪除節點時 EF 可能改動追蹤中實體的關聯，還原須使用原始內容
            var snapshot = await _dbContext.Set<MenuItem>().AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
            var existing = await _dbContext.Set<MenuItem>().ToListAsync(cancellationToken).ConfigureAwait(false);
            if (existing.Count > 0)
            {
                backupPath = await WriteBackupAsync(existing, cancellationToken).ConfigureAwait(false);
                _logger.LogWarning("選單重建：已備份 {Count} 個選單節點至 {Path}，即將重新產生節點並還原自訂內容。", existing.Count, backupPath);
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

            // 管理者自訂過的群組，或含有自訂上層之頁面的群組：即使只有一頁也須保留，才能還原自訂內容
            var keepGroupKeys = snapshot
                .Where(g => g.Type == MenuType.Group &&
                            (g.IsCustomized || snapshot.Any(m => m.ParentId == g.Id && m.IsFieldCustomized(nameof(MenuItem.ParentId)))))
                .Select(g => g.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            await SeedAndSyncMenusAsync(keepGroupKeys, cancellationToken).ConfigureAwait(false);

            var rebuilt = await _dbContext.Set<MenuItem>().ToListAsync(cancellationToken).ConfigureAwait(false);
            var restored = MenuCustomizationRestorer.Restore(snapshot, rebuilt);
            _dbContext.Set<MenuItem>().AddRange(restored);
            await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("選單重建：已還原自訂內容，自訂節點 {Customized} 個，補回未重新產生的節點 {Added} 個。",
                snapshot.Count(m => m.IsCustomized), restored.Count);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }).ConfigureAwait(false);

        return backupPath;
    }

    private async Task<string> WriteBackupAsync(List<MenuItem> items, CancellationToken cancellationToken)
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "MenuBackups");
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory, $"menuitems-{_timeProvider.GetUtcNow():yyyyMMddHHmmssfff}-{Guid.NewGuid().ToString("N")[..8]}.json");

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
                m.BlazorRoute,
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