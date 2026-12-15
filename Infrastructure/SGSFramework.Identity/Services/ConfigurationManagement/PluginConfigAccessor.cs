using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SGSFramework.Core.Abstractions.Entities.SystemConfigurations;
using SGSFramework.Core.Configurations.Management;
using System.Globalization;
using System.Text.Json;

namespace SGSFramework.Identity.Services.ConfigurationManagement
{
    /// <summary>建立綁定單一模組的設定讀取器</summary>
    public sealed class PluginConfigAccessorFactory(
        IServiceScopeFactory scopeFactory,
        ConfigurationCache cache,
        IConfigurationProtector protector) : IPluginConfigAccessorFactory
    {
        public IPluginConfigAccessor For(string moduleCode)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(moduleCode);
            return new PluginConfigAccessor(moduleCode.Trim(), scopeFactory, cache, protector);
        }
    }

    /// <summary>
    /// 外掛設定讀取器：嚴格限定 ScopeType = Plugin 且 ModuleCode 為綁定的模組，無法讀取其他模組或主系統參數；
    /// 支援型別轉換與自動解密。
    /// </summary>
    public sealed class PluginConfigAccessor(
        string moduleCode,
        IServiceScopeFactory scopeFactory,
        ConfigurationCache cache,
        IConfigurationProtector protector) : IPluginConfigAccessor
    {
        public string ModuleCode { get; } = moduleCode;

        public async Task<T?> GetValueAsync<T>(string paramName, T? defaultValue = default, CancellationToken ct = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(paramName);

            var key = ConfigurationCache.Key(ConfigScopeType.Plugin, ModuleCode, paramName);
            var entry = await cache.GetOrLoadAsync(key, token => LoadAsync(paramName, token), ct).ConfigureAwait(false);

            if (!entry.Exists)
            {
                return defaultValue;
            }

            var raw = !string.IsNullOrEmpty(entry.StoredValue) ? entry.StoredValue : entry.DefaultValue;
            if (string.IsNullOrEmpty(raw))
            {
                return defaultValue;
            }

            var plain = entry.IsMasked ? protector.Unprotect(raw) : raw;
            return Convert<T>(plain, paramName);
        }

        private async Task<CachedConfig> LoadAsync(string paramName, CancellationToken ct)
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DbContext>();

            var module = ModuleCode;
            var row = await db.Set<SystemConfiguration>()
                .AsNoTracking()
                .Where(x => x.ScopeType == ConfigScopeType.Plugin && x.ModuleCode == module && x.ParamName == paramName)
                .Select(x => new CachedConfig(true, x.ParamValue, x.DefaultValue, x.IsMasked, x.Version))
                .FirstOrDefaultAsync(ct)
                .ConfigureAwait(false);

            return row ?? CachedConfig.Missing;
        }

        private T? Convert<T>(string raw, string paramName)
        {
            var type = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
            try
            {
                object? result;
                if (type == typeof(string)) result = raw;
                else if (type.IsEnum) result = Enum.Parse(type, raw, ignoreCase: true);
                else if (type == typeof(Guid)) result = Guid.Parse(raw);
                else if (type == typeof(TimeSpan)) result = TimeSpan.Parse(raw, CultureInfo.InvariantCulture);
                else if (type == typeof(DateTimeOffset)) result = DateTimeOffset.Parse(raw, CultureInfo.InvariantCulture);
                else if (type.IsPrimitive || type == typeof(decimal)) result = System.Convert.ChangeType(raw, type, CultureInfo.InvariantCulture);
                else result = JsonSerializer.Deserialize(raw, typeof(T), JsonSerializerOptions.Web);

                return (T?)result;
            }
            catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or ArgumentException or JsonException)
            {
                // 訊息不含設定值（可能為機密）
                throw new InvalidOperationException(
                    string.Create(CultureInfo.InvariantCulture, $"設定 {ModuleCode}/{paramName} 的值無法轉換為 {typeof(T).Name}。"), ex);
            }
        }
    }
}
