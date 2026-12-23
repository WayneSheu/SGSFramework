// ==========================================
// 檔案路徑: src/SGSFramework/Infrastructure/SGSFramework.AuthTokenBucket/Extensions/AuthTokenBucketServiceCollectionExtensions.cs
// 架構層級: Infrastructure Layer / Extensions
// ==========================================

namespace SGSFramework.AuthTokenBucket.Extensions;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using SGSFramework.Application.Strategies;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.AuthTokenBucket.Configurations;
using SGSFramework.AuthTokenBucket.Queries.Menuitems;
using SGSFramework.AuthTokenBucket.Repositories;
using SGSFramework.AuthTokenBucket.RuleEngine.Abstractions;
using SGSFramework.AuthTokenBucket.RuleEngine.Rules.Laboratory;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.AuthTokenBucket.Services.Factories;
using SGSFramework.AuthTokenBucket.Services.Strategies;
using SGSFramework.Core.Abstractions.Adapters;
using SGSFramework.Core.Abstractions.DbContexts;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.Core.Abstractions.Menus;
using SGSFramework.Core.Abstractions.Permissions;
using SGSFramework.Core.Abstractions.Permissions.Contract;
using SGSFramework.Core.Abstractions.Permissions.Repositories;
using SGSFramework.Core.Abstractions.ReportAccess;
using SGSFramework.Core.Abstractions.Strategies;
using System;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

public static class AuthTokenBucketServiceCollectionExtensions
{
    private const string DefaultSigningKeyId = "SGS_AuthTokenBucket_SigningKey";

    /// <summary>
    /// 註冊 Token Bucket 身分驗證、JWT 驗證處理器與動態權限服務 (預設主鍵為 Guid)
    /// </summary>
    public static IServiceCollection AddTokenBucketAuthentication<TDbContext, TUser, TRole>(
        this IServiceCollection services,
        Action<AuthTokenBucketOptions> configureOptions,
        params Assembly[] assembliesToScan)
        where TDbContext : DbContext, ITokenDbContext
        where TUser : ApplicationUser, new()
        where TRole : ApplicationRole, new()
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configureOptions);

        // 1. 綁定組態選項
        services.Configure(configureOptions);

        var options = new AuthTokenBucketOptions();
        configureOptions(options);

        if (string.IsNullOrWhiteSpace(options.SecretKey))
        {
            throw new InvalidOperationException("Token Bucket 資安配置錯誤：SecretKey 不得為空。");
        }

        var keyBytes = Encoding.UTF8.GetBytes(options.SecretKey);
        if (keyBytes.Length < 32)
        {
            throw new InvalidOperationException("Token Bucket 資安配置錯誤：SecretKey 長度必須至少為 256 位元 (32 位元組)。");
        }

        // 2. 建立指定 KeyId 的安全性金鑰 (對齊 TokenManager 簽發標頭)
        var securityKey = new SymmetricSecurityKey(keyBytes)
        {
            KeyId = DefaultSigningKeyId
        };

        // 3. 註冊 JwtBearer 身分驗證處理器
        services.AddAuthentication(authOptions =>
        {
            authOptions.DefaultScheme = JwtBearerDefaults.AuthenticationScheme;
            authOptions.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            authOptions.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            authOptions.DefaultForbidScheme = JwtBearerDefaults.AuthenticationScheme;
        })
        .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, jwtOptions =>
        {
            jwtOptions.RequireHttpsMetadata = false;
            jwtOptions.SaveToken = true;

            jwtOptions.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = securityKey,
                // 動態金鑰解析器：避免同時設定 IssuerSigningKey 與 IssuerSigningKeys 導致重複金鑰驗證警告
                // 當 Token 缺少 kid 標頭時，自動降級提供預設主金鑰進行簽章驗證
                IssuerSigningKeyResolver = (token, securityToken, kid, validationParameters) => new SecurityKey[] { securityKey },
                ValidateIssuer = !string.IsNullOrWhiteSpace(options.Issuer),
                ValidIssuer = options.Issuer,
                ValidateAudience = !string.IsNullOrWhiteSpace(options.Audience),
                ValidAudience = options.Audience,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromSeconds(options.ClockSkewSeconds < 0 ? 0 : options.ClockSkewSeconds)
            };

            jwtOptions.Events = new JwtBearerEvents
            {
                // 瀏覽器 WebSocket / SSE 無法自訂 Authorization 標頭，SignalR 改以 access_token 查詢參數傳遞 Token
                OnMessageReceived = context =>
                {
                    var accessToken = context.Request.Query["access_token"];
                    if (!string.IsNullOrEmpty(accessToken) &&
                        context.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                    {
                        context.Token = accessToken;
                    }
                    return Task.CompletedTask;
                },
                // 簽章與效期驗證通過後，再確認該裝置工作階段未被撤銷（登出 / 全裝置登出 / 裝置數上限淘汰）
                OnTokenValidated = async context =>
                {
                    var principal = context.Principal;

                    // 系統帳號（M2M）權杖：檢查帳號狀態與撤銷時間點，停用 / 凍結後立即失效
                    if (principal.IsSystemAccount())
                    {
                        var accountId = principal!.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                        // 優先使用毫秒精度的 iat_ms，避免與撤銷時間點同一秒時誤判為有效
                        var issuedAt = long.TryParse(principal!.FindFirst(SystemAccountClaims.IssuedAtMilliseconds)?.Value, out var issuedAtMs)
                            ? DateTimeOffset.FromUnixTimeMilliseconds(issuedAtMs)
                            : new DateTimeOffset(DateTime.SpecifyKind(context.SecurityToken.ValidFrom, DateTimeKind.Utc));
                        var accountValidator = context.HttpContext.RequestServices.GetService<ISystemAccountTokenValidator>();

                        var failure = accountValidator is null
                            ? "系統未啟用系統帳號驗證服務。"
                            : string.IsNullOrWhiteSpace(accountId)
                                ? "系統帳號權杖缺少帳號識別碼。"
                                : await accountValidator.ValidateAsync(accountId, issuedAt, context.HttpContext.RequestAborted);

                        if (failure is not null)
                        {
                            context.Fail(failure);
                        }
                        return;
                    }

                    var deviceId = principal?.FindFirst("device_id")?.Value;
                    if (string.IsNullOrWhiteSpace(deviceId))
                    {
                        // 非本系統 TokenBucket 簽發（無裝置綁定）之憑證不在此檢查範圍
                        return;
                    }

                    var userId = principal!.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                                 ?? principal.FindFirst("sub")?.Value
                                 ?? principal.FindFirst("nameid")?.Value;

                    var validator = context.HttpContext.RequestServices.GetRequiredService<ISessionValidator>();
                    if (string.IsNullOrWhiteSpace(userId) ||
                        !await validator.IsSessionActiveAsync(userId, deviceId, context.HttpContext.RequestAborted))
                    {
                        context.Fail("工作階段已撤銷或不存在，請重新登入。");
                    }
                },
                OnAuthenticationFailed = context =>
                {
                    var logger = context.HttpContext.RequestServices
                        .GetRequiredService<ILoggerFactory>()
                        .CreateLogger("JwtBearerAuthentication");

                    // Access Token 過期屬正常流程（前端收到 401 後以 Refresh Token 換票重送），不視為錯誤
                    if (context.Exception is SecurityTokenExpiredException expired)
                    {
                        logger.LogInformation("JWT Access Token 已過期（到期 UTC {Expires:yyyy-MM-dd HH:mm:ss}），回應 401 等待前端換票。Path: {Path}",
                            expired.Expires, context.HttpContext.Request.Path);
                        return Task.CompletedTask;
                    }

                    // 其餘才是真正的驗證失敗（簽章不符、簽發者 / 對象錯誤、格式損毀等）
                    logger.LogError(context.Exception, "JWT 驗證失敗（{ExceptionType}）：{Message}",
                        context.Exception.GetType().Name, context.Exception.Message);
                    return Task.CompletedTask;
                }
            };
        });

        // 4. 後置鎖定 Authentication Scheme
        services.PostConfigureAll<AuthenticationOptions>(authOptions =>
        {
            authOptions.DefaultScheme = JwtBearerDefaults.AuthenticationScheme;
            authOptions.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            authOptions.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            authOptions.DefaultForbidScheme = JwtBearerDefaults.AuthenticationScheme;
        });

        // 系統帳號（M2M）授權策略：可用 [Authorize(Policy = SystemAccountClaims.SystemOnlyPolicy)] 限定僅系統帳號呼叫，
        // 細部 Scope 檢查請使用 [RequiresSystemScope]（由 PermissionAuthorizationFilter 執行）
        services.AddAuthorizationBuilder()
            .AddPolicy(SystemAccountClaims.SystemOnlyPolicy, policy => policy
                .RequireAuthenticatedUser()
                .RequireClaim(SystemAccountClaims.AccountType, SystemAccountClaims.SystemAccountType));

        // 5. 註冊核心服務（解決 ITokenManager 抽象介面無法被 TokenBucketEngine 解析之問題）
        services.AddScoped<IModuleStatusReader, ModuleStatusReader>();
        services.AddScoped<ITokenManager, TokenManager>();
        services.AddScoped<TokenManager>(sp => (TokenManager)sp.GetRequiredService<ITokenManager>());

        services.AddScoped<ITokenStorageProvider, SqlTokenStorageProvider<TDbContext>>();
        services.AddScoped<IUserRefreshTokenRepository, UserRefreshTokenRepository<TDbContext>>();
        services.AddMemoryCache();
        services.AddScoped<ISessionValidator, SessionValidator<TDbContext>>();

        // 工作階段即時通知 (SignalR)：需於 Host 端呼叫 app.MapTokenBucketHubs()
        services.AddSignalR();
        services.AddSingleton<ISessionNotifier, SessionNotifier>();
        // 使用者即時推播（通知中心等外掛經 Core 契約使用，沿用 SessionHub 的 user:{id} 群組）
        services.AddSingleton<SGSFramework.Core.UserNotifications.IUserRealtimeSender, UserRealtimeSender>();
        
        // 註冊帶有 TDbContext 泛型型態的 PermissionManagementService
        services.AddScoped<IPermissionManagementService, PermissionManagementService<TDbContext>>();
        services.AddScoped<IUserLabPermissionAssignmentService, UserLabPermissionAssignmentService>();

        // 6. 動態權限掃描與註冊
        // 註冊實驗室存取與權限驗證服務 
        services.AddScoped<ILaboratoryAccessService, LaboratoryAccessService>();

        // 實驗室元數據提供者後援註冊：正式實作由 ORG 外掛模組於 AddModulePlugin 階段先行註冊（TryAdd 不覆蓋）；
        // 當 plugins 目錄缺少 ORG 模組時，改以 fail-closed 後援實作滿足 DI 容器驗證，避免啟動時拋出
        // Unable to resolve service for type 'ILaboratoryMetadataProvider' 而無法激活 LaboratoryAccessService。
        services.TryAddScoped<ILaboratoryMetadataProvider, UnconfiguredLaboratoryMetadataProvider>();
        var entryAssembly = Assembly.GetEntryAssembly();
        var fullAssembliesToScan = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => a.FullName != null &&
                       (a.FullName.StartsWith("SGSFramework") ||
                        a.FullName.StartsWith("SGS.") ||
                        a.FullName.StartsWith("PhysLIMS") ||
                        (entryAssembly != null && a == entryAssembly)))
            .Union(assembliesToScan ?? Array.Empty<Assembly>())
            .Distinct()
            .ToArray();

        var registry = new DynamicPermissionRegistry();
        registry.ScanAndRegisterAssemblies(fullAssembliesToScan);
        services.AddSingleton<IPermissionRegistry>(registry);

        // 註冊權限同步服務
        services.AddScoped<IPermissionSeedService>(sp =>
            new PermissionSeedService<TDbContext>(
                sp.GetRequiredService<TDbContext>(),
                sp.GetRequiredService<IPermissionRegistry>(),
                sp.GetRequiredService<ILogger<PermissionSeedService<TDbContext>>>()
            ));

        // 註冊權限授權服務
        services.AddScoped<IPermissionGrantService, PermissionGrantService<TDbContext>>();
      
        // 註冊 Metadata Repository 介面與實作
        services.AddScoped<IPermissionMetadataRepository, PermissionMetadataRepository<TDbContext>>();
        // 由於 UserPermissionRepository 依賴 DbContext（其預設為 Scoped），因此必須註冊為 Scoped
        services.AddScoped<IUserPermissionRepository, UserPermissionRepository>();
        services.AddScoped<IRolePermissionRepository, RolePermissionRepository>();
        services.AddScoped<IUserLabPermissionRepository, UserLabPermissionRepository<TDbContext>>();

        // 註冊動態權限解析策略
        services.AddScoped<IPermissionResolver, DefaultPermissionResolver>();
        services.AddScoped<TokenBucketEngine<TUser>>();
        // 確保將 PrimaryLabPermissionStrategy 與 SecondaryLabPermissionStrategy 註冊至 DI 容器
        services.AddScoped<ILabPermissionStrategy, PrimaryLabPermissionStrategy>();
        services.AddScoped<ILabPermissionStrategy, AdjunctLabPermissionStrategy>();


        // 選單種子開關與群組層級設定 (SeedMenu)
        services.AddOptions<SeedMenuOptions>()
            .BindConfiguration(SeedMenuOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        // 註冊獨立的動態選單種子服務
        services.AddScoped<IMenuSeedService, MenuSeedService<TDbContext>>();
        // 於所有 HostedService 寫入 ControllerMetadata 之後 (StartedAsync) 才同步選單
        services.AddHostedService<SGSFramework.AuthTokenBucket.HostedServices.MenuSeedHostedService>();
        // 註冊所有選單解析策略實作
        services.AddScoped<IMenuResolutionStrategy, DatabaseMenuResolutionStrategy>();
        // 註冊選單策略工廠
        services.AddScoped<IMenuStrategyFactory, MenuStrategyFactory>();
        // 角色有效權限（納入執行期權限檢查，排除停用角色）與權限異動通知（清快取 + SignalR）
        services.AddScoped<IRoleEffectivePermissionProvider, RoleEffectivePermissionProvider>();
        services.AddScoped<IPermissionChangeNotifier, PermissionChangeNotifier>();
        services.AddScoped<IRoleAuditService, RoleAuditService>();
        services.AddScoped<IRoleGovernanceService, RoleGovernanceService>();
        services.AddScoped<SGSFramework.Core.Abstractions.Governance.IWorkflowGovernanceSettings, WorkflowGovernanceSettings>();
        // 註冊執行期作用域服務
        services.AddScoped<ILabFunctionScopeService, LabFunctionScopeService>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<ILabAuditService, LabAuditService>();
        services.AddScoped<IUserRuntimeScopeService, UserRuntimeScopeService>();
        // 報告資料層授權（類別 × 實驗室 × 密級 × 狀態 × 簽署資格）
        services.AddScoped<IReportAccessAuthorizationService, ReportAccessAuthorizationService>();
        services.AddScoped<IReportCategoryManagementService, ReportCategoryManagementService>();
        // 註冊權限遮罩服務
        services.AddScoped<IPermissionBitmaskService, PermissionBitmaskService>();
        return services;
    }

    /// <summary>
    /// 註冊 Token Bucket 身分驗證與動態權限服務 (預設 TRole 為 ApplicationRole)
    /// </summary>
    public static IServiceCollection AddTokenBucketAuthentication<TDbContext, TUser>(
        this IServiceCollection services,
        Action<AuthTokenBucketOptions> configureOptions,
        params Assembly[] assembliesToScan)
        where TDbContext : DbContext, ITokenDbContext
        where TUser : ApplicationUser, new()
    {
        return services.AddTokenBucketAuthentication<TDbContext, TUser, ApplicationRole>(configureOptions, assembliesToScan);
    }
}