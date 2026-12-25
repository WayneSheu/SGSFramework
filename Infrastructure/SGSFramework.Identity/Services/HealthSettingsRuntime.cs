using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGSFramework.Core.Abstractions.Entities.SystemSettings;
using SGSFramework.Core.Health;
using SGSFramework.Identity.DTOs;
using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SGSFramework.Identity.Services
{
    /// <summary>
    /// 健康檢查參數的執行期套用器（Singleton）。
    /// <para>
    /// 健康探針與匿名端點限流透過 IOptions&lt;HealthOptions&gt; 取得的是同一個 Singleton 實例，
    /// 因此系統配置變更時直接更新該實例的屬性，後續請求立即生效；建構時先擷取 appsettings 原始值作為預設值。
    /// </para>
    /// </summary>
    public sealed class HealthSettingsRuntime
    {
        private readonly HealthOptions _live;
        private readonly HealthSettingsDto _defaults;
        private readonly Lock _sync = new();

        public HealthSettingsRuntime(IOptions<HealthOptions> options)
        {
            ArgumentNullException.ThrowIfNull(options);

            _live = options.Value;
            _defaults = Capture(_live);
        }

        /// <summary>啟動時（appsettings）的預設值（複本）</summary>
        public HealthSettingsDto Defaults => Clone(_defaults);

        /// <summary>目前生效中的值</summary>
        public HealthSettingsDto Current
        {
            get
            {
                lock (_sync)
                {
                    return Capture(_live);
                }
            }
        }

        public void Apply(HealthSettingsDto settings)
        {
            ArgumentNullException.ThrowIfNull(settings);

            lock (_sync)
            {
                _live.ProbeTimeoutSeconds = settings.ProbeTimeoutSeconds;
                _live.CacheSeconds = settings.CacheSeconds;
                _live.RateLimitPerMinute = settings.RateLimitPerMinute;
                // 以新陣列整體替換（參考指派為原子操作），讀取端不會看到半套內容
                _live.DisabledProbes = [.. settings.DisabledProbes];
            }
        }

        private static HealthSettingsDto Capture(HealthOptions o) => new()
        {
            ProbeTimeoutSeconds = o.ProbeTimeoutSeconds,
            CacheSeconds = o.CacheSeconds,
            RateLimitPerMinute = o.RateLimitPerMinute,
            DisabledProbes = [.. o.DisabledProbes]
        };

        private static HealthSettingsDto Clone(HealthSettingsDto s) => new()
        {
            ProbeTimeoutSeconds = s.ProbeTimeoutSeconds,
            CacheSeconds = s.CacheSeconds,
            RateLimitPerMinute = s.RateLimitPerMinute,
            DisabledProbes = [.. s.DisabledProbes]
        };
    }

    /// <summary>啟動時把資料庫中已儲存的健康檢查參數套用至執行期（Migration 完成後才啟動）。</summary>
    public sealed class HealthSettingsStartupLoader(
        IServiceScopeFactory scopeFactory,
        HealthSettingsRuntime runtime,
        ILogger<HealthSettingsStartupLoader> logger) : IHostedService
    {
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();

                var stored = await dbContext.Set<SystemSetting>()
                    .AsNoTracking()
                    .Where(s => s.Key == SystemSettingKeys.Health)
                    .Select(s => s.Value)
                    .FirstOrDefaultAsync(cancellationToken);

                if (string.IsNullOrWhiteSpace(stored))
                {
                    logger.LogInformation("尚未自訂健康檢查參數，沿用 appsettings 預設值。");
                    return;
                }

                var settings = JsonSerializer.Deserialize<HealthSettingsDto>(stored, SystemSettingKeys.JsonOptions);
                if (settings is not null && HealthSettingsValidator.Validate(settings) is null)
                {
                    runtime.Apply(settings);
                    logger.LogInformation("已套用資料庫中的健康檢查參數（探針逾時 {Timeout}s、快取 {Cache}s、限流 {Limit}/分）。",
                        settings.ProbeTimeoutSeconds, settings.CacheSeconds, settings.RateLimitPerMinute);
                }
                else
                {
                    logger.LogWarning("資料庫中的健康檢查參數無效，沿用 appsettings 預設值。");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 不阻擋系統啟動：讀取失敗時沿用 appsettings 預設值
                logger.LogError(ex, "載入資料庫健康檢查參數失敗，沿用 appsettings 預設值。");
            }
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>健康檢查參數驗證（範圍與 <see cref="HealthOptions"/> 的 DataAnnotations 一致）</summary>
    public static class HealthSettingsValidator
    {
        public const int MaxDisabledProbes = 50;
        public const int MaxProbeNameLength = 100;

        /// <summary>回傳錯誤訊息；null 表示有效</summary>
        public static string? Validate(HealthSettingsDto s)
        {
            if (s.ProbeTimeoutSeconds is < 1 or > 60) return "探針逾時秒數必須介於 1 到 60 之間。";
            if (s.CacheSeconds is < 0 or > 60) return "健康狀態快取秒數必須介於 0 到 60 之間。";
            if (s.RateLimitPerMinute is < 10 or > 6000) return "每來源 IP 每分鐘請求上限必須介於 10 到 6000 之間。";
            if (s.DisabledProbes is null) return "停用探針清單不可為空值。";
            if (s.DisabledProbes.Count > MaxDisabledProbes) return $"停用探針最多 {MaxDisabledProbes} 項。";
            if (s.DisabledProbes.Any(p => string.IsNullOrWhiteSpace(p) || p.Length > MaxProbeNameLength))
                return $"停用探針名稱不可為空白，且長度不可超過 {MaxProbeNameLength} 字。";
            return null;
        }
    }
}
