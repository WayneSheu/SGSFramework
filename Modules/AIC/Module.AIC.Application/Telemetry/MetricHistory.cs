namespace SGS.Modules.AIC.Application.Telemetry;

/// <summary>一段時間的彙總；沒有樣本的指標為 null。</summary>
public sealed record HistoryPoint(DateTimeOffset AtUtc, IReadOnlyList<double?> Average, IReadOnlyList<double?> Max);

public sealed record MetricSummary(int Count, double? Average, double? Max);

/// <summary>
/// 以分鐘彙總、只存在記憶體的指標歷史，保留 24 小時。服務重新啟動後從頭累積；
/// 需要長期歷史時應由 Prometheus 保存。
/// </summary>
public sealed class MetricHistory(TimeProvider time)
{
    public static readonly TimeSpan Retention = TimeSpan.FromHours(24);
    public const int MaxPoints = 120;
    private readonly object _sync = new();
    private readonly Dictionary<string, LinkedList<Bucket>> _series = new(StringComparer.Ordinal);

    public DateTimeOffset StartedAt { get; } = time.GetUtcNow();

    public void Add(string key, params double?[] values)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(values);
        var now = time.GetUtcNow();
        var minute = Floor(now, TimeSpan.FromMinutes(1));
        lock (_sync)
        {
            if (!_series.TryGetValue(key, out var buckets)) _series[key] = buckets = new LinkedList<Bucket>();
            if (buckets.Last is not { } last || last.Value.At != minute) last = buckets.AddLast(new Bucket(minute, values.Length));
            last.Value.Add(values);
            while (buckets.First is { } first && now - first.Value.At > Retention) buckets.RemoveFirst();
        }
    }

    /// <summary>移除已超過保留時間的數列（例如已從組態移除的 GPU）。</summary>
    public void Trim()
    {
        var limit = time.GetUtcNow() - Retention;
        lock (_sync)
        {
            foreach (var key in _series.Where(s => s.Value.Last is not { } l || l.Value.At < limit).Select(s => s.Key).ToList()) _series.Remove(key);
        }
    }

    /// <summary>取得最近一段時間的數列，最多約 <see cref="MaxPoints"/> 點；沒有資料的時段不補點。</summary>
    public IReadOnlyList<HistoryPoint> Get(string key, TimeSpan window)
    {
        var step = TimeSpan.FromMinutes(Math.Max(1, Math.Ceiling(window.TotalMinutes / MaxPoints)));
        lock (_sync)
        {
            return [.. Window(key, window).GroupBy(b => Floor(b.At, step)).Select(g =>
            {
                var all = Bucket.Merge(g.Key, g);
                return new HistoryPoint(g.Key, [.. Enumerable.Range(0, all.Length).Select(all.Average)], [.. Enumerable.Range(0, all.Length).Select(all.Maximum)]);
            })];
        }
    }

    public MetricSummary Summarize(string key, int metric, TimeSpan window)
    {
        lock (_sync)
        {
            var all = Bucket.Merge(default, Window(key, window));
            return metric < all.Length ? new MetricSummary(all.Count(metric), all.Average(metric), all.Maximum(metric)) : new MetricSummary(0, null, null);
        }
    }

    private IEnumerable<Bucket> Window(string key, TimeSpan window)
    {
        var from = time.GetUtcNow() - window;
        return _series.TryGetValue(key, out var buckets) ? buckets.Where(b => b.At > from) : [];
    }

    private static DateTimeOffset Floor(DateTimeOffset value, TimeSpan step) => new(value.UtcTicks - value.UtcTicks % step.Ticks, TimeSpan.Zero);

    private sealed class Bucket(DateTimeOffset at, int length)
    {
        private readonly int[] _count = new int[length];
        private readonly double[] _sum = new double[length];
        private readonly double[] _max = new double[length];

        public DateTimeOffset At { get; } = at;
        public int Length => _count.Length;
        public int Count(int i) => _count[i];
        public double? Average(int i) => _count[i] == 0 ? null : _sum[i] / _count[i];
        public double? Maximum(int i) => _count[i] == 0 ? null : _max[i];

        public void Add(double?[] values)
        {
            for (var i = 0; i < Math.Min(Length, values.Length); i++)
                if (values[i] is { } v) Combine(i, 1, v, v);
        }

        public static Bucket Merge(DateTimeOffset at, IEnumerable<Bucket> source)
        {
            Bucket? merged = null;
            foreach (var b in source)
            {
                merged ??= new Bucket(at, b.Length);
                for (var i = 0; i < Math.Min(b.Length, merged.Length); i++)
                    if (b._count[i] > 0) merged.Combine(i, b._count[i], b._sum[i], b._max[i]);
            }
            return merged ?? new Bucket(at, 0);
        }

        private void Combine(int i, int count, double sum, double max)
        {
            _max[i] = _count[i] == 0 ? max : Math.Max(_max[i], max);
            _count[i] += count;
            _sum[i] += sum;
        }
    }
}
