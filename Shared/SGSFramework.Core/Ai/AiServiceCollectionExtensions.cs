using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using SGSFramework.Core.Ai.Pipeline;
using SGSFramework.Core.Configurations;
using SGSFramework.Core.Documents;

namespace SGSFramework.Core.Ai;

public static class AiServiceCollectionExtensions
{
    /// <summary>
    /// 註冊共用 AI 基礎設施：<see cref="AiGatewayOptions"/>（Fail-Fast 驗證）、Keyed 上游、<see cref="IAiChatClientProvider"/> 管線、
    /// <see cref="IAiTaskScheduler"/> 算力排程（基本版）與 <see cref="IDocumentTextExtractor"/>。全部為 Singleton，跨外掛模組共用同一個 GPU 槽。
    /// </summary>
    public static IServiceCollection AddSGSFrameworkAi(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddValidatedOptions<AiGatewayOptions>(AiGatewayOptions.SectionName)
            .Validate(o => !o.Enabled || InternalUrlRules.IsAllowed(o.BaseUrl),
                "AiGateway:BaseUrl 必須是本機或內網位址（loopback／私有網段／單一標籤主機名）。")
            .Validate(o => o.AttemptTimeoutSeconds <= o.TotalTimeoutSeconds,
                "AiGateway:AttemptTimeoutSeconds 不得大於 TotalTimeoutSeconds。");

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddKeyedSingleton<IChatClient>(AiServiceKeys.UpstreamRawChatClient,
            (sp, _) => new ReloadingUpstreamChatClient(sp.GetRequiredService<IOptionsMonitor<AiGatewayOptions>>()));
        services.TryAddSingleton<IAiChatClientProvider, AiChatClientProvider>();
        // 基本版：安裝 SGS.Modules.AIC 後由模組以 Replace 換成完整版（優先序、會議互斥）
        services.TryAddSingleton<IAiTaskScheduler, BasicAiTaskScheduler>();
        services.TryAddSingleton<IAiPlacementAdvisor, LocalOnlyPlacementAdvisor>();
        services.TryAddSingleton<IDocumentTextExtractor, DocumentTextExtractor>();
        return services;
    }
}
