using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using SGSFramework.AuthTokenBucket.Hubs;
using SGSFramework.Core.UserNotifications;

namespace SGSFramework.AuthTokenBucket.Services;

/// <summary>
/// <see cref="IUserRealtimeSender"/> 實作：沿用 <see cref="SessionHub"/> 的 user:{id} 群組推播，
/// 前端每個分頁只維持一條 WebSocket。推播失敗只記錄（資料已持久化，前端重連後會重新拉取）。
/// </summary>
public sealed class UserRealtimeSender(IHubContext<SessionHub> hubContext, ILogger<UserRealtimeSender> logger) : IUserRealtimeSender
{
    public async Task SendToUsersAsync(IEnumerable<string> userIds, string eventName, object payload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        ArgumentNullException.ThrowIfNull(payload);

        var groups = userIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(SessionHubGroups.User)
            .ToList();
        if (groups.Count == 0) return;

        try
        {
            await hubContext.Clients.Groups(groups).SendAsync(eventName, payload, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "[Realtime] 推播事件 {Event} 給 {Count} 位使用者失敗。", eventName, groups.Count);
        }
    }
}
