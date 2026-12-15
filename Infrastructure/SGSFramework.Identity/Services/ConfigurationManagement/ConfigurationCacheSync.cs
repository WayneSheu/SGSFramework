using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGSFramework.Core.Abstractions.Entities.SystemConfigurations;
using SGSFramework.Core.Configurations.Management;

namespace SGSFramework.Identity.Services.ConfigurationManagement
{
    /// <summary>預設的跨節點發佈端：不發佈（由 <see cref="DbVersionPollingCacheSync"/> 以 DB Version 輪詢達成同步）；可替換為 Redis Pub/Sub 實作</summary>
    public sealed class NoOpConfigurationCacheEventPublisher : IConfigurationCacheEventPublisher
    {
        public Task PublishAsync(ConfigScopeType scopeType, string moduleCode, string paramName, CancellationToken ct = default) => Task.CompletedTask;
    }

    /// <summary>本機快取失效 + 通知其他節點</summary>
    public sealed class CompositeConfigurationCacheInvalidator(
        ConfigurationCache cache,
        IConfigurationCacheEventPublisher publisher) : IConfigurationCacheInvalidator
    {
        public async Task InvalidateAsync(ConfigScopeType scopeType, string moduleCode, string paramName, CancellationToken ct = default)
        {
            cache.Remove(ConfigurationCache.Key(scopeType, moduleCode, paramName));
            await publisher.PublishAsync(scopeType, moduleCode, paramName, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 多節點快取同步（DB 版本輪詢）：定期比對本機已快取項目的 Version 與資料庫，不一致即失效。
    /// 快取 TTL 為漏偵測的兜底。
    /// </summary>
    public sealed class DbVersionPollingCacheSync(
        IServiceScopeFactory scopeFactory,
        ConfigurationCache cache,
        IOptions<ConfigurationManagementOptions> options,
        ILogger<DbVersionPollingCacheSync> logger) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.PollIntervalSeconds));
            try
            {
                while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                {
                    await PollOnceAsync(stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // 主機關閉
            }
        }

        /// <summary>執行一次同步；回傳被失效的 Key 數（供測試）</summary>
        public async Task<int> PollOnceAsync(CancellationToken ct)
        {
            var snapshot = cache.Snapshot();
            if (snapshot.Count == 0) return 0;

            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<DbContext>();

                var rows = await db.Set<SystemConfiguration>().AsNoTracking()
                    .Select(x => new { x.ScopeType, x.ModuleCode, x.ParamName, x.Version })
                    .ToListAsync(ct).ConfigureAwait(false);
                var versions = rows.ToDictionary(x => ConfigurationCache.Key(x.ScopeType, x.ModuleCode, x.ParamName), x => x.Version, StringComparer.Ordinal);

                var evicted = 0;
                foreach (var (key, cachedVersion) in snapshot)
                {
                    var dbVersion = versions.TryGetValue(key, out var v) ? v : 0;
                    if (dbVersion != cachedVersion)
                    {
                        cache.Remove(key);
                        evicted++;
                    }
                }

                return evicted;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 資料表尚未建立或資料庫暫時無法連線：下一輪再試，TTL 仍會兜底
                logger.LogWarning(ex, "配置快取版本輪詢失敗，下一輪重試。");
                return 0;
            }
        }
    }
}
