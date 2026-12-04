using Hangfire;
using Microsoft.Extensions.Logging;
using SGS.Modules.SCH.Application.Abstractions;
using SGS.Modules.SCH.Application.Http;
using SGSFramework.Core.Health;

namespace SGS.Modules.SCH.Application.Jobs;

/// <summary>健康探針執行結果（對應 HLT 模組 POST api/v1/health/run 的回應）。</summary>
public sealed record HealthRunResult(IReadOnlyList<HealthRunProbe> Results);

/// <summary>健康歷史清除結果（對應 HLT 模組 POST api/v1/health/purge 的回應）。</summary>
public sealed record HealthPurgeResult(int PurgedRecords);

public sealed record HealthRunProbe(string Name, HealthProbeStatus Status, int DurationMs, string? Message);

/// <summary>
/// 健康探針定期執行：以系統帳號 (scope: health.run) 呼叫 POST api/v1/health/run（端點由 SGS.Modules.HLT 外掛提供），
/// 由 HLT 執行全部探針、寫入歷史、偵測狀態轉換告警並清除過期紀錄。預設每 5 分鐘。
/// 異常探針不會讓作業失敗（告警由 HLT 依連續失敗門檻發出）；僅 API 呼叫本身失敗才算作業失敗。
/// </summary>
public sealed class HealthProbeJob(SchedulerApiClient apiClient, ILogger<HealthProbeJob> logger) : IRecurringJob
{
    public const string JobId = "health-probe";

    [JobDisplayName("健康探針檢查")]
    [AutomaticRetry(Attempts = 1, DelaysInSeconds = [60], OnlyOn = [typeof(TransientScheduledJobException), typeof(HttpRequestException), typeof(TaskCanceledException)])]
    [DisableConcurrentExecution(timeoutInSeconds: 60)]
    public async Task<string?> ExecuteAsync(CancellationToken cancellationToken)
    {
        var result = await apiClient.PostAsync<HealthRunResult>(
            "api/v1/health/run", null, TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false);

        var bad = result.Results.Where(r => r.Status != HealthProbeStatus.Healthy).Select(r => $"{r.Name}={r.Status}").ToList();
        logger.LogInformation("[Scheduler] 健康探針檢查完成：{Total} 項，異常 {Bad} 項。", result.Results.Count, bad.Count);

        return $"共 {result.Results.Count} 項探針"
               + (bad.Count > 0 ? $"；異常：{string.Join("、", bad)}" : "；全部正常");
    }
}

/// <summary>
/// 健康歷史每日清理：以系統帳號 (scope: health.purge) 呼叫 POST api/v1/health/purge，
/// 由 HLT 刪除超過 HealthMonitor:RetentionDays 的探針歷史。預設每日 03:30。
/// </summary>
public sealed class HealthPurgeJob(SchedulerApiClient apiClient, ILogger<HealthPurgeJob> logger) : IRecurringJob
{
    public const string JobId = "health-purge";

    [JobDisplayName("健康歷史清理")]
    [AutomaticRetry(Attempts = 1, DelaysInSeconds = [300], OnlyOn = [typeof(TransientScheduledJobException), typeof(HttpRequestException), typeof(TaskCanceledException)])]
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task<string?> ExecuteAsync(CancellationToken cancellationToken)
    {
        var result = await apiClient.PostAsync<HealthPurgeResult>(
            "api/v1/health/purge", null, TimeSpan.FromMinutes(5), cancellationToken).ConfigureAwait(false);

        logger.LogInformation("[Scheduler] 健康歷史清理完成：刪除 {Count} 筆。", result.PurgedRecords);
        return $"清除歷史 {result.PurgedRecords:N0} 筆";
    }
}
