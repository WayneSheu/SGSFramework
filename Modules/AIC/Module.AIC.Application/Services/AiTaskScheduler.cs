using System.Diagnostics.Metrics;
using SGSFramework.Core.Ai;

namespace SGS.Modules.AIC.Application.Services;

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
