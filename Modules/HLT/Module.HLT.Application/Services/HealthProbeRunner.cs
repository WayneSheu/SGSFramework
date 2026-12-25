using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.HLT.Application.Options;
using SGS.Modules.HLT.Infrastructure.Dbcontexts;
using SGS.Modules.HLT.Infrastructure.Entities;
using SGSFramework.Alert.Abstractions;
using SGSFramework.Core.Health;

namespace SGS.Modules.HLT.Application.Services;

/// <summary>單一探針本次執行結果（Message 僅含摘要，不含例外細節）。</summary>
public sealed record ProbeRunResult(string Name, HealthProbeStatus Status, int DurationMs, string? Message, AlertAction Action);

public interface IHealthProbeRunner
{
    /// <summary>執行全部已註冊探針（live / ready / deep），寫入歷史與目前狀態，並於狀態轉換時告警。</summary>
    Task<IReadOnlyList<ProbeRunResult>> RunAsync(CancellationToken cancellationToken);

    /// <summary>刪除超過保留天數的歷史紀錄，回傳刪除筆數。</summary>
    Task<int> PurgeExpiredAsync(CancellationToken cancellationToken);
}

public sealed class HealthProbeRunner(
    IServiceProvider services,
    IServiceScopeFactory scopes,
    IOptions<HealthMonitorOptions> options,
    TimeProvider time,
    ILogger<HealthProbeRunner> logger) : IHealthProbeRunner
{
    public async Task<IReadOnlyList<ProbeRunResult>> RunAsync(CancellationToken cancellationToken)
    {
        var o = options.Value;
        var probes = services.GetServices<IHealthProbe>()
            .Where(p => !o.DisabledProbes.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
            .ToList();

        var raw = await Task.WhenAll(probes.Select(p => ExecuteAsync(p, o.ProbeTimeoutSeconds, cancellationToken))).ConfigureAwait(false);

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HLTDbContext>();
        var now = time.GetUtcNow();
        var names = raw.Select(r => r.Name).ToList();
        var states = await db.ProbeStates.Where(s => names.Contains(s.ProbeName)).ToDictionaryAsync(s => s.ProbeName, cancellationToken).ConfigureAwait(false);

        var results = new List<ProbeRunResult>(raw.Length);
        foreach (var r in raw)
        {
            states.TryGetValue(r.Name, out var previous);
            var reminder = o.ReminderHours > 0 ? TimeSpan.FromHours(o.ReminderHours) : (TimeSpan?)null;
            var (state, action) = ProbeTransitionEvaluator.Evaluate(previous, r.Name, r.Status, r.Message, o.FailureThreshold, now, reminder);
            if (previous is null) db.ProbeStates.Add(state);

            db.ProbeResults.Add(new ProbeResult
            {
                ProbeName = r.Name,
                Status = r.Status,
                DurationMs = r.DurationMs,
                Message = r.Message is { Length: > 500 } ? r.Message[..500] : r.Message,
                CheckedAtUtc = now
            });
            results.Add(r with { Action = action });
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // 狀態已落地後才告警；告警失敗不影響探測結果
        foreach (var r in results.Where(x => x.Action != AlertAction.None))
        {
            await TryAlertAsync(r, o.FailureThreshold, cancellationToken).ConfigureAwait(false);
        }

        return results;
    }

    public async Task<int> PurgeExpiredAsync(CancellationToken cancellationToken)
    {
        var cutoff = time.GetUtcNow().AddDays(-options.Value.RetentionDays);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HLTDbContext>();
        var purged = await db.ProbeResults.Where(x => x.CheckedAtUtc < cutoff).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        // 已移除或停用、超過保留天數未再檢查的探針，其目前狀態列一併清除（仍在告警中的不刪，避免遺失恢復通知）
        await db.ProbeStates.Where(s => s.LastCheckedAtUtc < cutoff && !s.AlertSent).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        return purged;
    }

    private async Task<ProbeRunResult> ExecuteAsync(IHealthProbe probe, int timeoutSeconds, CancellationToken ct)
    {
        var start = time.GetTimestamp();
        var failure = probe.FailureIsDegraded ? HealthProbeStatus.Degraded : HealthProbeStatus.Unhealthy;
        HealthProbeStatus status;
        string? message = null;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            var r = await probe.CheckAsync(cts.Token).ConfigureAwait(false);
            status = r.Status == HealthProbeStatus.Unhealthy ? failure : r.Status;
            message = r.Description;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            status = failure;
            message = $"逾時（{timeoutSeconds} 秒）";
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[HLT] 探針 {Probe} 執行失敗", probe.Name);
            status = failure;
            message = ex.GetType().Name; // 僅記錄型別，避免連線字串等細節進入歷史表
        }

        var ms = (int)Math.Min(int.MaxValue, time.GetElapsedTime(start).TotalMilliseconds);
        return new ProbeRunResult(probe.Name, status, ms, message, AlertAction.None);
    }

    private async Task TryAlertAsync(ProbeRunResult r, int threshold, CancellationToken ct)
    {
        var dispatcher = services.GetService<IAlertDispatcherService>();
        var raise = r.Action != AlertAction.Recover;
        var statusText = r.Status == HealthProbeStatus.Unhealthy ? "Unhealthy" : "Degraded";
        var detail = r.Message is null ? "" : "：" + r.Message;
        var text = r.Action switch
        {
            AlertAction.Raise => $"健康探針 {r.Name} 連續 {threshold} 次異常（{statusText}）{detail}",
            AlertAction.Remind => $"健康探針 {r.Name} 仍持續異常（{statusText}）{detail}",
            _ => $"健康探針 {r.Name} 已恢復正常"
        };

        if (dispatcher is null)
        {
            logger.LogWarning("[HLT] 無告警調度服務，僅記錄：{Message}", text);
            return;
        }

        try
        {
            await dispatcher.DispatchAsync(new AlertMessageModel
            {
                AlertId = Guid.NewGuid().ToString("N"),
                SourceModule = "HLT",
                AlertCode = (raise ? "PROBE_FAILED_" : "PROBE_RECOVERED_") + r.Name,
                Message = text,
                CreatedAtUtc = time.GetUtcNow()
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[HLT] 告警送出失敗：{Probe}", r.Name);
        }
    }
}
