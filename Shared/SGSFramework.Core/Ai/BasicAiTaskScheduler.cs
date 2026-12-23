namespace SGSFramework.Core.Ai;

/// <summary>
/// <see cref="IAiTaskScheduler"/> 的基本版（未安裝 AI 算力排程模組 SGS.Modules.AIC 時的預設）：
/// 仍保證同一時間只有 1 個重型推論，避免多個模組同時搶占 GPU；但不分優先序、依序排隊，也不支援會議互斥鎖。
/// </summary>
public sealed class BasicAiTaskScheduler : IAiTaskScheduler
{
    // 未使用 AvailableWaitHandle，無非受控資源，不需 Dispose
    private readonly SemaphoreSlim _slot = new(1, 1);
    private int _highWaiting;
    private int _lowWaiting;

    // 0＝閒置，其餘為優先序 + 1
    private int _current;

    public async ValueTask<IAsyncDisposable> AcquireAsync(AiTaskPriority priority, CancellationToken cancellationToken = default) =>
        await AcquireCoreAsync(priority, Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("無逾時等待不應回傳空租約。");

    public ValueTask<IAsyncDisposable?> TryAcquireAsync(TimeSpan wait, CancellationToken cancellationToken = default) =>
        AcquireCoreAsync(AiTaskPriority.High, wait, cancellationToken);

    /// <summary>基本版不支援會議互斥，不做任何事。</summary>
    public void MarkMeetingActive(string meetingKey, TimeSpan? ttl = null) => ArgumentException.ThrowIfNullOrWhiteSpace(meetingKey);

    /// <summary>基本版不支援會議互斥，一律回傳 false。</summary>
    public bool ClearMeetingActive(string? meetingKey) => false;

    public AiSchedulerStatus GetStatus()
    {
        var current = Volatile.Read(ref _current);
        return new AiSchedulerStatus(current != 0, current == 0 ? null : (AiTaskPriority)(current - 1),
            Volatile.Read(ref _highWaiting), Volatile.Read(ref _lowWaiting), false, null, null);
    }

    private async ValueTask<IAsyncDisposable?> AcquireCoreAsync(AiTaskPriority priority, TimeSpan wait, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_slot.Wait(0, CancellationToken.None))
        {
            CountWaiting(priority, 1);
            try
            {
                if (!await _slot.WaitAsync(wait, cancellationToken).ConfigureAwait(false)) return null;
            }
            finally
            {
                CountWaiting(priority, -1);
            }
        }
        Volatile.Write(ref _current, (int)priority + 1);
        return new Lease(this);
    }

    private void CountWaiting(AiTaskPriority priority, int delta)
    {
        if (priority == AiTaskPriority.High) Interlocked.Add(ref _highWaiting, delta);
        else Interlocked.Add(ref _lowWaiting, delta);
    }

    private void Release()
    {
        Volatile.Write(ref _current, 0);
        _slot.Release();
    }

    private sealed class Lease(BasicAiTaskScheduler owner) : IAsyncDisposable
    {
        private int _disposed;

        public ValueTask DisposeAsync()
        {
            // 重複歸還不得多釋放槽位
            if (Interlocked.Exchange(ref _disposed, 1) == 0) owner.Release();
            return ValueTask.CompletedTask;
        }
    }
}
