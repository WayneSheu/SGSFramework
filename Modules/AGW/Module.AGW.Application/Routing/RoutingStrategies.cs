using SGSFramework.Core.Ai;

namespace SGS.Modules.AGW.Application.Routing;

/// <param name="Eligible">已通過外送檢查的目標；策略只負責排序，不得加入清單以外的目標。</param>
public sealed record RoutingInput(AiModelTier Tier, int InputTokens, int OutputTokens, AiPlacementAdvice Advice, IReadOnlyList<AgwTarget> Eligible);

/// <summary>路由策略：決定嘗試順序，第一個失敗時依序備援。以 Keyed DI 註冊，由 <c>AiGateway:Routing:Strategy</c> 選用。</summary>
public interface IAiRoutingStrategy
{
    string StrategyKey { get; }

    IReadOnlyList<AgwTarget> Rank(RoutingInput input);
}

public static class RoutingStrategyKeys
{
    public const string LocalOnly = "LocalOnly";
    public const string LocalFirst = "LocalFirst";
    public const string CostOptimized = "CostOptimized";

    public static readonly IReadOnlyList<string> All = [LocalOnly, LocalFirst, CostOptimized];
}

/// <summary>等級適配（純函式）：完全符合優先，其次較高等級，最後才用較低等級。視覺等級不可替代。</summary>
public static class TierMatchRules
{
    public static int Distance(AgwTarget target, AiModelTier tier)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Supports(tier)) return 0;
        var best = int.MaxValue;
        foreach (var t in target.Tiers.Where(t => t is not (AiModelTier.Vision or AiModelTier.Auto)))
        {
            var d = t - tier;
            best = Math.Min(best, d > 0 ? d : 10 - d);
        }
        return best;
    }

    /// <summary>可處理此等級的目標；需要視覺時必須明確支援。</summary>
    public static bool CanServe(AgwTarget target, AiModelTier tier)
    {
        ArgumentNullException.ThrowIfNull(target);
        return tier == AiModelTier.Vision ? target.Supports(tier) : Distance(target, tier) != int.MaxValue;
    }
}

/// <summary>只用地端目標，忽略溢出建議。</summary>
public sealed class LocalOnlyRoutingStrategy : IAiRoutingStrategy
{
    public string StrategyKey => RoutingStrategyKeys.LocalOnly;

    public IReadOnlyList<AgwTarget> Rank(RoutingInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return [.. input.Eligible.Where(t => !t.IsCloud).OrderBy(t => TierMatchRules.Distance(t, input.Tier)).ThenBy(t => t.Order)];
    }
}

/// <summary>地端優先、雲端備援；算力排程建議溢出時改為雲端優先。</summary>
public sealed class LocalFirstRoutingStrategy : IAiRoutingStrategy
{
    public string StrategyKey => RoutingStrategyKeys.LocalFirst;

    public IReadOnlyList<AgwTarget> Rank(RoutingInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var cloudFirst = input.Advice.Placement == AiPlacement.Cloud;
        return [.. input.Eligible.OrderBy(t => t.IsCloud == cloudFirst ? 0 : 1)
            .ThenBy(t => TierMatchRules.Distance(t, input.Tier)).ThenBy(t => t.Order)];
    }
}

/// <summary>等級足夠者中取估算成本最低；算力排程建議溢出時，地端排到最後。</summary>
public sealed class CostOptimizedRoutingStrategy : IAiRoutingStrategy
{
    public string StrategyKey => RoutingStrategyKeys.CostOptimized;

    public IReadOnlyList<AgwTarget> Rank(RoutingInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var burst = input.Advice.Placement == AiPlacement.Cloud;
        return [.. input.Eligible
            .OrderBy(t => burst && !t.IsCloud ? 1 : 0)
            // 較低等級的模型不因便宜而優先
            .ThenBy(t => TierMatchRules.Distance(t, input.Tier) >= 10 ? 1 : 0)
            .ThenBy(t => t.Cost(input.InputTokens, input.OutputTokens))
            .ThenBy(t => TierMatchRules.Distance(t, input.Tier)).ThenBy(t => t.Order)];
    }
}
