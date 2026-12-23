namespace SGSFramework.AuthTokenBucket.Configurations;

/// <summary>動態選單種子同步組態（appsettings 區段 <c>SeedMenu</c>）</summary>
public sealed class SeedMenuOptions
{
    public const string SectionName = "SeedMenu";

    /// <summary>
    /// 是否於 API 啟動時自動同步選單種子。
    /// 關閉後仍可於選單管理執行「手動同步選單」與「重建選單」；全新資料庫關閉時選單會是空的。
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// 是否省略不必要的群組層級：群組只有一個頁面，或群組與模組同名時，頁面直接掛在模組之下。
    /// 設為 false 時維持「領域類別 → 模組 → 群組 → 頁面」四層；已省略的群組需重建選單才會恢復。
    /// </summary>
    public bool FlattenSinglePageGroups { get; set; } = true;
}
