using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SGS.Modules.NTF.Application.Options;
using SGS.Modules.NTF.Application.Services;
using SGS.Modules.NTF.Application.WebPush;
using SGSFramework.Core.UserNotifications;

namespace SGS.Modules.NTF.Application.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 NTF Application 層：設定、通知發送（覆蓋 Core 預設的 NullUserNotificationPublisher）、
    /// 個人收件匣、清理服務與外部通道背景佇列。
    /// </summary>
    public static IServiceCollection AddModuleNtfApplication(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<NotificationOptions>()
            .Bind(configuration.GetSection(NotificationOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);

        // 其他模組只依賴 Core 的 IUserNotificationPublisher；NTF 載入時以此實作覆蓋 Core 預設的 Null 實作
        services.AddScoped<IUserNotificationPublisher, UserNotificationPublisher>();
        services.AddScoped<INotificationInboxService, NotificationInboxService>();
        services.AddScoped<INotificationMaintenanceService, NotificationMaintenanceService>();

        // Web Push（VAPID）：金鑰未設定時 IWebPushSender.IsEnabled 為 false，其餘功能照常
        services.AddOptions<WebPushOptions>()
            .Bind(configuration.GetSection(WebPushOptions.SectionName))
            .ValidateDataAnnotations();
        services.AddHttpClient(WebPushSender.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(15))
            // 不跟隨轉址：推播端點由使用者提供，避免被導向內部網址（SSRF）
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            });
        services.AddSingleton<IWebPushSender, WebPushSender>();
        services.AddScoped<IPushSubscriptionService, PushSubscriptionService>();

        services.AddSingleton<NotificationDispatchQueue>();
        services.AddHostedService<NotificationDispatchWorker>();
        return services;
    }
}
