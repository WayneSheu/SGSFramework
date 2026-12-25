using Microsoft.Extensions.Options;
using SGS.Modules.AGW.Application.Options;
using SGS.Modules.AGW.Application.Rules;

namespace SGS.Modules.AGW.Application.Services;

/// <param name="Tokens">產生此回答時實際使用的 Token；命中時即為省下的用量。</param>
public sealed record CachedAnswer(string Text, string? ModelId, long Tokens = 0, decimal Cost = 0, TimeSpan Duration = default);

/// <summary>
/// 語意快取儲存：只存在記憶體（內容可能含機密，不落地）。分區鍵已包含使用範圍、工作類型與系統提示，
/// 不同分區之間絕不比對。每個分區與分區總數都有上限，超過時淘汰最久未使用者。
/// </summary>
public sealed class SemanticCache(IOptionsMonitor<AgwOptions> options, TimeProvider time)
{
    private readonly object _sync = new();
    private readonly Dictionary<string, Partition> _partitions = new(StringComparer.Ordinal);

    private sealed class Partition(string scope)
    {
        public string Scope { get; } = scope;
        public DateTimeOffset LastUsed { get; set; }
        public Dictionary<string, Item> Items { get; } = new(StringComparer.Ordinal);
    }

    private sealed record Item(string Signature, float[]? Vector, CachedAnswer Answer, DateTimeOffset ExpiresAt)
    {
        public DateTimeOffset LastUsed { get; set; }
    }

    public int Count { get { lock (_sync) return _partitions.Values.Sum(p => p.Items.Count); } }

    public CachedAnswer? FindExact(string partition, string query)
    {
        var now = time.GetUtcNow();
        lock (_sync)
        {
            if (!_partitions.TryGetValue(partition, out var p) || !p.Items.TryGetValue(query, out var item) || item.ExpiresAt <= now) return null;
            p.LastUsed = item.LastUsed = now;
            return item.Answer;
        }
    }

    public CachedAnswer? FindSimilar(string partition, string query, float[] vector)
    {
        ArgumentNullException.ThrowIfNull(vector);
        var now = time.GetUtcNow();
        var signature = SemanticMatchRules.Signature(query);
        var threshold = options.CurrentValue.Cache.SimilarityThreshold;
        lock (_sync)
        {
            if (!_partitions.TryGetValue(partition, out var p)) return null;
            Item? best = null;
            var bestScore = threshold;
            foreach (var item in p.Items.Values)
            {
                if (item.Vector is null || item.ExpiresAt <= now || !string.Equals(item.Signature, signature, StringComparison.Ordinal)) continue;
                var score = SemanticMatchRules.Cosine(vector, item.Vector);
                if (score >= bestScore) { best = item; bestScore = score; }
            }
            if (best is null) return null;
            p.LastUsed = best.LastUsed = now;
            return best.Answer;
        }
    }

    public void Store(string partition, string scope, string query, float[]? vector, CachedAnswer answer)
    {
        var o = options.CurrentValue.Cache;
        var now = time.GetUtcNow();
        lock (_sync)
        {
            if (!_partitions.TryGetValue(partition, out var p))
            {
                if (_partitions.Count >= o.MaxPartitions) _partitions.Remove(_partitions.MinBy(x => x.Value.LastUsed).Key);
                _partitions[partition] = p = new Partition(scope);
            }
            p.LastUsed = now;
            foreach (var expired in p.Items.Where(i => i.Value.ExpiresAt <= now).Select(i => i.Key).ToList()) p.Items.Remove(expired);
            if (!p.Items.ContainsKey(query) && p.Items.Count >= o.MaxEntriesPerPartition) p.Items.Remove(p.Items.MinBy(i => i.Value.LastUsed).Key);
            p.Items[query] = new Item(SemanticMatchRules.Signature(query), vector, answer, now.AddMinutes(o.TtlMinutes)) { LastUsed = now };
        }
    }

    /// <summary>清除指定範圍（例如 <c>Lab:{id}</c>）；null 為全部。回傳清除筆數。</summary>
    public int Clear(string? scope = null)
    {
        lock (_sync)
        {
            var removed = 0;
            foreach (var (key, p) in _partitions.Where(p => scope is null || string.Equals(p.Value.Scope, scope, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                removed += p.Items.Count;
                _partitions.Remove(key);
            }
            return removed;
        }
    }
}
