using Microsoft.Extensions.DependencyInjection;
using SGSFramework.AuthTokenBucket.RuleEngine.Abstractions;
using SGSFramework.Core.Abstractions.Adapters;
using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.Core.Abstractions.Permissions.Contract;
using SGSFramework.Core.Rules;
using System;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

namespace SGSFramework.AuthTokenBucket.RuleEngine.Rules.Laboratory
{
    /// <summary>
    /// 端點存取規則：<see cref="LabAuthContext.RuleKey"/> 有值時，以動態規則（RUL「端點存取」Access 規則）
    /// 評估目前實驗室情境是否可使用此端點。fail-closed：規則引擎不存在、規則鍵沒有任何有效規則或例外時一律拒絕。
    /// 未指定 RuleKey 的端點不受影響（沿用 <see cref="LaboratoryCategoryRule"/>）。
    /// </summary>
    public sealed class EndpointAccessRule : ILabAuthorizationRule
    {
        private const string NoRuleMessage = EndpointAccessSupport.NoRuleMessage;
        private const string DefaultDeniedMessage = "實驗室類別未符合當前功能操作的授權要求範圍。";

        private readonly ILaboratoryAccessService _labAccessService;
        private readonly ILaboratoryMetadataProvider _metadataProvider;
        private readonly IServiceProvider _services;
        private readonly ICurrentUserService _currentUser;

        public int ExecutionOrder => 5;

        public EndpointAccessRule(
            ILaboratoryAccessService labAccessService,
            ILaboratoryMetadataProvider metadataProvider,
            IServiceProvider services,
            ICurrentUserService currentUser)
        {
            _labAccessService = labAccessService ?? throw new ArgumentNullException(nameof(labAccessService));
            _metadataProvider = metadataProvider ?? throw new ArgumentNullException(nameof(metadataProvider));
            _services = services ?? throw new ArgumentNullException(nameof(services));
            _currentUser = currentUser ?? throw new ArgumentNullException(nameof(currentUser));
        }

        public async Task<(bool IsPassed, string ErrorMessage)> EvaluateAsync(LabAuthContext context, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(context);

            // 僅處理實驗室類別端點（報告類別端點由 ReportCategoryAccessRule 處理）
            if (context.Kind != LabAuthRuleKind.LaboratoryCategory || string.IsNullOrWhiteSpace(context.RuleKey))
            {
                return (true, string.Empty);
            }

            // 1. 基本存取：使用者須能存取該實驗室（與舊行為一致）
            if (!await _labAccessService.ValidateUserLaboratoryAccessAsync(context.UserId, context.TargetLabId, cancellationToken))
            {
                return (false, "使用者無權存取指定的實驗室上下文。");
            }

            // 2. 動態規則：沒有規則引擎或實驗室資料時 fail-closed
            var engine = _services.GetService<IRuleEngine>();
            if (engine is null)
            {
                return (false, NoRuleMessage);
            }

            var meta = await _metadataProvider.GetLaboratoryMetadataAsync(context.TargetLabId, cancellationToken);
            if (meta is null)
            {
                return (false, DefaultDeniedMessage);
            }

            var lab = new LaboratoryContext
            {
                LabId = meta.LabId,
                TenantLabId = meta.TenantLabId,
                Category = meta.Category,
                DepartmentCode = meta.DepartmentCode,
                Code = meta.Code,
                IsActive = meta.IsActive
            };

            var user = EndpointAccessSupport.BuildUser(context, _currentUser);

            var decision = engine.EvaluateAccess(user, lab, context.RuleKey);
            if (!decision.HasRules)
            {
                return (false, NoRuleMessage);
            }

            return decision.Allowed
                ? (true, string.Empty)
                : (false, string.IsNullOrWhiteSpace(decision.Message) ? DefaultDeniedMessage : decision.Message!);
        }
    }
}
