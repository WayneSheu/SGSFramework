using Microsoft.Extensions.Options;
using SGS.Modules.AGW.Application.Pipeline;
using SGS.Modules.AGW.Application.Routing;
using SGSFramework.Core.Ai;
using SGSFramework.Core.Health;

namespace SGS.Modules.AGW.Application.Services;

/// <summary>AI 閘道探針：依斷路狀態判斷，不為了檢查而呼叫模型（避免佔用算力或產生雲端費用）。</summary>
public sealed class GatewayHealthProbe(TargetCatalog catalog, TargetRoutingChatClient router, IOptionsMonitor<AiGatewayOptions> core) : IHealthProbe
{
    public string Name => "ai-gateway";
    public IReadOnlyCollection<string> Tags { get; } = [HealthProbeTags.Deep];
    public bool FailureIsDegraded => true;

    public Task<HealthProbeResult> CheckAsync(CancellationToken cancellationToken)
    {
        if (!core.CurrentValue.Enabled) return Task.FromResult(HealthProbeResult.Healthy("未啟用"));
        var targets = catalog.Current.Targets;
        var open = targets.Where(t => router.GetCircuitState(t) is "Open" or "Isolated").Select(t => t.Name).ToList();
        return Task.FromResult(open.Count == 0
            ? HealthProbeResult.Healthy($"{targets.Count} 個目標可用")
            : open.Count == targets.Count
                ? HealthProbeResult.Unhealthy("所有 AI 目標皆已斷路")
                : HealthProbeResult.Degraded($"已斷路的 AI 目標：{string.Join("、", open)}"));
    }
}
