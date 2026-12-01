using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SGS.Modules.NTF.Application.Contracts;
using SGS.Modules.NTF.Application.Options;
using SGS.Modules.NTF.Infrastructure.Dbcontexts;
using SGSFramework.Core.UserNotifications;

namespace SGS.Modules.NTF.Application.Services;

/// <summary>個人通知收件匣：所有操作一律以呼叫者自己的 UserId 過濾，無法讀寫他人通知。</summary>
public interface INotificationInboxService
{
    Task<UnreadSummaryDto> GetUnreadSummaryAsync(string userId, CancellationToken ct);
    Task<NotificationPage> SearchAsync(string userId, NotificationSearchRequest request, CancellationToken ct);
    Task<MarkReadResult> MarkReadAsync(string userId, IReadOnlyList<long> ids, CancellationToken ct);
    Task<MarkReadResult> MarkAllReadAsync(string userId, CancellationToken ct);
}

public sealed class NotificationInboxService(
    NTFDbContext db,
    IUserRealtimeSender realtime,
    TimeProvider timeProvider,
    IOptions<NotificationOptions> options) : INotificationInboxService
{
    private const int MaxMarkBatch = 200;

    public async Task<UnreadSummaryDto> GetUnreadSummaryAsync(string userId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        var unread = db.UserNotifications.AsNoTracking().Where(n => n.UserId == userId && !n.IsRead);
        var count = await unread.CountAsync(ct).ConfigureAwait(false);
        var recent = await unread.OrderByDescending(n => n.CreatedAtUtc).ThenByDescending(n => n.Id)
            .Take(options.Value.RecentLimit)
            .ToListAsync(ct).ConfigureAwait(false);

        return new UnreadSummaryDto(count, recent.Select(n => n.ToDto()).ToList());
    }

    public async Task<NotificationPage> SearchAsync(string userId, NotificationSearchRequest request, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentNullException.ThrowIfNull(request);

        var page = Math.Max(1, request.Page);
        var size = Math.Clamp(request.PageSize, 1, 100);

        var q = db.UserNotifications.AsNoTracking().Where(n => n.UserId == userId);
        if (request.UnreadOnly == true) q = q.Where(n => !n.IsRead);
        if (!string.IsNullOrWhiteSpace(request.Category))
        {
            var category = request.Category.Trim().ToLowerInvariant();
            q = q.Where(n => n.Category == category);
        }
        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var keyword = request.Keyword.Trim();
            q = q.Where(n => n.Title.Contains(keyword) || n.Message.Contains(keyword));
        }

        var total = await q.CountAsync(ct).ConfigureAwait(false);
        var rows = await q.OrderByDescending(n => n.CreatedAtUtc).ThenByDescending(n => n.Id)
            .Skip((page - 1) * size).Take(size)
            .ToListAsync(ct).ConfigureAwait(false);
        var unreadCount = await CountUnreadAsync(userId, ct).ConfigureAwait(false);

        return new NotificationPage(total, page, size, unreadCount, rows.Select(n => n.ToDto()).ToList());
    }

    public async Task<MarkReadResult> MarkReadAsync(string userId, IReadOnlyList<long> ids, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentNullException.ThrowIfNull(ids);

        var targetIds = ids.Distinct().Take(MaxMarkBatch).ToList();
        if (targetIds.Count == 0)
            return new MarkReadResult(0, await CountUnreadAsync(userId, ct).ConfigureAwait(false));

        var now = timeProvider.GetUtcNow();
        // 只更新自己的未讀通知；先取出實際會變更的 Id，供其他分頁同步
        var changedIds = await db.UserNotifications.AsNoTracking()
            .Where(n => n.UserId == userId && !n.IsRead && targetIds.Contains(n.Id))
            .Select(n => n.Id)
            .ToListAsync(ct).ConfigureAwait(false);

        var updated = changedIds.Count == 0 ? 0 : await db.UserNotifications
            .Where(n => n.UserId == userId && !n.IsRead && changedIds.Contains(n.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.IsRead, true).SetProperty(n => n.ReadAtUtc, now), ct)
            .ConfigureAwait(false);

        var unreadCount = await CountUnreadAsync(userId, ct).ConfigureAwait(false);
        if (updated > 0)
        {
            await realtime.SendToUsersAsync([userId], UserNotificationEvents.NotificationRead,
                new NotificationReadMessage(changedIds, false, unreadCount), ct).ConfigureAwait(false);
        }

        return new MarkReadResult(updated, unreadCount);
    }

    public async Task<MarkReadResult> MarkAllReadAsync(string userId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        var now = timeProvider.GetUtcNow();
        var updated = await db.UserNotifications
            .Where(n => n.UserId == userId && !n.IsRead)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.IsRead, true).SetProperty(n => n.ReadAtUtc, now), ct)
            .ConfigureAwait(false);

        if (updated > 0)
        {
            await realtime.SendToUsersAsync([userId], UserNotificationEvents.NotificationRead,
                new NotificationReadMessage([], true, 0), ct).ConfigureAwait(false);
        }

        return new MarkReadResult(updated, 0);
    }

    private Task<int> CountUnreadAsync(string userId, CancellationToken ct) =>
        db.UserNotifications.AsNoTracking().CountAsync(n => n.UserId == userId && !n.IsRead, ct);
}
