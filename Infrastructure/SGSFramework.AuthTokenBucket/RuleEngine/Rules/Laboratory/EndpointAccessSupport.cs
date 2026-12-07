using SGSFramework.AuthTokenBucket.RuleEngine.Abstractions;
using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.Core.Rules;
using System;
using System.Linq;
using System.Security.Claims;

namespace SGSFramework.AuthTokenBucket.RuleEngine.Rules.Laboratory
{
    /// <summary>端點存取規則共用工具：訊息與規則使用者情境。</summary>
    internal static class EndpointAccessSupport
    {
        public const string NoRuleMessage = "尚未設定此功能的存取規則，已拒絕存取。";

        public static RuleUserContext BuildUser(LabAuthContext context, ICurrentUserService currentUser) => new()
        {
            UserId = context.UserId.ToString(),
            Roles = context.User.FindAll(ClaimTypes.Role).Select(c => c.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            IsAdmin = currentUser.IsAdmin
        };
    }
}
