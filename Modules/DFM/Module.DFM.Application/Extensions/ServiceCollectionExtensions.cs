using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SGS.Modules.DFM.Application.Abstractions;
using SGS.Modules.DFM.Application.Services;

namespace SGS.Modules.DFM.Application.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 DFM Application 層：表單 / 版本 / 範本、填寫紀錄、選項清單、資料來源登錄與已發佈 Schema 快取。
    /// 其他模組可另行註冊 <see cref="IFormDataSourceProvider"/>、<see cref="IAsyncFormFunction"/> 擴充。
    /// </summary>
    public static IServiceCollection AddModuleDfmApplication(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        try
        {
            services.TryAddSingleton(TimeProvider.System);
            services.AddMemoryCache();
            services.AddOptions<DfmOptions>().Bind(configuration.GetSection(DfmOptions.Section));

            services.AddSingleton<DfmSchemaCache>();
            services.AddScoped<IFormDataSourceProvider, LookupDataSourceProvider>();
            services.AddScoped<IFormDataSourceProvider, PublishedFormsDataSourceProvider>();
            services.AddScoped<IAsyncFormFunction, MySubmissionsTotalFunction>();
            services.AddScoped<IAsyncFormFunction, MySubmissionsTodayFunction>();
            services.AddScoped<IDfmAuditor, DfmAuditor>();
            services.AddScoped<DataSourceService>();
            services.AddScoped<FormCatalogService>();
            // 工作流程結案回呼（WFL 未安裝時不會被呼叫）
            services.AddScoped<SGSFramework.Core.Workflows.IWorkflowCompletionHandler, DfmWorkflowCompletionHandler>();
            services.AddScoped<DfmFileService>();
            services.AddScoped<OrphanUploadService>();
            services.AddScoped<SubmissionService>();
            services.AddScoped<SubmissionExportService>();
            services.AddScoped<ReportTemplateService>();
            services.AddSingleton<SGSFramework.Core.FileManagement.IFileCategoryContributor, DfmFileCategories>();
            services.AddScoped<LookupService>();
            return services;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("[DFM.Application] 依賴服務註冊失敗", ex);
        }
    }
}
