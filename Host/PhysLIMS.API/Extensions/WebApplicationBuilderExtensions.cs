// Path: src/SGSFramework/Host/PhysLIMS.API/Extensions/WebApplicationBuilderExtensions.cs
namespace PhysLIMS.API.Extensions;

using Asp.Versioning;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.OpenApi;
using PhysLIMS.API.Dbcontexts;
using SGSFramework.ApiInfrastructure.Configurations;
using SGSFramework.ApiInfrastructure.Filters;
using SGSFramework.ApiInfrastructure.Transformers;
using SGSFramework.AuditLog.Extensions;
using SGSFramework.AuthTokenBucket.Extensions;
using SGSFramework.CodeSecurity.Extensions;
using SGSFramework.Core.Configurations;
using SGSFramework.Core.Abstractions.DbContexts;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.ApiDoc.Extensions;
using SGSFramework.Core.Migrations;
using SGSFramework.Core.SSOs;
using SGSFramework.Identity.Extensions;
using SGSFramework.Persistent.Extensions;
using SGSFramework.VerifyLedger.Extensions;
using System.Reflection;

/// <summary>
/// WebApplicationBuilder 服務註冊依賴注入擴充類別
/// </summary>
public static class WebApplicationBuilderExtensions
{
    private const string JwtSettingsSectionName = "JwtSettings";

    /// <summary>
    /// 配置企業級 API 版本控制與多版本 OpenAPI/Scalar 文件
    /// </summary>
    public static IServiceCollection AddEnterpriseApiVersioningAndDocs(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddApiVersioning(options =>
        {
            // 設定預設版本為 v1.0
            options.DefaultApiVersion = new ApiVersion(1, 0);
            // 版本未指定時使用預設版本
            options.AssumeDefaultVersionWhenUnspecified = true;
            // 設定版本路由為 /api/{version:apiVersion}/{controller}/{action}/{id?}
            options.ReportApiVersions = true;
            // 設定版本路由為 /api/{controller}/{action}/{id?}
            options.ApiVersionReader = new UrlSegmentApiVersionReader();
        })
        .AddApiExplorer(options =>
        {
            options.GroupNameFormat = "'v'VVV";
            //自動將 OpenAPI / Scalar 路由中的 {version:apiVersion} 替換為實際版號 (例如 v1)
            options.SubstituteApiVersionInUrl = true;
        });

        // 註冊 v1 OpenAPI 文件規格
        services.AddOpenApi("v1", options =>
        {
            options.ShouldInclude = (description) => true;
            //API過時標記， 描述的最上方或結尾處自動附加 Deprecated 標籤
            options.AddOperationTransformer((operation, context, cancellationToken) =>
            {
                // 取得該端點上的 ObsoleteAttribute 實例
                var obsoleteAttr = context.Description.ActionDescriptor.EndpointMetadata
                    .OfType<ObsoleteAttribute>()
                    .FirstOrDefault();

                if (obsoleteAttr != null)
                {
                    // 1. 標記為過時，讓 Scalar 顯示 Deprecated 標籤
                    operation.Deprecated = true;

                    // 2. 將 Obsolete 的自訂文字自動附加到 API 描述的最上方或結尾處
                    var warningMessage = $"⚠️ **[系統警示] 此 API 已過時**：{obsoleteAttr.Message}\n\n---";

                    if (string.IsNullOrEmpty(operation.Description))
                    {
                        operation.Description = warningMessage;
                    }
                    else
                    {
                        operation.Description = $"{warningMessage}\n\n{operation.Description}";
                    }
                }

                return Task.CompletedTask;
            });

            options.AddOperationTransformer<MenuAttributeTransformer>();
            options.AddDocumentTransformer<DynamicControllerDocumentFilter>();
            options.AddDocumentTransformer<OpenApiSecurityRequirementTransformer>();

            // 啟用 Server Base URL 動態對應
            options.AddDocumentTransformer((document, context, cancellationToken) =>
            {
                var httpContextAccessor = context.ApplicationServices.GetRequiredService<IHttpContextAccessor>();
                var request = httpContextAccessor?.HttpContext?.Request;

                if (request != null)
                {
                    var pathBase = request.PathBase.Value;
                    var baseUrl = $"{request.Scheme}://{request.Host}{pathBase}";
                    document.Servers = new List<OpenApiServer> { new OpenApiServer { Url = baseUrl } };
                }
                else
                {
                    document.Servers = new List<OpenApiServer> { new OpenApiServer { Url = "/" } };
                }
                return Task.CompletedTask;
            });
        });


        //// 註冊 v2 OpenAPI 文件規格（同樣套用此修正）
        //services.AddOpenApi("v2", options =>
        //{
        //    options.ShouldInclude = (description) => string.Equals(description.GroupName, "v2", StringComparison.OrdinalIgnoreCase);
        //    options.AddOperationTransformer<MenuAttributeTransformer>();
        //    options.AddDocumentTransformer<DynamicControllerDocumentFilter>();
        //    options.AddDocumentTransformer<OpenApiSecurityRequirementTransformer>();

        //    options.AddDocumentTransformer((document, context, cancellationToken) =>
        //    {
        //        var httpContextAccessor = context.ApplicationServices.GetService<IHttpContextAccessor>();
        //        var request = httpContextAccessor?.HttpContext?.Request;

        //        if (request != null)
        //        {
        //            // 確保動態取得正確的 PathBase (若 IIS 有設定虛擬應用程式名稱)
        //            var pathBase = request.PathBase.Value;
        //            var baseUrl = $"{request.Scheme}://{request.Host}{pathBase}";
        //            document.Servers = [new OpenApiServer { Url = baseUrl }];
        //        }
        //        else
        //        {
        //            document.Servers = [new OpenApiServer { Url = "/" }];
        //        }
        //        return Task.CompletedTask;
        //    });
        //});

        // 註冊「用戶操作手冊專用」精簡規格文件（供操作手冊管理模組的 AI 生成使用）
        services.AddUserManualOpenApi();

        // 註冊 Scalar API 文件規格
        services.AddAPIDocServices();
        return services;
    }

    /// <summary>
    /// 配置核心資料庫層與 PhysLIMSDbContext
    /// </summary>
    public static IServiceCollection AddCoreDatabaseInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(config);

        services.AddAuditLog(config);
        services.AddPersistentServices();

        services.AddModuleDatabaseWithAudit<PhysLIMSDbContext>(
            configuration: config,
            connectionStringKey: PersistentConnectionOptions.SectionName,
            schemaName: "core",
            configureOptions: options =>
            {
                options.ReplaceService<IRelationalAnnotationProvider, CustomSqlServerAnnotationProvider>();
                options.ReplaceService<IMigrationsSqlGenerator, CustomSqlServerMigrationsSqlGenerator>()
                       .ConfigureWarnings(warnings =>
                           warnings.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));
            });

        services.AddScoped<ICoreDbContext>(sp => sp.GetRequiredService<PhysLIMSDbContext>());
        services.AddScoped<ITokenDbContext>(sp => sp.GetRequiredService<PhysLIMSDbContext>());
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<PhysLIMSDbContext>());

        // Identity 預設規則改由 appsettings 的 PersistentSettings:IdentitySettings 提供 (建置期驗證)，
        // 系統配置頁儲存的規則會於啟動後由 IdentityPolicyStartupLoader 覆蓋
        var identitySettings = config.GetValidatedOptions<IdentitySettingsOptions>(IdentitySettingsOptions.SectionName);

        services.AddGenericIdentityPackage<PhysLIMSDbContext, ApplicationUser, ApplicationRole, Guid>(options =>
        {
            identitySettings.ApplyTo(options);
            options.SignIn.RequireConfirmedAccount = false;
        });

        return services;
    }

    /// <summary>
    /// 配置 Token Bucket 安全身分驗證與授權機制
    /// </summary>
    public static IServiceCollection AddTokenBucketSecurity(this IServiceCollection services, IConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(config);

        var scannedAssemblies = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => a.FullName != null &&
                       (a.FullName.StartsWith("SGS.", StringComparison.Ordinal) ||
                        a.FullName.StartsWith("SGSFramework", StringComparison.Ordinal) ||
                        a.FullName.StartsWith("PhysLIMS", StringComparison.Ordinal) ||
                        a == Assembly.GetEntryAssembly()))
            .Distinct()
            .ToArray();

        // 整個 JwtSettings 區段直接綁定至 AuthTokenBucketOptions (過期時間、裝置上限、寬限期皆由組態決定，不再寫死)
        var jwtSection = config.GetRequiredSection(JwtSettingsSectionName);

        services.AddTokenBucketAuthentication<PhysLIMSDbContext, ApplicationUser>(options =>
        {
            jwtSection.Bind(options);

            // 相容舊版鍵名 JwtSettings:Secret (含既有環境變數 JwtSettings__Secret)
            if (string.IsNullOrWhiteSpace(options.SecretKey))
            {
                options.SecretKey = jwtSection["Secret"] ?? string.Empty;
            }
        },
        scannedAssemblies);

        services.AddSSOServices();
        services.AddAuthorization();

        return services;
    }

    /// <summary>
    /// 配置企業級 CORS 政策
    /// </summary>
    public static IServiceCollection AddEnterpriseCorsPolicy(this IServiceCollection services, IConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(config);

        // 建置期即驗證，組態錯誤時於啟動階段立即失敗
        var corsSettings = config.GetValidatedOptions<CorsSettingsOptions>(CorsSettingsOptions.SectionName);

        services.AddCors(options =>
        {
            options.AddPolicy(CorsSettingsOptions.PolicyName, policy =>
            {
                policy.WithOrigins(corsSettings.AllowedOrigins)
                      .AllowAnyMethod()
                      .AllowAnyHeader()
                      // 讓跨來源的前端 (7252 → 7253) 讀得到追蹤碼，用於錯誤回報與日誌追朔
                      // ETag：系統配置版本端點（GET system-settings/versions）供非 SignalR 前端（Vue）輪詢時讀取並回送 If-None-Match
                      .WithExposedHeaders("X-Correlation-ID", "Content-Disposition", "ETag")
                      .AllowCredentials();
            });
        });

        return services;
    }

    /// <summary>
    /// 集中注入生產環境管理者 Seed 服務、帳本驗證與程式碼資安防護
    /// </summary>
    public static IServiceCollection AddEnterpriseSecurityAndSeeders(this IServiceCollection services, IConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(config);

        // 修正：明確指定 PhysLIMSDbContext 泛型型別引數
        services.AddProductionAdminSeeder<PhysLIMSDbContext>(config);
        services.AddLedgerVerificationServices();
        services.AddCodeSecurity(config);

        return services;
    }

}