namespace SGSFramework.Core.Ai;

/// <summary>算力配置建議：留在地端，或溢出到雲端。</summary>
public enum AiPlacement
{
    Local = 0,
    Cloud = 1
}

/// <param name="CloudEligible">閘道已確認內容可外送且有可用的雲端目標；為 false 時一律回傳地端。</param>
public sealed record AiPlacementRequest(AiTaskPriority Priority, AiModelTier Tier, int EstimatedTokens, bool CloudEligible);

/// <param name="Reason">低基數原因代碼（遙測與用量紀錄用）。</param>
public sealed record AiPlacementAdvice(AiPlacement Placement, string Reason);

/// <summary>
/// 算力排程對閘道的負載回饋（Core 契約，Singleton）。只提供建議：能否外送由閘道依資料分級決定，
/// 本介面不得用來放寬外送限制。
/// </summary>
public interface IAiPlacementAdvisor
{
    AiPlacementAdvice Advise(AiPlacementRequest request);
}

/// <summary>未安裝 AI 算力排程模組時的預設：永不溢出。</summary>
public sealed class LocalOnlyPlacementAdvisor : IAiPlacementAdvisor
{
    private static readonly AiPlacementAdvice Local = new(AiPlacement.Local, "local-only");

    public AiPlacementAdvice Advise(AiPlacementRequest request) => Local;
}
