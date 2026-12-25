using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.AIC.Application.Options;
using SGS.Modules.AIC.Application.Services;
using SGS.Modules.AIC.Application.Strategies;
using SGS.Modules.AIC.Application.Telemetry;
using SGS.Modules.AIC.Application.Tidal;
using SGSFramework.Core.Ai;
using SGSFramework.Core.Configurations;
using SGSFramework.Core.Health;

namespace SGS.Modules.AIC.Application.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>以完整版排程器與溢出建議取代 Core 的基本實作（Singleton，全行程共用）。</summary>
    public static IServiceCollection AddModuleAicApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddValidatedOptions<AiComputeOptions>(AiComputeOptions.SectionName);
        services.AddSingleton<IValidateOptions<AiComputeOptions>, AiComputeOptionsValidator>();
        services.TryAddSingleton(TimeProvider.System);

        services.AddSingleton<INodeSelectionStrategy, LeastLoadedSelectionStrategy>();
        services.AddSingleton<INodeSelectionStrategy, VramBestFitSelectionStrategy>();
        services.AddKeyedSingleton<IComputePlacementStrategy, LocalOnlyPlacementStrategy>(PlacementStrategyKeys.LocalOnly);
        services.AddKeyedSingleton<IComputePlacementStrategy, LocalFirstBurstPlacementStrategy>(PlacementStrategyKeys.LocalFirstBurst);
        services.AddKeyedSingleton<IComputePlacementStrategy, OffPeakLocalPlacementStrategy>(PlacementStrategyKeys.OffPeakLocal);

        services.AddHttpClient(NodeHttpReader.ClientName, c => c.MaxResponseContentBufferSize = NodeHttpReader.MaxResponseBytes)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddSingleton<NodeHttpReader>();
        services.AddSingleton<DcgmReader>();
        services.AddKeyedSingleton<INodeTelemetryProvider, OpenAiCompatibleTelemetryProvider>(AiNodeEngine.OpenAiCompatible);
        services.AddKeyedSingleton<INodeTelemetryProvider, VllmTelemetryProvider>(AiNodeEngine.Vllm);

        services.AddSingleton<MetricHistory>();
        services.AddSingleton<HardwareMonitor>();
        services.AddSingleton<TidalSchedule>();
        services.AddSingleton<SaturationGate>();
        services.AddSingleton(sp => new AiTaskScheduler(sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<IOptionsMonitor<AiComputeOptions>>(),
            sp.GetRequiredService<TidalSchedule>(), sp.GetServices<INodeSelectionStrategy>(), sp.GetRequiredService<ILogger<AiTaskScheduler>>(),
            sp.GetRequiredService<MetricHistory>()));
        services.Replace(ServiceDescriptor.Singleton<IAiTaskScheduler>(sp => sp.GetRequiredService<AiTaskScheduler>()));
        services.Replace(ServiceDescriptor.Singleton<IAiPlacementAdvisor, ComputePlacementAdvisor>());

        services.AddHostedService<NodeMonitorWorker>();
        services.AddSingleton<IHealthProbe, ComputeHealthProbe>();
        services.AddSingleton<IHealthProbe, HardwareHealthProbe>();
        return services;
    }
}
