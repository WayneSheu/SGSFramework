using Microsoft.Extensions.Options;
using SGS.Modules.AGW.Application.Options;
using SGSFramework.Core.Ai;
using SGSFramework.Core.Ai.Pipeline;

namespace SGS.Modules.AGW.Application.Routing;

/// <summary>可路由的模型目標（組態的不可變快照）。</summary>
public sealed record AgwTarget(
    string Name,
    AgwTargetKind Kind,
    AiUpstreamEndpoint Endpoint,
    IReadOnlySet<AiModelTier> Tiers,
    int Order,
    bool UseCompute,
    bool? DisableReasoning,
    AiTimeoutOverride Timeouts,
    decimal InputCostPer1K,
    decimal OutputCostPer1K)
{
    public bool IsCloud => Kind == AgwTargetKind.Cloud;

    public decimal Cost(long inputTokens, long outputTokens) =>
        inputTokens / 1000m * InputCostPer1K + outputTokens / 1000m * OutputCostPer1K;

    public bool Supports(AiModelTier tier) => Tiers.Count == 0 || tier == AiModelTier.Auto || Tiers.Contains(tier);
}

public sealed record TargetSnapshot(string Fingerprint, IReadOnlyList<AgwTarget> Targets);

/// <summary>目前生效的目標清單；組態變更時自動重建。</summary>
public sealed class TargetCatalog : IDisposable
{
    public const string DefaultTargetName = "default";

    private readonly IOptionsMonitor<AiGatewayOptions> _core;
    private readonly IOptionsMonitor<AgwOptions> _agw;
    private readonly IDisposable?[] _subscriptions;
    private volatile TargetSnapshot? _snapshot;

    public TargetCatalog(IOptionsMonitor<AiGatewayOptions> core, IOptionsMonitor<AgwOptions> agw)
    {
        _core = core;
        _agw = agw;
        _subscriptions = [core.OnChange(_ => _snapshot = null), agw.OnChange(_ => _snapshot = null)];
    }

    public TargetSnapshot Current => _snapshot ??= Build(_core.CurrentValue, _agw.CurrentValue);

    public static TargetSnapshot Build(AiGatewayOptions core, AgwOptions agw)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(agw);

        var targets = agw.Targets.Where(t => t.Value.Enabled)
            .Select(t => new AgwTarget(
                t.Key, t.Value.Kind,
                new AiUpstreamEndpoint(t.Key, t.Value.BaseUrl, t.Value.Model, t.Value.ApiKey, t.Value.Kind == AgwTargetKind.Cloud),
                t.Value.Tiers.ToHashSet(), t.Value.Order,
                t.Value.Kind == AgwTargetKind.Local && t.Value.UseCompute,
                t.Value.DisableReasoning ?? (t.Value.Kind == AgwTargetKind.Cloud ? false : null),
                new AiTimeoutOverride(t.Value.TotalTimeoutSeconds, t.Value.AttemptTimeoutSeconds, t.Value.MaxRetries),
                t.Value.InputCostPer1K, t.Value.OutputCostPer1K))
            .OrderBy(t => t.Order).ThenBy(t => t.Name, StringComparer.Ordinal).ToList();

        if (agw.Targets.Count == 0)
        {
            targets.Add(new AgwTarget(DefaultTargetName, AgwTargetKind.Local,
                new AiUpstreamEndpoint(DefaultTargetName, core.BaseUrl, core.Model, core.ApiKey),
                new HashSet<AiModelTier>(), 0, true, null, new AiTimeoutOverride(null, null, null), 0, 0));
        }

        var fingerprint = string.Join('|', targets.Select(t => $"{t.Name}={t.Endpoint.BaseUrl}#{t.Endpoint.Model}"));
        return new TargetSnapshot(fingerprint, targets);
    }

    public void Dispose()
    {
        foreach (var s in _subscriptions) s?.Dispose();
    }
}
