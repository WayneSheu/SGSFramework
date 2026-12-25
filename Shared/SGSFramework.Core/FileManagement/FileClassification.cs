namespace SGSFramework.Core.FileManagement;

/// <summary>
/// 檔案機密等級（參考 ISO 27001 / 營業秘密實務）。數值越大越敏感，可直接比較大小。
/// 每個等級對應一組資安處理政策（加密、遮蔽、浮水印），於「檔案管理配置」維護。
/// </summary>
public enum FileClassification
{
    /// <summary>公開：對外發布也不會造成損害（官網資訊、產品型錄、新聞稿）</summary>
    Public = 0,

    /// <summary>內部：外洩僅造成輕微作業或商譽影響（內部公告、一般會議紀錄）</summary>
    Internal = 1,

    /// <summary>機密：外洩會明顯影響營運或業務（合約、報價、財報、客戶名單、一般個資）</summary>
    Confidential = 2,

    /// <summary>極機密：外洩會嚴重影響長期目標或危及存續（核心技術、原始碼、併購案、特種個資）</summary>
    TopSecret = 3
}

/// <summary>某一機密等級的資安處理政策</summary>
/// <param name="Encrypt">儲存時以 AES-256-GCM 加密（與分類的加密設定取聯集：只能加強，不能關閉）</param>
/// <param name="Mask">遮蔽：通用端點回傳的檔名遮蔽（保留首字與副檔名）、不提供縮圖、稽核明細不記錄原檔名</param>
/// <param name="Watermark">浮水印：通用端點不提供原檔下載，只能經 /view 取得帶動態浮水印的內容</param>
public sealed record FileClassificationPolicy(bool Encrypt, bool Mask, bool Watermark);

/// <summary>機密等級的預設政策與顯示資訊</summary>
public static class FileClassifications
{
    public static FileClassificationPolicy DefaultPolicy(FileClassification level) => level switch
    {
        FileClassification.Public => new(false, false, false),
        FileClassification.Internal => new(true, false, false),
        FileClassification.Confidential => new(true, false, true),
        FileClassification.TopSecret => new(true, true, true),
        _ => new(true, true, true)
    };

    public static string Label(FileClassification level) => level switch
    {
        FileClassification.Public => "公開",
        FileClassification.Internal => "內部",
        FileClassification.Confidential => "機密",
        FileClassification.TopSecret => "極機密",
        _ => level.ToString()
    };

    public static string Description(FileClassification level) => level switch
    {
        FileClassification.Public => "對外發布也不會造成損害（如官網資訊、產品型錄、新聞稿）",
        FileClassification.Internal => "外洩僅造成輕微作業或商譽影響（如內部公告、一般會議紀錄）",
        FileClassification.Confidential => "外洩會明顯影響營運或業務（如合約、報價、財報、客戶名單、一般個資）",
        FileClassification.TopSecret => "外洩會嚴重影響長期目標或危及存續（如核心技術、原始碼、併購案、特種個資）",
        _ => string.Empty
    };

    /// <summary>遮蔽檔名：保留第一個字元與副檔名，其餘以 * 取代（至少 3 個，不洩漏長度）</summary>
    public static string MaskFileName(string fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return fileName;

        var ext = Path.GetExtension(fileName);
        var stem = fileName[..^ext.Length];
        var first = stem.Length > 0 ? char.ConvertFromUtf32(char.ConvertToUtf32(stem, 0)) : string.Empty;
        return first + "***" + ext;
    }
}
