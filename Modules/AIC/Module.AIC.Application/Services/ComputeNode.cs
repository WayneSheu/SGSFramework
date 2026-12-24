using SGS.Modules.AIC.Application.Options;
using SGS.Modules.AIC.Application.Telemetry;
using SGSFramework.Core.Ai;

namespace SGS.Modules.AIC.Application.Services;

/// <summary>節點執行狀態；所有成員須在排程器的鎖內存取。</summary>
internal sealed class ComputeNode(string name, AiNodeOptions options, AiUpstreamEndpoint? endpoint)
{
    public string Name { get; } = name;
    public AiNodeOptions Options { get; set; } = options;
    public AiUpstreamEndpoint? Endpoint { get; set; } = endpoint;

    public int Running { get; set; }

    /// <summary>取樣時由其他來源（例如其他 API 執行個體）占用的請求數。</summary>
    public int Foreign { get; set; }

    public NodeSample? Sample { get; set; }
    public DateTimeOffset SampledAt { get; set; }
    public int Failures { get; set; }

    /// <summary>連續探測失敗，或外部作業歸還後尚未確認引擎已恢復。</summary>
    public bool Unhealthy { get; set; }

    /// <summary>管理員停止派工。</summary>
    public bool Drained { get; set; }

    public BatchLeaseState? Lease { get; set; }

    public bool Usable => !Unhealthy && !Drained && Lease is null;
    public int Used => Running + Foreign;
    public int FreeSlots => Usable ? Math.Max(0, Options.MaxConcurrency - Used) : 0;

    public bool SupportsTier(AiModelTier tier) =>
        tier == AiModelTier.Vision ? Endpoint is null || Options.Tiers.Contains(tier)
        : tier == AiModelTier.Auto || Options.Tiers.Count == 0 || Options.Tiers.Contains(tier);

    public bool AcceptsPriority(AiTaskPriority priority) => Options.Role != AiNodeRole.Batch || priority >= AiTaskPriority.Low;
}

internal sealed class BatchLeaseState(Guid id, string owner, string purpose, DateTimeOffset createdAt)
{
    public Guid Id { get; } = id;
    public string Owner { get; } = owner;
    public string Purpose { get; } = purpose;
    public DateTimeOffset CreatedAt { get; } = createdAt;
    public DateTimeOffset LastHeartbeat { get; set; } = createdAt;
    public bool OverdueLogged { get; set; }
}
