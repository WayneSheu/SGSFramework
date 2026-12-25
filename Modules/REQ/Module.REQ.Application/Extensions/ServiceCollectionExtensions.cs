using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SGS.Modules.REQ.Application.Options;
using SGS.Modules.REQ.Application.Services;
using SGSFramework.Core.Configurations;

namespace SGS.Modules.REQ.Application.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 REQ Application 層：需求文件維護、AI 萃取佇列與背景執行者、稽核寫入與檔案分類。
    /// LLM、算力排程與文件萃取由 Core（AddSGSFrameworkAi）提供；會議逐字稿由 MTG 經 Core 契約提供（未安裝時為 Null 實作）。
    /// </summary>
    public static IServiceCollection AddModuleReqApplication(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddSingleton<SGSFramework.Core.FileManagement.IFileCategoryContributor, ReqFileCategories>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddValidatedOptions<ReqOptions>(ReqOptions.SectionName);

        services.AddSingleton<ReqAiQueue>();
        services.AddScoped<ReqAuditWriter>();
        services.AddScoped<ReqLinkService>();
        services.AddScoped<RequirementDocumentService>();
        services.AddScoped<ReqAiJobService>();
        services.AddScoped<RequirementExtractionService>();
        services.AddScoped<RequirementReviewService>();
        services.AddScoped<ReqExportService>();
        services.AddScoped<ReqArtifactService>();
        services.AddScoped<ReqBaselineChangeService>();
        services.AddScoped<ReqDownstreamService>();
        services.AddScoped<ReqScopeService>();
        services.AddScoped<ReqInteractiveJobService>();
        services.AddScoped<ReqOutboxDispatcher>();
        services.AddValidatedOptions<AnythingLlmOptions>(AnythingLlmOptions.SectionName);
        services.AddHttpClient(AnythingLlmClient.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan); // 逾時由每次呼叫控制
        services.AddScoped<IAnythingLlmClient, AnythingLlmClient>();
        services.AddScoped<SGSFramework.Core.Workflows.IWorkflowCompletionHandler, ReqWorkflowCompletionHandler>();
        services.AddHostedService<ReqAiWorker>();
        services.AddHostedService<ReqOutboxWorker>();
        return services;
    }
}
