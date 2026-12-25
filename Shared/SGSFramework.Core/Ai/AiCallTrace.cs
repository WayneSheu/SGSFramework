using System.ClientModel;
using System.Net;
using Microsoft.Extensions.AI;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace SGSFramework.Core.Ai;

/// <summary>AI 呼叫的處理步驟。</summary>
public enum AiStepKind
{
    Cache = 0,
    Budget = 1,
    Guard = 2,
    Masking = 3,

    /// <summary>等待算力節點。</summary>
    Queue = 4,

    /// <summary>實際送往模型一次；同一目標第 2 次起即為重試。</summary>
    Attempt = 5,

    /// <summary>節點連不上，改向其他節點取得算力。</summary>
    NodeSwitch = 6,

    /// <summary>目標失敗，改用下一個模型目標。</summary>
    Fallback = 7,

    /// <summary>模型要求執行的工具（含 MCP 工具）。</summary>
    Tool = 8
}

public enum AiStepStatus
{
    Ok = 0,
    Failed = 1,

    /// <summary>快取命中。</summary>
    Hit = 2,
    Miss = 3,

    /// <summary>命中規則但未攔截。</summary>
    Flagged = 4,
    Blocked = 5
}

/// <summary>錯誤分類（低基數，供統計使用）。</summary>
public enum AiErrorKind
{
    None = 0,

    /// <summary>上游回應 429。</summary>
    RateLimited = 1,

    /// <summary>超過本系統設定的預算或速率。</summary>
    QuotaExceeded = 2,
    Timeout = 3,

    /// <summary>連不上模型服務。</summary>
    Connection = 4,

    /// <summary>模型服務回應 5xx。</summary>
    ModelError = 5,

    /// <summary>模型服務拒絕請求（4xx），通常是模型名稱、金鑰或參數設定錯誤。</summary>
    InvalidRequest = 6,

    /// <summary>算力忙碌，等不到節點。</summary>
    Capacity = 7,

    /// <summary>目標連續失敗，暫停使用中。</summary>
    CircuitOpen = 8,

    /// <summary>被提示防護攔截。</summary>
    Rejected = 9,
    Canceled = 10,
    Unknown = 11
}

/// <summary>
/// 單一步驟。<b>不得放入提示詞、回應、工具參數或例外訊息</b>：<paramref name="Name"/> 只放節點、目標、工具名稱或類別代碼。
/// </summary>
/// <param name="Count">遮罩筆數或第幾次嘗試。</param>
public sealed record AiCallStep(AiStepKind Kind, string Name, AiStepStatus Status, DateTimeOffset StartedAtUtc, TimeSpan Duration, int Count = 0, AiErrorKind Error = AiErrorKind.None);

/// <summary>
/// 單次 AI 呼叫的步驟收集器，附加在 <see cref="ChatOptions"/> 由各層填寫。執行緒安全；超過上限的步驟捨棄，避免失控的重試或工具迴圈耗盡記憶體。
/// </summary>
public sealed class AiCallTrace(TimeProvider time)
{
    public const int MaxSteps = 100;
    private readonly object _sync = new();
    private List<AiCallStep> _steps = [];

    public long Start() => time.GetTimestamp();

    /// <param name="startedAt"><see cref="Start"/> 的回傳值；null 表示沒有耗時可記錄。</param>
    public void Add(AiStepKind kind, string? name, AiStepStatus status, long? startedAt = null, int count = 0, AiErrorKind error = AiErrorKind.None)
    {
        var duration = startedAt is { } s ? time.GetElapsedTime(s) : TimeSpan.Zero;
        var step = new AiCallStep(kind, string.IsNullOrWhiteSpace(name) ? "unknown" : name, status, time.GetUtcNow() - duration, duration, count, error);
        lock (_sync)
        {
            if (_steps.Count < MaxSteps) _steps.Add(step);
        }
    }

    /// <summary>取出並清空目前累積的步驟；使用工具時一個請求會呼叫模型多次，每次各自取走自己的步驟。</summary>
    public IReadOnlyList<AiCallStep> Drain()
    {
        lock (_sync)
        {
            var steps = _steps;
            _steps = [];
            return steps;
        }
    }
}

/// <summary>將例外歸類為 <see cref="AiErrorKind"/>（純函式）。</summary>
public static class AiErrorRules
{
    /// <param name="callerCanceled">呼叫端是否已取消；未取消卻收到取消例外，代表是逾時。</param>
    public static AiErrorKind Classify(Exception? ex, bool callerCanceled = false) => ex switch
    {
        null => AiErrorKind.None,
        AiQuotaExceededException => AiErrorKind.QuotaExceeded,
        AiPromptRejectedException => AiErrorKind.Rejected,
        AiCapacityException => AiErrorKind.Capacity,
        TimeoutRejectedException or TimeoutException => AiErrorKind.Timeout,
        OperationCanceledException => callerCanceled ? AiErrorKind.Canceled : AiErrorKind.Timeout,
        BrokenCircuitException => AiErrorKind.CircuitOpen,
        ClientResultException e => FromStatus(e.Status),
        HttpRequestException e => FromStatus((int)(e.StatusCode ?? 0)),
        AiGatewayException { InnerException: { } inner } => Classify(inner, callerCanceled),
        _ => AiErrorKind.Unknown
    };

    private static AiErrorKind FromStatus(int status) => status switch
    {
        0 => AiErrorKind.Connection,
        (int)HttpStatusCode.TooManyRequests => AiErrorKind.RateLimited,
        (int)HttpStatusCode.RequestTimeout or (int)HttpStatusCode.GatewayTimeout => AiErrorKind.Timeout,
        >= 500 => AiErrorKind.ModelError,
        >= 400 => AiErrorKind.InvalidRequest,
        _ => AiErrorKind.Unknown
    };
}
