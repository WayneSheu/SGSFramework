using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.NTF.Application.Contracts;
using SGS.Modules.NTF.Application.Options;
using SGS.Modules.NTF.Application.Rules;
using SGS.Modules.NTF.Application.WebPush;
using SGS.Modules.NTF.Infrastructure.Configurations;
using SGS.Modules.NTF.Infrastructure.Dbcontexts;
using SGS.Modules.NTF.Infrastructure.Entities;
using SGSFramework.Core.UserNotifications;

namespace SGS.Modules.NTF.Application.Services;

/// <summary>個人 Web Push 訂閱管理（一律以登入者為範圍）。</summary>
public interface IPushSubscriptionService
{
    PushConfigDto GetConfig();

    /// <summary>新增或更新訂閱；同一端點已屬其他使用者時改歸目前使用者（同一瀏覽器換人登入）。</summary>
    Task<PushSubscribeResult> SubscribeAsync(string userId, PushSubscribeRequest request, string? userAgent, CancellationToken cancellationToken = default);

    /// <summary>依端點刪除訂閱（不限擁有者：持有端點即控制該瀏覽器，用於登出與換人登入時解除綁定）。</summary>
    Task<bool> UnsubscribeAsync(string endpoint, CancellationToken cancellationToken = default);

    /// <summary>只以 Web Push 發一則測試推播給自己的所有裝置（不建立站內通知）。</summary>
    Task<PushTestResult> SendTestAsync(string userId, CancellationToken cancellationToken = default);
}

public sealed class PushSubscriptionService(
    NTFDbContext db,
    IWebPushSender pushSender,
    NotificationDispatchQueue dispatchQueue,
    IOptions<WebPushOptions> options,
    TimeProvider timeProvider,
    ILogger<PushSubscriptionService> logger) : IPushSubscriptionService
{
    public PushConfigDto GetConfig() => new(pushSender.IsEnabled, pushSender.PublicKey);

    public async Task<PushSubscribeResult> SubscribeAsync(string userId, PushSubscribeRequest request, string? userAgent, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentNullException.ThrowIfNull(request);

        if (!pushSender.IsEnabled) return new PushSubscribeResult(false, "系統尚未啟用 Web Push。", 0);

        var error = WebPushRules.ValidateSubscription(request.Endpoint, request.P256dh, request.Auth, options.Value.EffectiveAllowedHosts);
        if (error is not null) return new PushSubscribeResult(false, error, 0);

        var endpoint = request.Endpoint.Trim();
        var hash = NotificationRules.EndpointHash(endpoint);
        var agent = NotificationRules.TruncateOrNull(userAgent, NotificationFieldLimits.UserAgent);

        if (!await UpsertAsync(userId, endpoint, hash, request, agent, cancellationToken).ConfigureAwait(false))
        {
            // 並行重複送出撞到唯一索引：以更新方式重試一次
            db.ChangeTracker.Clear();
            await UpsertAsync(userId, endpoint, hash, request, agent, cancellationToken).ConfigureAwait(false);
        }

        await TrimExcessAsync(userId, hash, cancellationToken).ConfigureAwait(false);
        var count = await db.PushSubscriptions.CountAsync(s => s.UserId == userId, cancellationToken).ConfigureAwait(false);
        return new PushSubscribeResult(true, null, count);
    }

    public async Task<bool> UnsubscribeAsync(string endpoint, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(endpoint) || endpoint.Length > WebPushRules.EndpointMax) return false;
        var hash = NotificationRules.EndpointHash(endpoint);
        var deleted = await db.PushSubscriptions.Where(s => s.EndpointHash == hash)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        if (deleted > 0) logger.LogInformation("[NTF] Web Push 訂閱已由瀏覽器解除（關閉桌面通知、登出或換人登入）。");
        return deleted > 0;
    }

    public async Task<PushTestResult> SendTestAsync(string userId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        if (!pushSender.IsEnabled) return new PushTestResult(0);

        var devices = await db.PushSubscriptions.CountAsync(s => s.UserId == userId, cancellationToken).ConfigureAwait(false);
        if (devices == 0) return new PushTestResult(0);

        var job = new ExternalDispatchJob(
            [new DispatchRecipient(userId, null)],
            "測試推播",
            "這是一則 Web Push 測試；關閉或最小化瀏覽器時也能收到系統通知。",
            WebPushRules.DefaultClickUrl,
            NotificationCategories.System,
            (int)NotificationSeverity.Info,
            Email: false,
            WebPush: true,
            ForceDisplay: true);

        return dispatchQueue.TryEnqueue(job) ? new PushTestResult(devices) : new PushTestResult(0);
    }

    private async Task<bool> UpsertAsync(string userId, string endpoint, string hash, PushSubscribeRequest request, string? agent, CancellationToken ct)
    {
        var p256dh = request.P256dh.Trim();
        var auth = request.Auth.Trim();
        var existing = await db.PushSubscriptions.FirstOrDefaultAsync(s => s.EndpointHash == hash, ct).ConfigureAwait(false);
        if (existing is null)
        {
            db.PushSubscriptions.Add(new PushSubscription
            {
                UserId = userId,
                Endpoint = endpoint,
                EndpointHash = hash,
                P256dh = p256dh,
                Auth = auth,
                UserAgent = agent,
                CreatedAtUtc = timeProvider.GetUtcNow()
            });
        }
        else
        {
            if (!string.Equals(existing.UserId, userId, StringComparison.OrdinalIgnoreCase))
                logger.LogInformation("[NTF] Web Push 訂閱改歸使用者 {UserId}（同一瀏覽器換人登入）。", userId);

            existing.UserId = userId;
            existing.Endpoint = endpoint;
            existing.P256dh = p256dh;
            existing.Auth = auth;
            existing.UserAgent = agent;
            existing.FailureCount = 0;
        }

        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException) when (existing is null)
        {
            return false;
        }
    }

    /// <summary>每位使用者最多保留 MaxSubscriptionsPerUser 個裝置，超過時刪除最久未成功推播者（本次登記的裝置一律保留）。</summary>
    private async Task TrimExcessAsync(string userId, string currentHash, CancellationToken ct)
    {
        var max = options.Value.MaxSubscriptionsPerUser;
        var staleIds = await db.PushSubscriptions.AsNoTracking()
            .Where(s => s.UserId == userId && s.EndpointHash != currentHash)
            .OrderByDescending(s => s.LastSuccessAtUtc ?? s.CreatedAtUtc)
            .Skip(max - 1)
            .Select(s => s.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        if (staleIds.Count == 0) return;

        await db.PushSubscriptions.Where(s => staleIds.Contains(s.Id)).ExecuteDeleteAsync(ct).ConfigureAwait(false);
    }
}
