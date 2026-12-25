using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SGS.Modules.HLT.Application.Options;
using SGS.Modules.HLT.Application.Probes;
using SGS.Modules.HLT.Application.Services;
using SGSFramework.Core.Health;

namespace SGS.Modules.HLT.Application.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>註冊 HLT Application 層：設定、deep 探針與探針執行器。探針以 IHealthProbe 註冊，Host 聚合器與本模組執行器皆可解析。</summary>
    public static IServiceCollection AddModuleHltApplication(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<HealthMonitorOptions>()
            .Bind(configuration.GetSection(HealthMonitorOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpClient();

        services.AddSingleton<IHealthProbe, DiskSpaceProbe>();
        services.AddSingleton<IHealthProbe, ResourceProbe>();
        services.AddSingleton<IHealthProbe, SmtpProbe>();

        // 外部 HTTP 相依於註冊時依組態展開（HealthMonitor:HttpTargets）
        var targets = configuration.GetSection(HealthMonitorOptions.SectionName).Get<HealthMonitorOptions>()?.HttpTargets ?? [];
        foreach (var t in targets.Where(t => !string.IsNullOrWhiteSpace(t.Name) && !string.IsNullOrWhiteSpace(t.Url)))
        {
            var target = t;
            services.AddSingleton<IHealthProbe>(sp => new HttpDependencyProbe(target, sp.GetRequiredService<IHttpClientFactory>()));
        }

        services.AddSingleton<IHealthProbeRunner, HealthProbeRunner>();
        return services;
    }
}
