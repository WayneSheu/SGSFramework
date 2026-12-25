using Hangfire;
using Microsoft.Extensions.Logging;
using SGS.Modules.SCH.Application.Abstractions;
using SGS.Modules.SCH.Application.Http;

namespace SGS.Modules.SCH.Application.Jobs;

/// <summary>
/// DFM 未連結上傳清除（dfm-orphan-upload-purge）：以系統帳號 (scope: dfm.upload.purge) 呼叫 POST api/v1/dfm/maintenance/purge-orphan-uploads，
/// 把超過 Dfm:OrphanUploadRetentionHours 仍未存入任何填寫紀錄的附件 / 簽名從檔案管理刪除。預設每日 03:50（FMS 已刪除檔案清除 04:00 之前，
/// 這裡刪除的是虛擬刪除，實體檔由 FMS 保留期排程再清）；端點由 SGS.Modules.DFM 外掛提供，僅在 Dfm:OrphanUploadRetentionHours 大於 0 時註冊。
/// </summary>
public sealed class DfmOrphanUploadPurgeJob(SchedulerApiClient apiClient, ILogger<DfmOrphanUploadPurgeJob> logger) : IRecurringJob
{
    public const string JobId = "dfm-orphan-upload-purge";

    private sealed record PurgeResponse(int RetentionHours, int Scanned, int Orphans, int Deleted, int Failed, string Message);

    [JobDisplayName("DFM 未連結上傳清除")]
    [AutomaticRetry(Attempts = 2, DelaysInSeconds = [300, 900], OnlyOn = [typeof(TransientScheduledJobException), typeof(HttpRequestException), typeof(TaskCanceledException)])]
    [DisableConcurrentExecution(timeoutInSeconds: 60)]
    public async Task<string?> ExecuteAsync(CancellationToken cancellationToken)
    {
        var result = await apiClient.PostAsync<PurgeResponse>(
            "api/v1/dfm/maintenance/purge-orphan-uploads", null, TimeSpan.FromMinutes(10), cancellationToken).ConfigureAwait(false);

        logger.LogInformation("[Scheduler] DFM 未連結上傳清除：{Message}", result.Message);

        // 有檔案刪除失敗時讓作業失敗，才會出現在執行紀錄與失敗告警（下次排程會再試）
        if (result.Failed > 0) throw new InvalidOperationException($"DFM 未連結上傳清除有 {result.Failed} 筆失敗：{result.Message}");

        return result.Message;
    }
}
