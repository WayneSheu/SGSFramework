using System;
using System.Collections.Generic;
using System.Text;

namespace SGSFramework.Identity.DTOs
{
    public sealed class ForgotPasswordRequest
    {
        /// <summary>帳號或 Email（兩者皆可）</summary>
        public string Email { get; set; } = string.Empty;

        /// <summary>
        /// 前端網站來源（例如 https://host:port），用於組成信件中的重設連結。
        /// 僅接受 CorsSettings:AllowedOrigins 內的來源，其餘一律改用第一個允許來源（防止釣魚連結注入）。
        /// </summary>
        public string? ClientOrigin { get; set; }
    }
}
