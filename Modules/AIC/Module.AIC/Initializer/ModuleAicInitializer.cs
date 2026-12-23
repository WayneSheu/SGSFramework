using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using SGS.Modules.AIC.Application.Extensions;
using SGS.Modules.AIC.Application.Services;
using SGSFramework.Core.Ai;
using SGSFramework.Core.Controllers.Providers;
using SGSFramework.ModulePlugin.Abstractions;

namespace SGS.Modules.AIC.Initializer;

/// <summary>
/// AIC AI 算力排程外掛模組初始化器：以完整版取代 Core 的基本版排程器。排程狀態只存在記憶體，無資料表與遷移。
/// </summary>
public sealed class ModuleAicInitializer : IModuleInitializer
{
    private IServiceProvider? _serviceProvider;

    public string ModuleName => "SGS.Modules.AIC";

    /// <summary>健康條件：作用中的排程器確實為本模組的完整版。</summary>
    public ModuleHealthReport GetHealthStatus() =>
        new(ModuleName, TimeSpan.Zero, _serviceProvider?.GetService<IAiTaskScheduler>() is AiTaskScheduler, GC.GetTotalMemory(false));

    public IServiceCollection RegisterDependencies(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddModuleAicApplication();
        services.AddControllers()
                .ConfigureApplicationPartManager(manager => manager.FeatureProviders.Add(new InternalControllerFeatureProvider()));

        Log.Information("模組 {ModuleName} 依賴註冊完成。", ModuleName);
        return services;
    }

    public Task OnApplicationConfigureAsync(IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        _serviceProvider = app.ApplicationServices;
        return Task.CompletedTask;
    }
}
