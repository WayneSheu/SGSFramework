using Microsoft.EntityFrameworkCore;
using SGSFramework.Core.Abstractions.DbContexts;
using SGSFramework.Core.Abstractions.Entities.Controller;

namespace SGSFramework.AuthTokenBucket.Services;

/// <summary>
/// 導覽選單頁面的可見性判斷（側邊選單與切換實驗室回傳的選單共用同一規則）。
/// 頁面未設定權限鍵值時不可直接視為公開（例如於「系統選單管理」手動新增的節點），依序推導實際所需權限：
/// 綁定的功能 → 節點 Key 即為權限鍵 → 路由相同的功能 / 頁面；皆無法推導時僅管理員可見（預設拒絕）。
/// 只有對應功能於程式碼明確未要求權限者（例如「我的待辦」）才對所有登入者公開。
/// </summary>
public sealed class MenuAccessPolicy
{
    private readonly Dictionary<Guid, string> _keyByControllerId = [];
    private readonly HashSet<string> _knownKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _keysByRoute = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _publicRoutes = new(StringComparer.OrdinalIgnoreCase);

    public MenuAccessPolicy(IEnumerable<ControllerMetadata> functions, IEnumerable<MenuItem> menuItems)
    {
        ArgumentNullException.ThrowIfNull(functions);
        ArgumentNullException.ThrowIfNull(menuItems);

        foreach (var function in functions)
        {
            var key = function.PermissionKey?.Trim() ?? string.Empty;
            _keyByControllerId[function.Id] = key;
            if (key.Length > 0) _knownKeys.Add(key);

            if (NormalizeRoute(function.Path) is not { } route) continue;
            if (key.Length > 0) AddRouteKey(route, key);
            else _publicRoutes.Add(route);
        }

        // 頁面路由可於選單管理自訂，與程式碼宣告的路徑不同，故一併納入已設定權限的頁面
        foreach (var item in menuItems)
        {
            if (item.Type == MenuType.Page &&
                !string.IsNullOrWhiteSpace(item.PermissionKey) &&
                NormalizeRoute(item.Route) is { } route)
            {
                AddRouteKey(route, item.PermissionKey.Trim());
            }
        }
    }

    /// <summary>由資料庫載入現行功能並建立判斷規則</summary>
    public static async Task<MenuAccessPolicy> LoadAsync(
        ITokenDbContext dbContext,
        IEnumerable<MenuItem> menuItems,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dbContext);

        var functions = await dbContext.Set<ControllerMetadata>()
            .AsNoTracking()
            .Where(c => c.IsActive)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new MenuAccessPolicy(functions, menuItems);
    }

    /// <summary>
    /// 節點本身是否可見。容器（標題 / 區段 / 群組）一律回傳 false：僅於其下有可見頁面時由樹狀裁切保留。
    /// </summary>
    public bool CanView(MenuItem item, IReadOnlySet<string> permissions, bool isAdmin)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(permissions);

        if (item.Type != MenuType.Page) return false;
        if (isAdmin) return true;

        if (!string.IsNullOrWhiteSpace(item.PermissionKey))
        {
            return permissions.Contains(item.PermissionKey.Trim());
        }

        if (item.ControllerId is { } controllerId && _keyByControllerId.TryGetValue(controllerId, out var functionKey))
        {
            return functionKey.Length == 0 || permissions.Contains(functionKey);
        }

        var nodeKey = item.Key.Trim();
        if (_knownKeys.Contains(nodeKey)) return permissions.Contains(nodeKey);

        if (NormalizeRoute(item.Route) is not { } route) return false;

        return _keysByRoute.TryGetValue(route, out var routeKeys)
            ? routeKeys.Any(permissions.Contains)
            : _publicRoutes.Contains(route);
    }

    private void AddRouteKey(string route, string key)
    {
        if (!_keysByRoute.TryGetValue(route, out var keys))
        {
            _keysByRoute[route] = keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        keys.Add(key);
    }

    /// <summary>忽略查詢字串、錨點與首尾斜線</summary>
    private static string? NormalizeRoute(string? route)
    {
        if (string.IsNullOrWhiteSpace(route)) return null;

        var end = route.IndexOfAny(['?', '#']);
        var path = (end >= 0 ? route[..end] : route).Trim().Trim('/');
        return path.Length == 0 ? null : path;
    }
}
