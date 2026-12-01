using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SGS.Modules.NTF.Application.Rules;
using SGS.Modules.NTF.Application.WebPush;
using SGS.Modules.NTF.Infrastructure.Configurations;
using SGS.Modules.NTF.Infrastructure.Dbcontexts;
using SGS.Modules.NTF.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.UserNotifications;

namespace SGS.Modules.NTF.Application.Services;

/// <summary>
/// <see cref="IUserNotificationPublisher"/> 實作：展開收件者 → 去重 → 寫入 ntf.UserNotifications → SignalR 即時推播 → 外部通道排入背景佇列。
/// 只有參數錯誤會拋出例外；推播與外部通道失敗只記錄（通知已持久化，前端重連時會重新拉取）。
/// </summary>
public sealed class UserNotificationPublisher(
    NTFDbContext db,
    UserManager<ApplicationUser> userManager,
    IUserRealtimeSender realtime,
    NotificationDispatchQueue dispatchQueue,
    IWebPushSender pushSender,
    TimeProvider timeProvider,
    ILogger<UserNotificationPublisher> logger) : IUserNotificationPublisher
{
    private const int InsertChunkSize = 500;

    public async Task<UserNotificationPublishResult> PublishAsync(UserNotificationRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Title);

        var recipients = await ResolveRecipientsAsync(request, cancellationToken).ConfigureAwait(false);
        if (recipients.Count == 0) return UserNotificationPublishResult.Empty;

        var title = NotificationRules.Truncate(request.Title, NotificationFieldLimits.Title);
        var message = NotificationRules.Truncate(request.Message, NotificationFieldLimits.Message);
        var url = NotificationRules.NormalizeUrl(request.Url, NotificationFieldLimits.Url);
        var dedupKey = NotificationRules.TruncateOrNull(request.DedupKey, NotificationFieldLimits.DedupKey);

        var targets = recipients;
        if (dedupKey is not null)
        {
            var existing = await db.UserNotifications.AsNoTracking()
                .Where(n => n.DedupKey == dedupKey && recipients.Contains(n.UserId))
                .Select(n => n.UserId)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var existingSet = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
            targets = recipients.Where(id => !existingSet.Contains(id)).ToList();
        }

        var created = new List<UserNotification>(targets.Count);
        if (request.Channels.HasFlag(NotificationChannels.InApp) && targets.Count > 0)
        {
            var now = timeProvider.GetUtcNow();
            var entities = targets.Select(userId => new UserNotification
            {
                UserId = userId,
                Category = NotificationRules.NormalizeCategory(request.Category, NotificationFieldLimits.Category),
                Severity = (int)request.Severity,
                Title = title,
                Message = message,
                Url = url,
                SourceModule = NotificationRules.TruncateOrNull(request.SourceModule, NotificationFieldLimits.SourceModule),
                SourceRef = NotificationRules.TruncateOrNull(request.SourceRef, NotificationFieldLimits.SourceRef),
                DedupKey = dedupKey,
                CreatedAtUtc = now
            }).ToList();

            foreach (var chunk in entities.Chunk(InsertChunkSize))
            {
                created.AddRange(await InsertChunkAsync(chunk, cancellationToken).ConfigureAwait(false));
            }

            // 每位使用者收到自己的通知（Id 不同）
            foreach (var n in created)
            {
                await realtime.SendToUsersAsync([n.UserId], UserNotificationEvents.NotificationReceived, n.ToDto(), cancellationToken).ConfigureAwait(false);
            }
        }

        // 外部通道只送給本次實際新增的對象（去重後），避免排程重送時重複寄信 / 推播
        IReadOnlyList<DispatchRecipient> externalTargets = request.Channels.HasFlag(NotificationChannels.InApp)
            ? created.Select(n => new DispatchRecipient(n.UserId, n.Id)).ToList()
            : targets.Select(id => new DispatchRecipient(id, null)).ToList();
        var sendEmail = request.Channels.HasFlag(NotificationChannels.Email);
        var sendPush = request.Channels.HasFlag(NotificationChannels.WebPush) && pushSender.IsEnabled;
        if ((sendEmail || sendPush) && externalTargets.Count > 0)
        {
            var job = new ExternalDispatchJob(
                externalTargets, title, message, url,
                NotificationRules.NormalizeCategory(request.Category, NotificationFieldLimits.Category),
                (int)request.Severity, sendEmail, sendPush);
            if (!dispatchQueue.TryEnqueue(job))
                logger.LogWarning("[NTF] 外部通道佇列無法排入，略過 {Count} 位收件人的郵件 / 推播。", externalTargets.Count);
        }

        var skipped = recipients.Count - externalTargets.Count;
        logger.LogInformation("[NTF] 通知「{Title}」：收件 {Recipients}、新增 {Created}、略過 {Skipped}。來源 {Source}",
            title, recipients.Count, created.Count, skipped, request.SourceModule ?? "-");

        return new UserNotificationPublishResult(recipients.Count, created.Count, skipped);
    }

    /// <summary>批次寫入；與並行發送撞到去重唯一索引時，改為逐筆寫入並略過重複者。</summary>
    private async Task<IReadOnlyList<UserNotification>> InsertChunkAsync(IReadOnlyList<UserNotification> chunk, CancellationToken ct)
    {
        db.UserNotifications.AddRange(chunk);
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return chunk;
        }
        catch (DbUpdateException) when (chunk[0].DedupKey is not null)
        {
            db.ChangeTracker.Clear();
        }

        var saved = new List<UserNotification>(chunk.Count);
        foreach (var item in chunk)
        {
            item.Id = 0;
            db.UserNotifications.Add(item);
            try
            {
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                saved.Add(item);
            }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear(); // 已存在相同去重鍵
            }
        }
        return saved;
    }

    private async Task<IReadOnlyList<string>> ResolveRecipientsAsync(UserNotificationRequest request, CancellationToken ct)
    {
        if (request.AllUsers)
        {
            var users = await userManager.Users.AsNoTracking().Where(u => !u.IsDeleted)
                .ToListAsync(ct).ConfigureAwait(false);
            return users.Where(u => u.CanLogin()).Select(u => u.Id.ToString()).ToList();
        }

        var roleMembers = new List<string>();
        foreach (var role in request.RoleNames.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var members = await userManager.GetUsersInRoleAsync(role.Trim()).ConfigureAwait(false);
            roleMembers.AddRange(members.Where(m => m.CanLogin()).Select(m => m.Id.ToString()));
        }

        return NotificationRules.MergeRecipients(request.UserIds, roleMembers);
    }
}
