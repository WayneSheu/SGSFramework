using SGSFramework.Core.Abstractions.Entities.Controller;
using SGSFramework.Core.Abstractions.Menus;

namespace SGSFramework.AuthTokenBucket.Services;

/// <summary>
/// 選單管理樹的模組可見性過濾：隱藏未安裝模組殘留的節點。
/// 只影響顯示，資料列保留；模組重新安裝後，原本的位置與自訂內容隨即恢復。
/// </summary>
public static class MenuTreeFilter
{
    /// <summary>外掛模組的命名前綴；節點的模組名稱可由管理者自由輸入，非外掛名稱一律不視為未安裝</summary>
    private const string PluginPrefix = "SGS.Modules.";

    /// <summary>
    /// 移除未安裝模組的節點，以及子節點因此全部隱藏的標題 / 區塊 / 群組。
    /// 仍有可見子節點者保留，避免其下的節點失去上層；原本就沒有子節點的容器（如剛新增者）亦保留。
    /// </summary>
    public static List<MenuItemDto> KeepInstalled(IEnumerable<MenuItemDto> nodes, IReadOnlySet<string> installedModules)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(installedModules);

        var result = new List<MenuItemDto>();
        foreach (var node in nodes)
        {
            bool hadChildren = node.Children.Count > 0;
            node.Children = KeepInstalled(node.Children, installedModules);

            bool uninstalled = IsUninstalledPlugin(node.ModuleName, installedModules);
            bool emptied = hadChildren && node.Type != MenuType.Page;
            if (node.Children.Count > 0 || !(uninstalled || emptied)) result.Add(node);
        }

        return result;
    }

    /// <summary>是否為目前未安裝的外掛模組</summary>
    public static bool IsUninstalledPlugin(string moduleName, IReadOnlySet<string> installedModules) =>
        moduleName.StartsWith(PluginPrefix, StringComparison.OrdinalIgnoreCase) && !installedModules.Contains(moduleName);

    /// <summary>
    /// 找出刪除頁面後可一併刪除的空容器：<paramref name="modules"/> 的區塊 / 群組，以及因此清空的領域標題。
    /// 仍有任何子節點者不刪除；原本就是空的標題與管理者自建的標題亦不刪除。
    /// </summary>
    /// <param name="items">全部選單節點</param>
    /// <param name="deletedIds">已決定刪除的節點識別碼</param>
    /// <param name="modules">本次清除的未安裝模組</param>
    public static List<MenuItem> FindEmptiedContainers(IReadOnlyCollection<MenuItem> items, IReadOnlySet<Guid> deletedIds, IReadOnlySet<string> modules)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(deletedIds);
        ArgumentNullException.ThrowIfNull(modules);

        var remaining = items.Where(m => !deletedIds.Contains(m.Id)).ToList();
        var affectedParents = items.Where(m => deletedIds.Contains(m.Id) && m.ParentId.HasValue).Select(m => m.ParentId!.Value).ToHashSet();
        var result = new List<MenuItem>();

        // 由下往上：群組刪除後，其上層區塊與標題才可能變空
        while (remaining.FirstOrDefault(m => IsRemovable(m) && !remaining.Any(c => c.ParentId == m.Id)) is { } empty)
        {
            remaining.Remove(empty);
            result.Add(empty);
            if (empty.ParentId is { } parentId) affectedParents.Add(parentId);
        }

        return result;

        bool IsRemovable(MenuItem m) => m.Type switch
        {
            MenuType.Page => false,
            MenuType.Label => affectedParents.Contains(m.Id) && m.Key.StartsWith("LBL_", StringComparison.Ordinal),
            _ => modules.Contains(m.ModuleName)
        };
    }
}
