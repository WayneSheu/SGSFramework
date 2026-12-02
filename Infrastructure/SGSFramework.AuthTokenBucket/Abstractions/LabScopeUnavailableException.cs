namespace SGSFramework.AuthTokenBucket.Abstractions;

/// <summary>
/// 無法取得使用者的可存取實驗室清單（資料庫 / 視圖查詢失敗等系統問題）。
/// 與「查詢成功但使用者確實沒有任何實驗室」不同：後者是授權結果（回 403 無權限），
/// 前者是系統故障（回 503），不可被吞成空清單而誤報成「未獲得任何實驗室的存取權限」。
/// </summary>
public sealed class LabScopeUnavailableException : Exception
{
    public LabScopeUnavailableException(string userId, Exception innerException)
        : base($"無法取得使用者 {userId} 的可存取實驗室清單。", innerException)
    {
        UserId = userId;
    }

    /// <summary>查詢失敗的使用者識別碼</summary>
    public string UserId { get; }
}
