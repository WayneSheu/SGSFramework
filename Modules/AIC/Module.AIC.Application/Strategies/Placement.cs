using SGS.Modules.AIC.Application.Options;
using SGSFramework.Core.Ai;

namespace SGS.Modules.AIC.Application.Strategies;

/// <param name="Saturated">經遲滯與冷卻處理後的滿載狀態。</param>
/// <param name="LocalAvailable">是否有健康的地端節點可處理。</param>
public sealed record PlacementInput(AiPlacementRequest Request, bool Saturated, bool LocalAvailable, bool OffPeak);

/// <summary>地端／雲端分流策略；只提供建議，能否外送由閘道決定。</summary>
public interface IComputePlacementStrategy
{
    string StrategyKey { get; }

    AiPlacementAdvice Decide(PlacementInput input);
}

public static class PlacementStrategyKeys
{
    public const string LocalOnly = "LocalOnly";
    public const string LocalFirstBurst = "LocalFirstBurst";
    public const string OffPeakLocal = "OffPeakLocal";
    public static readonly IReadOnlyList<string> All = [LocalOnly, LocalFirstBurst, OffPeakLocal];
}

public sealed class LocalOnlyPlacementStrategy : IComputePlacementStrategy
{
    public string StrategyKey => PlacementStrategyKeys.LocalOnly;
    public AiPlacementAdvice Decide(PlacementInput input) => new(AiPlacement.Local, "local-only");
}

/// <summary>地端優先，滿載或無可用節點時溢出。Batch 可延後，不為它付雲端費用。</summary>
public sealed class LocalFirstBurstPlacementStrategy : IComputePlacementStrategy
{
    public string StrategyKey => PlacementStrategyKeys.LocalFirstBurst;

    public AiPlacementAdvice Decide(PlacementInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!input.Request.CloudEligible) return new(AiPlacement.Local, "not-eligible");
        if (input.Request.Priority == AiTaskPriority.Batch) return new(AiPlacement.Local, "deferrable");
        if (!input.LocalAvailable) return new(AiPlacement.Cloud, "local-unavailable");
        return input.Saturated ? new(AiPlacement.Cloud, "saturated") : new(AiPlacement.Local, "capacity");
    }
}

/// <summary>離峰一律留在地端（攤提成本低、可以等）；尖峰比照 <see cref="LocalFirstBurstPlacementStrategy"/>。</summary>
public sealed class OffPeakLocalPlacementStrategy : IComputePlacementStrategy
{
    private readonly LocalFirstBurstPlacementStrategy _peak = new();
    public string StrategyKey => PlacementStrategyKeys.OffPeakLocal;

    public AiPlacementAdvice Decide(PlacementInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input.OffPeak && input.LocalAvailable ? new(AiPlacement.Local, "off-peak") : _peak.Decide(input);
    }
}

/// <summary>滿載判定：進入與解除使用不同門檻，並維持最短冷卻時間，避免在門檻附近來回切換。</summary>
public sealed class SaturationGate(TimeProvider time)
{
    private readonly object _sync = new();
    private DateTimeOffset _lastSaturated;
    private bool _active;

    public bool IsActive { get { lock (_sync) return _active; } }

    public bool Update(int waiting, TimeSpan wait, AiPlacementOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var now = time.GetUtcNow();
        lock (_sync)
        {
            if (waiting >= options.EnterQueueLength || wait >= TimeSpan.FromSeconds(options.EnterWaitSeconds))
            {
                _active = true;
                _lastSaturated = now;
            }
            else if (_active && waiting <= options.ExitQueueLength && wait <= TimeSpan.FromSeconds(options.ExitWaitSeconds)
                     && now - _lastSaturated >= TimeSpan.FromSeconds(options.CooldownSeconds))
            {
                _active = false;
            }
            return _active;
        }
    }
}
