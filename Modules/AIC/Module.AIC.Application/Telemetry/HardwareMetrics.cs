using System.Text.Json.Serialization;

namespace SGS.Modules.AIC.Application.Telemetry;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ThermalState
{
    /// <summary>缺少溫度或降頻溫度，無法判斷。</summary>
    Unknown = 0,
    Normal = 1,

    /// <summary>接近降頻溫度。</summary>
    Warning = 2,

    /// <summary>已達降頻溫度，或最近發生過熱降頻。</summary>
    Critical = 3
}

/// <summary>MIG 切片；使用率是相對於該切片的運算能力。</summary>
public sealed record GpuSlice(string Id, string? Profile, double? Utilization, double? MemoryUsedBytes, double? MemoryTotalBytes);

/// <summary>一張 GPU 的取樣；比例皆為 0～1，未提供的指標為 null。</summary>
/// <param name="ThrottleCounter">過熱降頻累計值；單位依版本不同，只用來判斷是否增加。</param>
public sealed record GpuReading(string Gpu, string? Model, double? Utilization, double? MemoryUsedBytes, double? MemoryTotalBytes, double? TemperatureC,
    double? MemoryTemperatureC, double? SlowdownC, double? FanRatio, double? PowerWatts, double? PowerLimitWatts, double? NvlinkBytesPerSecond,
    double? ThrottleCounter, IReadOnlyList<GpuSlice> Slices)
{
    /// <summary>內建顯示晶片：記憶體與系統共用，不是專用 VRAM。</summary>
    public bool MemoryShared { get; init; }
}

/// <summary>
/// 解析 DCGM exporter 指標。新版名稱帶有單位（例如 <c>_RATIO</c>、<c>_BYTES</c>），舊版為百分比與 MB，一律換算成相同單位。
/// 舊版 NVLink 指標的官方文件未載明單位，因此不採用。
/// </summary>
public static class DcgmGpuParser
{
    private enum Metric { Utilization, Used, Free, Reserved, Capacity, Temperature, MemoryTemperature, Slowdown, Fan, Power, PowerLimit, Nvlink, NvlinkTx, NvlinkRx, Throttle }

    private const double Percent = 0.01;
    private const double MiB = 1024 * 1024;

    private static readonly Dictionary<string, (Metric Metric, double Scale)> Map = new(StringComparer.Ordinal)
    {
        ["DCGM_FI_DEV_GPU_UTIL_RATIO"] = (Metric.Utilization, 1),
        ["DCGM_FI_DEV_GPU_UTIL"] = (Metric.Utilization, Percent),
        // MIG 模式沒有整卡使用率，改看繪圖運算引擎
        ["DCGM_FI_PROF_GR_ENGINE_UTIL_RATIO"] = (Metric.Utilization, 1),
        ["DCGM_FI_PROF_GR_ENGINE_ACTIVE"] = (Metric.Utilization, 1),
        ["DCGM_FI_DEV_FB_USED_BYTES"] = (Metric.Used, 1),
        ["DCGM_FI_DEV_FB_USED"] = (Metric.Used, MiB),
        ["DCGM_FI_DEV_FB_FREE_BYTES"] = (Metric.Free, 1),
        ["DCGM_FI_DEV_FB_FREE"] = (Metric.Free, MiB),
        ["DCGM_FI_DEV_FB_RESERVED_BYTES"] = (Metric.Reserved, 1),
        ["DCGM_FI_DEV_FB_RESERVED"] = (Metric.Reserved, MiB),
        ["DCGM_FI_DEV_FB_CAPACITY_BYTES"] = (Metric.Capacity, 1),
        ["DCGM_FI_DEV_GPU_TEMP_CELSIUS"] = (Metric.Temperature, 1),
        ["DCGM_FI_DEV_GPU_TEMP"] = (Metric.Temperature, 1),
        ["DCGM_FI_DEV_MEMORY_TEMP_CELSIUS"] = (Metric.MemoryTemperature, 1),
        ["DCGM_FI_DEV_MEMORY_TEMP"] = (Metric.MemoryTemperature, 1),
        ["DCGM_FI_DEV_GPU_TEMP_SLOWDOWN_CELSIUS"] = (Metric.Slowdown, 1),
        ["DCGM_FI_DEV_SLOWDOWN_TEMP"] = (Metric.Slowdown, 1),
        ["DCGM_FI_DEV_FAN_SPEED_RATIO"] = (Metric.Fan, 1),
        ["DCGM_FI_DEV_FAN_SPEED"] = (Metric.Fan, Percent),
        ["DCGM_FI_DEV_BOARD_POWER_WATTS"] = (Metric.Power, 1),
        ["DCGM_FI_DEV_POWER_USAGE"] = (Metric.Power, 1),
        ["DCGM_FI_DEV_BOARD_POWER_LIMIT_ENFORCED_WATTS"] = (Metric.PowerLimit, 1),
        ["DCGM_FI_DEV_ENFORCED_POWER_LIMIT"] = (Metric.PowerLimit, 1),
        ["DCGM_FI_DEV_NVLINK_THROUGHPUT_BYTES_PER_SECOND"] = (Metric.Nvlink, 1),
        ["DCGM_FI_PROF_NVLINK_TX_BYTES_PER_SECOND"] = (Metric.NvlinkTx, 1),
        ["DCGM_FI_PROF_NVLINK_RX_BYTES_PER_SECOND"] = (Metric.NvlinkRx, 1),
        ["DCGM_FI_DEV_GPU_THERMAL_THROTTLE_SECONDS_TOTAL"] = (Metric.Throttle, 1),
        ["DCGM_FI_DEV_THERMAL_VIOLATION"] = (Metric.Throttle, 1)
    };

    private static readonly HashSet<string> Names = [.. Map.Keys];

    public static IReadOnlyList<GpuReading> Parse(string text) =>
    [
        .. PrometheusText.Parse(text, Names)
            .Where(s => s.Value >= 0 && !string.IsNullOrEmpty(s.Labels.GetValueOrDefault("gpu")))
            .GroupBy(s => s.Labels["gpu"], StringComparer.Ordinal)
            .OrderBy(g => int.TryParse(g.Key, out var n) ? n : int.MaxValue).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => Read(g.Key, [.. g]))
    ];

    private static GpuReading Read(string gpu, List<MetricSample> all)
    {
        var slices = all.Where(s => SliceId(s) is not null).GroupBy(s => SliceId(s) ?? string.Empty, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var own = g.ToList();
                return new GpuSlice(g.Key, own[0].Labels.GetValueOrDefault("GPU_I_PROFILE"), Ratio(Get(own, Metric.Utilization)), Get(own, Metric.Used), Total(own));
            })
            .Where(s => s.Utilization is not null || s.MemoryUsedBytes is not null).ToList();

        var card = all.Where(s => SliceId(s) is null).ToList();
        // 記憶體沒有整卡數值時由切片加總；使用率不可加總，保留 null。溫度、功耗為整卡共用，可能只附在切片標籤上
        var used = Get(card, Metric.Used) ?? Sum(slices.Select(s => s.MemoryUsedBytes));
        var total = Total(card) ?? Sum(slices.Select(s => s.MemoryTotalBytes));
        var nvlink = Get(all, Metric.Nvlink) ?? (Get(all, Metric.NvlinkTx) is { } tx && Get(all, Metric.NvlinkRx) is { } rx ? tx + rx : null);
        return new GpuReading(gpu, all.Select(s => s.Labels.GetValueOrDefault("modelName")).FirstOrDefault(m => !string.IsNullOrEmpty(m)),
            Ratio(Get(card, Metric.Utilization)), used, total, Get(all, Metric.Temperature), Positive(Get(all, Metric.MemoryTemperature)), Positive(Get(all, Metric.Slowdown)),
            Ratio(Get(all, Metric.Fan)), Get(all, Metric.Power), Positive(Get(all, Metric.PowerLimit)), nvlink, Get(all, Metric.Throttle), slices);
    }

    private static string? SliceId(MetricSample s) => s.Labels.GetValueOrDefault("GPU_I_ID") is { Length: > 0 } id ? id : null;

    private static double? Get(List<MetricSample> samples, Metric metric)
    {
        double? max = null;
        foreach (var s in samples)
        {
            var (m, scale) = Map[s.Name];
            if (m == metric && (max is null || s.Value * scale > max)) max = s.Value * scale;
        }
        return max;
    }

    private static double? Total(List<MetricSample> samples) =>
        Positive(Get(samples, Metric.Capacity)) ?? (Get(samples, Metric.Used) is { } used && Get(samples, Metric.Free) is { } free
            ? Positive(used + free + (Get(samples, Metric.Reserved) ?? 0)) : null);

    private static double? Sum(IEnumerable<double?> values)
    {
        var list = values.ToList();
        return list.Count > 0 && list.All(v => v is not null) ? list.Sum() : null;
    }

    private static double? Ratio(double? value) => value is >= 0 and <= 1.001 ? Math.Min(1, value.Value) : null;
    private static double? Positive(double? value) => value > 0 ? value : null;
}

/// <summary>主機所有 InfiniBand 連接埠的累計流量與線路速率（node_exporter 的 infiniband collector，預設啟用）。</summary>
public sealed record InfinibandCounters(int Ports, double TransmittedBytes, double ReceivedBytes, double? CapacityBytesPerSecond)
{
    private const string Tx = "node_infiniband_port_data_transmitted_bytes_total";
    private const string Rx = "node_infiniband_port_data_received_bytes_total";
    private const string Rate = "node_infiniband_rate_bytes_per_second";
    private static readonly HashSet<string> Names = [Tx, Rx, Rate];

    /// <summary>沒有 InfiniBand 裝置時回傳 null。</summary>
    public static InfinibandCounters? Parse(string text)
    {
        var samples = PrometheusText.Parse(text, Names);
        var tx = samples.Where(s => s.Name == Tx).ToList();
        if (tx.Count == 0) return null;
        var rate = samples.Where(s => s.Name == Rate).Sum(s => s.Value);
        return new InfinibandCounters(tx.Count, tx.Sum(s => s.Value), samples.Where(s => s.Name == Rx).Sum(s => s.Value), rate > 0 ? rate : null);
    }
}
