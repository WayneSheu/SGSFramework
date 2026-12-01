using Hangfire;
using Microsoft.Extensions.Logging;
using SGS.Modules.SCH.Application.Abstractions;
using SGS.Modules.SCH.Application.Http;

namespace SGS.Modules.SCH.Application.Jobs;

/// <summary>通知清理結果（對應 NTF 模組 POST api/v1/notifications/admin/cleanup 的回應）。</summary>
public sealed record NtfCleanupResult(int DeletedRead, int DeletedUnread);

/// <summary>
/// 過期通知每日清理：以系統帳號 (scope: ntf.cleanup) 呼叫 POST api/v1/notifications/admin/cleanup（端點由 SGS.Modules.NTF 外掛提供），
/// 由 NTF 分批刪除已讀逾 Notification:ReadRetentionDays、未讀逾 UnreadRetentionDays 的通知。預設每日 03:40。
/// 多節點部署由 Hangfire SQL 分散式鎖 + DisableConcurrentExecution 確保只有一個節點執行。
/// </summary>
public sealed class NtfCleanupJob(SchedulerApiClient apiClient, ILogger<NtfCleanupJob> logger) : IRecurringJob
{
    public const string JobId = "ntf-cleanup";

    [JobDisplayName("過期通知清理")]
    [AutomaticRetry(Attempts = 1, DelaysInSeconds = [300], OnlyOn = [typeof(TransientScheduledJobException), typeof(HttpRequestException), typeof(TaskCanceledException)])]
    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    public async Task<string?> ExecuteAsync(CancellationToken cancellationToken)
    {
        var result = await apiClient.PostAsync<NtfCleanupResult>(
            "api/v1/notifications/admin/cleanup", null, TimeSpan.FromMinutes(10), cancellationToken).ConfigureAwait(false);

        logger.LogInformation("[Scheduler] 通知清理完成：已讀 {Read} 筆、未讀 {Unread} 筆。", result.DeletedRead, result.DeletedUnread);
        return $"清除已讀 {result.DeletedRead:N0} 筆、逾期未讀 {result.DeletedUnread:N0} 筆";
    }
}
