using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SGS.Modules.AGW.Application.Options;
using SGS.Modules.AGW.Infrastructure.Dbcontexts;
using SGS.Modules.AGW.Infrastructure.Entities;
using SGSFramework.Core.Ai;

namespace SGS.Modules.AGW.Application.Services;

public sealed record InsightQuery : RangeQuery
{
    [StringLength(32)]
    public string? Module { get; init; }
}

/// <summary>快取成效；命中率分母只含可快取的請求（<see cref="Lookups"/>）。</summary>
public sealed record CacheInsight(int Exact, int Semantic, int Miss, long SavedTokens, decimal SavedCost, long SavedMs)
{
    public int Lookups => Exact + Semantic + Miss;

    /// <summary>沒有可快取的請求時為 null，不以 0% 表示。</summary>
    public double? HitRate => Lookups == 0 ? null : (Exact + Semantic) / (double)Lookups;
}

public sealed record NamedCount(string Name, int Count);

/// <summary>某種自動處理的觸發次數與最後成功的次數。</summary>
public sealed record RescueCount(int Calls, int Rescued);

/// <summary><paramref name="Failures"/> 為最終失敗的呼叫；三個 Hits 為過程中發生的次數，含重試後成功者。</summary>
public sealed record ErrorInsight(IReadOnlyList<NamedCount> Failures, int RateLimitHits, int TimeoutHits, int ModelErrorHits, int Truncated,
    RescueCount Retry, RescueCount NodeSwitch, RescueCount Fallback);

/// <summary>類別明細來自追蹤步驟，只涵蓋 <paramref name="CategoriesSinceUtc"/> 之後。</summary>
public sealed record GuardInsight(int PiiCalls, int PiiItems, int GuardCalls, int BlockedCalls, IReadOnlyList<NamedCount> PiiCategories,
    IReadOnlyList<NamedCount> GuardCategories, DateTimeOffset CategoriesSinceUtc);

/// <param name="DetailSinceUtc">區間內第一筆含處理步驟的紀錄；更早的紀錄沒有這些資訊，不列入統計。null 表示區間內沒有資料。</param>
public sealed record InsightDto(int Calls, DateTimeOffset? DetailSinceUtc, CacheInsight Cache, ErrorInsight Errors, GuardInsight Guard);

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TraceFilter
{
    All = 0,

    /// <summary>未成功或回應被截斷。</summary>
    Problems = 1,

    /// <summary>曾重試、換節點或換模型。</summary>
    Recovery = 2,

    /// <summary>曾遮罩個資或命中提示防護。</summary>
    Guarded = 3,

    /// <summary>曾呼叫工具。</summary>
    Tools = 4
}

public sealed record TraceQuery : RangeQuery
{
    [StringLength(32)]
    public string? Module { get; init; }

    [EnumDataType(typeof(TraceFilter))]
    public TraceFilter Filter { get; init; }

    [StringLength(64)]
    public string? TraceId { get; init; }

    [Range(1, 100_000)]
    public int PageNumber { get; init; } = 1;

    [Range(1, 100)]
    public int PageSize { get; init; } = 20;
}

public sealed record TraceItem(long Id, DateTimeOffset OccurredAtUtc, string Module, string Workload, string? LabId, string? UserId, string? Target, string? Model, bool IsCloud,
    string Outcome, string? ErrorKind, int DurationMs, long InputTokens, long OutputTokens, bool IsEstimated, decimal Cost, string? CacheResult, int Retries, int NodeSwitches, int Fallbacks,
    int PiiMasked, int GuardHits, int ToolCalls, bool IsTruncated, bool HasDetail, string? TraceId);

public sealed record TracePage(IReadOnlyList<TraceItem> Items, int PageNumber, int PageSize, int TotalCount);

public sealed record TraceStepDto(int Sequence, string Kind, string Name, string Status, DateTimeOffset StartedAtUtc, int DurationMs, int Count, string? ErrorKind);

/// <param name="Related">相同追蹤識別碼的其他呼叫（例如同一作業的多段，或使用工具的多輪呼叫），依時間排序。</param>
public sealed record TraceDetail(TraceItem Call, IReadOnlyList<TraceStepDto> Steps, IReadOnlyList<TraceItem> Related);

/// <summary>成效統計與單筆追蹤；彙總一律在資料庫執行。</summary>
public sealed class InsightService(AGWDbContext db, IOptionsMonitor<AgwOptions> options, TimeProvider time)
{
    private const int MaxRelated = 50;

    public async Task<InsightDto> GetInsightsAsync(InsightQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var now = time.GetUtcNow();
        var (from, to) = UsageQueryService.ResolveRange(query.FromUtc, query.ToUtc, now);
        var rows = db.UsageRecords.AsNoTracking().Where(r => r.HasDetail && r.OccurredAtUtc >= from && r.OccurredAtUtc < to);
        if (!string.IsNullOrWhiteSpace(query.Module)) rows = rows.Where(r => r.Module == query.Module);

        var t = await Totals(rows).FirstOrDefaultAsync(ct).ConfigureAwait(false) ?? new InsightTotals();
        var failures = await Failures(rows).ToListAsync(ct).ConfigureAwait(false);
        var categories = await Categories(rows, db.TraceSteps.AsNoTracking()).ToListAsync(ct).ConfigureAwait(false);
        var retained = now.AddDays(-options.CurrentValue.Governance.TraceRetentionDays);

        IReadOnlyList<NamedCount> Of(AiStepKind kind) => categories.Where(c => c.Kind == kind).Select(c => new NamedCount(c.Name, c.Count))
            .OrderByDescending(c => c.Count).ThenBy(c => c.Name, StringComparer.Ordinal).ToList();

        return new InsightDto(t.Calls, t.Since,
            new CacheInsight(t.Exact, t.Semantic, t.Miss, t.SavedTokens, t.SavedCost, t.SavedMs),
            new ErrorInsight(failures.Select(f => new NamedCount((f.Kind ?? AiErrorKind.Unknown).ToString(), f.Count)).ToList(), t.RateLimitHits, t.TimeoutHits, t.ModelErrorHits, t.Truncated,
                new RescueCount(t.RetryCalls, t.RetryRescued), new RescueCount(t.SwitchCalls, t.SwitchRescued), new RescueCount(t.FallbackCalls, t.FallbackRescued)),
            new GuardInsight(t.PiiCalls, t.PiiItems, t.GuardCalls, t.BlockedCalls, Of(AiStepKind.Masking), Of(AiStepKind.Guard), retained > from ? retained : from));
    }

    public async Task<TracePage> SearchTracesAsync(TraceQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (from, to) = UsageQueryService.ResolveRange(query.FromUtc, query.ToUtc, time.GetUtcNow());
        var rows = Filtered(db.UsageRecords.AsNoTracking().Where(r => r.OccurredAtUtc >= from && r.OccurredAtUtc < to), query.Filter);
        if (!string.IsNullOrWhiteSpace(query.Module)) rows = rows.Where(r => r.Module == query.Module);
        if (query.TraceId?.Trim() is { Length: > 0 } traceId) rows = rows.Where(r => r.TraceId == traceId);

        var size = Math.Clamp(query.PageSize, 1, 100);
        var page = Math.Max(1, query.PageNumber);
        var count = await rows.CountAsync(ct).ConfigureAwait(false);
        var items = await rows.OrderByDescending(r => r.OccurredAtUtc).ThenByDescending(r => r.Id).Skip((page - 1) * size).Take(size).ToListAsync(ct).ConfigureAwait(false);
        return new TracePage(items.Select(Map).ToList(), page, size, count);
    }

    public async Task<TraceDetail?> GetTraceAsync(long id, CancellationToken ct = default)
    {
        var record = await db.UsageRecords.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct).ConfigureAwait(false);
        if (record is null) return null;
        var steps = await db.TraceSteps.AsNoTracking().Where(s => s.UsageRecordId == id).OrderBy(s => s.Sequence).ToListAsync(ct).ConfigureAwait(false);
        var related = record.TraceId is null
            ? []
            : await db.UsageRecords.AsNoTracking().Where(r => r.TraceId == record.TraceId && r.Id != id).OrderBy(r => r.Id).Take(MaxRelated).ToListAsync(ct).ConfigureAwait(false);
        return new TraceDetail(Map(record),
            steps.Select(s => new TraceStepDto(s.Sequence, s.Kind.ToString(), s.Name, s.Status.ToString(), s.StartedAtUtc, s.DurationMs, s.Count, s.ErrorKind?.ToString())).ToList(),
            related.Select(Map).ToList());
    }

    // 以下查詢公開供測試確認 SQL Server 能完整轉譯

    public static IQueryable<AiUsageRecord> Filtered(IQueryable<AiUsageRecord> rows, TraceFilter filter) => filter switch
    {
        TraceFilter.Problems => rows.Where(r => (r.Outcome != UsageOutcome.Succeeded && r.Outcome != UsageOutcome.CacheHit) || r.IsTruncated),
        TraceFilter.Recovery => rows.Where(r => r.Retries > 0 || r.NodeSwitches > 0 || r.Fallbacks > 0),
        TraceFilter.Guarded => rows.Where(r => r.PiiMasked > 0 || r.GuardHits > 0),
        TraceFilter.Tools => rows.Where(r => r.ToolCalls > 0),
        _ => rows
    };

    public static IQueryable<InsightTotals> Totals(IQueryable<AiUsageRecord> rows) => rows.GroupBy(_ => 1).Select(g => new InsightTotals
    {
        Calls = g.Count(),
        Since = g.Min(r => r.OccurredAtUtc),
        Exact = g.Sum(r => r.CacheResult == CacheLookup.Exact ? 1 : 0),
        Semantic = g.Sum(r => r.CacheResult == CacheLookup.Semantic ? 1 : 0),
        Miss = g.Sum(r => r.CacheResult == CacheLookup.Miss ? 1 : 0),
        SavedTokens = g.Sum(r => r.SavedTokens),
        SavedCost = g.Sum(r => r.SavedCost),
        SavedMs = g.Sum(r => (long)r.SavedMs),
        RateLimitHits = g.Sum(r => r.RateLimitHits),
        TimeoutHits = g.Sum(r => r.TimeoutHits),
        ModelErrorHits = g.Sum(r => r.ModelErrorHits),
        Truncated = g.Sum(r => r.IsTruncated ? 1 : 0),
        RetryCalls = g.Sum(r => r.Retries > 0 ? 1 : 0),
        RetryRescued = g.Sum(r => r.Retries > 0 && r.Outcome == UsageOutcome.Succeeded ? 1 : 0),
        SwitchCalls = g.Sum(r => r.NodeSwitches > 0 ? 1 : 0),
        SwitchRescued = g.Sum(r => r.NodeSwitches > 0 && r.Outcome == UsageOutcome.Succeeded ? 1 : 0),
        FallbackCalls = g.Sum(r => r.Fallbacks > 0 ? 1 : 0),
        FallbackRescued = g.Sum(r => r.Fallbacks > 0 && r.Outcome == UsageOutcome.Succeeded ? 1 : 0),
        PiiCalls = g.Sum(r => r.PiiMasked > 0 ? 1 : 0),
        PiiItems = g.Sum(r => r.PiiMasked),
        GuardCalls = g.Sum(r => r.GuardHits > 0 ? 1 : 0),
        BlockedCalls = g.Sum(r => r.Outcome == UsageOutcome.Rejected ? 1 : 0)
    });

    public static IQueryable<FailureCount> Failures(IQueryable<AiUsageRecord> rows) => rows
        .Where(r => r.Outcome != UsageOutcome.Succeeded && r.Outcome != UsageOutcome.CacheHit)
        .GroupBy(r => r.ErrorKind).Select(g => new FailureCount { Kind = g.Key, Count = g.Count() }).OrderByDescending(f => f.Count);

    public static IQueryable<StepCategory> Categories(IQueryable<AiUsageRecord> rows, IQueryable<AiTraceStep> steps) => steps
        .Where(s => (s.Kind == AiStepKind.Masking || s.Kind == AiStepKind.Guard) && rows.Any(r => r.Id == s.UsageRecordId))
        .GroupBy(s => new { s.Kind, s.Name }).Select(g => new StepCategory { Kind = g.Key.Kind, Name = g.Key.Name, Count = g.Sum(s => s.Count) });

    private static TraceItem Map(AiUsageRecord r) => new(r.Id, r.OccurredAtUtc, r.Module, r.Workload, r.LabId, r.UserId, r.Target, r.Model, r.IsCloud,
        r.Outcome.ToString(), r.ErrorKind?.ToString(), r.DurationMs, r.InputTokens, r.OutputTokens, r.IsEstimated, r.Cost, r.CacheResult?.ToString(), r.Retries, r.NodeSwitches, r.Fallbacks,
        r.PiiMasked, r.GuardHits, r.ToolCalls, r.IsTruncated, r.HasDetail, r.TraceId);
}

public sealed class InsightTotals
{
    public int Calls { get; init; }
    public DateTimeOffset? Since { get; init; }
    public int Exact { get; init; }
    public int Semantic { get; init; }
    public int Miss { get; init; }
    public long SavedTokens { get; init; }
    public decimal SavedCost { get; init; }
    public long SavedMs { get; init; }
    public int RateLimitHits { get; init; }
    public int TimeoutHits { get; init; }
    public int ModelErrorHits { get; init; }
    public int Truncated { get; init; }
    public int RetryCalls { get; init; }
    public int RetryRescued { get; init; }
    public int SwitchCalls { get; init; }
    public int SwitchRescued { get; init; }
    public int FallbackCalls { get; init; }
    public int FallbackRescued { get; init; }
    public int PiiCalls { get; init; }
    public int PiiItems { get; init; }
    public int GuardCalls { get; init; }
    public int BlockedCalls { get; init; }
}

public sealed class FailureCount
{
    public AiErrorKind? Kind { get; init; }
    public int Count { get; init; }
}

public sealed class StepCategory
{
    public AiStepKind Kind { get; init; }
    public string Name { get; init; } = string.Empty;
    public int Count { get; init; }
}
