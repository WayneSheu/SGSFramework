namespace SGSFramework.Core.Ai;

/// <summary>AI 推論優先序，數值越小越優先。</summary>
public enum AiTaskPriority
{
    /// <summary>關鍵業務：可使用專屬保留槽。</summary>
    Critical = 0,

    /// <summary>互動式：使用者等待中、流程 AI 初審、Mermaid 自我修正。</summary>
    High = 1,

    /// <summary>背景作業：紀要、RFP 解析。</summary>
    Low = 2,

    /// <summary>離峰批次：可長時間延後。</summary>
    Batch = 3
}

/// <summary>單一算力節點的狀態。</summary>
public sealed record AiNodeStatus(
    string Name,
    string Role,
    bool Available,
    int Running,
    int MaxConcurrency,
    string? Model,
    string? MigProfile,
    double? KvCacheUsage,
    double? VramUsage,
    int? EngineWaiting,
    string? Note)
{
    /// <summary>管理員已停止派工。</summary>
    public bool Drained { get; init; }
}

/// <summary>算力排程狀態（管理頁顯示用）。</summary>
public sealed record AiSchedulerStatus(
    bool SlotBusy,
    AiTaskPriority? CurrentPriority,
    int HighWaiting,
    int LowWaiting,
    bool MeetingActive,
    string? MeetingKey,
    DateTimeOffset? MeetingExpiresAtUtc)
{
    public int CriticalWaiting { get; init; }
    public int BatchWaiting { get; init; }
    public IReadOnlyList<AiNodeStatus> Nodes { get; init; } = Array.Empty<AiNodeStatus>();
}

/// <summary>算力需求。<paramref name="MaxWait"/> 為 null 表示一直等待。</summary>
public sealed record AiComputeRequest(
    AiTaskPriority Priority,
    AiModelTier Tier = AiModelTier.Auto,
    int EstimatedTokens = 0,
    TimeSpan? MaxWait = null)
{
    /// <summary>不可再分派的節點（剛才已連線失敗）；排除後沒有可用節點時立即回傳 null，不等待。</summary>
    public IReadOnlyCollection<string> ExcludedNodes { get; init; } = Array.Empty<string>();

    /// <summary>來源模組與工作類型，僅供任務清單顯示。</summary>
    public string? Module { get; init; }

    public string? Workload { get; init; }
}

/// <summary>
/// 算力租約；必須 <c>DisposeAsync</c> 歸還（建議 <c>await using</c>）。
/// <see cref="Endpoint"/> 為 null 表示使用呼叫端原本的端點（單機部署）。
/// </summary>
public interface IAiComputeLease : IAsyncDisposable
{
    string NodeName { get; }
    AiUpstreamEndpoint? Endpoint { get; }
}

/// <summary>
/// 地端 GPU 算力排程（Core 契約，Singleton，全行程共用）。由 AI 管線的 <c>SchedulingChatClient</c> 呼叫；
/// <b>經由 <see cref="IAiChatClientProvider"/> 呼叫模型的程式不得再自行取得租約</b>，單槽部署會自我死結。
/// 只有不經管線、直連地端模型的程式才需要直接使用。
/// <para>
/// Core 預設為 <see cref="BasicAiTaskScheduler"/>（單槽、依序）；安裝 SGS.Modules.AIC 後由完整版取代，
/// 另提供多節點、優先序與會議互斥鎖（<see cref="MarkMeetingActive"/> 期間暫停 Low／Batch，TTL 到期自動解除）。
/// </para>
/// </summary>
public interface IAiTaskScheduler
{
    /// <summary>等待取得算力；超過 <see cref="AiComputeRequest.MaxWait"/> 回傳 null。</summary>
    ValueTask<IAiComputeLease?> AcquireAsync(AiComputeRequest request, CancellationToken cancellationToken = default);

    /// <summary>標記會議收音中（重複呼叫會延長 TTL）。</summary>
    void MarkMeetingActive(string meetingKey, TimeSpan? ttl = null);

    /// <summary>解除會議互斥；<paramref name="meetingKey"/> 為 null 時強制解除（管理員手動解鎖）。回傳是否確實解除。</summary>
    bool ClearMeetingActive(string? meetingKey);

    AiSchedulerStatus GetStatus();
}

public static class AiTaskSchedulerExtensions
{
    /// <summary>以指定優先序等待取得算力（可被取消）。</summary>
    public static async ValueTask<IAiComputeLease> AcquireAsync(this IAiTaskScheduler scheduler, AiTaskPriority priority, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        return await scheduler.AcquireAsync(new AiComputeRequest(priority), cancellationToken).ConfigureAwait(false)
               ?? throw new InvalidOperationException("無逾時等待不應回傳空租約。");
    }

    /// <summary>以 High 優先序最多等待 <paramref name="wait"/>；取不到回傳 null（呼叫端應降級，不排隊）。</summary>
    public static ValueTask<IAiComputeLease?> TryAcquireAsync(this IAiTaskScheduler scheduler, TimeSpan wait, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        return scheduler.AcquireAsync(new AiComputeRequest(AiTaskPriority.High, MaxWait: wait), cancellationToken);
    }
}
