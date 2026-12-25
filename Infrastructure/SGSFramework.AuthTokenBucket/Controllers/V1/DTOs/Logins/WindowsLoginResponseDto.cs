using SGSFramework.AuthTokenBucket.Models;

namespace SGSFramework.AuthTokenBucket.Controllers.V1.DTOs.Logins
{
    /// <summary>
    /// Windows 網域單一登入成功的回應（GET api/v1/auth/adlogin）
    /// </summary>
    public sealed record WindowsLoginResponseDto
    {
        /// <summary>結果訊息</summary>
        public string Message { get; init; } = string.Empty;

        /// <summary>Windows 驗證取得的完整網域帳號，例如 DOMAIN\user</summary>
        public string? Identity { get; init; }

        /// <summary>對應到系統使用者的帳號名稱（已去除網域前綴）</summary>
        public string? SanitizedUserName { get; init; }

        /// <summary>工作階段憑證（Access Token / Refresh Token）</summary>
        public required TokenResult TokenData { get; init; }
    }
}
