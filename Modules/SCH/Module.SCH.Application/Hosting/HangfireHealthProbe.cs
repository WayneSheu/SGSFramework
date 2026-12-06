using Hangfire;
using Microsoft.Extensions.Options;
using SGS.Modules.SCH.Application.Options;
using SGSFramework.Core.Health;

namespace SGS.Modules.SCH.Application.Hosting;

/// <summary>
/// Hangfire 健康探針（deep）：伺服器啟用時須至少一個存活的 Server，並回報近期（1 小時內）失敗 / 積壓作業數。
/// 僅於排程啟用時註冊。失敗視為 Degraded（排程異常不影響主要業務流量）。
/// </summary>
public sealed class HangfireHealthProbe(IOptions<SchedulerOptions> options, TimeProvider timeProvider) : IHealthProbe
{
    private const int FailedWarnThreshold = 20;
    /// <summary>僅計算此視窗內失敗的作業，避免已排除問題的歷史失敗紀錄造成長期告警。</summary>
    private static readonly TimeSpan FailedWindow = TimeSpan.FromHours(1);
    private const int FailedScanLimit = 200;
    private const int EnqueuedWarnThreshold = 500;

    public string Name => "hangfire";
    public IReadOnlyCollection<string> Tags { get; } = [HealthProbeTags.Deep];
    public bool FailureIsDegraded => true;

    public Task<HealthProbeResult> CheckAsync(CancellationToken cancellationToken)
    {
        var api = JobStorage.Current.GetMonitoringApi();
        var notes = new List<string>();

        if (options.Value.ServerEnabled && api.Servers().Count == 0)
            notes.Add("無存活的 Hangfire Server");

        var stats = api.GetStatistics();
        if (stats.Failed >= FailedWarnThreshold)
        {
            // 最近失敗的作業在前；只計視窗內者（最多掃描 FailedScanLimit 筆，達門檻即足夠判斷）
            var cutoff = timeProvider.GetUtcNow().UtcDateTime - FailedWindow;
            var recentFailed = api.FailedJobs(0, FailedScanLimit).Count(j => j.Value.FailedAt >= cutoff);
            if (recentFailed >= FailedWarnThreshold)
                notes.Add($"近 {(int)FailedWindow.TotalMinutes} 分鐘失敗作業 {recentFailed}（累計 {stats.Failed}）");
        }
        if (stats.Enqueued >= EnqueuedWarnThreshold) notes.Add($"佇列積壓 {stats.Enqueued}");

        return Task.FromResult(notes.Count == 0
            ? HealthProbeResult.Healthy()
            : HealthProbeResult.Degraded(string.Join("；", notes)));
    }
}
