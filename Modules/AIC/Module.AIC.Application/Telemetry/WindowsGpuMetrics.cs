namespace SGS.Modules.AIC.Application.Telemetry;

/// <summary>
/// 解析 windows_exporter 的 <c>gpu</c> collector，適用 Windows 上各廠牌 GPU（含 Intel Arc）。
/// 使用率由兩次取樣的引擎執行時間換算，因此每台主機各用一個執行個體，且不支援並行呼叫。
/// </summary>
public sealed class WindowsGpuSampler
{
    private const string Prefix = "windows_gpu_";
    private const string Info = Prefix + "info";
    private const string EngineTime = Prefix + "engine_time_seconds_total";
    private const string DedicatedUsed = Prefix + "adapter_memory_dedicated_bytes";
    private const string SharedUsed = Prefix + "adapter_memory_shared_bytes";
    private const string DedicatedSize = Prefix + "dedicated_video_memory_size_bytes";
    private const string SharedSize = Prefix + "shared_system_memory_size_bytes";
    private const string Temperature = Prefix + "temperature_celsius";
    private const string FanSpeed = Prefix + "fan_speed_rpm";
    private const string FanMax = Prefix + "fan_speed_max_rpm";
    private static readonly HashSet<string> Names = [Info, EngineTime, DedicatedUsed, SharedUsed, DedicatedSize, SharedSize, Temperature, FanSpeed, FanMax];

    /// <summary>專用記憶體不超過此值視為內建顯示晶片，改看與系統共用的記憶體。</summary>
    private const double IntegratedLimitBytes = 512d * 1024 * 1024;

    /// <summary>容許取樣時間誤差；單一程序在單一引擎的忙碌時間超過經過時間即為驅動程式回報錯誤（實測 Intel 影像解碼引擎會出現 800%）。</summary>
    private const double MaxBusyRatio = 1.25;

    private Dictionary<string, double> _engineTime = new(StringComparer.Ordinal);
    private HashSet<string> _adapters = new(StringComparer.Ordinal);
    private DateTimeOffset? _at;

    public IReadOnlyList<GpuReading> Read(string text, DateTimeOffset now)
    {
        var adapters = PrometheusText.Parse(text, Names).Where(s => s.Value >= 0 && Label(s, "luid").Length > 0)
            .GroupBy(s => Label(s, "luid"), StringComparer.Ordinal).Select(g => (Luid: g.Key, Samples: g.ToList()))
            .Where(a => a.Samples.Any(s => s.Name == Info) && !IsNpu(a.Samples))
            // luid 重新開機後會改變，編號改依裝置識別碼排序
            .OrderBy(a => a.Samples.Select(s => Label(s, "device_id")).FirstOrDefault(d => d.Length > 0), StringComparer.Ordinal).ThenBy(a => a.Luid, StringComparer.Ordinal).ToList();

        var seconds = (now - _at)?.TotalSeconds ?? 0;
        var engineTime = new Dictionary<string, double>(StringComparer.Ordinal);
        var result = adapters.Select((a, index) => Read(index.ToString(System.Globalization.CultureInfo.InvariantCulture), a.Luid, a.Samples, seconds, engineTime)).ToList();
        _engineTime = engineTime;
        _adapters = [.. adapters.Select(a => a.Luid)];
        _at = now;
        return result;
    }

    private GpuReading Read(string gpu, string luid, List<MetricSample> samples, double seconds, Dictionary<string, double> engineTime)
    {
        var busy = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var s in samples.Where(s => s.Name == EngineTime))
        {
            var engine = $"{Label(s, "phys")}|{Label(s, "eng")}";
            var key = $"{luid}|{engine}|{Label(s, "process_id")}";
            engineTime[key] = s.Value;
            // 新出現的處理程序沒有基準、結束或重新使用編號時累計值會變小，都不計，避免高估
            if (_engineTime.TryGetValue(key, out var before) && s.Value > before && s.Value - before <= seconds * MaxBusyRatio)
                busy[engine] = busy.GetValueOrDefault(engine) + s.Value - before;
        }
        // 與工作管理員相同：各引擎分開計算，取最忙碌的引擎；第一次取樣尚無法計算
        double? utilization = seconds > 0 && _adapters.Contains(luid) ? Math.Min(1, busy.Values.DefaultIfEmpty(0).Max() / seconds) : null;

        double? Sum(string name) => samples.Any(s => s.Name == name) ? samples.Where(s => s.Name == name).Sum(s => s.Value) : null;
        double? Max(string name) => samples.Where(s => s.Name == name && s.Value > 0).Select(s => (double?)s.Value).Max();
        var dedicated = Max(DedicatedSize);
        var shared = Max(SharedSize);
        var integrated = shared is not null && (dedicated ?? 0) <= IntegratedLimitBytes;
        var used = integrated ? Sum(SharedUsed) + (Sum(DedicatedUsed) ?? 0) : Sum(DedicatedUsed);
        var total = integrated ? shared + (dedicated ?? 0) : dedicated;
        double? fan = Max(FanSpeed) is { } rpm && Max(FanMax) is { } max ? Math.Min(1, rpm / max) : null;
        return new GpuReading(gpu, samples.Where(s => s.Name == Info).Select(s => Label(s, "name")).FirstOrDefault(n => n.Length > 0),
            utilization, used, total, Max(Temperature), null, null, fan, null, null, null, null, []) { MemoryShared = integrated };
    }

    /// <summary>NPU 也會列為顯示介面卡，但只有 Neural 引擎。</summary>
    private static bool IsNpu(List<MetricSample> samples)
    {
        var types = samples.Where(s => s.Name == EngineTime).Select(s => Label(s, "engtype")).ToList();
        return types.Count > 0 && types.All(t => t.Equals("Neural", StringComparison.OrdinalIgnoreCase));
    }

    private static string Label(MetricSample s, string name) => s.Labels.GetValueOrDefault(name) ?? string.Empty;
}
