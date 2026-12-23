using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SGS.Modules.AIC.Application.Services;
using SGSFramework.Core.Ai;

namespace SGS.Modules.AIC.Application.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>以完整版排程器取代 Core 的 <see cref="BasicAiTaskScheduler"/>（Singleton，全行程共用同一個 GPU 槽）。</summary>
    public static IServiceCollection AddModuleAicApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.Replace(ServiceDescriptor.Singleton<IAiTaskScheduler>(sp => new AiTaskScheduler(sp.GetRequiredService<TimeProvider>())));
        return services;
    }
}
