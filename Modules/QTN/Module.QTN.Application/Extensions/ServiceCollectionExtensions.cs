using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SGS.Modules.QTN.Application.Services;

namespace SGS.Modules.QTN.Application.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>註冊 QTN Application 層：主檔、商機、報價（估時／定價／審批／版本）、附件、PDF、CR 評估、結案復盤、儀表板。</summary>
    public static IServiceCollection AddModuleQtnApplication(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // 宣告本模組擁有的檔案分類（FMS 併入組態，不在「檔案管理配置」頁維護）
        services.AddSingleton<SGSFramework.Core.FileManagement.IFileCategoryContributor, QTNFileCategories>();

        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<QtnAccess>();
        services.AddScoped<QtnMailNotifier>();
        services.AddScoped<MasterDataService>();
        services.AddScoped<OpportunityService>();
        services.AddScoped<QuoteService>();
        services.AddScoped<SGSFramework.Core.Workflows.IWorkflowCompletionHandler, QuoteWorkflowCompletionHandler>();
        services.AddScoped<SGSFramework.Core.Workflows.IWorkflowRuleEvaluator, QuoteMarginRuleEvaluator>();
        // Core 契約：REQ 凍結基準 → 報價草稿（覆寫 Core 以 TryAddScoped 註冊的 NullRequirementQuoteDraft）
        services.AddScoped<SGSFramework.Core.ProjectContracts.IRequirementQuoteDraft, RequirementQuoteDraftService>();
        services.AddScoped<SGSFramework.Core.ProjectContracts.IRequirementOpportunityLookup, RequirementOpportunityLookup>();
        services.AddScoped<QuoteAttachmentService>();
        services.AddScoped<QuoteExportService>();
        services.AddScoped<ChangeAssessmentService>();
        services.AddScoped<VarianceReviewService>();
        services.AddScoped<QuoteDashboardService>();
        return services;
    }
}
