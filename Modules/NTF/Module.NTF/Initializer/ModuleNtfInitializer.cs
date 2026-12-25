using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using SGS.Modules.NTF.Application.Extensions;
using SGS.Modules.NTF.Infrastructure.Dbcontexts;
using SGS.Modules.NTF.Infrastructure.Extensions;
using SGS.Modules.NTF.Infrastructure.Services;
using SGSFramework.Core.Controllers.Providers;
using SGSFramework.ModulePlugin.Abstractions;

namespace SGS.Modules.NTF.Initializer;

/// <summary>NTF 通知中心外掛模組初始化器：註冊通知發送、收件匣與清理服務，啟動時套用 ntf schema 遷移。</summary>
public sealed class ModuleNtfInitializer : IModuleInitializer
{
    private static readonly SemaphoreSlim MigrationLock = new(1, 1);
    private static volatile bool _isMigrated;

    private IServiceProvider? _serviceProvider;

    public string ModuleName => "SGS.Modules.NTF";

    private readonly Type[] _requiredServices = [typeof(NTFDbContext), typeof(SGSFramework.Core.UserNotifications.IUserNotificationPublisher), typeof(NtfMigrationService)];

    public ModuleHealthReport GetHealthStatus()
    {
        if (_serviceProvider is null)
            return new ModuleHealthReport(ModuleName, TimeSpan.Zero, false, GC.GetTotalMemory(false));

        bool healthy;
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var db = scope.ServiceProvider.GetService<NTFDbContext>();
            healthy = db is not null && db.Database.CanConnect()
                      && _requiredServices.All(t => scope.ServiceProvider.GetService(t) is not null);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[{ModuleName}] 健康檢查執行期間發生例外異常。", ModuleName);
            healthy = false;
        }

        return new ModuleHealthReport(ModuleName, TimeSpan.Zero, healthy, GC.GetTotalMemory(false));
    }

    public IServiceCollection RegisterDependencies(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        try
        {
            Log.Information(">>> 正在註冊模組: {ModuleName} 的依賴項目", ModuleName);
            services.AddModuleNtfInfrastructure(configuration);
            services.AddModuleNtfApplication(configuration);
            services.AddControllers()
                    .ConfigureApplicationPartManager(m => m.FeatureProviders.Add(new InternalControllerFeatureProvider()));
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

        if (_isMigrated) return;

        await MigrationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_isMigrated) return;

            using var scope = app.ApplicationServices.CreateScope();
            var migrationService = scope.ServiceProvider.GetService<NtfMigrationService>()
                ?? throw new InvalidOperationException($"無法自 DI 容器取得 {ModuleName} 之 NtfMigrationService 實例。");

            Log.Information("開始執行 {ModuleName} 模組資料庫自動遷移 (Schema: ntf)...", ModuleName);
            await migrationService.MigrateAsync().ConfigureAwait(false);
            _isMigrated = true;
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
}
