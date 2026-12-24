using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.AGW.Application.Options;
using SGS.Modules.AGW.Infrastructure.Entities;
using SGSFramework.Core.Ai;
using SGSFramework.Core.Helpers;

namespace SGS.Modules.AGW.Application.Services;

/// <summary>雲端成本閘：每月上限用完，或尚未載入本月累計時，一律不可外送。</summary>
public interface ICloudSpendGate
{
    bool CanSpend(decimal estimatedCost);
}

public sealed record BudgetRule(BudgetScope Scope, string ScopeKey, string DisplayName, long? MonthlyTokens, decimal? MonthlyCost,
    int? RequestsPerMinute, int? TokensPerMinute, BudgetAction Action);

public sealed record UsageTotal(BudgetScope Scope, string ScopeKey, long Tokens, decimal Cost);

/// <summary>
/// 預算與速率的記憶體帳本（Singleton）：呼叫前以估算值預留，完成後以實際用量結算。
/// 本月累計＝資料庫彙總（定期校正）＋本行程尚未寫入的用量＋進行中的預留；多執行個體之間會有一個校正週期的落差。
/// </summary>
public sealed class BudgetLedger(IOptionsMonitor<AgwOptions> options, TimeProvider time, ILogger<BudgetLedger> logger) : ICloudSpendGate
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private const double WarnRatio = 0.8;

    private readonly object _sync = new();
    private Dictionary<(BudgetScope, string), Entry> _entries = [];
    private decimal _cloudPersisted;
    private decimal _cloudPending;
    private bool _loaded;

    private sealed class Entry(BudgetRule rule)
    {
        public BudgetRule Rule { get; set; } = rule;
        public long PersistedTokens { get; set; }
        public decimal PersistedCost { get; set; }
        public long PendingTokens { get; set; }
        public decimal PendingCost { get; set; }
        public long ReservedTokens { get; set; }
        public Queue<Slot> Recent { get; } = new();
        public bool Warned { get; set; }
        public long Tokens => PersistedTokens + PendingTokens + ReservedTokens;
        public decimal Cost => PersistedCost + PendingCost;
    }

    private sealed class Slot(DateTimeOffset at, long tokens)
    {
        public DateTimeOffset At { get; } = at;
        public long Tokens { get; set; } = tokens;
    }

    /// <summary>一次呼叫的預留；必須以 <see cref="Settle"/> 結清。</summary>
    public sealed class Reservation
    {
        internal Reservation(long tokens) => Tokens = tokens;
        internal long Tokens { get; }
        internal List<(object Entry, object Slot)> Items { get; } = [];
        internal bool Settled { get; set; }
    }

    /// <summary>檢查並預留；任一 Block 規則不足時全部不預留並拋 <see cref="AiQuotaExceededException"/>。</summary>
    public Reservation Reserve(AiRequestContext context, long estimatedTokens)
    {
        ArgumentNullException.ThrowIfNull(context);
        var now = time.GetUtcNow();
        lock (_sync)
        {
            var matched = Match(context.LabId, context.ProjectId, context.Module);
            foreach (var e in matched)
            {
                Trim(e, now);
                if (Violation(e, estimatedTokens, now) is not { } v) continue;
                if (e.Rule.Action == BudgetAction.Block)
                {
                    logger.LogWarning("[AGW] 預算 {Budget}（{Scope}）已達上限：{Reason}，拒絕呼叫。", e.Rule.DisplayName, e.Rule.Scope, v.Reason);
                    throw new AiQuotaExceededException($"「{e.Rule.DisplayName}」的 AI {v.Reason}已達上限，{v.Advice}", v.RetryAfter);
                }
                if (!e.Warned) logger.LogWarning("[AGW] 預算 {Budget}（{Scope}）已達上限：{Reason}（僅警告）。", e.Rule.DisplayName, e.Rule.Scope, v.Reason);
                e.Warned = true;
            }

            var reservation = new Reservation(estimatedTokens);
            foreach (var e in matched)
            {
                var slot = new Slot(now, estimatedTokens);
                e.ReservedTokens += estimatedTokens;
                e.Recent.Enqueue(slot);
                reservation.Items.Add((e, slot));
            }
            return reservation;
        }
    }

    /// <summary>以實際用量結算並釋放預留；重複呼叫無作用。</summary>
    public void Settle(Reservation reservation, long actualTokens, decimal cost, bool isCloud)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        lock (_sync)
        {
            if (reservation.Settled) return;
            reservation.Settled = true;
            foreach (var (entry, slot) in reservation.Items)
            {
                if (entry is not Entry e || slot is not Slot s) continue;
                e.ReservedTokens -= reservation.Tokens;
                e.PendingTokens += actualTokens;
                e.PendingCost += cost;
                s.Tokens = actualTokens;
                if (!e.Warned && (e.Rule.MonthlyTokens is { } t && e.Tokens >= t * WarnRatio || e.Rule.MonthlyCost is { } c && e.Cost >= c * (decimal)WarnRatio))
                {
                    e.Warned = true;
                    logger.LogWarning("[AGW] 預算 {Budget}（{Scope}）本月用量已超過 80%。", e.Rule.DisplayName, e.Rule.Scope);
                }
            }
            if (isCloud) _cloudPending += cost;
        }
    }

    public bool CanSpend(decimal estimatedCost)
    {
        lock (_sync) return _loaded && _cloudPersisted + _cloudPending + estimatedCost < options.CurrentValue.Governance.CloudMonthlyCostLimit;
    }

    /// <summary>紀錄已寫入資料庫：由「未寫入」移到「已寫入」。須與 <see cref="Load"/> 在同一個背景迴圈依序呼叫，避免重複計算。</summary>
    public void MarkPersisted(IReadOnlyCollection<AiUsageRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        lock (_sync)
        {
            foreach (var r in records)
            {
                var tokens = r.InputTokens + r.OutputTokens;
                foreach (var e in Match(r.LabId, r.ProjectId, r.Module))
                {
                    e.PendingTokens = Math.Max(0, e.PendingTokens - tokens);
                    e.PendingCost = Math.Max(0, e.PendingCost - r.Cost);
                    e.PersistedTokens += tokens;
                    e.PersistedCost += r.Cost;
                }
                if (!r.IsCloud) continue;
                _cloudPending = Math.Max(0, _cloudPending - r.Cost);
                _cloudPersisted += r.Cost;
            }
        }
    }

    /// <summary>以資料庫的規則與本月累計校正帳本；保留進行中的預留與速率視窗。</summary>
    public void Load(IReadOnlyCollection<BudgetRule> rules, IReadOnlyCollection<UsageTotal> totals, decimal cloudCost)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(totals);
        var sums = totals.ToDictionary(t => (t.Scope, Key(t.ScopeKey)));
        lock (_sync)
        {
            var next = new Dictionary<(BudgetScope, string), Entry>();
            foreach (var rule in rules)
            {
                var key = (rule.Scope, Key(rule.ScopeKey));
                var entry = _entries.GetValueOrDefault(key) ?? new Entry(rule);
                var persisted = sums.GetValueOrDefault(key);
                // 規則調整或跨月歸零後重新允許警告
                if (entry.Rule != rule || (persisted?.Tokens ?? 0) < entry.PersistedTokens) entry.Warned = false;
                entry.Rule = rule;
                entry.PersistedTokens = persisted?.Tokens ?? 0;
                entry.PersistedCost = persisted?.Cost ?? 0;
                next[key] = entry;
            }
            _entries = next;
            _cloudPersisted = cloudCost;
            _loaded = true;
        }
    }

    /// <summary>本月起點（台灣時間每月 1 日 0 時）。</summary>
    public static DateTimeOffset MonthStart(DateTimeOffset now)
    {
        var tw = DateTimeHelper.ConvertToTaiwanTime(now);
        return new DateTimeOffset(tw.Year, tw.Month, 1, 0, 0, 0, tw.Offset).ToUniversalTime();
    }

    private static string Key(string value) => value.Trim().ToUpperInvariant();

    private List<Entry> Match(string? labId, string? projectId, string module)
    {
        var result = new List<Entry>(3);
        if (labId is not null && _entries.TryGetValue((BudgetScope.Lab, Key(labId)), out var lab)) result.Add(lab);
        if (projectId is not null && _entries.TryGetValue((BudgetScope.Project, Key(projectId)), out var project)) result.Add(project);
        if (_entries.TryGetValue((BudgetScope.Module, Key(module)), out var m)) result.Add(m);
        return result;
    }

    private static void Trim(Entry e, DateTimeOffset now)
    {
        while (e.Recent.TryPeek(out var s) && now - s.At >= Window) e.Recent.Dequeue();
    }

    private static (string Reason, string Advice, TimeSpan? RetryAfter)? Violation(Entry e, long tokens, DateTimeOffset now)
    {
        const string month = "請聯絡管理者調整預算或等待下個月。";
        if (e.Rule.MonthlyTokens is { } mt && e.Tokens + tokens > mt) return ("每月 Token 額度", month, null);
        if (e.Rule.MonthlyCost is { } mc && e.Cost >= mc) return ("每月成本", month, null);
        var retry = e.Recent.TryPeek(out var oldest) ? Window - (now - oldest.At) : Window;
        if (e.Rule.RequestsPerMinute is { } rpm && e.Recent.Count + 1 > rpm) return ("每分鐘請求數", "請稍後再試。", retry);
        // 單次即超過每分鐘上限的大型請求：視窗為空時放行，否則永遠無法執行
        if (e.Rule.TokensPerMinute is { } tpm && e.Recent.Count > 0 && e.Recent.Sum(s => s.Tokens) + tokens > tpm) return ("每分鐘 Token 用量", "請稍後再試。", retry);
        return null;
    }
}
