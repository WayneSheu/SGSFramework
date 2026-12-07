using Microsoft.Extensions.DependencyInjection;
using SGSFramework.AuthTokenBucket.RuleEngine.Abstractions;
using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.Core.Abstractions.ReportAccess;
using SGSFramework.Core.Rules;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SGSFramework.AuthTokenBucket.RuleEngine.Rules.Laboratory
{
    /// <summary>
    /// 報告類別端點規則：<see cref="LabAuthContext.RuleKey"/> 有值（報告類別端點）時，以動態規則決定「此端點需要哪些報告類別」。
    /// 事實由使用者授權快照（<see cref="IReportAccessAuthorizationService.GetSubjectAsync"/>，含快取）與
    /// <see cref="ReportAccessPolicy.AuthorizedCategoryCodes"/> 計算；單筆報告授權（<see cref="ReportAccessPolicy.Evaluate"/>）不受影響。
    /// fail-closed：引擎不存在、規則鍵沒有任何有效規則、無法識別使用者或例外時一律拒絕。
    /// </summary>
    public sealed class ReportCategoryAccessRule : ILabAuthorizationRule
    {
        private const string DefaultDeniedMessage = "不具此報告類別於目前實驗室之授權，或該實驗室未承作此類別。";

        private readonly IReportAccessAuthorizationService _reportAccessService;
        private readonly IServiceProvider _services;
        private readonly ICurrentUserService _currentUser;

        public int ExecutionOrder => 25;

        public ReportCategoryAccessRule(
            IReportAccessAuthorizationService reportAccessService,
            IServiceProvider services,
            ICurrentUserService currentUser)
        {
            _reportAccessService = reportAccessService ?? throw new ArgumentNullException(nameof(reportAccessService));
            _services = services ?? throw new ArgumentNullException(nameof(services));
            _currentUser = currentUser ?? throw new ArgumentNullException(nameof(currentUser));
        }

        public async Task<(bool IsPassed, string ErrorMessage)> EvaluateAsync(LabAuthContext context, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(context);

            if (context.Kind != LabAuthRuleKind.ReportCategory || string.IsNullOrWhiteSpace(context.RuleKey))
            {
                return (true, string.Empty);
            }

            var engine = _services.GetService<IRuleEngine>();
            if (engine is null)
            {
                return (false, EndpointAccessSupport.NoRuleMessage);
            }

            var subject = await _reportAccessService.GetSubjectAsync(context.User, context.TargetLabId, cancellationToken);
            if (subject is null)
            {
                return (false, DefaultDeniedMessage);
            }

            var target = new ReportCategoryAccessContext
            {
                Action = context.RequiredAction.ToString(),
                IsSuperAdmin = subject.IsSuperAdmin,
                IsLabMember = subject.IsLabMember,
                TenantLabId = subject.TenantLabId,
                LabCategories = new HashSet<string>(subject.LabCategoryCodes, StringComparer.OrdinalIgnoreCase),
                AuthorizedCategories = new HashSet<string>(
                    ReportAccessPolicy.AuthorizedCategoryCodes(subject, context.RequiredAction), StringComparer.OrdinalIgnoreCase)
            };

            var decision = engine.EvaluateAccess(EndpointAccessSupport.BuildUser(context, _currentUser), target, context.RuleKey);
            if (!decision.HasRules)
            {
                return (false, EndpointAccessSupport.NoRuleMessage);
            }

            return decision.Allowed
                ? (true, string.Empty)
                : (false, string.IsNullOrWhiteSpace(decision.Message) ? DefaultDeniedMessage : decision.Message!);
        }
    }
}
