using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SGS.Modules.AGW.Application.Options;
using SGS.Modules.AGW.Infrastructure.Dbcontexts;
using SGS.Modules.AGW.Infrastructure.Entities;

namespace SGS.Modules.AGW.Application.Services;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum UsageGroupBy
{
    /// <summary>台灣時間的日期。</summary>
    Day = 0,
    Module = 1,
    Workload = 2,
    Lab = 3,
    Project = 4,
    Target = 5
}

public sealed record UsageQuery
{
    public DateTimeOffset? FromUtc { get; init; }
    public DateTimeOffset? ToUtc { get; init; }

    [EnumDataType(typeof(UsageGroupBy))]
    public UsageGroupBy GroupBy { get; init; } = UsageGroupBy.Module;

    [StringLength(32)]
    public string? Module { get; init; }

    [StringLength(64)]
    public string? LabId { get; init; }

    [StringLength(64)]
    public string? ProjectId { get; init; }

    [Range(1, 100_000)]
    public int PageNumber { get; init; } = 1;

    [Range(1, 100)]
    public int PageSize { get; init; } = 50;
}

/// <summary>彙總列；<paramref name="Key"/> 為 null 表示未歸屬。</summary>
public sealed record UsageRow(string? Key, int Requests, int Failed, int CacheHits, long InputTokens, long OutputTokens, long CloudTokens, decimal Cost, double AverageDurationMs);

public sealed record UsagePage(IReadOnlyList<UsageRow> Items, int PageNumber, int PageSize, int TotalCount, UsageRow Total, DateTimeOffset FromUtc, DateTimeOffset ToUtc);

/// <summary>資料庫端的彙總結果。</summary>
public sealed class UsageBucket<TKey>
{
    public required TKey Key { get; init; }
    public int Requests { get; init; }
    public int Failed { get; init; }
    public int CacheHits { get; init; }
    public long Input { get; init; }
    public long Output { get; init; }
    public long Cloud { get; init; }
    public decimal Cost { get; init; }
    public double Duration { get; init; }
}

/// <summary>用量彙總查詢與過期清除；彙總一律在資料庫執行。</summary>
public sealed class UsageQueryService(AGWDbContext db, IOptionsMonitor<AgwOptions> options, TimeProvider time)
{
    public static readonly TimeSpan MaxRange = TimeSpan.FromDays(400);
    private const int TaiwanOffsetHours = 8;
    private const int PurgeBatch = 5_000;

    public async Task<UsagePage> SearchAsync(UsageQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var to = query.ToUtc ?? time.GetUtcNow();
        var from = query.FromUtc ?? BudgetLedger.MonthStart(to);
        if (from >= to) throw new ArgumentException("起始時間必須早於結束時間。", nameof(query));
        if (to - from > MaxRange) throw new ArgumentException($"查詢區間不得超過 {MaxRange.TotalDays:0} 天。", nameof(query));

        var rows = db.UsageRecords.AsNoTracking().Where(r => r.OccurredAtUtc >= from && r.OccurredAtUtc < to);
        if (!string.IsNullOrWhiteSpace(query.Module)) rows = rows.Where(r => r.Module == query.Module);
        if (!string.IsNullOrWhiteSpace(query.LabId)) rows = rows.Where(r => r.LabId == query.LabId);
        if (!string.IsNullOrWhiteSpace(query.ProjectId)) rows = rows.Where(r => r.ProjectId == query.ProjectId);

        var size = Math.Clamp(query.PageSize, 1, 100);
        var page = Math.Max(1, query.PageNumber);
        var (items, count) = query.GroupBy == UsageGroupBy.Day
            ? await PageAsync(ByDay(rows), d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), page, size, ct).ConfigureAwait(false)
            : await PageAsync(ByKey(rows, query.GroupBy), k => k, page, size, ct).ConfigureAwait(false);

        var total = await rows.GroupBy(_ => 1).Select(g => new UsageRow(null, g.Count(),
            g.Sum(r => r.Outcome != UsageOutcome.Succeeded && r.Outcome != UsageOutcome.CacheHit ? 1 : 0),
            g.Sum(r => r.Outcome == UsageOutcome.CacheHit ? 1 : 0),
            g.Sum(r => r.InputTokens), g.Sum(r => r.OutputTokens),
            g.Sum(r => r.IsCloud ? r.InputTokens + r.OutputTokens : 0), g.Sum(r => r.Cost), g.Average(r => (double)r.DurationMs)))
            .FirstOrDefaultAsync(ct).ConfigureAwait(false) ?? new UsageRow(null, 0, 0, 0, 0, 0, 0, 0, 0);

        return new UsagePage(items, page, size, count, total, from, to);
    }

    /// <summary>分批刪除超過保留天數的紀錄，避免長時間鎖表。</summary>
    public async Task<int> PurgeAsync(CancellationToken ct = default)
    {
        var cutoff = time.GetUtcNow().AddDays(-options.CurrentValue.Governance.UsageRetentionDays);
        var total = 0;
        int deleted;
        do
        {
            deleted = await db.UsageRecords.Where(r => r.OccurredAtUtc < cutoff).OrderBy(r => r.Id).Take(PurgeBatch).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            total += deleted;
        }
        while (deleted == PurgeBatch);
        return total;
    }

    /// <summary>依台灣日期彙總；沒有日光節約時間，固定 +8 小時即可在資料庫端分日。公開供測試確認 SQL Server 能完整轉譯。</summary>
    public static IQueryable<UsageBucket<DateTime>> ByDay(IQueryable<AiUsageRecord> rows) =>
        Summarize(rows.GroupBy(r => r.OccurredAtUtc.AddHours(TaiwanOffsetHours).Date)).OrderBy(b => b.Key);

    /// <summary>依文字維度彙總，用量大者在前。</summary>
    public static IQueryable<UsageBucket<string?>> ByKey(IQueryable<AiUsageRecord> rows, UsageGroupBy groupBy)
    {
        IQueryable<IGrouping<string?, AiUsageRecord>> groups = groupBy switch
        {
            UsageGroupBy.Workload => rows.GroupBy(r => (string?)r.Workload),
            UsageGroupBy.Lab => rows.GroupBy(r => r.LabId),
            UsageGroupBy.Project => rows.GroupBy(r => r.ProjectId),
            UsageGroupBy.Target => rows.GroupBy(r => r.Target),
            _ => rows.GroupBy(r => (string?)r.Module)
        };
        return Summarize(groups).OrderByDescending(b => b.Input + b.Output).ThenBy(b => b.Key);
    }

    private static IQueryable<UsageBucket<TKey>> Summarize<TKey>(IQueryable<IGrouping<TKey, AiUsageRecord>> groups) => groups.Select(g => new UsageBucket<TKey>
    {
        Key = g.Key,
        Requests = g.Count(),
        Failed = g.Sum(r => r.Outcome != UsageOutcome.Succeeded && r.Outcome != UsageOutcome.CacheHit ? 1 : 0),
        CacheHits = g.Sum(r => r.Outcome == UsageOutcome.CacheHit ? 1 : 0),
        Input = g.Sum(r => r.InputTokens),
        Output = g.Sum(r => r.OutputTokens),
        Cloud = g.Sum(r => r.IsCloud ? r.InputTokens + r.OutputTokens : 0),
        Cost = g.Sum(r => r.Cost),
        Duration = g.Average(r => (double)r.DurationMs)
    });

    private static async Task<(List<UsageRow> Items, int Count)> PageAsync<TKey>(IQueryable<UsageBucket<TKey>> buckets, Func<TKey, string?> key, int page, int size, CancellationToken ct)
    {
        var count = await buckets.CountAsync(ct).ConfigureAwait(false);
        var items = await buckets.Skip((page - 1) * size).Take(size).ToListAsync(ct).ConfigureAwait(false);
        return (items.Select(b => new UsageRow(key(b.Key), b.Requests, b.Failed, b.CacheHits, b.Input, b.Output, b.Cloud, b.Cost, b.Duration)).ToList(), count);
    }
}
