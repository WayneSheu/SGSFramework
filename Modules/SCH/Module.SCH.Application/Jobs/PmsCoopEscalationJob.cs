using Hangfire;
using Microsoft.Extensions.Logging;
using SGS.Modules.SCH.Application.Abstractions;
using SGS.Modules.SCH.Application.Http;

namespace SGS.Modules.SCH.Application.Jobs;

/// <summary>
/// PMS 協力逾期自動升級（pms-coop-escalation）：以系統帳號 (scope: pms.coop.escalation) 呼叫 POST api/v1/pms/contracts/coop-escalation-scan，
/// 對有甲方協力逾期的合約以流程 pms.coop.escalation 起單（每合約每 ISO 週最多一次、單次上限 50；非工作日、流程未發佈或 WFL 未安裝時不做事）。
/// 預設平日 09:30，且僅在 ProjectManagement:CoopEscalationEnabled 為 true 時註冊（自動起單須經使用者同意，預設關閉）。
/// </summary>
public sealed class PmsCoopEscalationJob(SchedulerApiClient apiClient, ILogger<PmsCoopEscalationJob> logger) : IRecurringJob
{
    public const string JobId = "pms-coop-escalation";

    private sealed record ScanResponse(int Scanned, int Started, int Skipped, int Failed, string? Note);

    [JobDisplayName("PMS 協力逾期自動升級")]
    [AutomaticRetry(Attempts = 1, DelaysInSeconds = [300], OnlyOn = [typeof(TransientScheduledJobException), typeof(HttpRequestException), typeof(TaskCanceledException)])]
    [DisableConcurrentExecution(timeoutInSeconds: 60)]
    public async Task<string?> ExecuteAsync(CancellationToken cancellationToken)
    {
        var result = await apiClient.PostAsync<ScanResponse>(
            "api/v1/pms/contracts/coop-escalation-scan", null, TimeSpan.FromMinutes(5), cancellationToken).ConfigureAwait(false);

        var message = $"掃描 {result.Scanned} 筆、起單 {result.Started} 筆、略過 {result.Skipped} 筆、失敗 {result.Failed} 筆" + (string.IsNullOrWhiteSpace(result.Note) ? "" : $"：{result.Note}");
        logger.LogInformation("[Scheduler] PMS 協力逾期自動升級：{Message}", message);

        // 有合約起單失敗時讓作業失敗，才會出現在執行紀錄與失敗告警（下次掃描會再試）
        if (result.Failed > 0) throw new InvalidOperationException($"PMS 協力逾期自動升級有 {result.Failed} 筆失敗：{message}");
        return message;
    }
}
