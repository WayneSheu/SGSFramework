namespace SGSFramework.Core.FileManagement;

/// <summary>
/// 外掛模組宣告的檔案分類預設值。分類屬於各業務模組（授權、格式、大小上限都由該模組決定），
/// 因此由模組在自己的 DI 註冊中提供，而不是集中寫在 FMS 或 Host 的 appsettings。
/// </summary>
/// <param name="Code">分類代碼（需與模組上傳時使用的代碼一致）</param>
/// <param name="Container">容器名稱（小寫英數與連字號）</param>
/// <param name="AllowedExtensions">允許的副檔名（含句點）</param>
/// <param name="MaxFileSizeBytes">單檔上限（位元組）</param>
/// <param name="Target">儲存目標；預設地端機密</param>
/// <param name="AllowGenericApi">是否允許通用端點 api/v1/files 存取；業務檔案預設 false（須經模組授權）</param>
/// <param name="Encrypt">是否加密儲存；預設 true</param>
/// <param name="ViewOnly">是否僅供檢視</param>
/// <param name="CacheMaxAgeSeconds">快取秒數</param>
public sealed record FileCategoryDefinition(
    string Code,
    string Container,
    string[] AllowedExtensions,
    long MaxFileSizeBytes,
    StorageTarget Target = StorageTarget.LocalPrivate,
    bool AllowGenericApi = false,
    bool Encrypt = true,
    bool ViewOnly = false,
    int CacheMaxAgeSeconds = 0);

/// <summary>
/// 由外掛模組實作並註冊（<c>services.AddSingleton&lt;IFileCategoryContributor, XxxFileCategories&gt;()</c>），
/// FMS 會把這些分類併入檔案管理組態。優先順序：資料庫自訂配置不可改動模組分類；
/// Host appsettings 的 <c>FileManagement:Categories</c> 同代碼項目可覆寫（維運緊急調整用）；其次才是模組預設值。
/// </summary>
public interface IFileCategoryContributor
{
    /// <summary>擁有這些分類的模組名稱（顯示於檔案管理配置頁）</summary>
    string ModuleName { get; }

    IReadOnlyCollection<FileCategoryDefinition> GetCategories();
}
