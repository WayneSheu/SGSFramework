namespace SGSFramework.ApiInfrastructure.DependencyInjection;

using SGSFramework.RuleEngine;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SGSFramework.ApiInfrastructure.Services.DatabaseSchemas;
using SGSFramework.ApiInfrastructure.Filters;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.AuthTokenBucket.Filters;
using SGSFramework.AuthTokenBucket.Queries.Menuitems;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Controllers.Providers;
using SGSFramework.Core.Converters; // 引用 NullableGuidJsonConverter 所在的命名空間
using SGSFramework.Identity.Abstractions;
using SGSFramework.Identity.Services;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// ModularMonolith 架構中，將 Controller 的註冊獨立出來，
    /// 整合內部控制器發現、全域 Authorization Filter 與全域 JSON 轉譯器。
    /// </summary>
    /// <param name="services">DI 服務容器</param>
    /// <param name="config">應用程式組態設定</param>
    /// <returns>IServiceCollection 實例</returns>
    public static IServiceCollection AddControllerInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(config);

        services.AddScoped<IPermissionAuthorizationService, PermissionAuthorizationService>();

        var mvcBuilder = services.AddControllers(options =>
        {
            // 先擋下已手動停用的功能，再進行權限比對
            options.Filters.Add<FunctionStatusAuthorizationFilter>();
            options.Filters.Add<PermissionAuthorizationFilter>();
        })
        .ConfigureApplicationPartManager(manager =>
        {
            manager.FeatureProviders.Add(new InternalControllerFeatureProvider());
        })
        .AddJsonOptions(options =>
        {
            options.JsonSerializerOptions.Converters.Add(new NullableGuidJsonConverter());
        });

        services.AddScoped<IControllerMetadataService, ControllerMetadataService>();
        services.AddScoped<IOrphanFunctionService, OrphanFunctionService>();

        // 系統配置管理：設定服務 + Identity 規則執行期套用 (啟動時自資料庫載入)
        services.AddScoped<ISystemSettingsService, SystemSettingsService>();
        // 系統配置類別目錄：核心類別在此宣告；外掛模組若要登錄自己的配置類別，可於各自 DI 註冊 ISystemSettingCategoryContributor / AddSystemSettingCategory<T>（目前決議：外掛模組配置回歸各模組自己的設定頁，不在系統配置顯示），
        // 目錄依「所屬模組是否已載入且啟用」決定可見性（卸載 / 停用 / 未安裝皆不顯示）。
        foreach (var contributor in SGSFramework.Identity.Services.BuiltInSettingCategories.Create())
        {
            services.AddSingleton(contributor);
        }
        services.AddScoped<SGSFramework.Identity.Abstractions.ISystemSettingCategoryCatalog, SGSFramework.Identity.Services.SystemSettingCategoryCatalog>();
        // 動態規則引擎（引擎本體由 Host 載入；規則來源由 RUL 外掛覆寫）
        services.AddDynamicRuleEngine();
        services.AddRuleTarget<SGSFramework.Core.Abstractions.Entities.Identities.ApplicationUser>("使用者（使用者管理的成員範圍）");
        services.AddRuleTarget<SGSFramework.Core.Rules.LaboratoryContext>("實驗室情境（端點存取規則）");
        services.AddRuleTarget<SGSFramework.Core.Rules.ReportCategoryAccessContext>("報告類別授權情境（端點存取規則）");
        services.AddSingleton<IdentityPolicyRuntime>();
        services.AddHostedService<IdentityPolicyStartupLoader>();
        services.TryAddSingleton(TimeProvider.System);

        // 系統帳號（M2M）：管理 / 權杖換發服務、JwtBearer 即時撤銷檢查、[RequiresSystemScope] 目錄
        services.AddScoped<ISystemAccountService, SystemAccountService>();
        services.AddScoped<ISystemAccountTokenValidator, SystemAccountTokenValidator>();
        services.AddSingleton<SystemScopeCatalog>();
        services.AddScoped<IEntityDescriptionProvider, EfModelDescriptionProvider>();
        services.AddScoped<IMigrationHistoryProvider, EfMigrationHistoryProvider>();
        services.AddScoped<IDatabaseSchemaService, SqlServerDatabaseSchemaService>();

        return services;
    }
}