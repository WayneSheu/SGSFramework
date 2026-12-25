using Hangfire;
using Microsoft.Extensions.Logging;
using SGS.Modules.SCH.Application.Abstractions;
using SGS.Modules.SCH.Application.Http;

namespace SGS.Modules.SCH.Application.Jobs;

/// <summary>
/// WFL 簽核逾期巡檢（wfl-sla-patrol）：以系統帳號 (scope: wfl.sla.patrol) 呼叫 POST api/v1/wf/maintenance/sla-patrol，
/// 對已逾簽核期限的待辦發送提醒，並依流程節點設定升級給簽核人的上層主管。預設每 15 分鐘；巡檢是冪等的，重複執行不會重複提醒或升級。
/// 端點由 SGS.Modules.WFL 外掛提供，僅在 Wfl:SlaPatrolEnabled 為 true 時註冊；排程帳號須在系統帳號管理授與 scope：wfl.sla.patrol。
/// </summary>
public sealed class WflSlaPatrolJob(SchedulerApiClient apiClient, ILogger<WflSlaPatrolJob> logger) : IRecurringJob
{
    public const string JobId = "wfl-sla-patrol";

    private sealed record PatrolResponse(int Scanned, int Reminded, int Escalated, int Failed, string Message);

    [JobDisplayName("WFL 簽核逾期巡檢")]
    [AutomaticRetry(Attempts = 1, DelaysInSeconds = [120], OnlyOn = [typeof(TransientScheduledJobException), typeof(HttpRequestException), typeof(TaskCanceledException)])]
    [DisableConcurrentExecution(timeoutInSeconds: 60)]
    public async Task<string?> ExecuteAsync(CancellationToken cancellationToken)
    {
        var result = await apiClient.PostAsync<PatrolResponse>(
            "api/v1/wf/maintenance/sla-patrol", null, TimeSpan.FromMinutes(5), cancellationToken).ConfigureAwait(false);

        logger.LogInformation("[Scheduler] WFL 簽核逾期巡檢：{Message}", result.Message);

        // 有待辦處理失敗時讓作業失敗，才會出現在執行紀錄與失敗告警（下次巡檢會再試）
        if (result.Failed > 0) throw new InvalidOperationException($"WFL 簽核逾期巡檢有 {result.Failed} 筆失敗：{result.Message}");

        return result.Message;
    }
}
