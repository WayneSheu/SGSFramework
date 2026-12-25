using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.NTF.Application.Contracts;
using SGS.Modules.NTF.Application.Options;
using SGS.Modules.NTF.Application.Rules;
using SGS.Modules.NTF.Infrastructure.Dbcontexts;

namespace SGS.Modules.NTF.Application.Services;

/// <summary>
/// 過期通知清理：分批刪除（先取一批 Id 再刪除，每批之間短暫等待），避免長時間鎖表。
/// 多節點防重複由 SCH（Hangfire SQL 分散式鎖 + DisableConcurrentExecution）負責，本服務不另加鎖。
/// </summary>
public interface INotificationMaintenanceService
{
    Task<NotificationCleanupResult> CleanupAsync(CancellationToken ct);
}

public sealed class NotificationMaintenanceService(
    NTFDbContext db,
    TimeProvider timeProvider,
    IOptions<NotificationOptions> options,
    ILogger<NotificationMaintenanceService> logger) : INotificationMaintenanceService
{
    public async Task<NotificationCleanupResult> CleanupAsync(CancellationToken ct)
    {
        var o = options.Value;
        var (readCutoff, unreadCutoff) = NotificationRules.CleanupCutoffs(timeProvider.GetUtcNow(), o.ReadRetentionDays, o.UnreadRetentionDays);

        var deletedRead = await DeleteInBatchesAsync(true, readCutoff, o, ct).ConfigureAwait(false);
        var deletedUnread = await DeleteInBatchesAsync(false, unreadCutoff, o, ct).ConfigureAwait(false);

        logger.LogInformation("[NTF] 通知清理完成：已讀 {Read} 筆（早於 {ReadCutoff:yyyy-MM-dd}）、未讀 {Unread} 筆（早於 {UnreadCutoff:yyyy-MM-dd}）。",
            deletedRead, readCutoff, deletedUnread, unreadCutoff);
        return new NotificationCleanupResult(deletedRead, deletedUnread);
    }

    private async Task<int> DeleteInBatchesAsync(bool isRead, DateTimeOffset cutoff, NotificationOptions o, CancellationToken ct)
    {
        var total = 0;
        while (!ct.IsCancellationRequested)
        {
            var ids = await db.UserNotifications.AsNoTracking()
                .Where(n => n.IsRead == isRead && n.CreatedAtUtc < cutoff)
                .OrderBy(n => n.Id)
                .Select(n => n.Id)
                .Take(o.CleanupBatchSize)
                .ToListAsync(ct).ConfigureAwait(false);
            if (ids.Count == 0) break;

            total += await db.UserNotifications.Where(n => ids.Contains(n.Id)).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            if (ids.Count < o.CleanupBatchSize) break;
            if (o.CleanupBatchDelayMs > 0)
                await Task.Delay(TimeSpan.FromMilliseconds(o.CleanupBatchDelayMs), timeProvider, ct).ConfigureAwait(false);
        }
        return total;
    }
}
