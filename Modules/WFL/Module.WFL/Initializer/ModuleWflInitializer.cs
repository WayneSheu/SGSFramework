using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using SGS.Modules.WFL.Application.Extensions;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Extensions;
using SGS.Modules.WFL.Infrastructure.Services;
using SGSFramework.Core.Controllers.Providers;
using SGSFramework.ModulePlugin.Abstractions;

namespace SGS.Modules.WFL.Initializer;

/// <summary>
/// WFL（工作流程）外掛模組初始化器：註冊 DI、啟動時套用 wf schema 遷移、種子內建流程定義並回報健康狀態。
/// </summary>
public sealed class ModuleWflInitializer : IModuleInitializer
{
    private static readonly SemaphoreSlim MigrationLock = new(1, 1);
    private static volatile bool _isMigrated;

    private IServiceProvider? _serviceProvider;
    private bool _isInitialized;

    public string ModuleName => "SGS.Modules.WFL";

    private readonly Type[] _requiredServices =
    [
        typeof(WFLDbContext),
        typeof(WflMigrationService),
        typeof(SGS.Modules.WFL.Application.Services.ApprovalDecisionService),
        typeof(SGS.Modules.WFL.Application.Services.WorkflowDefinitionService),
        typeof(SGSFramework.Core.Workflows.IWorkflowLauncher)
    ];

    public ModuleHealthReport GetHealthStatus()
    {
        if (_serviceProvider is null)
        {
            return new ModuleHealthReport(ModuleName, TimeSpan.Zero, false, GC.GetTotalMemory(false));
        }

        bool isHealthy;
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var provider = scope.ServiceProvider;

            var dbContext = provider.GetService<WFLDbContext>();
            bool dbConnected = dbContext is not null && dbContext.Database.CanConnect();
            isHealthy = dbConnected && CheckDependencies(provider) && _isInitialized;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[{ModuleName}] 健康檢查執行期間發生例外異常。", ModuleName);
            isHealthy = false;
        }

        return new ModuleHealthReport(ModuleName, TimeSpan.Zero, isHealthy, GC.GetTotalMemory(false));
    }

    public IServiceCollection RegisterDependencies(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        try
        {
            Log.Information(">>> 正在註冊模組: {ModuleName} 的依賴項目", ModuleName);

            services.AddModuleWflInfrastructure(configuration);
            services.AddModuleWflApplication(configuration);

            // 配置 Dynamic Controller 特性提供者
            services.AddControllers()
                    .ConfigureApplicationPartManager(manager =>
                    {
                        manager.FeatureProviders.Add(new InternalControllerFeatureProvider());
                    });

            Log.Information("模組 {ModuleName} 依賴註冊完成。", ModuleName);
            return services;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "模組 {ModuleName} 依賴註冊失敗。", ModuleName);
            throw new InvalidOperationException($"模組:{ModuleName} 初始化失敗，原因:{ex.Message}", ex);
        }
    }

    public async Task OnApplicationConfigureAsync(IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        _serviceProvider = app.ApplicationServices;

        if (_isMigrated)
        {
            Log.Debug("[{ModuleName}] 模組資料庫遷移已於先前完成，跳過重複執行。", ModuleName);
            return;
        }

        await MigrationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_isMigrated) return;

            using var scope = app.ApplicationServices.CreateScope();
            var migrationService = scope.ServiceProvider.GetService<WflMigrationService>()
                ?? throw new InvalidOperationException($"無法自 DI 容器取得 {ModuleName} 之 WflMigrationService 實例。");

            Log.Information("開始執行 {ModuleName} 模組資料庫自動遷移 (Schema: wf)...", ModuleName);
            await migrationService.MigrateAsync().ConfigureAwait(false);

            // 內建流程定義（定義鍵不存在時才建立）
            var seeder = scope.ServiceProvider.GetRequiredService<SGS.Modules.WFL.Application.Extensions.WflSeeder>();
            await seeder.SeedAsync().ConfigureAwait(false);

            _isMigrated = true;
            _isInitialized = true;
            Log.Information("{ModuleName} 模組資料庫遷移作業成功完成。", ModuleName);
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "{ModuleName} 資料庫遷移作業失敗！", ModuleName);
            throw;
        }
        finally
        {
            MigrationLock.Release();
        }
    }

    private bool CheckDependencies(IServiceProvider provider)
    {
        foreach (var serviceType in _requiredServices)
        {
            if (provider.GetService(serviceType) is null)
            {
                Log.Warning("[{ModuleName}] 缺少必要依賴服務: {ServiceType}", ModuleName, serviceType.Name);
                return false;
            }
        }
        return true;
    }
}
