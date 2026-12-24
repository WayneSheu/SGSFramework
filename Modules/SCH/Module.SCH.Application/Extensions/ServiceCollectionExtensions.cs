using Enterprise.HttpSdk.Extensions;
using Hangfire;
using Hangfire.SqlServer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGSFramework.Core.Configurations;
using SGSFramework.Core.Scheduling;
using Hangfire.Common;
using SGS.Modules.SCH.Application.Abstractions;
using SGS.Modules.SCH.Application.Hosting;
using SGS.Modules.SCH.Application.Http;
using SGS.Modules.SCH.Application.Jobs;
using SGS.Modules.SCH.Application.Maintenance;
using SGS.Modules.SCH.Application.Options;
using SGS.Modules.SCH.Application.Services;

namespace SGS.Modules.SCH.Application.Extensions;

/// <summary>
/// 排程框架 (Hangfire) 註冊。
/// <para>
/// 架構：Hangfire 週期作業 → SchedulerApiClient（系統帳號 Client Credentials 權杖）→ 內部 API（[RequiresSystemScope]）。
/// 作業本身不直接操作資料，所有授權、稽核（CreatedBy = 系統帳號 ID）、撤銷檢查都沿用 API 既有管線；
/// 停用 / 凍結系統帳號即可立即中止所有排程的實際執行。
/// </para>
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 註冊排程模組 Application 層與內建作業（資料庫完整 / 差異備份、定期權限覆核、日誌清除、檔案清除）。
    /// Scheduler:Enabled = false 時僅註冊備份服務與作業清單（內部端點仍可由外部排程器呼叫），不啟動 Hangfire。
    /// 由 ModuleSchInitializer 呼叫（外掛模組，於 Host AddTokenBucketSecurity 前載入）。
    /// </summary>
    public static IServiceCollection AddModuleSchApplication(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddValidatedOptions<SchedulerOptions>(SchedulerOptions.SectionName)
            .Validate(o => !o.Enabled || o.ApiBaseAddress is { IsAbsoluteUri: true },
                "Scheduler:ApiBaseAddress 必須為絕對網址（排程作業呼叫內部 API 的位址）。")
            .Validate(o => !o.Enabled ||
                           (!string.IsNullOrWhiteSpace(o.SystemAccount.ClientId) && !string.IsNullOrWhiteSpace(o.SystemAccount.ClientSecret)),
                "Scheduler:SystemAccount 需設定 ClientId 與 ClientSecret（金鑰請以環境變數 Scheduler__SystemAccount__ClientSecret 注入）。");

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<IDatabaseBackupService, SqlServerDatabaseBackupService>();
        services.TryAddScoped<ILogCleanupService, LogCleanupService>();

        // 作業類別一律註冊（供作業清單與 DI 啟動驗證），其相依的 SchedulerApiClient 亦須一律可解析；
        // 停用時具名 HttpClient 不掛系統帳號 Handler，但作業也不會被排入執行
        services.AddHttpClient();
        services.TryAddTransient<SchedulerApiClient>();

        // 內建週期作業（預設值，可由 Scheduler:Jobs:{Id} 覆寫 Enabled / Cron / TimeZone）
        services.AddRecurringJob<DatabaseFullBackupJob>(DatabaseFullBackupJob.JobId, "資料庫完整備份", "0 2 * * *");
        services.AddRecurringJob<DatabaseDifferentialBackupJob>(DatabaseDifferentialBackupJob.JobId, "資料庫差異備份", "0 13 * * *", enabledByDefault: false);
        services.AddRecurringJob<AccessReviewCampaignJob>(AccessReviewCampaignJob.JobId, "定期權限覆核", "0 8 1 1,4,7,10 *");
        services.AddRecurringJob<LogCleanupJob>(LogCleanupJob.JobId, "日誌清除", "30 3 * * *");

        // 日誌庫年度換庫準備（端點由 SGS.Modules.LOG 外掛提供）：僅於設定換庫帳號連線時註冊，未設定時不產生每年失敗的作業。
        // 只做到「備份並還原為待核准的冷庫」，不可逆的刪除舊熱庫 / 建立新熱庫需管理者核准
        if (!string.IsNullOrWhiteSpace(configuration["PersistentSettings:ConnectionStrings:RotationConnection"])
            && !string.IsNullOrWhiteSpace(configuration["PersistentSettings:ConnectionStrings:LogConnection"]))
        {
            services.AddRecurringJob<LogRotationPrepareJob>(LogRotationPrepareJob.JobId, "日誌庫換庫準備", "0 1 1 1 *");
        }

        // 已刪除檔案清除（端點由 SGS.Modules.FMS 外掛提供）：僅於 FileManagement:Enabled 時註冊，避免模組未啟用時每日失敗告警
        if (configuration.GetValue<bool>("FileManagement:Enabled"))
        {
            services.AddRecurringJob<FilePurgeJob>(FilePurgeJob.JobId, "已刪除檔案清除", "0 4 * * *");
        }

        // PMS 排程作業：CR 評估逾期提醒、月度維運報告自動產生（端點由 SGS.Modules.PMS 外掛提供）：僅於 ProjectManagement:Enabled 時註冊，
        // 避免未部署專案管理模組時每個工作日失敗告警。預設平日 09:00（台灣時間），工作日由 PMS 端再依國定假日判斷
        if (configuration.GetValue<bool>("ProjectManagement:Enabled"))
        {
            services.AddRecurringJob<PmsCrEvalWatchJob>(PmsCrEvalWatchJob.JobId, "PMS CR 評估逾期提醒", "0 9 * * 1-5");
            // 合約履約每日監看（協力遲延提醒、審查擬制通過、擬制驗收、付款放行與提醒）：平日 09:00，PMS 端再依國定假日判斷工作日
            services.AddRecurringJob<PmsContractWatchJob>(PmsContractWatchJob.JobId, "PMS 合約履約每日監看", "0 9 * * 1-5");
            // 每天 18:00（台灣時間）執行；是否為月底最後工作日／月初補產日由 PMS 端依國定假日判斷，故不必在假日調整 cron
            services.AddRecurringJob<PmsMonthlyReportJob>(PmsMonthlyReportJob.JobId, "PMS 月度維運報告自動產生", "0 18 * * *");
            // 協力逾期自動升級（自動起 WFL 流程，須使用者同意才開）：平日 09:30，另需 ProjectManagement:CoopEscalationEnabled 為 true
            if (configuration.GetValue<bool>("ProjectManagement:CoopEscalationEnabled"))
            {
                services.AddRecurringJob<PmsCoopEscalationJob>(PmsCoopEscalationJob.JobId, "PMS 協力逾期自動升級", "30 9 * * 1-5");
            }
        }

        // CAL 排程作業（端點由 SGS.Modules.CAL 外掛提供）：僅於 Calendar:Enabled 時註冊，避免未部署行事曆模組時持續失敗告警。
        // 政府辦公日曆每月 1 日 03:00 自動同步（伺服器須能連外網）；活動提醒每 5 分鐘掃描一次到期提醒
        if (configuration.GetValue<bool>("Calendar:Enabled"))
        {
            services.AddRecurringJob<CalHolidaySyncJob>(CalHolidaySyncJob.JobId, "CAL 政府辦公日曆同步", "0 3 1 * *");
            services.AddRecurringJob<CalEventReminderJob>(CalEventReminderJob.JobId, "CAL 活動提醒派送", "*/5 * * * *");
        }

        // QTN 排程作業（端點由 SGS.Modules.QTN 外掛提供）：僅於 Quotation:Enabled 時註冊。
        // 報價到期每日 07:30；CR 評估逾期與結案復盤逾期平日早上提醒（工作日由 QTN 端依國定假日計算期限）
        if (configuration.GetValue<bool>("Quotation:Enabled"))
        {
            services.AddRecurringJob<QtnQuoteExpiryJob>(QtnQuoteExpiryJob.JobId, "QTN 報價到期掃描", "30 7 * * *");
            services.AddRecurringJob<QtnCrOverdueJob>(QtnCrOverdueJob.JobId, "QTN CR 評估逾期提醒", "0 9 * * 1-5");
            services.AddRecurringJob<QtnVarianceDueJob>(QtnVarianceDueJob.JobId, "QTN 結案復盤逾期提醒", "30 9 * * 1-5");
        }

        // MTG 排程作業（端點由 SGS.Modules.MTG 外掛提供）：僅於設定錄音保存天數（Meeting:AudioRetentionDays > 0）時註冊，
        // 沒設定就代表錄音不自動刪除，不該每天產生一筆什麼都沒做的作業。每日 04:30（FMS 已刪除檔案清除之後），
        // 這裡刪除的是「超過保存期限的錄音」（FMS 虛擬刪除，實體檔案由 FMS 的保留期排程再清）
        if (configuration.GetValue<int>("Meeting:AudioRetentionDays") > 0)
        {
            services.AddRecurringJob<MtgAudioRetentionJob>(MtgAudioRetentionJob.JobId, "MTG 過期錄音清除", "30 4 * * *");
        }

        // DFM 排程作業（端點由 SGS.Modules.DFM 外掛提供）：僅於設定未連結上傳保留時數（Dfm:OrphanUploadRetentionHours > 0）時註冊。
        // 每日 03:50：清除上傳後超過保留時數仍未存入任何填寫紀錄的附件 / 簽名（FMS 虛擬刪除，實體檔由 FMS 保留期排程再清）
        if (configuration.GetValue<int>("Dfm:OrphanUploadRetentionHours") > 0)
        {
            services.AddRecurringJob<DfmOrphanUploadPurgeJob>(DfmOrphanUploadPurgeJob.JobId, "DFM 未連結上傳清除", "50 3 * * *");
        }

        // WFL 簽核逾期巡檢（端點由 SGS.Modules.WFL 外掛提供）：僅於 Wfl:SlaPatrolEnabled 時註冊，每 15 分鐘（排程管理頁可調整）。
        // 排程帳號須在系統帳號管理授與 scope：wfl.sla.patrol
        if (configuration.GetValue<bool>("Wfl:SlaPatrolEnabled"))
        {
            services.AddRecurringJob<WflSlaPatrolJob>(WflSlaPatrolJob.JobId, "WFL 簽核逾期巡檢", "*/15 * * * *");
        }

        // HLT 健康探針定期執行（端點由 SGS.Modules.HLT 外掛提供）：僅於 HealthMonitor:Enabled 時註冊，每 5 分鐘（排程管理頁可調整，下限 5 分鐘）
        if (configuration.GetValue<bool>("HealthMonitor:Enabled"))
        {
            services.AddRecurringJob<HealthProbeJob>(HealthProbeJob.JobId, "健康探針檢查", "*/5 * * * *");
            services.AddRecurringJob<HealthPurgeJob>(HealthPurgeJob.JobId, "健康歷史清理", "30 3 * * *");
        }

        // AGW AI 用量清理（端點由 SGS.Modules.AGW 外掛提供）：僅於 AiGateway:Enabled 且 AiGateway:Governance:PurgeJobEnabled 時註冊。
        // 排程帳號須在系統帳號管理授與 scope：agw.usage.purge
        if (configuration.GetValue<bool>("AiGateway:Enabled") && configuration.GetValue<bool>("AiGateway:Governance:PurgeJobEnabled"))
        {
            services.AddRecurringJob<AiUsagePurgeJob>(AiUsagePurgeJob.JobId, "AI 用量清理", "55 3 * * *");
        }

        // NTF 過期通知清理（端點由 SGS.Modules.NTF 外掛提供）：僅於 Notification:Enabled 時註冊，避免未部署通知模組時每日失敗告警。每日 03:40
        if (configuration.GetValue<bool>("Notification:Enabled"))
        {
            services.AddRecurringJob<NtfCleanupJob>(NtfCleanupJob.JobId, "過期通知清理", "40 3 * * *");
        }

        // Hangfire 只序列化 Core 的 IScheduledJobDispatcher（Default ALC），再由此實作依作業 ID 執行外掛內的作業類別
        services.TryAddSingleton<ScheduledJobCatalog>();
        services.TryAddScoped<IScheduledJobDispatcher, ScheduledJobDispatcher>();

        var options = configuration.GetSection(SchedulerOptions.SectionName).Get<SchedulerOptions>() ?? new SchedulerOptions();
        if (!options.Enabled)
        {
            return services;
        }

        // 系統帳號 (M2M) HttpClient：權杖換發 / 快取 / 401 自動重新換發、CorrelationId、重試與斷路器
        services.AddSystemAccountHttpClient(
            SchedulerApiClient.HttpClientName,
            SchedulerApiClient.AccountName,
            client =>
            {
                client.BaseAddress = options.ApiBaseAddress;
                client.Timeout = Timeout.InfiniteTimeSpan; // 由 SchedulerApiClient 依作業決定逾時
            },
            account =>
            {
                configuration.GetSection($"{SchedulerOptions.SectionName}:SystemAccount").Bind(account);
                account.TokenEndpoint ??= new Uri(options.ApiBaseAddress!, "api/v1/system-accounts/token");
            });

        services.AddHangfire((sp, hangfire) =>
        {
            var scheduler = sp.GetRequiredService<IOptions<SchedulerOptions>>().Value;
            var connections = sp.GetRequiredService<IOptions<PersistentConnectionOptions>>().Value;

            if (scheduler.Storage.PrepareSchemaIfNecessary)
            {
                InstallSchema(connections, scheduler.Storage.SchemaName, sp.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ServiceCollectionExtensions)));
            }

            // 執行紀錄 + 最終失敗告警（每次嘗試一筆，見 JobRunRecorderFilter）
            hangfire.UseFilter(ActivatorUtilities.CreateInstance<JobRunRecorderFilter>(sp));

            // 派送作業共用同一介面方法：各作業的重試策略與防重複執行改由此提供者依作業 ID 套用
            RegisterFilterProvider(new ScheduledJobFilterProvider(sp.GetRequiredService<ScheduledJobCatalog>()));

            hangfire
                .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
                .UseSimpleAssemblyNameTypeSerializer()
                .UseRecommendedSerializerSettings()
                .UseSqlServerStorage(
                    () => new SqlConnection(connections.DefaultConnection),
                    new SqlServerStorageOptions
                    {
                        SchemaName = scheduler.Storage.SchemaName,
                        PrepareSchemaIfNecessary = false, // 執行期帳號不具 DDL 權限，結構由 InstallSchema 以部署帳號建立
                        CommandBatchMaxTimeout = TimeSpan.FromMinutes(5),
                        SlidingInvisibilityTimeout = TimeSpan.FromMinutes(5),
                        QueuePollInterval = TimeSpan.Zero,
                        UseRecommendedIsolationLevel = true,
                        DisableGlobalLocks = true
                    });
        });

        if (options.ServerEnabled)
        {
            services.AddHangfireServer(server =>
            {
                server.ServerName = $"{Environment.MachineName}:{Environment.ProcessId}";
                server.Queues = options.Server.Queues is { Length: > 0 } queues ? queues : ["default"];
                if (options.Server.WorkerCount > 0) server.WorkerCount = options.Server.WorkerCount;
            });
        }

        // Hangfire 健康探針（IHealthProbe 契約位於 Core，HLT 執行器與 Host 聚合器以 DI 解析）
        services.AddSingleton<SGSFramework.Core.Health.IHealthProbe, HangfireHealthProbe>();

        services.AddScoped<IScheduledJobManager, ScheduledJobManager>();
        services.AddHostedService<RecurringJobRegistrar>();
        return services;
    }

    /// <summary>
    /// 註冊自訂週期作業。作業類別以 DI Scope 建立，建議僅以 <see cref="SchedulerApiClient"/> 呼叫標註 RequiresSystemScope 的內部端點。
    /// </summary>
    /// <param name="id">作業 ID（Scheduler:Jobs 的 Key）</param>
    /// <param name="displayName">顯示名稱</param>
    /// <param name="defaultCron">預設 Cron（5 碼）</param>
    /// <param name="enabledByDefault">未設定覆寫時是否啟用</param>
    public static IServiceCollection AddRecurringJob<TJob>(
        this IServiceCollection services, string id, string displayName, string defaultCron, bool enabledByDefault = true)
        where TJob : class, IRecurringJob
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultCron);

        services.TryAddScoped<TJob>();
        services.AddSingleton(new RecurringJobDescriptor(id, typeof(TJob), displayName, defaultCron, enabledByDefault));
        return services;
    }

    /// <summary>
    /// 對應 Hangfire Dashboard（Scheduler:Dashboard:Enabled = true 時）。以 Endpoint 對應，仍經過 UseAuthentication / UseAuthorization。
    /// 由 ModuleSchInitializer.OnApplicationConfigureAsync 呼叫。
    /// </summary>
    public static IEndpointRouteBuilder MapSchedulerDashboard(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var options = endpoints.ServiceProvider.GetRequiredService<IOptions<SchedulerOptions>>().Value;
        if (!options.Enabled || !options.Dashboard.Enabled) return endpoints;

        var readOnly = options.Dashboard.ReadOnly;
        endpoints.MapHangfireDashboard(options.Dashboard.Path, new DashboardOptions
        {
            DashboardTitle = "排程管理",
            Authorization = [new SchedulerDashboardAuthorizationFilter(options.Dashboard.LocalRequestsOnly)],
            IsReadOnlyFunc = _ => readOnly,
            DisplayStorageConnectionString = false,
            AppPath = null
        });

        return endpoints;
    }

    private static ScheduledJobFilterProvider? _filterProvider;

    /// <summary>
    /// 將篩選器提供者加入 Hangfire 全域提供者集合（Hangfire.AspNetCore 以 JobFilterProviders.Providers 作為 IJobFilterProvider）；
    /// 重複呼叫（例如測試重建 Host）時替換舊的實例。
    /// </summary>
    private static void RegisterFilterProvider(ScheduledJobFilterProvider provider)
    {
        lock (JobFilterProviders.Providers)
        {
            if (_filterProvider is not null) JobFilterProviders.Providers.Remove(_filterProvider);
            JobFilterProviders.Providers.Add(provider);
            _filterProvider = provider;
        }
    }

    /// <summary>
    /// 以部署帳號 (MigrationConnection，具 db_ddladmin) 建立 / 升級 Hangfire 資料表；未設定時回退 DefaultConnection。
    /// 失敗僅記錄錯誤：資料表已由 DBA 建立時，執行期仍可正常運作。
    /// </summary>
    private static void InstallSchema(PersistentConnectionOptions connections, string schemaName, ILogger logger)
    {
        var connectionString = string.IsNullOrWhiteSpace(connections.MigrationConnection)
            ? connections.DefaultConnection
            : connections.MigrationConnection;

        try
        {
            using var connection = new SqlConnection(connectionString);
            connection.Open();
            SqlServerObjectsInstaller.Install(connection, schemaName, enableHeavyMigrations: false);
            logger.LogInformation("[Scheduler] Hangfire 資料表結構已就緒（Schema：{Schema}）。", schemaName);
            GrantRuntimeAccess(connection, connections, schemaName, logger);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[Scheduler] 建立 Hangfire 資料表失敗（Schema：{Schema}），請確認部署帳號具 db_ddladmin 或由 DBA 執行 Scheduler 授權腳本。", schemaName);
        }
    }

    /// <summary>
    /// 以部署帳號（Hangfire Schema 擁有者）授予執行期帳號該 Schema 的 DML。
    /// Schema 層級授權會隨 Schema 刪除而消失：資料庫重建後若只靠人工腳本，執行期帳號會缺 SELECT/INSERT/UPDATE 而讓 Hangfire 持續失敗。
    /// 與 SchMigrationService 對 [sch] 的作法一致；冪等，重複 GRANT 無副作用。
    /// </summary>
    private static void GrantRuntimeAccess(SqlConnection connection, PersistentConnectionOptions connections, string schemaName, ILogger logger)
    {
        if (RuntimeGrantee(connections) is not { } runtimeUser) return;
        try
        {
            using var command = connection.CreateCommand();
            // Schema 與帳號名稱皆以參數傳入，於 T-SQL 內以 QUOTENAME 組合，避免注入
            command.CommandText = """
                IF SCHEMA_ID(@schema) IS NOT NULL AND DATABASE_PRINCIPAL_ID(@user) IS NOT NULL
                BEGIN
                    DECLARE @sql nvarchar(600) = N'GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::' + QUOTENAME(@schema) + N' TO ' + QUOTENAME(@user) + N';';
                    EXEC (@sql);
                END
                """;
            command.Parameters.Add(new SqlParameter("@schema", System.Data.SqlDbType.NVarChar, 128) { Value = schemaName });
            command.Parameters.Add(new SqlParameter("@user", System.Data.SqlDbType.NVarChar, 128) { Value = runtimeUser });
            command.ExecuteNonQuery();
            logger.LogInformation("[Scheduler] 已確認執行期帳號具 Hangfire Schema 的 DML 權限（Schema：{Schema}）。", schemaName);
        }
        catch (SqlException ex)
        {
            logger.LogWarning(ex, "[Scheduler] 無法授予執行期帳號 Hangfire Schema 權限（Schema：{Schema}），請由 DBA 執行 docs/sql/20261028_grant_scheduler_hangfire_backup.sql。", schemaName);
        }
    }

    /// <summary>
    /// 需要授權的執行期帳號：DefaultConnection 的 SQL 登入名稱，且與部署帳號不同時才需授權
    /// （未設定 MigrationConnection 時以 DefaultConnection 建表，已是擁有者；Windows 整合驗證無 UserID 時略過）。純函式，公開供單元測試（組件為強式名稱，無法用 InternalsVisibleTo）。
    /// </summary>
    public static string? RuntimeGrantee(PersistentConnectionOptions connections)
    {
        if (string.IsNullOrWhiteSpace(connections.MigrationConnection) || string.IsNullOrWhiteSpace(connections.DefaultConnection)) return null;
        try
        {
            var runtime = new SqlConnectionStringBuilder(connections.DefaultConnection).UserID;
            var deploy = new SqlConnectionStringBuilder(connections.MigrationConnection).UserID;
            return string.IsNullOrWhiteSpace(runtime) || string.Equals(runtime, deploy, StringComparison.OrdinalIgnoreCase) ? null : runtime;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
