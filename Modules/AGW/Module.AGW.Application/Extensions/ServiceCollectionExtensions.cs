using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using SGS.Modules.AGW.Application.Options;
using SGS.Modules.AGW.Application.Pipeline;
using SGS.Modules.AGW.Application.Routing;
using SGS.Modules.AGW.Application.Services;
using SGSFramework.Core.Ai;
using SGSFramework.Core.Configurations;
using SGSFramework.Core.Health;

namespace SGS.Modules.AGW.Application.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>註冊完整版 AI 閘道並取代 Core 的基本管線（<see cref="IAiChatClientProvider"/>）。</summary>
    public static IServiceCollection AddModuleAgwApplication(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddValidatedOptions<AgwOptions>(AiGatewayOptions.SectionName);
        services.AddSingleton<IValidateOptions<AgwOptions>, AgwOptionsValidator>();

        services.AddSingleton<GatewaySettingsStore>();
        services.AddSingleton<IPostConfigureOptions<AgwOptions>>(sp => sp.GetRequiredService<GatewaySettingsStore>());
        services.AddSingleton<IOptionsChangeTokenSource<AgwOptions>>(sp => sp.GetRequiredService<GatewaySettingsStore>());

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<TargetCatalog>();
        services.AddKeyedSingleton<IAiRoutingStrategy, LocalOnlyRoutingStrategy>(RoutingStrategyKeys.LocalOnly);
        services.AddKeyedSingleton<IAiRoutingStrategy, LocalFirstRoutingStrategy>(RoutingStrategyKeys.LocalFirst);
        services.AddKeyedSingleton<IAiRoutingStrategy, CostOptimizedRoutingStrategy>(RoutingStrategyKeys.CostOptimized);

        services.AddSingleton<SemanticCache>();
        services.TryAddSingleton<ITextEmbedder, LocalTextEmbedder>();
        services.AddSingleton<BudgetLedger>();
        services.AddSingleton<ICloudSpendGate>(sp => sp.GetRequiredService<BudgetLedger>());
        services.AddSingleton<UsageQueue>();
        services.AddSingleton<IUsageRecorder>(sp => sp.GetRequiredService<UsageQueue>());
        services.AddSingleton<TargetRoutingChatClient>();
        services.Replace(ServiceDescriptor.Singleton<IAiChatClientProvider, AgwChatClientProvider>());

        services.AddHostedService<UsageWorker>();
        services.AddScoped<BudgetService>();
        services.AddScoped<UsageQueryService>();
        services.AddScoped<InsightService>();
        services.AddScoped<GatewaySettingsService>();
        services.AddSingleton<IHealthProbe, GatewayHealthProbe>();
        return services;
    }
}

/// <summary>啟動時驗證目標設定：位址政策、必要欄位與策略鍵值，錯誤時立即失敗。</summary>
public sealed class AgwOptionsValidator(IOptionsMonitor<AiGatewayOptions> core) : IValidateOptions<AgwOptions>
{
    public ValidateOptionsResult Validate(string? name, AgwOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var gateway = core.CurrentValue;
        var errors = new List<string>();
        if (!RoutingStrategyKeys.All.Contains(options.Routing.Strategy, StringComparer.Ordinal))
            errors.Add($"AiGateway:Routing:Strategy 必須是 {string.Join("、", RoutingStrategyKeys.All)}。");

        foreach (var section in new object[] { options.Routing, options.Cache, options.Governance })
        {
            var results = new List<System.ComponentModel.DataAnnotations.ValidationResult>();
            System.ComponentModel.DataAnnotations.Validator.TryValidateObject(section, new(section), results, validateAllProperties: true);
            errors.AddRange(results.Select(r => $"AiGateway：{r.ErrorMessage}"));
        }
        if (!gateway.Enabled) return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);

        foreach (var (key, t) in options.Targets.Where(t => t.Value.Enabled))
        {
            if (string.IsNullOrWhiteSpace(t.Model)) errors.Add($"AiGateway:Targets:{key}:Model 不得為空。");
            // 雲端總開關關閉時，雲端目標只是停用，不視為錯誤
            if (t.Kind == AgwTargetKind.Cloud && gateway.Cloud.Enabled && !gateway.Cloud.IsAllowed(t.BaseUrl))
                errors.Add($"AiGateway:Targets:{key}:BaseUrl 必須是 HTTPS，且主機列在 AiGateway:Cloud:AllowedHosts。");
            if (t.Kind == AgwTargetKind.Local && !InternalUrlRules.IsAllowed(t.BaseUrl))
                errors.Add($"AiGateway:Targets:{key}:BaseUrl 必須是本機或內網位址。");
            if (t.InputCostPer1K < 0 || t.OutputCostPer1K < 0) errors.Add($"AiGateway:Targets:{key} 的單價不得為負數。");
            if (t.Kind == AgwTargetKind.Cloud && gateway.Cloud.Enabled && t.InputCostPer1K + t.OutputCostPer1K == 0)
                errors.Add($"AiGateway:Targets:{key} 為雲端目標，必須設定單價，否則成本上限不會生效。");
        }
        if (options.Targets.Count > 0 && !options.Targets.Values.Any(t => t.Enabled && t.Kind == AgwTargetKind.Local))
            errors.Add("AiGateway:Targets 至少要有一個啟用的地端目標，機密資料才有地方處理。");
        if (gateway.Cloud.Enabled && !gateway.MaskPii) errors.Add("啟用 AiGateway:Cloud 時，AiGateway:MaskPii 必須為 true。");
        if (!string.IsNullOrWhiteSpace(options.Cache.EmbeddingBaseUrl) && !InternalUrlRules.IsAllowed(options.Cache.EmbeddingBaseUrl))
            errors.Add("AiGateway:Cache:EmbeddingBaseUrl 必須是本機或內網位址。");
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
