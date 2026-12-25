using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using SGSFramework.Core.Health;
using static SGSFramework.Core.Security.DataProtection.DataProtectionHostingExtensions;

namespace PhysLIMS.API.Health;

public static class HealthEndpointExtensions
{
    private const string RateLimitPolicy = "health";

    /// <summary>註冊健康檢查：Options、內建探針、三組 IHealthCheck（live / ready / startup）與匿名端點限流。</summary>
    public static IServiceCollection AddPhysLimsHealth(this IServiceCollection services, IConfiguration config,
        DataProtectionSetup dataProtection)
    {
        services.AddOptions<HealthOptions>().Bind(config.GetSection(HealthOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<StartupGate>();
        services.AddSingleton(dataProtection);
        services.AddSingleton<IHealthProbe, SelfLiveProbe>();
        services.AddSingleton<IHealthProbe, StartupProbe>();
        services.AddSingleton<IHealthProbe, CoreDbProbe>();
        services.AddSingleton<IHealthProbe, LogDbProbe>();
        services.AddSingleton<IHealthProbe, PluginLoadProbe>();
        services.AddSingleton<IHealthProbe, DataProtectionKeysProbe>();

        var hc = services.AddHealthChecks();
        foreach (var tag in new[] { HealthProbeTags.Live, HealthProbeTags.Ready, HealthProbeTags.Startup })
        {
            var t = tag;
            hc.Add(new HealthCheckRegistration(t,
                sp => new ProbeHealthCheck(sp, t, sp.GetRequiredService<TimeProvider>(),
                    sp.GetRequiredService<IOptions<HealthOptions>>(), sp.GetRequiredService<ILogger<ProbeHealthCheck>>()),
                failureStatus: null, tags: [t]));
        }

        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // 回應內容 (RFC 9457 ProblemDetails) 由 UseStatusCodePages 補寫；此處僅附帶 Retry-After 讓呼叫端知道多久後重試
            o.OnRejected = (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                return ValueTask.CompletedTask;
            };
            o.AddPolicy(RateLimitPolicy, ctx =>
            {
                var limit = ctx.RequestServices.GetRequiredService<IOptions<HealthOptions>>().Value.RateLimitPerMinute;
                return RateLimitPartition.GetFixedWindowLimiter(
                    ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = limit,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0
                    });
            });
        });
        return services;
    }

    /// <summary>於 UseRouting 之後呼叫；啟動完成時標記 StartupGate。</summary>
    public static WebApplication UsePhysLimsHealthPipeline(this WebApplication app)
    {
        var gate = app.Services.GetRequiredService<StartupGate>();
        app.Lifetime.ApplicationStarted.Register(gate.MarkStarted);
        app.UseRateLimiter();
        return app;
    }

    /// <summary>映射匿名健康端點（僅回狀態字串，不洩漏細節）。須放在 MapControllers 旁、SPA 後備路由之前。</summary>
    public static IEndpointRouteBuilder MapPhysLimsHealth(this IEndpointRouteBuilder endpoints)
    {
        MapOne(endpoints, "/health/live", HealthProbeTags.Live);
        MapOne(endpoints, "/health/ready", HealthProbeTags.Ready);
        MapOne(endpoints, "/health/startup", HealthProbeTags.Startup);
        return endpoints;
    }

    private static void MapOne(IEndpointRouteBuilder endpoints, string path, string tag) =>
        endpoints.MapHealthChecks(path, new HealthCheckOptions
        {
            Predicate = r => r.Tags.Contains(tag),
            ResultStatusCodes =
            {
                [HealthStatus.Healthy] = StatusCodes.Status200OK,
                [HealthStatus.Degraded] = StatusCodes.Status200OK, // 降級仍可接流量
                [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable
            },
            ResponseWriter = (ctx, report) =>
            {
                ctx.Response.ContentType = "text/plain; charset=utf-8";
                ctx.Response.Headers.CacheControl = "no-store";
                return ctx.Response.WriteAsync(report.Status.ToString(), ctx.RequestAborted);
            }
        }).AllowAnonymous().RequireRateLimiting(RateLimitPolicy);
}
