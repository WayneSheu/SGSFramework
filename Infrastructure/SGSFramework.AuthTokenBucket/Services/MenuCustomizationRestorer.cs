using SGSFramework.Core.Abstractions.Entities.Controller;

namespace SGSFramework.AuthTokenBucket.Services;

/// <summary>
/// 重建選單後還原管理者的自訂內容。節點識別碼於重建後會改變，因此一律以 <see cref="MenuItem.Key"/> 對應：
/// <list type="bullet">
/// <item>重新產生的節點：只還原標記為自訂的欄位（整筆受保護者全部還原）</item>
/// <item>未重新產生的自訂節點（手動新增等）：連同所需的上層節點一併補回</item>
/// <item>未標記自訂的 Vue 路由（與 BlazorRoute 不同的 Route）：保留，與選單同步規則一致</item>
/// </list>
/// </summary>
internal static class MenuCustomizationRestorer
{
    /// <summary>將 <paramref name="previous"/>（重建前）的自訂內容套用至 <paramref name="current"/>（重建後）</summary>
    /// <returns>需新增至資料庫的節點</returns>
    public static IReadOnlyList<MenuItem> Restore(IReadOnlyCollection<MenuItem> previous, IReadOnlyCollection<MenuItem> current)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);

        var previousById = previous.ToDictionary(m => m.Id);
        var previousByKey = previous.ToDictionary(m => m.Key, StringComparer.OrdinalIgnoreCase);
        var currentByKey = current.ToDictionary(m => m.Key, StringComparer.OrdinalIgnoreCase);
        var added = new List<MenuItem>();
        var parentChanges = new List<(MenuItem Node, MenuItem Old)>();

        foreach (var old in previous)
        {
            if (currentByKey.TryGetValue(old.Key, out var node) && !added.Contains(node))
            {
                RestoreFields(old, node);
                if (old.IsFieldCustomized(nameof(MenuItem.ParentId)))
                {
                    parentChanges.Add((node, old));
                    AddMissingAncestors(old);
                }
            }
            else if (old.IsCustomized)
            {
                AddMissing(old);
                AddMissingAncestors(old);
            }
        }

        var nodesById = current.Concat(added).ToDictionary(m => m.Id);
        var vacatedParentIds = new HashSet<Guid>();
        foreach (var (node, old) in parentChanges)
        {
            Guid? parentId = old.ParentId is { } id && previousById.TryGetValue(id, out var oldParent)
                ? currentByKey[oldParent.Key].Id
                : null;
            if (parentId == node.ParentId || CreatesCycle(node.Id, parentId, nodesById)) continue;

            if (node.ParentId is { } vacated) vacatedParentIds.Add(vacated);
            node.ParentId = parentId;
        }

        HideVacatedGroups(vacatedParentIds, nodesById, previousByKey);
        return added;

        void AddMissing(MenuItem old)
        {
            if (currentByKey.ContainsKey(old.Key)) return;

            var copy = Clone(old);
            currentByKey.Add(copy.Key, copy);
            added.Add(copy);
            parentChanges.Add((copy, old));
        }

        void AddMissingAncestors(MenuItem old)
        {
            // 上層已存在即停止；補回的節點不會重複，因此資料異常的循環也會結束
            while (old.ParentId is { } id && previousById.TryGetValue(id, out var parent) && !currentByKey.ContainsKey(parent.Key))
            {
                AddMissing(parent);
                old = parent;
            }
        }
    }

    private static void RestoreFields(MenuItem old, MenuItem node)
    {
        if (old.IsFieldCustomized(nameof(MenuItem.DisplayName))) node.DisplayName = old.DisplayName;
        if (old.IsFieldCustomized(nameof(MenuItem.Icon))) node.Icon = old.Icon;
        if (old.IsFieldCustomized(nameof(MenuItem.BlazorRoute))) node.BlazorRoute = old.BlazorRoute;
        if (old.IsFieldCustomized(nameof(MenuItem.Component))) node.Component = old.Component;
        if (old.IsFieldCustomized(nameof(MenuItem.DisplayOrder))) node.DisplayOrder = old.DisplayOrder;
        if (old.IsFieldCustomized(nameof(MenuItem.IsActive))) node.IsActive = old.IsActive;
        if (old.IsFieldCustomized(nameof(MenuItem.IsVisible))) node.IsVisible = old.IsVisible;

        bool hasVueRoute = !string.IsNullOrWhiteSpace(old.Route) &&
                           !string.Equals(old.Route, old.BlazorRoute, StringComparison.OrdinalIgnoreCase);
        if (hasVueRoute || old.IsFieldCustomized(nameof(MenuItem.Route))) node.Route = old.Route;

        if (!old.IsCustomized) return;

        node.IsCustomized = true;
        node.CustomizedFields = old.CustomizedFields;

        // 整筆受保護（手動新增）的節點：非自訂欄位同樣屬於管理者
        if (string.IsNullOrWhiteSpace(old.CustomizedFields))
        {
            node.Type = old.Type;
            node.ModuleName = old.ModuleName;
            node.PermissionKey = old.PermissionKey;
            node.ControllerId = old.ControllerId;
        }
    }

    private static MenuItem Clone(MenuItem old) => new()
    {
        Id = old.Id,
        ControllerId = old.ControllerId,
        Key = old.Key,
        DisplayName = old.DisplayName,
        Icon = old.Icon,
        Route = old.Route,
        BlazorRoute = old.BlazorRoute,
        Component = old.Component,
        DisplayOrder = old.DisplayOrder,
        Type = old.Type,
        ModuleName = old.ModuleName,
        PermissionKey = old.PermissionKey,
        IsActive = old.IsActive,
        IsVisible = old.IsVisible,
        IsCustomized = old.IsCustomized,
        CustomizedFields = old.CustomizedFields
    };

    private static bool CreatesCycle(Guid nodeId, Guid? parentId, Dictionary<Guid, MenuItem> nodesById)
    {
        var visited = new HashSet<Guid> { nodeId };
        while (parentId is { } id)
        {
            if (!visited.Add(id)) return true;
            parentId = nodesById.TryGetValue(id, out var parent) ? parent.ParentId : null;
        }

        return false;
    }

    /// <summary>頁面還原至自訂位置後，隱藏因此變空的自動群組（重建前就顯示者維持顯示）</summary>
    private static void HideVacatedGroups(HashSet<Guid> vacatedIds, Dictionary<Guid, MenuItem> nodesById, Dictionary<string, MenuItem> previousByKey)
    {
        foreach (var id in vacatedIds)
        {
            if (nodesById.TryGetValue(id, out var group) &&
                group is { Type: MenuType.Group, IsVisible: true, IsCustomized: false } &&
                group.Key.StartsWith(MenuPlacementRules.GroupKeyPrefix, StringComparison.Ordinal) &&
                !(previousByKey.TryGetValue(group.Key, out var old) && old.IsVisible) &&
                !nodesById.Values.Any(m => m.ParentId == id && m.IsVisible))
            {
                group.IsVisible = false;
            }
        }
    }
}
