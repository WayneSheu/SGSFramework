using SGSFramework.Core.SystemSettings;

namespace SGSFramework.Identity.Abstractions
{
    /// <summary>某類別目前的可用性</summary>
    /// <param name="Contributor">類別宣告；未登錄時為 null</param>
    /// <param name="Available">類別是否可用（核心永遠可用；外掛類別需至少一個欄位的所屬模組可用）</param>
    /// <param name="UnavailableFields">所屬模組不可用的欄位（camelCase）</param>
    public sealed record SystemSettingCategoryAvailability(
        ISystemSettingCategoryContributor? Contributor,
        bool Available,
        IReadOnlyList<string> UnavailableFields)
    {
        public bool Registered => Contributor is not null;
    }

    /// <summary>
    /// 系統配置類別目錄：彙整核心與各外掛模組以 <see cref="ISystemSettingCategoryContributor"/> 登錄的類別，
    /// 並依「所屬模組是否已載入且啟用」決定可見性（未安裝、已停用、已卸載皆視為不可用）。
    /// </summary>
    public interface ISystemSettingCategoryCatalog
    {
        /// <summary>全部已登錄類別代碼（不分可用性）</summary>
        IReadOnlyList<string> RegisteredCodes { get; }

        /// <summary>查詢單一類別的可用性（代碼不分大小寫）</summary>
        Task<SystemSettingCategoryAvailability> GetAvailabilityAsync(string code, CancellationToken cancellationToken = default);

        /// <summary>取得目前可用的全部類別</summary>
        Task<IReadOnlyList<SystemSettingCategoryAvailability>> GetAvailableAsync(CancellationToken cancellationToken = default);
    }
}
