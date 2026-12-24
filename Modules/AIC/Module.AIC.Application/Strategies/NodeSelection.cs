namespace SGS.Modules.AIC.Application.Strategies;

/// <summary>可立即派工的節點。</summary>
/// <param name="Load">已使用槽數比例 0～1。</param>
public sealed record NodeCandidate(string Name, double Load, double? KvCacheUsage, double VramGb, double? VramUsage);

/// <summary>節點選擇策略；傳入的節點皆已符合等級、用途與容量條件。</summary>
public interface INodeSelectionStrategy
{
    string StrategyKey { get; }

    NodeCandidate Select(IReadOnlyList<NodeCandidate> candidates);
}

public static class NodeSelectionKeys
{
    public const string LeastLoaded = "LeastLoaded";
    public const string VramBestFit = "VramBestFit";
    public static readonly IReadOnlyList<string> All = [LeastLoaded, VramBestFit];
}

/// <summary>最閒置：槽使用率最低者，其次 KV Cache 使用率最低者。</summary>
public sealed class LeastLoadedSelectionStrategy : INodeSelectionStrategy
{
    public string StrategyKey => NodeSelectionKeys.LeastLoaded;

    public NodeCandidate Select(IReadOnlyList<NodeCandidate> candidates) =>
        candidates.OrderBy(c => c.Load).ThenBy(c => c.KvCacheUsage ?? 0).ThenBy(c => c.VramUsage ?? 0).ThenBy(c => c.Name, StringComparer.Ordinal).First();
}

/// <summary>VRAM 最適：優先使用容量最小的合格切片，把大容量節點留給長文與大型模型。</summary>
public sealed class VramBestFitSelectionStrategy : INodeSelectionStrategy
{
    public string StrategyKey => NodeSelectionKeys.VramBestFit;

    public NodeCandidate Select(IReadOnlyList<NodeCandidate> candidates) =>
        candidates.OrderBy(c => c.VramGb).ThenBy(c => c.Load).ThenBy(c => c.KvCacheUsage ?? 0).ThenBy(c => c.Name, StringComparer.Ordinal).First();
}
