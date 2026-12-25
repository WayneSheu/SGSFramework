using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SGS.Modules.PMS.Application.Services;
using SGS.Modules.PMS.Infrastructure.Entities;

namespace SGS.Modules.PMS.Application.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>註冊 PMS Application 層用例（M1：專案、成員、Gate、交付物）。</summary>
    public static IServiceCollection AddModulePmsApplication(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // 宣告本模組擁有的檔案分類（FMS 併入組態，不在「檔案管理配置」頁維護）
        services.AddSingleton<SGSFramework.Core.FileManagement.IFileCategoryContributor, PMSFileCategories>();

        // 規則引擎目標實體：RiskItem 可被 RUL 的列級／欄位規則引用。
        // 註冊介面定義於 Core，外掛模組無需依賴引擎組件（引擎由 Host 載入，避免 ALC 重複型別）。
        services.AddSingleton<SGSFramework.Core.Rules.IRuleTargetRegistration>(
            new PmsRuleTargetRegistration(typeof(RiskItem), "專案風險（RiskItem）"));

        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<ProjectService>();
        // IFileManagementService 由 Core 預設（NullFileManagementService，503）或 FMS 外掛提供
        services.AddScoped<DeliverableFileService>();
        services.AddScoped<HolidayService>();
        services.AddScoped<TicketService>();
        services.AddScoped<TicketAttachmentService>();
        services.AddScoped<ChangeRequestService>();
        services.AddScoped<ChangeRequestWatchService>();
        services.AddScoped<ReleaseChecklistService>();
        services.AddScoped<RcaService>();
        services.AddScoped<UatService>();
        services.AddScoped<RiskService>();
        services.AddScoped<GanttService>();
        services.AddScoped<GanttExportService>();
        services.AddScoped<ContractService>();
        services.AddScoped<SGSFramework.Core.Workflows.IWorkflowCompletionHandler, ContractWorkflowCompletionHandler>();
        services.AddScoped<SGSFramework.Core.Workflows.IWorkflowCompletionHandler, CrWorkflowCompletionHandler>();
        services.AddScoped<PmsAutomationService>();
        services.AddScoped<SGSFramework.Core.Workflows.IWorkflowCompletionHandler, PmsAutomationCompletionHandler>();
        services.AddScoped<SGSFramework.Core.Workflows.IWorkflowRuleEvaluator, CoopOverdueRuleEvaluator>();
        services.AddScoped<SGSFramework.Core.Workflows.IWorkflowRuleEvaluator, SsdlcGateRuleEvaluator>();
        services.AddScoped<SGSFramework.Core.Workflows.IWorkflowActionHandler, RiskRegisterActionHandler>();
        services.AddScoped<ContractAttachmentService>();
        services.AddScoped<ContractFulfillmentService>();
        services.AddScoped<ContractWatchService>();
        services.AddScoped<ContractSupportService>();
        services.AddScoped<ContractDashboardService>();
        services.AddScoped<ContractExportService>();
        services.AddScoped<UatAttachmentService>();
        services.AddScoped<PmsMailNotifier>();
        services.AddScoped<MonthlyReportService>();

        // 報價管理（QTN）只依賴 Core 的 IQuoteContractIntegration；PMS 載入時以此實作覆蓋 Core 預設的 Null（503）
        services.AddScoped<SGSFramework.Core.ProjectContracts.IQuoteContractIntegration, QuoteContractIntegration>();
        // 會議助理（MTG）只依賴 Core 的 IMeetingProjectLookup；PMS 載入時覆蓋 Core 預設的 Null（沒有可關聯的專案）
        services.AddScoped<SGSFramework.Core.ProjectContracts.IMeetingProjectLookup, MeetingProjectLookup>();
        services.AddScoped<SGSFramework.Core.ProjectContracts.IMeetingTaskWriteback, MeetingTaskWriteback>();
        // AI 需求分析（REQ）只依賴 Core 的 IRequirementTaskWriteback／IChangeRequestIntake；PMS 載入時覆蓋 Core 預設的 Null（503）
        services.AddScoped<SGSFramework.Core.ProjectContracts.IRequirementTaskWriteback, RequirementTaskWriteback>();
        services.AddScoped<SGSFramework.Core.ProjectContracts.IChangeRequestIntake, ChangeRequestIntake>();
        return services;
    }

    /// <summary>PMS 貢獻給規則引擎的目標實體註冊（IRuleTargetRegistration 定義於 Core）。</summary>
    internal sealed record PmsRuleTargetRegistration(Type Type, string? Description) : SGSFramework.Core.Rules.IRuleTargetRegistration;
}
