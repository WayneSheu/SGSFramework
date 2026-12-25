using System.Threading.Channels;

namespace SGS.Modules.NTF.Application.Services;

/// <summary>投遞對象：站內通知已建立時帶 NotificationId（Web Push 以此作為 tag，避免同一則重複顯示）。</summary>
public sealed record DispatchRecipient(string UserId, long? NotificationId);

/// <summary>外部通道投遞工作（Email / Web Push）：只帶識別碼與文字，由背景工作者另開 Scope 處理。</summary>
public sealed record ExternalDispatchJob(
    IReadOnlyList<DispatchRecipient> Recipients,
    string Title,
    string Message,
    string? Url,
    string Category,
    int Severity,
    bool Email,
    bool WebPush,
    bool ForceDisplay = false);

/// <summary>
/// 外部通道投遞佇列（Singleton，有界）：發送端只排入不等待，避免 SMTP / 推播服務延遲拖慢業務交易。
/// 佇列滿時丟棄最舊工作並記錄（站內通知已持久化，不會遺失）。
/// </summary>
public sealed class NotificationDispatchQueue
{
    private readonly Channel<ExternalDispatchJob> _channel = Channel.CreateBounded<ExternalDispatchJob>(
        new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    public bool TryEnqueue(ExternalDispatchJob job) => _channel.Writer.TryWrite(job);

    public IAsyncEnumerable<ExternalDispatchJob> ReadAllAsync(CancellationToken cancellationToken) =>
        _channel.Reader.ReadAllAsync(cancellationToken);
}
