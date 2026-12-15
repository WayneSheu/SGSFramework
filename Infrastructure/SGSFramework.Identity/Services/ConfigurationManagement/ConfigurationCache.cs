using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using SGSFramework.Core.Configurations.Management;
using System.Collections.Concurrent;

namespace SGSFramework.Identity.Services.ConfigurationManagement
{
    /// <summary>快取中的設定項目（保留儲存形式：遮蔽型為密文，讀取時才解密）</summary>
    public sealed record CachedConfig(bool Exists, string? StoredValue, string? DefaultValue, bool IsMasked, long Version)
    {
        public static CachedConfig Missing { get; } = new(false, null, null, false, 0);
    }

    /// <summary>
    /// 設定快取：IMemoryCache 優先（命中零查庫）、每 Key SemaphoreSlim 防 Stampede、
    /// 並記錄各 Key 載入時的 Version，供輪詢同步偵測其他節點的異動。
    /// </summary>
    public sealed class ConfigurationCache(IMemoryCache cache, IOptions<ConfigurationManagementOptions> options)
    {
        private readonly ConcurrentDictionary<string, long> _versions = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);

        public static string Key(ConfigScopeType scopeType, string moduleCode, string paramName) =>
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"cfg:{scopeType}:{moduleCode}:{paramName}");

        public async Task<CachedConfig> GetOrLoadAsync(string key, Func<CancellationToken, Task<CachedConfig>> loader, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(loader);

            if (cache.TryGetValue(key, out CachedConfig? hit) && hit is not null)
            {
                return hit;
            }

            var gate = _gates.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                // 等待期間可能已有其他呼叫端載入完成
                if (cache.TryGetValue(key, out hit) && hit is not null)
                {
                    return hit;
                }

                var loaded = await loader(ct).ConfigureAwait(false);
                cache.Set(key, loaded, TimeSpan.FromSeconds(options.Value.CacheSeconds));
                _versions[key] = loaded.Version;
                return loaded;
            }
            finally
            {
                gate.Release();
            }
        }

        public void Remove(string key)
        {
            cache.Remove(key);
            _versions.TryRemove(key, out _);
        }

        /// <summary>目前已載入 Key 與其 Version 的快照（Version 0 代表載入時不存在）</summary>
        public IReadOnlyList<KeyValuePair<string, long>> Snapshot() => [.. _versions];
    }
}
