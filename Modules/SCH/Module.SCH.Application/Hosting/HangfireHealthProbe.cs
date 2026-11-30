using Hangfire;
using Microsoft.Extensions.Options;
using SGS.Modules.SCH.Application.Options;
using SGSFramework.Core.Health;

namespace SGS.Modules.SCH.Application.Hosting;

/// <summary>
/// Hangfire 健康探針（deep）：伺服器啟用時須至少一個存活的 Server，並回報失敗 / 積壓作業數。
/// 僅於排程啟用時註冊。失敗視為 Degraded（排程異常不影響主要業務流量）。
/// </summary>
public sealed class HangfireHealthProbe(IOptions<SchedulerOptions> options) : IHealthProbe
{
    private const int FailedWarnThreshold = 20;
    private const int EnqueuedWarnThreshold = 500;

    public string Name => "hangfire";
    public IReadOnlyCollection<string> Tags { get; } = [HealthProbeTags.Deep];
    public bool FailureIsDegraded => true;

    public Task<HealthProbeResult> CheckAsync(CancellationToken cancellationToken)
    {
        var api = JobStorage.Current.GetMonitoringApi();
        var notes = new List<string>();

        if (options.Value.ServerEnabled && api.Servers().Count == 0)
            notes.Add("無存活的 Hangfire Server");

        var stats = api.GetStatistics();
        if (stats.Failed >= FailedWarnThreshold) notes.Add($"失敗作業 {stats.Failed}");
        if (stats.Enqueued >= EnqueuedWarnThreshold) notes.Add($"佇列積壓 {stats.Enqueued}");

        return Task.FromResult(notes.Count == 0
            ? HealthProbeResult.Healthy()
            : HealthProbeResult.Degraded(string.Join("；", notes)));
    }
}
