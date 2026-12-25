using Hangfire;
using Microsoft.Extensions.Logging;
using SGS.Modules.SCH.Application.Abstractions;
using SGS.Modules.SCH.Application.Http;

namespace SGS.Modules.SCH.Application.Jobs;

/// <summary>AI 用量清除結果（對應 AGW 模組 POST api/v1/ai-gateway/usage/purge 的回應）。</summary>
public sealed record AiUsagePurgeResult(int PurgedRecords);

/// <summary>
/// AI 用量每日清理：以系統帳號 (scope: agw.usage.purge) 呼叫 POST api/v1/ai-gateway/usage/purge，
/// 刪除超過 AiGateway:Governance:UsageRetentionDays 的紀錄。預設每日 03:55。
/// </summary>
public sealed class AiUsagePurgeJob(SchedulerApiClient apiClient, ILogger<AiUsagePurgeJob> logger) : IRecurringJob
{
    public const string JobId = "ai-usage-purge";

    [JobDisplayName("AI 用量清理")]
    [AutomaticRetry(Attempts = 1, DelaysInSeconds = [300], OnlyOn = [typeof(TransientScheduledJobException), typeof(HttpRequestException), typeof(TaskCanceledException)])]
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task<string?> ExecuteAsync(CancellationToken cancellationToken)
    {
        var result = await apiClient.PostAsync<AiUsagePurgeResult>(
            "api/v1/ai-gateway/usage/purge", null, TimeSpan.FromMinutes(5), cancellationToken).ConfigureAwait(false);

        logger.LogInformation("[Scheduler] AI 用量清理完成：刪除 {Count} 筆。", result.PurgedRecords);
        return $"清除用量 {result.PurgedRecords:N0} 筆";
    }
}
