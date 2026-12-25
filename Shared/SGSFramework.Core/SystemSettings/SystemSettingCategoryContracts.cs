using System.Text.Json.Nodes;

namespace SGSFramework.Core.SystemSettings;

/// <summary>配置的有效值來源</summary>
public enum SystemSettingSource
{
    /// <summary>僅來自 appsettings / 環境變數（Option Pattern 繫結結果，唯讀）</summary>
    AppSettings,

    /// <summary>僅儲存於資料庫（core.SystemSettings）</summary>
    Database,

    /// <summary>appsettings 為基準，資料庫自訂值覆蓋其上（可在系統配置頁調整）</summary>
    AppSettingsAndDatabase
}

/// <summary>
/// 配置類別中的單一欄位描述。
/// </summary>
/// <param name="Name">欄位名稱（camelCase，與 API 回應一致）</param>
/// <param name="OwnerModule">欄位所屬的外掛模組名稱；null 表示沿用類別的 <see cref="ISystemSettingCategoryContributor.OwnerModule"/></param>
/// <param name="Sensitive">敏感欄位：有效值一律遮蔽，不回傳明文</param>
public sealed record SystemSettingFieldDescriptor(string Name, string? OwnerModule = null, bool Sensitive = false);

/// <summary>
/// 系統配置「類別」宣告。核心與各外掛模組在自己的 DI 註冊中提供（<c>services.AddSingleton&lt;ISystemSettingCategoryContributor, ...&gt;()</c>），
/// 系統配置目錄（catalog）彙整後，依「所屬模組是否已載入且啟用」決定該類別 / 欄位是否對前端可見。
/// 新增外掛配置只需在該模組宣告，不必修改 Identity 或前端寫死的清單（OCP）。
/// </summary>
public interface ISystemSettingCategoryContributor
{
    /// <summary>類別代碼（kebab-case，全系統唯一，例如 workflow-governance、dfm）</summary>
    string Code { get; }

    /// <summary>顯示名稱</summary>
    string Title { get; }

    /// <summary>擁有此類別的外掛模組名稱（如 SGS.Modules.DFM）；null 表示核心配置，永遠可用</summary>
    string? OwnerModule { get; }

    /// <summary>對應的 appsettings 區段路徑（如 Dfm、FileManagement、PersistentSettings:IdentitySettings）；無則為 null</summary>
    string? ConfigSection { get; }

    /// <summary>有效值的來源</summary>
    SystemSettingSource Source { get; }

    /// <summary>是否可在系統配置頁修改（唯讀登錄為 false）</summary>
    bool Editable { get; }

    /// <summary>讀取 / 修改所用端點（相對於 /api/v1）；null 表示由 system-settings 端點處理</summary>
    string? Endpoint { get; }

    /// <summary>類別欄位清單；供欄位級的模組歸屬與敏感欄位標示</summary>
    IReadOnlyList<SystemSettingFieldDescriptor> Fields { get; }

    /// <summary>
    /// 取得目前生效的配置（敏感欄位已遮蔽）。由 system-settings 端點處理的類別（Endpoint 為 null）可回傳 null，
    /// 表示內容由專屬服務提供。
    /// </summary>
    Task<JsonObject?> GetEffectiveAsync(CancellationToken cancellationToken = default);
}
