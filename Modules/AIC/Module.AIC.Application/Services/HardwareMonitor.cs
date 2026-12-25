using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.AIC.Application.Options;
using SGS.Modules.AIC.Application.Telemetry;
using SGSFramework.Core.Health;

namespace SGS.Modules.AIC.Application.Services;

/// <param name="Nodes">使用這張 GPU 的推論節點。</param>
/// <param name="ThermalThrottledAtUtc">最近一次偵測到過熱降頻的時間。</param>
public sealed record GpuStatus(string Id, string Gpu, string? Model, IReadOnlyList<string> Nodes, double? Utilization, double? MemoryUsedBytes, double? MemoryTotalBytes,
    double? TemperatureC, double? MemoryTemperatureC, double? SlowdownC, double? FanRatio, double? PowerWatts, double? PowerLimitWatts, double? NvlinkBytesPerSecond,
    ThermalState Thermal, DateTimeOffset? ThermalThrottledAtUtc, IReadOnlyList<GpuSlice> Slices, bool MemoryShared);

/// <summary>InfiniBand 流量；第一次取樣尚無法計算速率，為 null。</summary>
public sealed record InfinibandStatus(int Ports, double? TransmitBytesPerSecond, double? ReceiveBytesPerSecond, double? CapacityBytesPerSecond);

/// <param name="Online">GPU 指標是否仍在更新；中斷時不回傳過期數值。</param>
public sealed record HostHardware(string Name, string? Rack, bool Online, DateTimeOffset? SampledAtUtc, IReadOnlyList<GpuStatus> Gpus, InfinibandStatus? Infiniband);

/// <summary>同一機櫃的 GPU 功耗合計；不含 CPU、風扇與電源損耗。</summary>
/// <param name="OfflineHosts">指標中斷、未計入合計的主機數。</param>
/// <param name="PowerLimitWatts">任一 GPU 未提供上限時為 null。</param>
public sealed record RackPower(string? Rack, int OfflineHosts, int GpuCount, int ReportingGpus, double? PowerWatts, double? PowerLimitWatts);

public sealed record HardwareOverview(bool Configured, DateTimeOffset HistorySinceUtc, IReadOnlyList<HostHardware> Hosts, IReadOnlyList<RackPower> Racks);

/// <summary>定期讀取各主機的 GPU 與互連指標。只負責觀察與示警，不影響派工。</summary>
public sealed class HardwareMonitor(NodeHttpReader http, MetricHistory history, IOptionsMonitor<AiComputeOptions> options, TimeProvider time, ILogger<HardwareMonitor> logger)
{
    private static readonly TimeSpan ThrottleWindow = TimeSpan.FromMinutes(10);
    private readonly object _sync = new();
    private Dictionary<string, HostState> _hosts = new(StringComparer.OrdinalIgnoreCase);

    public static string GpuKey(string gpuId) => "gpu:" + gpuId;

    public async Task SampleAsync(CancellationToken cancellationToken)
    {
        var o = options.CurrentValue;
        await Task.WhenAll(Sources(o).Select(async s =>
        {
            var gpuText = ReadAsync(s.Name, s.Options.DcgmMetricsUrl, o.Telemetry.TimeoutSeconds, cancellationToken);
            var windowsText = ReadAsync(s.Name, s.Options.WindowsExporterMetricsUrl, o.Telemetry.TimeoutSeconds, cancellationToken);
            var hostText = ReadAsync(s.Name, s.Options.NodeExporterMetricsUrl, o.Telemetry.TimeoutSeconds, cancellationToken);
            Report(s.Name, s.Options, await gpuText.ConfigureAwait(false), await hostText.ConfigureAwait(false), await windowsText.ConfigureAwait(false));
        })).ConfigureAwait(false);
    }

    /// <summary>寫入一次取樣；文字為 null 表示該來源這次讀取失敗或未設定。</summary>
    public void Report(string host, AiHostOptions hostOptions, string? dcgm, string? nodeExporter, string? windowsExporter = null)
    {
        ArgumentNullException.ThrowIfNull(hostOptions);
        var gpus = dcgm is null ? null : DcgmGpuParser.Parse(dcgm);
        var network = nodeExporter is null ? null : InfinibandCounters.Parse(nodeExporter);
        var margin = options.CurrentValue.Hardware.WarningMarginC;
        lock (_sync)
        {
            var now = time.GetUtcNow();
            if (!_hosts.TryGetValue(host, out var state)) _hosts[host] = state = new HostState();
            if (windowsExporter is not null) gpus = state.Windows.Read(windowsExporter, now);
            if (gpus is not null)
            {
                state.GpuAt = now;
                foreach (var g in gpus)
                {
                    // 計數器歸零（驅動程式重新載入）時只重設基準
                    if (g.ThrottleCounter is { } c)
                    {
                        if (state.Throttle.TryGetValue(g.Gpu, out var before) && c > before) state.ThrottledAt[g.Gpu] = now;
                        state.Throttle[g.Gpu] = c;
                    }
                    var thermal = Thermal(g, hostOptions, margin, state.ThrottledAt.TryGetValue(g.Gpu, out var at) ? at : null, now);
                    if (thermal != state.Thermal.GetValueOrDefault(g.Gpu) && thermal >= ThermalState.Warning)
                        logger.LogWarning("[AIC] 主機 {Host} 的 GPU {Gpu} 溫度狀態 {Thermal}：{Temperature}°C。", host, g.Gpu, thermal, g.TemperatureC);
                    state.Thermal[g.Gpu] = thermal;
                    history.Add(GpuKey($"{host}/{g.Gpu}"), g.Utilization, g.MemoryTotalBytes > 0 ? g.MemoryUsedBytes / g.MemoryTotalBytes : null, g.TemperatureC, g.PowerWatts, g.NvlinkBytesPerSecond);
                }
                state.Gpus = gpus;
            }
            if (network is not null)
            {
                var seconds = (now - state.NetworkAt)?.TotalSeconds ?? 0;
                double? Rate(double current, double? previous) => seconds > 0 && previous is { } p && current >= p ? (current - p) / seconds : null;
                state.Network = new InfinibandStatus(network.Ports, Rate(network.TransmittedBytes, state.Counters?.TransmittedBytes),
                    Rate(network.ReceivedBytes, state.Counters?.ReceivedBytes), network.CapacityBytesPerSecond);
                state.Counters = network;
                state.NetworkAt = now;
            }
        }
    }

    public HardwareOverview GetOverview()
    {
        var o = options.CurrentValue;
        var sources = Sources(o);
        lock (_sync)
        {
            var now = time.GetUtcNow();
            var stale = TimeSpan.FromSeconds(o.Telemetry.StaleSeconds);
            var hosts = sources.Select(s =>
            {
                var state = _hosts.GetValueOrDefault(s.Name);
                var online = state?.GpuAt is { } at && now - at <= stale;
                var nodes = o.Nodes.Where(n => n.Value.Enabled && SameUrl(n.Value.DcgmMetricsUrl, s.Options.DcgmMetricsUrl)).ToList();
                IReadOnlyList<GpuStatus> gpus = !online || state is null ? [] : [.. state.Gpus.Select(g =>
                {
                    DateTimeOffset? throttled = state.ThrottledAt.TryGetValue(g.Gpu, out var t) ? t : null;
                    return new GpuStatus($"{s.Name}/{g.Gpu}", g.Gpu, g.Model,
                        [.. nodes.Where(n => DcgmReader.MatchesGpu(n.Value.DcgmGpu, g.Gpu)).Select(n => n.Key).Order(StringComparer.Ordinal)],
                        g.Utilization, g.MemoryUsedBytes, g.MemoryTotalBytes, g.TemperatureC, g.MemoryTemperatureC, g.SlowdownC ?? s.Options.SlowdownTemperatureC, g.FanRatio,
                        g.PowerWatts, g.PowerLimitWatts, g.NvlinkBytesPerSecond, Thermal(g, s.Options, o.Hardware.WarningMarginC, throttled, now), throttled, g.Slices, g.MemoryShared);
                })];
                var network = state?.NetworkAt is { } n && now - n <= stale ? state.Network : null;
                return new HostHardware(s.Name, s.Options.Rack, online, state?.GpuAt, gpus, network);
            }).ToList();

            var racks = hosts.GroupBy(h => h.Rack, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key is null).ThenBy(g => g.Key, StringComparer.Ordinal).Where(g => g.Any(h => h.Gpus.Count > 0)).Select(g =>
            {
                var gpus = g.SelectMany(h => h.Gpus).ToList();
                var power = gpus.Where(x => x.PowerWatts is not null).ToList();
                return new RackPower(g.Key, g.Count(h => !h.Online), gpus.Count, power.Count, power.Count > 0 ? power.Sum(x => x.PowerWatts) : null,
                    gpus.All(x => x.PowerLimitWatts is not null) ? gpus.Sum(x => x.PowerLimitWatts) : null);
            }).ToList();
            return new HardwareOverview(sources.Count > 0, history.StartedAt, hosts, racks);
        }
    }

    /// <summary>節點所用 GPU 的最高使用率；沒有可用指標時為 null。</summary>
    public double? UtilizationOf(AiNodeOptions node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (string.IsNullOrWhiteSpace(node.DcgmMetricsUrl)) return null;
        var o = options.CurrentValue;
        var name = Sources(o).Where(s => SameUrl(s.Options.DcgmMetricsUrl, node.DcgmMetricsUrl)).Select(s => s.Name).FirstOrDefault();
        lock (_sync)
        {
            if (name is null || _hosts.GetValueOrDefault(name) is not { GpuAt: { } at } state || time.GetUtcNow() - at > TimeSpan.FromSeconds(o.Telemetry.StaleSeconds)) return null;
            var gpus = state.Gpus.Where(g => DcgmReader.MatchesGpu(node.DcgmGpu, g.Gpu));
            return string.IsNullOrWhiteSpace(node.DcgmGpuInstance)
                ? gpus.Max(g => g.Utilization)
                : gpus.SelectMany(g => g.Slices).Where(s => s.Id == node.DcgmGpuInstance).Max(s => s.Utilization);
        }
    }

    /// <summary>設定的主機，加上只在節點設定了 DCGM 位址的主機（以節點名稱顯示，不外露位址）。</summary>
    private static List<(string Name, AiHostOptions Options)> Sources(AiComputeOptions o)
    {
        var list = o.Hosts.Select(h => (h.Key, h.Value)).ToList();
        foreach (var (name, node) in o.Nodes.Where(n => n.Value.Enabled && !string.IsNullOrWhiteSpace(n.Value.DcgmMetricsUrl)).OrderBy(n => n.Key, StringComparer.Ordinal))
        {
            if (!list.Any(h => SameUrl(h.Value.DcgmMetricsUrl, node.DcgmMetricsUrl))) list.Add((name, new AiHostOptions { DcgmMetricsUrl = node.DcgmMetricsUrl }));
        }
        return list;
    }

    private static bool SameUrl(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && string.Equals(a.Trim().TrimEnd('/'), b.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    private static ThermalState Thermal(GpuReading g, AiHostOptions host, double margin, DateTimeOffset? throttledAt, DateTimeOffset now)
    {
        if (now - throttledAt <= ThrottleWindow) return ThermalState.Critical;
        if (g.TemperatureC is not { } t || (g.SlowdownC ?? host.SlowdownTemperatureC) is not { } limit) return ThermalState.Unknown;
        return t >= limit ? ThermalState.Critical : t >= limit - margin ? ThermalState.Warning : ThermalState.Normal;
    }

    private async Task<string?> ReadAsync(string host, string? url, int timeoutSeconds, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            return await http.GetAsync(url, null, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug("[AIC] 主機 {Host} 硬體指標讀取逾時。", host);
        }
        catch (HttpRequestException ex)
        {
            logger.LogDebug("[AIC] 主機 {Host} 硬體指標讀取失敗：{Status} {Error}。", host, ex.StatusCode, ex.HttpRequestError);
        }
        return null;
    }

    private sealed class HostState
    {
        public WindowsGpuSampler Windows { get; } = new();
        public DateTimeOffset? GpuAt { get; set; }
        public IReadOnlyList<GpuReading> Gpus { get; set; } = [];
        public Dictionary<string, double> Throttle { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, DateTimeOffset> ThrottledAt { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, ThermalState> Thermal { get; } = new(StringComparer.Ordinal);
        public DateTimeOffset? NetworkAt { get; set; }
        public InfinibandCounters? Counters { get; set; }
        public InfinibandStatus? Network { get; set; }
    }
}

/// <summary>GPU 過熱或硬體指標中斷；沿用最近一次取樣。未設定硬體監控時視為正常。</summary>
public sealed class HardwareHealthProbe(HardwareMonitor monitor) : IHealthProbe
{
    public string Name => "ai-hardware";
    public IReadOnlyCollection<string> Tags { get; } = [HealthProbeTags.Deep];
    public bool FailureIsDegraded => true;

    public Task<HealthProbeResult> CheckAsync(CancellationToken cancellationToken)
    {
        var hosts = monitor.GetOverview().Hosts;
        var problems = hosts.SelectMany(h => h.Gpus).Where(g => g.Thermal == ThermalState.Critical).Select(g => $"{g.Id} 過熱")
            // 尚未取得第一次取樣時不算中斷
            .Concat(hosts.Where(h => !h.Online && h.SampledAtUtc is not null).Select(h => $"{h.Name} 指標中斷")).ToList();
        return Task.FromResult(problems.Count > 0 ? HealthProbeResult.Degraded(string.Join("、", problems))
            : HealthProbeResult.Healthy(hosts.Count == 0 ? "未設定硬體監控" : $"{hosts.Sum(h => h.Gpus.Count)} 張 GPU 溫度正常或未提供"));
    }
}
