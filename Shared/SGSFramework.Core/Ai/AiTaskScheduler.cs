using System.Diagnostics.Metrics;

namespace SGSFramework.Core.Ai;

/// <summary>AI 推論優先序：High＝互動式（使用者等待中、流程 AI 初審、Mermaid 自我修正）；Low＝背景批次（紀要、RFP 解析）。</summary>
public enum AiTaskPriority
{
    High = 0,
    Low = 1
}

/// <summary>算力排程狀態（管理頁顯示用）。</summary>
public sealed record AiSchedulerStatus(
    bool SlotBusy,
    AiTaskPriority? CurrentPriority,
    int HighWaiting,
    int LowWaiting,
    bool MeetingActive,
    string? MeetingKey,
    DateTimeOffset? MeetingExpiresAtUtc);

/// <summary>
/// 本機 GPU 算力排程（Core 契約，Singleton，全行程共用）：單一時間只允許 1 個重型 LLM 推論。
/// <list type="bullet">
/// <item>High／Low 雙通道：釋放時一律先放行 High，同優先序先到先得。</item>
/// <item>會議互斥鎖：桌面端收音期間（<see cref="MarkMeetingActive"/>）暫停放行 Low（背景解析），High 照常；
/// 內建 TTL（預設 4 小時）自動釋放，避免桌面端閃退未送結束訊號造成永久掛起。</item>
/// </list>
/// 取得的租約必須 <c>DisposeAsync</c> 歸還（建議 <c>await using</c>）。
/// </summary>
public interface IAiTaskScheduler
{
    /// <summary>等待取得算力（可被取消）。</summary>
    ValueTask<IAsyncDisposable> AcquireAsync(AiTaskPriority priority, CancellationToken cancellationToken = default);

    /// <summary>以 High 優先序最多等待 <paramref name="wait"/>；取不到回傳 null（呼叫端應降級，不排隊）。</summary>
    ValueTask<IAsyncDisposable?> TryAcquireAsync(TimeSpan wait, CancellationToken cancellationToken = default);

    /// <summary>標記會議收音中（重複呼叫會延長 TTL）。</summary>
    void MarkMeetingActive(string meetingKey, TimeSpan? ttl = null);

    /// <summary>解除會議互斥；<paramref name="meetingKey"/> 為 null 時強制解除（管理員手動解鎖）。回傳是否確實解除。</summary>
    bool ClearMeetingActive(string? meetingKey);

    AiSchedulerStatus GetStatus();
}

/// <summary><see cref="IAiTaskScheduler"/> 的記憶體實作（單一行程；多執行個體部署時各自獨立，對應各自的 GPU）。</summary>
public sealed class AiTaskScheduler : IAiTaskScheduler, IDisposable
{
    public static readonly TimeSpan DefaultMeetingTtl = TimeSpan.FromHours(4);

    private static readonly Meter Meter = new(AiTelemetry.SourceName);
    private static readonly Counter<long> Acquired = Meter.CreateCounter<long>("ai.scheduler.acquired", description: "取得 AI 算力次數");
    private static readonly Counter<long> Rejected = Meter.CreateCounter<long>("ai.scheduler.try_rejected", description: "TryAcquire 未取得算力次數");
    private static readonly Histogram<double> WaitMs = Meter.CreateHistogram<double>("ai.scheduler.wait", "ms", "等待 AI 算力時間");

    private readonly TimeProvider _time;
    private readonly object _sync = new();
    private readonly LinkedList<Waiter> _high = new();
    private readonly LinkedList<Waiter> _low = new();
    private bool _busy;
    private AiTaskPriority? _currentPriority;
    private string? _meetingKey;
    private DateTimeOffset? _meetingExpiresAt;
    private ITimer? _meetingTimer;

    public AiTaskScheduler(TimeProvider? timeProvider = null) => _time = timeProvider ?? TimeProvider.System;

    public async ValueTask<IAsyncDisposable> AcquireAsync(AiTaskPriority priority, CancellationToken cancellationToken = default) =>
        await AcquireCoreAsync(priority, Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("無逾時等待不應回傳空租約。");

    public async ValueTask<IAsyncDisposable?> TryAcquireAsync(TimeSpan wait, CancellationToken cancellationToken = default)
    {
        var lease = await AcquireCoreAsync(AiTaskPriority.High, wait, cancellationToken).ConfigureAwait(false);
        if (lease is null) Rejected.Add(1);
        return lease;
    }

    private async ValueTask<IAsyncDisposable?> AcquireCoreAsync(AiTaskPriority priority, TimeSpan wait, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var start = _time.GetTimestamp();
        Waiter waiter;
        lock (_sync)
        {
            if (!_busy && CanGrant(priority) && _high.Count == 0 && (priority == AiTaskPriority.High || _low.Count == 0))
            {
                Grant(priority);
                Record(priority, start);
                return new Lease(this);
            }
            if (wait == TimeSpan.Zero) return null;

            waiter = new Waiter(priority);
            waiter.Node = (priority == AiTaskPriority.High ? _high : _low).AddLast(waiter);
        }

        using var timeoutCts = wait == Timeout.InfiniteTimeSpan ? null : new CancellationTokenSource(wait, _time);
        using var linked = timeoutCts is null
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        await using (linked.Token.Register(() => Abandon(waiter)).ConfigureAwait(false))
        {
            var granted = await waiter.Completion.Task.ConfigureAwait(false);
            if (granted)
            {
                Record(priority, start);
                return new Lease(this);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return null; // 逾時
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
            _meetingTimer = _time.CreateTimer(_ => OnMeetingTimer(), null, span, Timeout.InfiniteTimeSpan);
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
            return new AiSchedulerStatus(_busy, _currentPriority, _high.Count, _low.Count, active,
                active ? _meetingKey : null, active ? _meetingExpiresAt : null);
        }
    }

    public void Dispose()
    {
        lock (_sync) { _meetingTimer?.Dispose(); _meetingTimer = null; }
    }

    private void OnMeetingTimer()
    {
        lock (_sync)
        {
            if (_meetingExpiresAt is { } exp && _time.GetUtcNow() >= exp) ResetMeeting();
            Pump();
        }
    }

    private void Release()
    {
        lock (_sync)
        {
            _busy = false;
            _currentPriority = null;
            Pump();
        }
    }

    // 呼叫端須持有 _sync
    private void Pump()
    {
        if (_busy) return;
        if (TryDequeue(_high, out var w) || (CanGrant(AiTaskPriority.Low) && TryDequeue(_low, out w)))
        {
            Grant(w!.Priority);
            w.Completion.TrySetResult(true);
        }
    }

    private static bool TryDequeue(LinkedList<Waiter> queue, out Waiter? waiter)
    {
        while (queue.First is { } node)
        {
            queue.RemoveFirst();
            node.Value.Node = null;
            if (!node.Value.Completion.Task.IsCompleted) { waiter = node.Value; return true; }
        }
        waiter = null;
        return false;
    }

    private void Abandon(Waiter waiter)
    {
        lock (_sync)
        {
            if (waiter.Node is { } node)
            {
                node.List?.Remove(node);
                waiter.Node = null;
            }
            waiter.Completion.TrySetResult(false);
        }
    }

    private bool CanGrant(AiTaskPriority priority) => priority == AiTaskPriority.High || !IsMeetingActive();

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

    private void Grant(AiTaskPriority priority)
    {
        _busy = true;
        _currentPriority = priority;
    }

    private void Record(AiTaskPriority priority, long start)
    {
        var tag = new KeyValuePair<string, object?>("ai.priority", priority == AiTaskPriority.High ? "high" : "low");
        Acquired.Add(1, tag);
        WaitMs.Record(_time.GetElapsedTime(start).TotalMilliseconds, tag);
    }

    private sealed class Waiter(AiTaskPriority priority)
    {
        public AiTaskPriority Priority { get; } = priority;
        public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public LinkedListNode<Waiter>? Node { get; set; }
    }

    private sealed class Lease(AiTaskScheduler owner) : IAsyncDisposable
    {
        private int _disposed;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) owner.Release();
            return ValueTask.CompletedTask;
        }
    }
}
