using SGSFramework.Core.Abstractions.Entities.Controller;

namespace SGSFramework.AuthTokenBucket.Services;

/// <summary>選單種子共用的節點 Key 與群組層級判斷規則（純函式，不存取資料庫）</summary>
internal static class MenuPlacementRules
{
    public const string GroupKeyPrefix = "GRP_";

    public static string GroupKey(string moduleName, string controllerName) =>
        $"{GroupKeyPrefix}{moduleName.ToUpperInvariant()}_{controllerName.ToUpperInvariant()}";

    /// <summary>未設定權限鍵、或權限鍵已被其他功能的頁面使用時的頁面 Key</summary>
    public static string FallbackPageKey(ControllerMetadata meta) =>
        $"PAG_{meta.ControllerName.ToUpperInvariant()}_{meta.ActionName.ToUpperInvariant()}";

    public static string PageKey(ControllerMetadata meta) =>
        string.IsNullOrWhiteSpace(meta.PermissionKey) ? FallbackPageKey(meta) : meta.PermissionKey;

    /// <summary>此功能是否為頁面節點的來源（種子會依此功能產生該節點）</summary>
    public static bool IsSourceOf(ControllerMetadata meta, MenuItem page) =>
        string.Equals(PageKey(meta), page.Key, StringComparison.OrdinalIgnoreCase) ||
        (page.ControllerId == meta.Id && string.Equals(FallbackPageKey(meta), page.Key, StringComparison.OrdinalIgnoreCase));

    /// <summary>同一 Controller 的頁面 Key，依功能排序；共用同一權限鍵的功能只算一頁</summary>
    public static IReadOnlyList<string> OrderedPageKeys(IEnumerable<ControllerMetadata> pages) =>
        pages.OrderBy(p => p.DisplayOrder)
            .ThenBy(p => p.ActionName, StringComparer.Ordinal)
            .Select(PageKey)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>此 Controller 是否需要獨立的群組層級：多於一頁，且群組名稱與模組名稱不同</summary>
    public static bool RequiresGroup(IReadOnlyCollection<ControllerMetadata> pages)
    {
        if (OrderedPageKeys(pages).Count <= 1) return false;

        var sample = pages.First();
        return string.IsNullOrWhiteSpace(sample.ControllerTitle) ||
               !string.Equals(sample.ControllerTitle.Trim(), sample.ModuleTitle?.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
