using System.Diagnostics.Metrics;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SGS.Modules.AIC.Application.Options;
using SGS.Modules.AIC.Application.Strategies;
using SGS.Modules.AIC.Application.Telemetry;
using SGS.Modules.AIC.Application.Tidal;
using SGSFramework.Core.Ai;

namespace SGS.Modules.AIC.Application.Services;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BatchLeasePhase
{
    /// <summary>節點上仍有推論進行中，外部作業請先等待。</summary>
    Draining = 0,

    /// <summary>節點已淨空，可停止推論引擎並開始作業。</summary>
    Active = 1,

    /// <summary>已到交還時間，請儲存進度並歸還節點。</summary>
    Yielding = 2,

    /// <summary>排隊等候節點；請持續送出心跳。只有申請時要求等候才會出現。</summary>
    Queued = 3
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BatchLeaseKind
{
    /// <summary>離線批次作業。</summary>
    Batch = 0,

    /// <summary>模型訓練或微調。</summary>
    Training = 1
}

/// <param name="NodeName">排隊中為 null。</param>
/// <param name="StartedAtUtc">取得節點的時間；排隊中為 null。</param>
/// <param name="YieldBy">最晚交還時間；Batch 節點沒有期限時為 null。</param>
public sealed record BatchLeaseInfo(Guid Id, string? NodeName, string Owner, string Purpose, BatchLeaseKind Kind, BatchLeasePhase Phase,
    DateTimeOffset CreatedAtUtc, DateTimeOffset? StartedAtUtc, DateTimeOffset LastHeartbeatUtc, DateTimeOffset? YieldBy, int HeartbeatTimeoutSeconds);

/// <summary>執行中或排隊中的推論；不含提示詞與使用者。</summary>
/// <param name="NodeName">排隊中為 null。</param>
/// <param name="PausedByMeeting">因會議收音而暫停派送。</param>
public sealed record ComputeTaskInfo(string? Module, string? Workload, [property: JsonConverter(typeof(JsonStringEnumConverter))] AiTaskPriority Priority, string? NodeName, DateTimeOffset QueuedAtUtc, DateTimeOffset? StartedAtUtc, bool PausedByMeeting);

/// <summary>任務現況；清單各最多 <see cref="AiTaskScheduler.MaxListedTasks"/> 筆，總數另列。</summary>
/// <param name="RunSeconds">最近 24 小時已完成推論的執行秒數。</param>
/// <param name="WaitSeconds">最近 24 小時已完成推論的等待秒數。</param>
public sealed record ComputeTasks(int RunningCount, int WaitingCount, IReadOnlyList<ComputeTaskInfo> Running, IReadOnlyList<ComputeTaskInfo> Waiting,
    MetricSummary RunSeconds, MetricSummary WaitSeconds);

/// <summary>節點閒置率；期間內沒有可用時間時為 null。</summary>
/// <param name="UsesGpuMetrics">是否包含 GPU 使用率判斷；false 表示只看有沒有工作。</param>
public sealed record NodeIdle(string NodeName, double? LastHour, double? LastDay, bool UsesGpuMetrics);

/// <summary>目前負載，供溢出判斷使用。</summary>
public sealed record ComputeLoad(int Waiting, TimeSpan Wait, bool LocalAvailable);

/// <summary>
/// <see cref="IAiTaskScheduler"/> 的完整版：多節點、四級優先序、Critical 保留槽、等待過久提升、會議互斥與外部批次租約。
/// 狀態只存在記憶體；多執行個體部署時各自排隊，僅透過引擎指標得知彼此的負載。
/// </summary>
public sealed class AiTaskScheduler : IAiTaskScheduler, IDisposable
{
    public static readonly TimeSpan DefaultMeetingTtl = TimeSpan.FromHours(4);
    public const int MaxListedTasks = 50;
    private const int MaxQueuedLeases = 100;
    private const string DefaultNodeName = "local";
    private const string TaskSeries = "tasks";

    private static readonly Meter Meter = new(AiTelemetry.SourceName);
    private static readonly Counter<long> Acquired = Meter.CreateCounter<long>("ai.scheduler.acquired", description: "取得 AI 算力次數");
    private static readonly Counter<long> Rejected = Meter.CreateCounter<long>("ai.scheduler.try_rejected", description: "在允許時間內未取得算力次數");
    private static readonly Histogram<double> WaitMs = Meter.CreateHistogram<double>("ai.scheduler.wait", "ms", "等待 AI 算力時間");

    private readonly TimeProvider _time;
    private readonly IOptionsMonitor<AiComputeOptions>? _options;
    private readonly TidalSchedule? _tidal;
    private readonly IReadOnlyDictionary<string, INodeSelectionStrategy> _selection;
    private readonly ILogger _logger;
    private readonly IDisposable? _subscription;
    private readonly object _sync = new();
    private readonly LinkedList<Waiter> _waiters = new();
    private readonly HashSet<RunningTask> _running = [];
    private readonly LinkedList<BatchLeaseState> _leaseQueue = new();
    private readonly MetricHistory _history;
    private Dictionary<string, ComputeNode> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private double _averageSeconds;
    private string? _meetingKey;
    private DateTimeOffset? _meetingExpiresAt;
    private ITimer? _meetingTimer;

    public AiTaskScheduler(TimeProvider? timeProvider = null, IOptionsMonitor<AiComputeOptions>? options = null, TidalSchedule? tidal = null,
        IEnumerable<INodeSelectionStrategy>? selection = null, ILogger<AiTaskScheduler>? logger = null, MetricHistory? history = null)
    {
        _time = timeProvider ?? TimeProvider.System;
        _history = history ?? new MetricHistory(_time);
        _options = options;
        _tidal = tidal;
        _logger = logger ?? NullLogger<AiTaskScheduler>.Instance;
        _selection = (selection ?? [new LeastLoadedSelectionStrategy(), new VramBestFitSelectionStrategy()]).ToDictionary(s => s.StrategyKey, StringComparer.Ordinal);
        Configure(Options);
        _subscription = options?.OnChange(o => { lock (_sync) { Configure(o); Pump(); } });
    }

    private AiComputeOptions Options => _options?.CurrentValue ?? new AiComputeOptions();

    public async ValueTask<IAiComputeLease?> AcquireAsync(AiComputeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        var start = _time.GetTimestamp();
        var waiter = new Waiter(request, _time.GetUtcNow());
        lock (_sync)
        {
            if (request.Tier == AiModelTier.Vision && !_nodes.Values.Any(n => n.SupportsTier(AiModelTier.Vision)))
                throw new AiGatewayException("沒有可處理圖片的 AI 節點，請聯絡管理者。");
            waiter.Node = _waiters.AddLast(waiter);
            Pump();
            if (!waiter.Completion.Task.IsCompleted && request.MaxWait == TimeSpan.Zero) Abandon(waiter);
        }

        var wait = request.MaxWait ?? Timeout.InfiniteTimeSpan;
        using var timeoutCts = wait == Timeout.InfiniteTimeSpan || waiter.Completion.Task.IsCompleted ? null : new CancellationTokenSource(wait, _time);
        using var linked = timeoutCts is null
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        await using (linked.Token.Register(() => Abandon(waiter)).ConfigureAwait(false))
        {
            if (await waiter.Completion.Task.ConfigureAwait(false) is { } task)
            {
                var tag = new KeyValuePair<string, object?>("ai.priority", request.Priority.ToString().ToLowerInvariant());
                Acquired.Add(1, tag, new KeyValuePair<string, object?>("ai.node", task.Node.Name));
                WaitMs.Record(_time.GetElapsedTime(start).TotalMilliseconds, tag);
                return new Lease(this, task);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        Rejected.Add(1);
        return null; // 逾時，或目前沒有任何可用節點
    }

    public void MarkMeetingActive(string meetingKey, TimeSpan? ttl = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(meetingKey);
        var span = ttl is { } t && t > TimeSpan.Zero ? t : DefaultMeetingTtl;
        lock (_sync)
        {
            _meetingKey = meetingKey;
            _meetingExpiresAt = _time.GetUtcNow().Add(span);
            _meetingTimer?.Dispose();
            // TTL 到期時自動解除並放行等待中的背景作業
            _meetingTimer = _time.CreateTimer(_ => { lock (_sync) Pump(); }, null, span, Timeout.InfiniteTimeSpan);
        }
    }

    public bool ClearMeetingActive(string? meetingKey)
    {
        lock (_sync)
        {
            if (_meetingKey is null) return false;
            if (meetingKey is not null && !string.Equals(_meetingKey, meetingKey, StringComparison.Ordinal)) return false;
            ResetMeeting();
            Pump();
            return true;
        }
    }

    public AiSchedulerStatus GetStatus()
    {
        lock (_sync)
        {
            var active = IsMeetingActive();
            int Waiting(AiTaskPriority p) => _waiters.Count(w => w.Request.Priority == p);
            return new AiSchedulerStatus(_nodes.Values.Any(n => n.Running > 0) && _nodes.Values.All(n => n.FreeSlots == 0),
                _running.Count == 0 ? null : _running.Min(t => t.Request.Priority), Waiting(AiTaskPriority.High), Waiting(AiTaskPriority.Low), active,
                active ? _meetingKey : null, active ? _meetingExpiresAt : null)
            {
                CriticalWaiting = Waiting(AiTaskPriority.Critical),
                BatchWaiting = Waiting(AiTaskPriority.Batch),
                Nodes = _nodes.Values.OrderBy(n => n.Name, StringComparer.Ordinal).Select(Describe).ToList()
            };
        }
    }

    /// <summary>執行中與排隊中的推論，以及最近 24 小時的執行與等待時間。</summary>
    public ComputeTasks GetTasks()
    {
        lock (_sync)
        {
            var now = _time.GetUtcNow();
            var aging = TimeSpan.FromMinutes(Options.AgingMinutes);
            var meeting = IsMeetingActive();
            return new ComputeTasks(_running.Count, _waiters.Count,
                [.. _running.OrderBy(t => t.StartedAt).Take(MaxListedTasks).Select(t => new ComputeTaskInfo(t.Request.Module, t.Request.Workload, t.Request.Priority, t.Node.Name, t.QueuedAt, t.StartedAt, false))],
                [.. _waiters.OrderBy(w => EffectivePriority(w, now, aging)).Take(MaxListedTasks).Select(w => new ComputeTaskInfo(w.Request.Module, w.Request.Workload, w.Request.Priority, null, w.EnqueuedAt, null,
                    meeting && w.Request.Priority >= AiTaskPriority.Low))],
                _history.Summarize(TaskSeries, 0, MetricHistory.Retention), _history.Summarize(TaskSeries, 1, MetricHistory.Retention));
        }
    }

    /// <summary>
    /// 記錄節點這次取樣是否閒置：可用（或已出租）、沒有工作，且 GPU 使用率低於門檻。
    /// 停止派工與無法連線的時間不列入分母。
    /// </summary>
    public void SampleActivity(Func<AiNodeOptions, double?> gpuUtilization)
    {
        ArgumentNullException.ThrowIfNull(gpuUtilization);
        List<(ComputeNode Node, bool HasWork, bool Leased)> nodes;
        lock (_sync)
        {
            nodes = [.. _nodes.Values.Where(n => !n.Drained && (n.Lease is not null || !n.Unhealthy)).Select(n => (n, n.Used > 0 || n.Dispatched, n.Lease is not null))];
            foreach (var n in _nodes.Values) n.Dispatched = false;
        }
        var threshold = Options.Hardware.IdleUtilization;
        foreach (var (node, hasWork, leased) in nodes)
        {
            var gpu = gpuUtilization(node.Options);
            // 外部作業是否真的在運算只有 GPU 指標看得出來；沒有指標時視為使用中
            var idle = !hasWork && (gpu is { } u ? u < threshold : !leased);
            _history.Add(NodeKey(node.Name), idle ? 1 : 0, gpu is null ? 0 : 1);
        }
    }

    public IReadOnlyList<NodeIdle> GetIdleRates()
    {
        List<string> names;
        lock (_sync) names = [.. _nodes.Keys.Order(StringComparer.Ordinal)];
        return [.. names.Select(n => new NodeIdle(n, _history.Summarize(NodeKey(n), 0, TimeSpan.FromHours(1)).Average,
            _history.Summarize(NodeKey(n), 0, MetricHistory.Retention).Average, _history.Summarize(NodeKey(n), 1, TimeSpan.FromHours(1)).Average > 0))];
    }

    private static string NodeKey(string name) => "node:" + name;

    /// <summary>目前等待數與等待時間（取實際最久與預估的較大值）；會議互斥擋下的背景作業不計入。</summary>
    public ComputeLoad GetLoad(AiModelTier tier)
    {
        lock (_sync)
        {
            var now = _time.GetUtcNow();
            var meeting = IsMeetingActive();
            var waiting = _waiters.Where(w => w.Request.Priority != AiTaskPriority.Batch && !(meeting && w.Request.Priority >= AiTaskPriority.Low)).ToList();
            var nodes = _nodes.Values.Where(n => n.Usable && n.SupportsTier(tier) && n.AcceptsPriority(AiTaskPriority.High)).ToList();
            var slots = nodes.Sum(n => n.Options.MaxConcurrency);
            var wait = waiting.Count == 0 ? TimeSpan.Zero : now - waiting.Min(w => w.EnqueuedAt);
            if (slots > 0 && nodes.All(n => n.FreeSlots == 0))
            {
                var estimated = TimeSpan.FromSeconds(_averageSeconds * (waiting.Count + 1) / slots);
                if (estimated > wait) wait = estimated;
            }
            return new ComputeLoad(waiting.Count, wait, nodes.Count > 0);
        }
    }

    /// <summary>管理員停止或恢復派工；進行中的推論不受影響。</summary>
    public bool SetDrained(string nodeName, bool drained)
    {
        lock (_sync)
        {
            if (!_nodes.TryGetValue(nodeName, out var node)) return false;
            node.Drained = drained;
            Pump();
            return true;
        }
    }

    // ── 外部批次租約 ────────────────────────────────────────────────

    /// <summary>出租一個離峰節點給外部批次作業；沒有可出租的節點時回傳 null，或在 <paramref name="wait"/> 時排隊等候。</summary>
    public BatchLeaseInfo? CreateBatchLease(string? nodeName, string owner, string purpose, BatchLeaseKind kind = BatchLeaseKind.Batch, bool wait = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        lock (_sync)
        {
            GrantQueued(); // 先到先得：新申請不得越過已在排隊的作業
            var lease = new BatchLeaseState(Guid.NewGuid(), nodeName, owner, purpose, kind, _time.GetUtcNow());
            if (TryGrant(lease) is { } node) return Describe(node, lease);
            // 永遠不可能出租的節點不接受排隊
            if (!wait || _leaseQueue.Count >= MaxQueuedLeases || !_nodes.Values.Any(n => Matches(n, nodeName)
                && (n.Options.Role == AiNodeRole.Batch || n.Options.Role == AiNodeRole.Flex && Options.Tidal.OffPeak.Count > 0))) return null;
            _leaseQueue.AddLast(lease);
            return DescribeQueued(lease);
        }
    }

    /// <summary>更新心跳；租約不存在（已逾時或服務重新啟動）時回傳 null，外部作業應停止並重新申請。</summary>
    public BatchLeaseInfo? HeartbeatBatchLease(Guid id)
    {
        lock (_sync)
        {
            if (_leaseQueue.FirstOrDefault(l => l.Id == id) is { } queued)
            {
                queued.LastHeartbeat = _time.GetUtcNow();
                GrantQueued();
                if (queued.StartedAt is null) return DescribeQueued(queued);
            }
            if (FindLease(id) is not { Lease: { } lease } node) return null;
            lease.LastHeartbeat = _time.GetUtcNow();
            return Describe(node, lease);
        }
    }

    /// <summary>歸還節點或取消排隊；推論引擎通過健康檢查後才恢復派工。</summary>
    public bool ReleaseBatchLease(Guid id)
    {
        lock (_sync)
        {
            if (_leaseQueue.FirstOrDefault(l => l.Id == id) is { } queued) return _leaseQueue.Remove(queued);
            if (FindLease(id) is not { } node) return false;
            EndLease(node);
            _logger.LogInformation("[AIC] 節點 {Node} 已歸還（租約 {LeaseId}），等待健康檢查。", node.Name, id);
            return true;
        }
    }

    /// <summary>使用中的租約，其後為依序排隊的申請。</summary>
    public IReadOnlyList<BatchLeaseInfo> GetBatchLeases()
    {
        lock (_sync) return [.. _nodes.Values.Select(n => n.Lease is { } l ? Describe(n, l) : null).OfType<BatchLeaseInfo>(), .. _leaseQueue.Select(DescribeQueued)];
    }

    private static bool Matches(ComputeNode n, string? nodeName) =>
        n.Endpoint is not null && (nodeName is null || string.Equals(n.Name, nodeName, StringComparison.OrdinalIgnoreCase));

    private ComputeNode? TryGrant(BatchLeaseState lease)
    {
        var now = _time.GetUtcNow();
        var node = _nodes.Values
            .Where(n => Matches(n, lease.RequestedNode) && n.Lease is null && !n.Drained)
            .Where(n => n.Options.Role == AiNodeRole.Batch || n.Options.Role == AiNodeRole.Flex && YieldBy(n) > now)
            .OrderBy(n => n.Options.Role == AiNodeRole.Batch ? 0 : 1).ThenBy(n => n.Used).ThenBy(n => n.Name, StringComparer.Ordinal)
            .FirstOrDefault();
        if (node is null) return null;
        lease.StartedAt = now;
        node.Lease = lease;
        _logger.LogInformation("[AIC] 節點 {Node} 已出租給 {Owner}，租約 {LeaseId}。", node.Name, lease.Owner, lease.Id);
        Pump();
        return node;
    }

    private void GrantQueued()
    {
        foreach (var lease in _leaseQueue.ToList())
            if (TryGrant(lease) is not null) _leaseQueue.Remove(lease);
    }

    private BatchLeaseInfo DescribeQueued(BatchLeaseState l) => new(l.Id, null, l.Owner, l.Purpose, l.Kind, BatchLeasePhase.Queued, l.CreatedAt, null, l.LastHeartbeat, null,
        Options.BatchLease.HeartbeatTimeoutSeconds);

    // ── 背景服務回報 ────────────────────────────────────────────────

    /// <summary>需要探測的節點；預設單機節點沒有位址，不探測。</summary>
    public IReadOnlyList<(string Name, AiNodeOptions Options, int Running)> GetProbeTargets()
    {
        lock (_sync) return [.. _nodes.Values.Where(n => n.Endpoint is not null).Select(n => (n.Name, n.Options, n.Running))];
    }

    /// <summary>回報取樣結果；<paramref name="sample"/> 為 null 表示探測失敗。</summary>
    /// <param name="runningBefore">取樣前本行程的執行數，用來推算其他來源的占用。</param>
    public void Report(string nodeName, NodeSample? sample, int runningBefore)
    {
        lock (_sync)
        {
            if (!_nodes.TryGetValue(nodeName, out var node)) return;
            if (sample is null)
            {
                // 出租期間引擎本來就可能停止
                if (node.Lease is not null || ++node.Failures < Options.Telemetry.FailureThreshold || node.Unhealthy) return;
                node.Unhealthy = true;
                _logger.LogWarning("[AIC] 節點 {Node} 連續 {Failures} 次無法連線，停止派工。", node.Name, node.Failures);
                Pump();
                return;
            }
            node.Failures = 0;
            node.Sample = sample;
            node.SampledAt = _time.GetUtcNow();
            // 取樣期間本行程的請求數可能改變，取較大值以免把自己的請求誤認為外部占用
            node.Foreign = sample.Running is { } r ? Math.Max(0, r + (sample.Waiting ?? 0) - Math.Max(runningBefore, node.Running)) : 0;
            if (node.Unhealthy && node.Lease is null)
            {
                node.Unhealthy = false;
                _logger.LogInformation("[AIC] 節點 {Node} 健康檢查通過，恢復派工。", node.Name);
            }
            Pump();
        }
    }

    /// <summary>定期維護：回收逾時租約、淘汰過期指標、處理時段切換。</summary>
    public void Sweep()
    {
        lock (_sync)
        {
            var now = _time.GetUtcNow();
            var options = Options;
            foreach (var node in _nodes.Values)
            {
                if (node.Sample is not null && now - node.SampledAt > TimeSpan.FromSeconds(options.Telemetry.StaleSeconds)) { node.Sample = null; node.Foreign = 0; }
                if (node.Lease is not { } lease) continue;
                if (now - lease.LastHeartbeat > TimeSpan.FromSeconds(options.BatchLease.HeartbeatTimeoutSeconds))
                {
                    _logger.LogWarning("[AIC] 節點 {Node} 的外部租約 {LeaseId}（{Owner}）心跳逾時，已回收並等待健康檢查。", node.Name, lease.Id, lease.Owner);
                    EndLease(node);
                }
                else if (!lease.OverdueLogged && node.Options.Role == AiNodeRole.Flex && _tidal?.OffPeakUntil() is null)
                {
                    lease.OverdueLogged = true;
                    _logger.LogWarning("[AIC] 離峰時段已結束，節點 {Node} 仍由 {Owner} 占用（租約 {LeaseId}）。", node.Name, lease.Owner, lease.Id);
                }
            }
            foreach (var queued in _leaseQueue.Where(l => now - l.LastHeartbeat > TimeSpan.FromSeconds(options.BatchLease.HeartbeatTimeoutSeconds)).ToList())
            {
                _logger.LogWarning("[AIC] 排隊中的外部租約 {LeaseId}（{Owner}）心跳逾時，已移除。", queued.Id, queued.Owner);
                _leaseQueue.Remove(queued);
            }
            GrantQueued();
            Pump();
        }
    }

    public void Dispose()
    {
        _subscription?.Dispose();
        lock (_sync) { _meetingTimer?.Dispose(); _meetingTimer = null; }
    }

    // ── 以下呼叫端皆須持有 _sync ─────────────────────────────────────

    private void Configure(AiComputeOptions options)
    {
        var next = new Dictionary<string, ComputeNode>(StringComparer.OrdinalIgnoreCase);
        if (options.Nodes.Count == 0)
        {
            next[DefaultNodeName] = _nodes.GetValueOrDefault(DefaultNodeName) is { Endpoint: null } n ? n : new ComputeNode(DefaultNodeName, new AiNodeOptions(), null);
        }
        foreach (var (name, o) in options.Nodes.Where(x => x.Value.Enabled))
        {
            var endpoint = new AiUpstreamEndpoint(name, o.BaseUrl, o.Model, o.ApiKey);
            if (_nodes.TryGetValue(name, out var existing) && existing.Endpoint is not null)
            {
                existing.Options = o;
                existing.Endpoint = endpoint;
                next[name] = existing;
            }
            else
            {
                // 可出租的節點在服務重新啟動後可能仍被外部作業占用，須先確認引擎可用
                next[name] = new ComputeNode(name, o, endpoint) { Unhealthy = o.Role != AiNodeRole.Inference };
            }
        }
        _nodes = next;
    }

    private void Pump()
    {
        if (_waiters.Count == 0) return;
        var now = _time.GetUtcNow();
        var options = Options;
        var meeting = IsMeetingActive();
        var offPeak = _tidal?.OffPeakUntil() is not null;
        var aging = TimeSpan.FromMinutes(options.AgingMinutes);

        // 排序穩定：同級依進入順序。高優先序先嘗試，無法使用的節點（例如等級不符）不會擋住其他請求
        foreach (var w in _waiters.OrderBy(w => EffectivePriority(w, now, aging)).ToList())
        {
            if (meeting && w.Request.Priority >= AiTaskPriority.Low) continue;
            var eligible = Eligible(w.Request);
            if ((w.Request.Priority <= AiTaskPriority.High || w.Request.ExcludedNodes.Count > 0) && !eligible.Any(n => n.Usable))
            {
                Complete(w, null); // 互動請求與換節點重試不等待故障節點恢復，讓閘道立即備援或回報
                continue;
            }
            if (Pick(w.Request.Priority, eligible, options, offPeak) is not { } node) continue;
            node.Running++;
            node.Dispatched = true;
            var task = new RunningTask(node, w.Request, w.EnqueuedAt, now);
            _running.Add(task);
            Complete(w, task);
        }
    }

    private static int EffectivePriority(Waiter w, DateTimeOffset now, TimeSpan aging)
    {
        var p = (int)w.Request.Priority;
        return p <= (int)AiTaskPriority.High ? p : Math.Max((int)AiTaskPriority.High, p - (int)((now - w.EnqueuedAt) / aging));
    }

    /// <summary>等級、長度與用途符合的節點（不論目前是否可用）；沒有節點完全符合時逐步放寬。</summary>
    private List<ComputeNode> Eligible(AiComputeRequest request)
    {
        var nodes = _nodes.Values.Where(n => n.AcceptsPriority(request.Priority) && !request.ExcludedNodes.Contains(n.Name, StringComparer.OrdinalIgnoreCase)).ToList();
        var tiered = nodes.Where(n => n.SupportsTier(request.Tier)).ToList();
        if (tiered.Count == 0 && request.Tier != AiModelTier.Vision) tiered = nodes;
        var fitting = tiered.Where(n => n.Options.MaxContextTokens == 0 || request.EstimatedTokens <= n.Options.MaxContextTokens).ToList();
        return fitting.Count > 0 ? fitting : tiered;
    }

    private ComputeNode? Pick(AiTaskPriority priority, List<ComputeNode> eligible, AiComputeOptions options, bool offPeak)
    {
        var free = eligible.Where(n => n.FreeSlots > 0 && (n.Running == 0 || n.Sample?.KvCacheUsage is not { } kv || kv < options.KvCacheLimit)).ToList();
        if (priority != AiTaskPriority.Critical && options.ReservedCriticalSlots > 0
            && _nodes.Values.Where(n => n.AcceptsPriority(AiTaskPriority.Critical)).Sum(n => n.FreeSlots) <= options.ReservedCriticalSlots)
            free.RemoveAll(n => n.AcceptsPriority(AiTaskPriority.Critical));
        if (free.Count == 0) return null;

        // 背景作業先用離峰節點；互動請求在離峰時段最後才用 Flex，讓它有機會淨空出租
        var preferred = priority >= AiTaskPriority.Low
            ? free.Where(n => n.Options.Role == AiNodeRole.Batch || offPeak && n.Options.Role == AiNodeRole.Flex).ToList()
            : free.Where(n => !(offPeak && n.Options.Role == AiNodeRole.Flex)).ToList();
        if (preferred.Count > 0) free = preferred;

        var candidates = free.Select(n => new NodeCandidate(n.Name, (double)n.Used / n.Options.MaxConcurrency, n.Sample?.KvCacheUsage, n.Options.VramGb, n.Sample?.VramUsage)).ToList();
        var strategy = _selection.GetValueOrDefault(options.NodeSelection) ?? _selection[NodeSelectionKeys.LeastLoaded];
        return _nodes[strategy.Select(candidates).Name];
    }

    private void Complete(Waiter waiter, RunningTask? task)
    {
        if (waiter.Node is { } link)
        {
            link.List?.Remove(link);
            waiter.Node = null;
        }
        waiter.Completion.TrySetResult(task);
    }

    private void Abandon(Waiter waiter)
    {
        lock (_sync) Complete(waiter, null);
    }

    private void Release(RunningTask task)
    {
        lock (_sync)
        {
            task.Node.Running--;
            _running.Remove(task);
            var seconds = Math.Max(0, (_time.GetUtcNow() - task.StartedAt).TotalSeconds);
            _history.Add(TaskSeries, seconds, Math.Max(0, (task.StartedAt - task.QueuedAt).TotalSeconds));
            _averageSeconds = _averageSeconds == 0 ? seconds : _averageSeconds * 0.8 + seconds * 0.2;
            Pump();
        }
    }

    private ComputeNode? FindLease(Guid id) => _nodes.Values.FirstOrDefault(n => n.Lease?.Id == id);

    private static void EndLease(ComputeNode node)
    {
        node.Lease = null;
        node.Unhealthy = true;
        node.Failures = 0;
        node.Sample = null;
        node.Foreign = 0;
    }

    private DateTimeOffset? YieldBy(ComputeNode node) =>
        node.Options.Role == AiNodeRole.Flex ? _tidal?.OffPeakUntil()?.AddMinutes(-Options.Tidal.YieldLeadMinutes) : null;

    private BatchLeaseInfo Describe(ComputeNode node, BatchLeaseState lease)
    {
        var now = _time.GetUtcNow();
        // 離峰已結束仍未歸還：交還期限視為現在
        var yieldBy = node.Options.Role == AiNodeRole.Flex ? YieldBy(node) ?? now : (DateTimeOffset?)null;
        var phase = yieldBy <= now || node.Drained ? BatchLeasePhase.Yielding : node.Running > 0 ? BatchLeasePhase.Draining : BatchLeasePhase.Active;
        return new BatchLeaseInfo(lease.Id, node.Name, lease.Owner, lease.Purpose, lease.Kind, phase, lease.CreatedAt, lease.StartedAt, lease.LastHeartbeat, yieldBy, Options.BatchLease.HeartbeatTimeoutSeconds);
    }

    private static AiNodeStatus Describe(ComputeNode n) => new(n.Name, n.Options.Role.ToString(), n.Usable, n.Used, n.Options.MaxConcurrency,
        n.Endpoint?.Model, n.Options.MigProfile, n.Sample?.KvCacheUsage, n.Sample?.VramUsage, n.Sample?.Waiting,
        n.Lease is { } l ? $"外部作業使用中：{l.Purpose}" : n.Drained ? "已停止派工" : n.Unhealthy ? "無法連線或等待健康檢查" : null) { Drained = n.Drained };

    private bool IsMeetingActive()
    {
        if (_meetingKey is null) return false;
        if (_meetingExpiresAt is { } exp && _time.GetUtcNow() >= exp)
        {
            ResetMeeting();
            return false;
        }
        return true;
    }

    private void ResetMeeting()
    {
        _meetingKey = null;
        _meetingExpiresAt = null;
        _meetingTimer?.Dispose();
        _meetingTimer = null;
    }

    private sealed class Waiter(AiComputeRequest request, DateTimeOffset enqueuedAt)
    {
        public AiComputeRequest Request { get; } = request;
        public DateTimeOffset EnqueuedAt { get; } = enqueuedAt;
        public TaskCompletionSource<RunningTask?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public LinkedListNode<Waiter>? Node { get; set; }
    }

    private sealed class RunningTask(ComputeNode node, AiComputeRequest request, DateTimeOffset queuedAt, DateTimeOffset startedAt)
    {
        public ComputeNode Node { get; } = node;
        public AiComputeRequest Request { get; } = request;
        public DateTimeOffset QueuedAt { get; } = queuedAt;
        public DateTimeOffset StartedAt { get; } = startedAt;
    }

    private sealed class Lease(AiTaskScheduler owner, RunningTask task) : IAiComputeLease
    {
        private int _disposed;
        public string NodeName => task.Node.Name;
        public AiUpstreamEndpoint? Endpoint { get; } = task.Node.Endpoint;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) owner.Release(task);
            return ValueTask.CompletedTask;
        }
    }
}
