using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.NTF.Application.Options;
using SGS.Modules.NTF.Application.WebPush;
using SGS.Modules.NTF.Infrastructure.Dbcontexts;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Abstractions.Notifications;

namespace SGS.Modules.NTF.Application.Services;

/// <summary>
/// 外部通道背景投遞：
/// <list type="bullet">
/// <item>Web Push：查出收件人的瀏覽器訂閱，有限並行加密投遞；404/410 刪除訂閱，暫時性失敗累計達上限亦刪除。</item>
/// <item>Email：逐人寄送（不在收件人欄揭露其他人的 Email）。系統未設定 SMTP 時略過並記錄一次。</item>
/// </list>
/// </summary>
public sealed class NotificationDispatchWorker(
    NotificationDispatchQueue queue,
    IServiceScopeFactory scopeFactory,
    IWebPushSender pushSender,
    IOptions<WebPushOptions> pushOptions,
    TimeProvider timeProvider,
    ILogger<NotificationDispatchWorker> logger) : BackgroundService
{
    private const int QueryChunkSize = 500;
    private bool _mailUnavailableLogged;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var job in queue.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                // Web Push 時效性較高，先送
                if (job.WebPush) await RunSafelyAsync(() => SendWebPushAsync(job, stoppingToken), "Web Push", job).ConfigureAwait(false);
                if (job.Email) await RunSafelyAsync(() => SendEmailsAsync(job, stoppingToken), "郵件", job).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 正常關閉
        }
    }

    private async Task RunSafelyAsync(Func<Task> action, string channel, ExternalDispatchJob job)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "[NTF] {Channel}投遞失敗（{Count} 位收件人）。", channel, job.Recipients.Count);
        }
    }

    // ───────────────────────────── Web Push ─────────────────────────────

    private async Task SendWebPushAsync(ExternalDispatchJob job, CancellationToken ct)
    {
        if (!pushSender.IsEnabled) return;

        var notificationIds = job.Recipients
            .GroupBy(r => r.UserId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().NotificationId, StringComparer.OrdinalIgnoreCase);
        var options = pushOptions.Value;
        var urgency = WebPushRules.Urgency(job.Severity);

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NTFDbContext>();

        var results = new ConcurrentBag<(long Id, WebPushOutcome Outcome)>();
        foreach (var chunk in notificationIds.Keys.Chunk(QueryChunkSize))
        {
            var subscriptions = await db.PushSubscriptions.AsNoTracking()
                .Where(s => chunk.Contains(s.UserId))
                .Select(s => new { s.Id, s.UserId, s.Endpoint, s.P256dh, s.Auth })
                .ToListAsync(ct).ConfigureAwait(false);
            if (subscriptions.Count == 0) continue;

            await Parallel.ForEachAsync(subscriptions,
                new ParallelOptions { MaxDegreeOfParallelism = options.MaxParallelism, CancellationToken = ct },
                async (s, token) =>
                {
                    notificationIds.TryGetValue(s.UserId, out var notificationId);
                    var payload = WebPushRules.BuildPayload(notificationId, job.Title, job.Message, job.Url, job.Category, job.Severity, job.ForceDisplay);
                    var outcome = await pushSender.SendAsync(new WebPushTarget(s.Endpoint, s.P256dh, s.Auth), payload, urgency, token).ConfigureAwait(false);
                    results.Add((s.Id, outcome));
                }).ConfigureAwait(false);
        }

        if (results.IsEmpty) return;
        await ApplyOutcomesAsync(db, results, options.MaxFailures, ct).ConfigureAwait(false);
    }

    /// <summary>依投遞結果更新訂閱：成功歸零失敗次數、失效刪除、失敗累計並刪除超過上限者。</summary>
    private async Task ApplyOutcomesAsync(NTFDbContext db, IReadOnlyCollection<(long Id, WebPushOutcome Outcome)> results, int maxFailures, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow();
        var delivered = results.Where(r => r.Outcome == WebPushOutcome.Delivered).Select(r => r.Id).ToList();
        var gone = results.Where(r => r.Outcome == WebPushOutcome.Gone).Select(r => r.Id).ToList();
        var failed = results.Where(r => r.Outcome is WebPushOutcome.Failed or WebPushOutcome.Rejected).Select(r => r.Id).ToList();

        foreach (var ids in delivered.Chunk(QueryChunkSize))
        {
            await db.PushSubscriptions.Where(s => ids.Contains(s.Id))
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.LastSuccessAtUtc, now).SetProperty(s => s.FailureCount, 0), ct)
                .ConfigureAwait(false);
        }

        var removed = 0;
        foreach (var ids in gone.Chunk(QueryChunkSize))
        {
            removed += await db.PushSubscriptions.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        }

        foreach (var ids in failed.Chunk(QueryChunkSize))
        {
            await db.PushSubscriptions.Where(s => ids.Contains(s.Id))
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.FailureCount, s => s.FailureCount + 1), ct)
                .ConfigureAwait(false);
            removed += await db.PushSubscriptions.Where(s => ids.Contains(s.Id) && s.FailureCount >= maxFailures)
                .ExecuteDeleteAsync(ct).ConfigureAwait(false);
        }

        logger.LogInformation("[NTF] Web Push 投遞：成功 {Delivered}、失敗 {Failed}、移除失效訂閱 {Removed}。",
            delivered.Count, failed.Count, removed);
    }

    // ───────────────────────────── Email ─────────────────────────────

    private async Task SendEmailsAsync(ExternalDispatchJob job, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var mailSender = scope.ServiceProvider.GetService<IMailSender>();
        if (mailSender is null)
        {
            LogMailUnavailableOnce("IMailSender 未註冊");
            return;
        }

        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var html = BuildHtml(job);
        var sent = 0;

        foreach (var userId in job.Recipients.Select(r => r.UserId).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var user = await userManager.FindByIdAsync(userId).ConfigureAwait(false);
            if (user is null || !user.CanLogin() || string.IsNullOrWhiteSpace(user.Email)) continue;

            try
            {
                await mailSender.SendAsync(new MailRequest([user.Email.Trim()], [], SanitizeSubject(job.Title), html), ct).ConfigureAwait(false);
                sent++;
            }
            catch (MailNotConfiguredException ex)
            {
                LogMailUnavailableOnce(ex.Message);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "[NTF] 通知郵件寄送失敗，UserId: {UserId}", userId);
            }
        }

        logger.LogInformation("[NTF] 通知郵件已寄出 {Sent}/{Total} 封。", sent, job.Recipients.Count);
    }

    private void LogMailUnavailableOnce(string reason)
    {
        if (_mailUnavailableLogged) return;
        _mailUnavailableLogged = true;
        logger.LogWarning("[NTF] 郵件通道無法使用，略過通知郵件：{Reason}", reason);
    }

    private static string SanitizeSubject(string title) =>
        title.Replace('\r', ' ').Replace('\n', ' ').Trim();

    private static string BuildHtml(ExternalDispatchJob job)
    {
        var title = WebUtility.HtmlEncode(job.Title);
        var body = WebUtility.HtmlEncode(job.Message).Replace("\n", "<br/>", StringComparison.Ordinal);
        var link = string.IsNullOrWhiteSpace(job.Url)
            ? string.Empty
            : $"<p style=\"color:#666\">請登入系統查看詳細內容（{WebUtility.HtmlEncode(job.Url)}）。</p>";
        return $"<h3>{title}</h3><p>{body}</p>{link}";
    }
}
