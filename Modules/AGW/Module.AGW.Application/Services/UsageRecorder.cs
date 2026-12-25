using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.AGW.Application.Options;
using SGS.Modules.AGW.Infrastructure.Entities;

namespace SGS.Modules.AGW.Application.Services;

/// <summary>用量紀錄入口：放入有界佇列後立即返回，不拖慢 AI 呼叫。</summary>
public interface IUsageRecorder
{
    void Record(AiUsageRecord record);
}

public sealed class UsageQueue(IOptions<AgwOptions> options, ILogger<UsageQueue> logger) : IUsageRecorder
{
    private readonly Channel<AiUsageRecord> _channel = Channel.CreateBounded<AiUsageRecord>(
        new BoundedChannelOptions(options.Value.Governance.UsageQueueCapacity) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });

    public ChannelReader<AiUsageRecord> Reader => _channel.Reader;

    public void Record(AiUsageRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!_channel.Writer.TryWrite(record))
            logger.LogError("[AGW] 用量佇列已滿，遺失一筆用量紀錄（模組 {Module}、目標 {Target}），請檢查資料庫是否可寫入。", record.Module, record.Target);
    }
}
