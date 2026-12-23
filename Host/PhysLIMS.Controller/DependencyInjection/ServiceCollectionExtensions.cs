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
using SGSFramework.ApiInfrastructure.Configurations;
using SGSFramework.Core.SystemSettings;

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
            // RFC 9457：所有 ProblemDetails 回應統一附帶 traceId（含授權篩選器短路的 403）
            options.Filters.Add<SGSFramework.Core.Controllers.Filters.ProblemDetailsTraceIdFilter>();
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
        // 核心啟動 / 部署參數：唯讀登錄（多數需重啟才生效，且屬安全基線，不開放線上修改；機密欄位自動遮蔽）
        services.AddSystemSettingCategory<DatabaseStartupOptions>("database", "資料庫啟動", ownerModule: null, DatabaseStartupOptions.SectionName);
        services.AddSystemSettingCategory<SGSFramework.AuthTokenBucket.Configurations.SeedMenuOptions>("seed-menu", "選單種子", ownerModule: null, SGSFramework.AuthTokenBucket.Configurations.SeedMenuOptions.SectionName);
        services.AddSystemSettingCategory<IisHostingOptions>("iis-hosting", "IIS 託管", ownerModule: null, IisHostingOptions.SectionName);
        services.AddSystemSettingCategory<SGSFramework.ModulePlugin.Configurations.ModularOptions>("modular-plugins", "外掛模組載入", ownerModule: null, SGSFramework.ModulePlugin.Configurations.ModularOptions.SectionName);
        services.AddSystemSettingCategory<SGSFramework.CodeSecurity.Options.CodeSecurityOptions>("code-security", "程式碼簽章安全", ownerModule: null, "CodeSecurity");
        services.AddSystemSettingCategory<SGSFramework.DataProtection.Configurations.EncryptionOptions>("encryption", "加密策略", ownerModule: null, SGSFramework.DataProtection.Configurations.EncryptionOptions.SectionName);
        services.AddSystemSettingCategory<CorsSettingsOptions>("cors", "跨域政策 (CORS)", ownerModule: null, CorsSettingsOptions.SectionName);
        // DatabaseSettings 巢狀於 PersistentSettings 之下：只繫結此子區段，避免連同同層的連線字串集合一併顯示
        services.AddOptions<SGSFramework.Persistent.Configurations.Options.DatabaseOptions>()
            .Bind(config.GetSection($"{SGSFramework.Persistent.Configurations.Options.PersistentOptions.SectionName}:DatabaseSettings"));
        services.AddSystemSettingCategory<SGSFramework.Persistent.Configurations.Options.DatabaseOptions>("database-settings", "資料庫連線設定", ownerModule: null, $"{SGSFramework.Persistent.Configurations.Options.PersistentOptions.SectionName}:DatabaseSettings");
        services.AddSystemSettingCategory<SGSFramework.Identity.Options.SeedAdminOptions>("seed-admin", "初始管理員", ownerModule: null, SGSFramework.Identity.Options.SeedAdminOptions.SectionName);
        services.AddSystemSettingCategory<SGSFramework.Identity.Options.UserProvisioningOptions>("user-provisioning", "使用者配置策略", ownerModule: null, SGSFramework.Identity.Options.UserProvisioningOptions.SectionName);
        services.AddSystemSettingCategory<SGSFramework.DataProtection.Configurations.HmsOptions>("hms", "HMS 金鑰管理服務", ownerModule: null, SGSFramework.DataProtection.Configurations.HmsOptions.SectionName);
        // 健康檢查參數：可線上調整（runtime 直接更新 IOptions 單例，啟動時自資料庫載入）
        services.AddSingleton<SGSFramework.Identity.Services.HealthSettingsRuntime>();
        services.AddHostedService<SGSFramework.Identity.Services.HealthSettingsStartupLoader>();
        // 唯讀系統參數的欄位說明：啟動時以內建預設值寫入 core.SystemSettingFieldDescriptions（不覆蓋已自訂列）
        services.AddHostedService<SGSFramework.Identity.Services.SystemSettingFieldDescriptionSeeder>();
        // 配置管理組件（SystemConfigurations）：外掛預設參數同步、隔離讀取、快取與版本輪詢同步、參數維護 API
        SGSFramework.Identity.Services.ConfigurationManagement.ConfigurationManagementServiceCollectionExtensions.AddConfigurationManagement(services);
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