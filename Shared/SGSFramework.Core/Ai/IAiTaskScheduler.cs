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
/// Core 預設為 <see cref="BasicAiTaskScheduler"/>（依序排隊）；安裝 AI 算力排程模組（SGS.Modules.AIC）後由完整版取代，另提供：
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
