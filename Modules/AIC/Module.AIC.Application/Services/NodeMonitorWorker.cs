using System.Data.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.AIC.Application.Options;
using SGS.Modules.AIC.Application.Telemetry;
using SGS.Modules.AIC.Application.Tidal;
using SGSFramework.Core.Calendars;
using SGSFramework.Core.Health;
using SGSFramework.Core.Helpers;

namespace SGS.Modules.AIC.Application.Services;

/// <summary>定期探測節點、更新假日與回收逾時租約。未設定節點與離峰時段時不做任何外部呼叫。</summary>
public sealed class NodeMonitorWorker(AiTaskScheduler scheduler, HardwareMonitor hardware, MetricHistory history, TidalSchedule tidal, IServiceProvider providers, IServiceScopeFactory scopes,
    IOptionsMonitor<AiComputeOptions> options, TimeProvider time, ILogger<NodeMonitorWorker> logger) : BackgroundService
{
    private static readonly TimeSpan CalendarInterval = TimeSpan.FromHours(1);
    private DateTimeOffset _nextCalendar = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                await TickAsync(stoppingToken).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromSeconds(options.CurrentValue.Telemetry.IntervalSeconds), time, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 正常關閉
        }
    }

    public async Task TickAsync(CancellationToken cancellationToken)
    {
        if (options.CurrentValue.Tidal.OffPeak.Count > 0 && time.GetUtcNow() >= _nextCalendar) await RefreshCalendarAsync(cancellationToken).ConfigureAwait(false);
        // 同時進行：GPU 主機沒有回應時不拖慢節點健康檢查
        await Task.WhenAll(scheduler.GetProbeTargets().Select(t => ProbeAsync(t.Name, t.Options, t.Running, cancellationToken)).Append(hardware.SampleAsync(cancellationToken))).ConfigureAwait(false);
        scheduler.Sweep();
        scheduler.SampleActivity(hardware.UtilizationOf);
        history.Trim();
    }

    private async Task ProbeAsync(string name, AiNodeOptions node, int running, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(options.CurrentValue.Telemetry.TimeoutSeconds));
        NodeSample? sample = null;
        try
        {
            sample = await providers.GetRequiredKeyedService<INodeTelemetryProvider>(node.Engine).SampleAsync(node, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug("[AIC] 節點 {Node} 探測逾時。", name);
        }
        catch (HttpRequestException ex)
        {
            logger.LogDebug("[AIC] 節點 {Node} 探測失敗：{Status} {Error}。", name, ex.StatusCode, ex.HttpRequestError);
        }
        scheduler.Report(name, sample, running);
    }

    private async Task RefreshCalendarAsync(CancellationToken cancellationToken)
    {
        _nextCalendar = time.GetUtcNow().Add(CalendarInterval);
        try
        {
            var today = DateOnly.FromDateTime(DateTimeHelper.ConvertToTaiwanTime(time.GetUtcNow()).DateTime);
            using var scope = scopes.CreateScope();
            var calendar = scope.ServiceProvider.GetService<IWorkCalendarProvider>();
            if (calendar is not null)
                tidal.SetOverrides(await calendar.GetOverridesAsync(today.AddDays(-2), today.AddDays(31), cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException or TimeoutException)
        {
            logger.LogWarning("[AIC] 無法載入工作日曆（{ExceptionType}），沿用上次的假日設定。", ex.GetType().Name);
        }
    }
}

/// <summary>算力節點探針：沿用排程器已知狀態，不重複探測。</summary>
public sealed class ComputeHealthProbe(AiTaskScheduler scheduler) : IHealthProbe
{
    public string Name => "ai-compute";
    public IReadOnlyCollection<string> Tags { get; } = [HealthProbeTags.Deep];
    public bool FailureIsDegraded => true;

    public Task<HealthProbeResult> CheckAsync(CancellationToken cancellationToken)
    {
        var leased = scheduler.GetBatchLeases().Select(l => l.NodeName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        // 出租中的節點屬正常狀態
        var nodes = scheduler.GetStatus().Nodes.Where(n => !leased.Contains(n.Name)).ToList();
        var down = nodes.Where(n => !n.Available).Select(n => n.Name).ToList();
        return Task.FromResult(down.Count == 0
            ? HealthProbeResult.Healthy($"{nodes.Count} 個節點可用")
            : down.Count == nodes.Count
                ? HealthProbeResult.Unhealthy("沒有可用的 AI 節點")
                : HealthProbeResult.Degraded($"無法派工的節點：{string.Join("、", down)}"));
    }
}
