using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SGSFramework.Core.Abstractions.Adapters;
using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.Core.FileManagement;
using SGSFramework.Core.FileStorages;
using SGSFramework.Core.Generators;
using SGSFramework.Core.Identiies.CurrentUser;
using SGSFramework.Core.Identiies.Tenants;
using SGSFramework.Core.Identities.Services;
using SGSFramework.Core.Services;
using ZiggyCreatures.Caching.Fusion;

namespace SGSFramework.Core.Extensions
{
    public static class SGSFrameworkCoreExtensions
    {
        // 注入 SGSFramework.Core 的服務 
        public static void AddSGSFrameworkCore(this WebApplicationBuilder builder)
        {

            ArgumentNullException.ThrowIfNull(builder, nameof(builder));

            builder.Services.AddSingleton<IGuidGenerator, SystemGuidGenerator>();

            // MemoryCache
            builder.Services.AddMemoryCache();
            // 註冊 FusionCache 並設定全域預設選項
            // 🟢 FusionCache 2.x 建議的標準 Builder 模式寫法
            builder.Services.AddFusionCache()
                .TryWithAutoSetup()
                .WithDefaultEntryOptions(new FusionCacheEntryOptions
                {
                    Duration = TimeSpan.FromMinutes(10),
                    IsFailSafeEnabled = true,
                    FailSafeMaxDuration = TimeSpan.FromHours(1)
                });


            //註冊 HttpContextAccessor 以便在服務中存取 HttpContext (例如：取得使用者資訊、請求相關資料等)
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
            builder.Services.AddScoped<ITenantService, NullTenantService>();

            #region IO
            // 設定 Kestrel 伺服器預設請求上限（安全基線 10MB；合法大檔端點須各自以 [RequestSizeLimit] 或 IHttpMaxRequestBodySizeFeature 明確放寬）
            builder.Services.Configure<KestrelServerOptions>(options =>
            {
                options.Limits.MaxRequestBodySize = 10 * 1024 * 1024;
            });

            // 設定 HTTP Form / Multipart 預設傳輸限制（防範 CWE-400 記憶體與執行緒耗盡）
            builder.Services.Configure<FormOptions>(x =>
            {
                x.ValueLengthLimit = 4 * 1024 * 1024;
                x.MultipartBodyLengthLimit = 10 * 1024 * 1024;
                x.MultipartBoundaryLengthLimit = 128;
                x.MultipartHeadersCountLimit = 16;
                x.MultipartHeadersLengthLimit = 16 * 1024;
            });
            // 註冊檔案儲存服務 (LocalFileStorageHelper)
            builder.Services.AddScoped(typeof(IFileStorageHelper<>), typeof(LocalFileStorageHelper<>));
            #endregion

            // 使用 TryAddScoped 註冊 Fallback 的 Null 服務
            // 若 SGS.Modules.ORG 在後續階段有註冊真實實作，將會自動覆蓋此預設項目
            builder.Services.TryAddScoped<IOrganizationIntegrationService, NullOrganizationIntegrationService>();

            // 檔案管理：SGS.Modules.FMS 外掛載入時以 AddScoped 覆蓋；未安裝時回應 503（模組未安裝）
            builder.Services.TryAddScoped<IFileManagementService, NullFileManagementService>();

            // 公司工作日曆：SGS.Modules.CAL 外掛載入時以 AddScoped 覆蓋；未安裝時沒有假日例外（純週一至週五）
            builder.Services.TryAddScoped<SGSFramework.Core.Calendars.IWorkCalendarProvider, SGSFramework.Core.Calendars.NullWorkCalendarProvider>();

            // 報價 → 專案合約：SGS.Modules.PMS 外掛載入時以 AddScoped 覆蓋；未安裝時報價模組無法自動建立合約（503）
            builder.Services.TryAddScoped<SGSFramework.Core.ProjectContracts.IQuoteContractIntegration, SGSFramework.Core.ProjectContracts.NullQuoteContractIntegration>();
            builder.Services.TryAddScoped<SGSFramework.Core.ProjectContracts.IMeetingProjectLookup, SGSFramework.Core.ProjectContracts.NullMeetingProjectLookup>();
            builder.Services.TryAddScoped<SGSFramework.Core.ProjectContracts.IMeetingTaskWriteback, SGSFramework.Core.ProjectContracts.NullMeetingTaskWriteback>();

            // 日誌儲存：SGS.Modules.LOG 外掛載入時以 AddSingleton 覆蓋；未安裝時落檔緩衝（Log_Buffer），恢復後回補
            builder.Services.TryAddSingleton<SGSFramework.Core.Logging.ISystemLogStore, SGSFramework.Core.Logging.NullSystemLogStore>();
            builder.Services.TryAddSingleton<SGSFramework.Core.Logging.ISecurityLogStore, SGSFramework.Core.Logging.NullSecurityLogStore>();

            // 使用者通知：SGS.Modules.NTF 外掛載入時以 AddScoped 覆蓋；未安裝時不發送（業務流程照常）
            builder.Services.TryAddScoped<SGSFramework.Core.UserNotifications.IUserNotificationPublisher, SGSFramework.Core.UserNotifications.NullUserNotificationPublisher>();

            // 工作流程起單：SGS.Modules.WFL 外掛載入時以 AddScoped 覆蓋；未安裝時 IsAvailable=false，業務模組維持原本審批
            builder.Services.TryAddScoped<SGSFramework.Core.Workflows.IWorkflowLauncher, SGSFramework.Core.Workflows.NullWorkflowLauncher>();

            // 共用 AI 管線（AiGateway 組態，預設關閉）、GPU 算力排程（跨外掛共用單一槽）與需求文件文字萃取
            SGSFramework.Core.Ai.AiServiceCollectionExtensions.AddSGSFrameworkAi(builder.Services);

            // AI 需求分析（SGS.Modules.REQ）跨模組契約：各自由 MTG／PMS／QTN 外掛以 AddScoped 覆蓋；未安裝時回報 503
            builder.Services.TryAddScoped<SGSFramework.Core.ProjectContracts.IMeetingTranscriptSource, SGSFramework.Core.ProjectContracts.NullMeetingTranscriptSource>();
            builder.Services.TryAddScoped<SGSFramework.Core.ProjectContracts.IRequirementTaskWriteback, SGSFramework.Core.ProjectContracts.NullRequirementTaskWriteback>();
            builder.Services.TryAddScoped<SGSFramework.Core.ProjectContracts.IRequirementQuoteDraft, SGSFramework.Core.ProjectContracts.NullRequirementQuoteDraft>();
            builder.Services.TryAddScoped<SGSFramework.Core.ProjectContracts.IRequirementOpportunityLookup, SGSFramework.Core.ProjectContracts.NullRequirementOpportunityLookup>();
            builder.Services.TryAddScoped<SGSFramework.Core.ProjectContracts.IChangeRequestIntake, SGSFramework.Core.ProjectContracts.NullChangeRequestIntake>();


        }
    }
}