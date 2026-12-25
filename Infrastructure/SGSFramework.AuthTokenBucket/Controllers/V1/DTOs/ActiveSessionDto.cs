namespace SGSFramework.AuthTokenBucket.Controllers.V1.DTOs
{
    /// <summary>
    /// 使用者的一個有效裝置工作階段（GET api/v1/auth/sessions）
    /// </summary>
    public sealed record ActiveSessionDto
    {
        /// <summary>裝置識別碼（登入時以 X-Device-Id 標頭提供）</summary>
        public string DeviceId { get; init; } = string.Empty;

        /// <summary>裝置名稱（取自登入時的 User-Agent）</summary>
        public string DeviceName { get; init; } = string.Empty;

        /// <summary>登入時的來源 IP</summary>
        public string ClientIp { get; init; } = string.Empty;

        /// <summary>工作階段建立時間（UTC）</summary>
        public DateTime CreatedAt { get; init; }

        /// <summary>最後活動時間（UTC）</summary>
        public DateTime LastActiveAt { get; init; }

        /// <summary>是否為目前這個請求所屬的裝置（以 X-Device-Id 標頭比對）</summary>
        public bool IsCurrent { get; init; }
    }
}
