namespace SGSFramework.Identity.DTOs.Users
{
    /// <summary>
    /// 管理者解鎖使用者請求
    /// </summary>
    public sealed class UnlockUserRequest
    {
        /// <summary>解鎖原因（選填，寫入資安稽核紀錄）</summary>
        public string? Reason { get; set; }
    }
}
