namespace SGSFramework.AuthTokenBucket.Services;

/// <summary>
/// Blazor 專用路由的更新規則。Vue 與 Blazor 共用選單 API，Vue 儲存選單時不會送出 blazorPath，
/// 因此「未提供」必須與「清除」區分，否則會清掉管理者設定的 Blazor 路由。
/// </summary>
public static class MenuRouteRules
{
    public const int MaxLength = 200;

    /// <summary>檢核輸入值；合法（含未提供與清除）回傳 null，否則回傳錯誤說明</summary>
    public static string? ValidateBlazorPath(string? blazorPath)
    {
        if (string.IsNullOrWhiteSpace(blazorPath)) return null;

        var path = blazorPath.Trim();
        if (path.Length > MaxLength) return $"Blazor 路由路徑最長 {MaxLength} 個字元。";

        // 「//」與「/\」會被瀏覽器視為外部網址
        return path[0] != '/' || path.StartsWith("//", StringComparison.Ordinal) || path.StartsWith("/\\", StringComparison.Ordinal)
            ? "Blazor 路由路徑必須以單一「/」開頭。"
            : null;
    }

    /// <summary>未提供（null）保留原值；空白清除；有值則更新</summary>
    public static string? ResolveBlazorRoute(string? current, string? blazorPath)
    {
        if (blazorPath is null) return current;
        return string.IsNullOrWhiteSpace(blazorPath) ? null : blazorPath.Trim();
    }
}
