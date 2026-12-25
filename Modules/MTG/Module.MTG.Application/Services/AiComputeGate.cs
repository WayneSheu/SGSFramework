using SGSFramework.Core.Ai;

namespace SGS.Modules.MTG.Application.Services;

/// <summary>
/// 直連模型時的算力排隊（MTG 端轉接器）：交給 Core 的 <see cref="IAiTaskScheduler"/>，與其他模組共用算力。
/// 紀要作業以 Low 優先序長時間持有（會議收音期間暫停）；AI 初審以 High 優先序只等待短時間，取不到就降級人工。
/// <para><c>Meeting:Provider=Gateway</c> 時由 AI 閘道排隊，不得再使用本類別，否則單槽部署會自我死結。</para>
/// </summary>
public sealed class AiComputeGate(IAiTaskScheduler scheduler)
{
    /// <summary>取不到算力時回傳 null；租約以 <c>await using</c> 歸還。</summary>
    public async Task<IAsyncDisposable?> TryEnterAsync(TimeSpan wait, CancellationToken cancellationToken) =>
        await scheduler.TryAcquireAsync(wait, cancellationToken).ConfigureAwait(false);

    public async Task<IAsyncDisposable> EnterAsync(CancellationToken cancellationToken) =>
        await scheduler.AcquireAsync(AiTaskPriority.Low, cancellationToken).ConfigureAwait(false);
}
