using SGSFramework.AuthTokenBucket.Models;

namespace SGSFramework.AuthTokenBucket.Controllers.V1.DTOs.Logins
{
    /// <summary>
    /// 雙因子（2FA）驗證成功的回應（POST api/v1/auth/verify-2fa）
    /// </summary>
    public sealed record TwoFactorLoginResponseDto
    {
        /// <summary>結果訊息</summary>
        public string Message { get; init; } = string.Empty;

        /// <summary>新簽發的工作階段憑證（Access Token / Refresh Token）</summary>
        public required TokenResult TokenData { get; init; }
    }
}
