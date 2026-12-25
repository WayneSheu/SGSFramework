using Microsoft.AspNetCore.Http;
using System.Security.Claims;

namespace SGSFramework.Core.Identiies.CurrentUser.Providers
{
    public class UserClaimsAuditProvider : IUserClaimsAuditProvider
    {
        private readonly IHttpContextAccessor _httpContextAccessor;

        public UserClaimsAuditProvider(IHttpContextAccessor httpContextAccessor)
        {
            _httpContextAccessor = httpContextAccessor;
        }

        public AuditIdentity GetCurrentIdentity()
        {
            var userId = GetCurrentUserId();
            var traceId = _httpContextAccessor.HttpContext?.TraceIdentifier ?? Guid.NewGuid().ToString();
            var tenantId = GetTenantId();
            var remoteIp = GetUserIp();
            var userName = GetUserName();
            return new AuditIdentity(
                UserId: userId,
                TraceId: traceId,
                TenantId: tenantId,
                RemoteIp: remoteIp,
                UserAgent: _httpContextAccessor.HttpContext?.Request.Headers["User-Agent"].ToString(),
                MachineName: Environment.MachineName
            );
        }
        public string GetTenantId()
        {
            // 僅從已驗證 JWT Claims 取得租戶識別碼，嚴禁直接回退信任未驗證 HTTP Header
            var httpContext = _httpContextAccessor.HttpContext;
            var verifiedLabId = httpContext?.Items["TenantLabId"]?.ToString();
            if (!string.IsNullOrWhiteSpace(verifiedLabId)) return verifiedLabId;

            var user = httpContext?.User;
            if (user?.Identity?.IsAuthenticated == true)
            {
                var tenantClaim = user.FindFirst("tenant_id")?.Value
                                  ?? user.FindFirst("TenantLabId")?.Value
                                  ?? user.FindFirst("tenant")?.Value;
                if (!string.IsNullOrWhiteSpace(tenantClaim)) return tenantClaim;
            }

            return "Default";
        }

        public string GetCurrentUserId() =>
            _httpContextAccessor.HttpContext?.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "System";

        public string GetUserIp() =>
            _httpContextAccessor.HttpContext?.Connection?.RemoteIpAddress?.ToString() ?? "127.0.0.1";

        public string GetUserName() =>
            _httpContextAccessor.HttpContext?.User?.Identity?.Name ?? "Anonymous";
    }
}
