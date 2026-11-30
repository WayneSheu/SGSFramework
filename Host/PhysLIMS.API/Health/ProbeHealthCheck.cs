using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using SGSFramework.Core.Health;

namespace PhysLIMS.API.Health;

/// <summary>
/// 將所有符合標籤的 <see cref="IHealthProbe"/> 聚合為單一 <see cref="IHealthCheck"/>：
/// 每探針獨立逾時、結果短暫快取、例外一律轉為 Unhealthy（或 Degraded），並併行執行。
/// </summary>
public sealed class ProbeHealthCheck : IHealthCheck
{
    private readonly IServiceProvider _services;
    private readonly string _tag;
    private readonly TimeProvider _time;
    private readonly HealthOptions _options;
    private readonly ILogger<ProbeHealthCheck> _logger;
    private readonly object _gate = new();
    private (DateTimeOffset At, HealthCheckResult Result)? _cache;

    public ProbeHealthCheck(IServiceProvider services, string tag, TimeProvider time,
        IOptions<HealthOptions> options, ILogger<ProbeHealthCheck> logger)
    {
        _services = services;
        _tag = tag;
        _time = time;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (_cache is { } c && _options.CacheSeconds > 0 && now - c.At < TimeSpan.FromSeconds(_options.CacheSeconds))
                return c.Result;
        }

        var probes = _services.GetServices<IHealthProbe>()
            .Where(p => p.Tags.Contains(_tag) && !_options.DisabledProbes.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
            .ToList();

        var results = await Task.WhenAll(probes.Select(p => RunAsync(p, cancellationToken))).ConfigureAwait(false);

        var data = new Dictionary<string, object>();
        var worst = HealthStatus.Healthy;
        for (var i = 0; i < probes.Count; i++)
        {
            data[probes[i].Name] = results[i].ToString();
            if (results[i] < worst) worst = results[i]; // HealthStatus: Unhealthy=0 < Degraded=1 < Healthy=2
        }

        var aggregate = new HealthCheckResult(worst, data: data);
        lock (_gate) { _cache = (now, aggregate); }
        return aggregate;
    }

    private async Task<HealthStatus> RunAsync(IHealthProbe probe, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(_options.ProbeTimeoutSeconds));
        var failure = probe.FailureIsDegraded ? HealthStatus.Degraded : HealthStatus.Unhealthy;
        try
        {
            var r = await probe.CheckAsync(cts.Token).ConfigureAwait(false);
            return r.Status switch
            {
                HealthProbeStatus.Healthy => HealthStatus.Healthy,
                HealthProbeStatus.Degraded => HealthStatus.Degraded,
                _ => failure
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("健康探針 {Probe} 逾時 ({Timeout}s)", probe.Name, _options.ProbeTimeoutSeconds);
            return failure;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "健康探針 {Probe} 失敗", probe.Name);
            return failure;
        }
    }
}
