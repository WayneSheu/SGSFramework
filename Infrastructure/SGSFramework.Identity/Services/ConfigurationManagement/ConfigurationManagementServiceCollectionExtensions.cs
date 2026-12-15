using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SGSFramework.Core.Configurations;
using SGSFramework.Core.Configurations.Management;
using SGSFramework.Core.Security.FieldEncryption;

namespace SGSFramework.Identity.Services.ConfigurationManagement
{
    public static class ConfigurationManagementServiceCollectionExtensions
    {
        /// <summary>
        /// 註冊配置管理組件（單一入口）。外掛模組於 OnApplicationConfigureAsync 以 <see cref="IPluginConfigurationSeeder"/> 同步預設參數、
        /// 以 <see cref="IPluginConfigAccessorFactory"/> 取得綁定自身模組的讀取器。
        /// 預設以 DB Version 輪詢同步多節點快取；需要 Redis 時先註冊自己的 <see cref="IConfigurationCacheEventPublisher"/> 再呼叫本方法。
        /// </summary>
        public static IServiceCollection AddConfigurationManagement(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);

            services.AddValidatedOptions<ConfigurationManagementOptions>(ConfigurationManagementOptions.SectionName);
            services.AddMemoryCache();
            services.TryAddSingleton(TimeProvider.System);
            services.TryAddSingleton<IConfigurationProtector, ConfigurationProtector>();
            services.TryAddSingleton<ConfigurationCache>();
            services.TryAddSingleton<IConfigurationCacheEventPublisher, NoOpConfigurationCacheEventPublisher>();
            services.TryAddSingleton<IConfigurationCacheInvalidator, CompositeConfigurationCacheInvalidator>();
            services.TryAddSingleton<IPluginConfigAccessorFactory, PluginConfigAccessorFactory>();
            services.TryAddScoped<IPluginConfigurationSeeder, PluginConfigurationSeeder>();
            services.TryAddScoped<ISystemConfigurationQueryService, SystemConfigurationQueryService>();
            services.TryAddScoped<ISystemConfigurationUpdateService, SystemConfigurationUpdateService>();
            services.AddHostedService<DbVersionPollingCacheSync>();
            return services;
        }
    }
}
