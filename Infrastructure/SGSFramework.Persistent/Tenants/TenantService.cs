using Microsoft.AspNetCore.Http;
using SGSFramework.Core.Identiies.Tenants;

namespace SGSFramework.Persistent.Tenants
{
    public class TenantService(IHttpContextAccessor httpContextAccessor) : ITenantService
    {
        public string GetTenantId()
        {
            var httpContext = httpContextAccessor.HttpContext;
            if (httpContext is null)
            {
                throw new InvalidOperationException("HTTP context is not available.");
            }

            // 僅採信授權過濾器驗證後寫入的上下文或已簽署 JWT Claims，嚴禁直接信任未驗證 HTTP Header
            var verifiedTenantId = httpContext.Items["TenantLabId"]?.ToString();
            if (!string.IsNullOrWhiteSpace(verifiedTenantId))
            {
                return verifiedTenantId;
            }

            var user = httpContext.User;
            if (user?.Identity?.IsAuthenticated == true)
            {
                var claimTenantId = user.FindFirst("tenant_id")?.Value
                                    ?? user.FindFirst("TenantLabId")?.Value
                                    ?? user.FindFirst("tenant")?.Value;
                if (!string.IsNullOrWhiteSpace(claimTenantId))
                {
                    return claimTenantId;
                }
            }

            throw new InvalidOperationException("Verified tenant ID claim is missing.");
        }

        // 取得資料庫位置
        public string GetConnectionString()
        {
            return string.Empty;
        }

        public string GetSchemaName()
        {
            return string.Empty;
        }

    }
}
