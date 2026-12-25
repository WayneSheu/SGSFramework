using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.AGW.Application.Options;
using SGS.Modules.AGW.Infrastructure.Dbcontexts;
using SGS.Modules.AGW.Infrastructure.Entities;
using SGSFramework.Core.Ai;

namespace SGS.Modules.AGW.Application.Services;

/// <summary>
/// 背景寫入用量並定期校正預算帳本。兩件事刻意放在同一個迴圈：校正時不會有寫到一半的紀錄，累計不會重複或遺漏。
/// 資料庫無法使用時保留批次重試，不影響 AI 呼叫。
/// </summary>
public sealed class UsageWorker(UsageQueue queue, BudgetLedger ledger, IServiceScopeFactory scopes, IOptionsMonitor<AgwOptions> options,
    IOptionsMonitor<AiGatewayOptions> core, TimeProvider time, ILogger<UsageWorker> logger, GatewaySettingsStore settings) : BackgroundService
{
    private const int BatchSize = 200;
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(2);
    private readonly List<AiUsageRecord> _batch = [];
    private DateTimeOffset _nextRefresh = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Tick, time);
        try
        {
            do
            {
                await FlushAsync(stoppingToken).ConfigureAwait(false);
                if (time.GetUtcNow() >= _nextRefresh) await RefreshAsync(stoppingToken).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 正常關閉
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await FlushAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("[AGW] 關閉時未能在時限內寫完用量紀錄。");
        }
    }

    /// <summary>寫入佇列中的全部紀錄；資料庫失敗時保留批次，下次再試。</summary>
    public async Task FlushAsync(CancellationToken ct)
    {
        while (true)
        {
            while (_batch.Count < BatchSize && queue.Reader.TryRead(out var r)) _batch.Add(r);
            if (_batch.Count == 0) return;
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AGWDbContext>();
                db.UsageRecords.AddRange(_batch);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DbUpdateException or DbException or InvalidOperationException or TimeoutException)
            {
                foreach (var r in _batch)
                {
                    r.Id = 0;
                    foreach (var s in r.Steps) { s.Id = 0; s.UsageRecordId = 0; }
                }
                logger.LogWarning("[AGW] 用量紀錄寫入失敗（{ExceptionType}），保留 {Count} 筆稍後重試。", ex.GetType().Name, _batch.Count);
                return;
            }
            ledger.MarkPersisted(_batch);
            _batch.Clear();
        }
    }

    public async Task RefreshAsync(CancellationToken ct)
    {
        _nextRefresh = time.GetUtcNow().AddSeconds(options.CurrentValue.Governance.RefreshSeconds);
        await settings.ReloadAsync(scopes, logger, ct).ConfigureAwait(false);
        if (!core.CurrentValue.Enabled) return;
        // 還有未寫入的批次時先不校正，否則這些用量會同時少算又多算
        if (_batch.Count > 0) return;
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AGWDbContext>();
            var rules = await db.Budgets.AsNoTracking().Where(b => b.IsActive)
                .Select(b => new BudgetRule(b.Scope, b.ScopeKey, b.DisplayName, b.MonthlyTokenLimit, b.MonthlyCostLimit, b.RequestsPerMinute, b.TokensPerMinute, b.Action))
                .ToListAsync(ct).ConfigureAwait(false);
            var (totals, cloud) = await UsageTotals.QueryAsync(db, BudgetLedger.MonthStart(time.GetUtcNow()), ct).ConfigureAwait(false);
            ledger.Load(rules, totals, cloud);
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException or TimeoutException)
        {
            logger.LogWarning("[AGW] 無法載入 AI 預算（{ExceptionType}），沿用上次的額度；未曾載入前不允許雲端呼叫。", ex.GetType().Name);
        }
    }
}

public static class UsageTotals
{
    /// <summary>自 <paramref name="since"/> 起各範圍的累計，以及雲端總成本。</summary>
    public static async Task<(IReadOnlyList<UsageTotal> Totals, decimal CloudCost)> QueryAsync(AGWDbContext db, DateTimeOffset since, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rows = await db.UsageRecords.AsNoTracking().Where(r => r.OccurredAtUtc >= since)
            .GroupBy(r => new { r.LabId, r.ProjectId, r.Module, r.IsCloud })
            .Select(g => new { g.Key.LabId, g.Key.ProjectId, g.Key.Module, g.Key.IsCloud, Tokens = g.Sum(r => r.InputTokens + r.OutputTokens), Cost = g.Sum(r => r.Cost) })
            .ToListAsync(ct).ConfigureAwait(false);

        var totals = rows.SelectMany(r => new (BudgetScope Scope, string? Key, long Tokens, decimal Cost)[]
            {
                (BudgetScope.Lab, r.LabId, r.Tokens, r.Cost),
                (BudgetScope.Project, r.ProjectId, r.Tokens, r.Cost),
                (BudgetScope.Module, r.Module, r.Tokens, r.Cost)
            })
            .Where(x => !string.IsNullOrWhiteSpace(x.Key))
            .GroupBy(x => (x.Scope, Key: (x.Key ?? string.Empty).Trim().ToUpperInvariant()))
            .Select(g => new UsageTotal(g.Key.Scope, g.Key.Key, g.Sum(x => x.Tokens), g.Sum(x => x.Cost)))
            .ToList();
        return (totals, rows.Where(r => r.IsCloud).Sum(r => r.Cost));
    }
}
