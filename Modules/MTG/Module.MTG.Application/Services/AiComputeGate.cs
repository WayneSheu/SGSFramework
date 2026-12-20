using SGSFramework.Core.Ai;

namespace SGS.Modules.MTG.Application.Services;

/// <summary>
/// 本機模型算力互斥鎖（MTG 端轉接器）：實際排程交給 Core 的 <see cref="IAiTaskScheduler"/>（全行程共用單一 GPU 槽，
/// 與 AI 需求分析等其他模組互斥）。紀要作業以 Low 優先序長時間持有（會議收音期間暫停）；AI 初審以 High 優先序只等待短時間，取不到就降級人工。
/// <para>Core 排程器為單一槽位，同一時間最多只有一份租約，因此以單一欄位保存即可。</para>
/// </summary>
public sealed class AiComputeGate(IAiTaskScheduler scheduler)
{
    private IAsyncDisposable? _lease;

    /// <summary>單元測試用：獨立的排程器（不與其他模組共用）。</summary>
    public AiComputeGate() : this(new AiTaskScheduler())
    {
    }

    public async Task<bool> TryEnterAsync(TimeSpan wait, CancellationToken cancellationToken)
    {
        var lease = await scheduler.TryAcquireAsync(wait, cancellationToken).ConfigureAwait(false);
        if (lease is null) return false;
        Interlocked.Exchange(ref _lease, lease);
        return true;
    }

    public async Task EnterAsync(CancellationToken cancellationToken)
    {
        var lease = await scheduler.AcquireAsync(AiTaskPriority.Low, cancellationToken).ConfigureAwait(false);
        Interlocked.Exchange(ref _lease, lease);
    }

    public void Exit()
    {
        var lease = Interlocked.Exchange(ref _lease, null);
        // 租約歸還為同步完成（僅釋放記憶體鎖），不會阻塞
        lease?.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
