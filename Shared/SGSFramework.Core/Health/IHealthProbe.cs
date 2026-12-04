using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using SGSFramework.Core.Abstractions.Statuses;
namespace SGSFramework.Core.Health;

/// <summary>健康探針分類標籤（對應 /health/live、/health/ready、/health/startup 與管理端 deep 檢查）。</summary>
public static class HealthProbeTags
{
    /// <summary>行程存活（不得有外部相依）。</summary>
    public const string Live = "live";

    /// <summary>可接流量（核心相依：資料庫、外掛載入…）。</summary>
    public const string Ready = "ready";

    /// <summary>啟動完成。</summary>
    public const string Startup = "startup";

    /// <summary>深度檢查（外部相依、儲存、資源），僅管理端 / 排程執行，不進 ready。</summary>
    public const string Deep = "deep";
}

/// <summary>探針結果狀態（API 以成員名稱字串傳遞；資料庫以數值儲存）。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
[StatusEnum("core.healthProbe", "健康探針狀態", Description = "探針執行結果；Unhealthy 在非關鍵相依（FailureIsDegraded）時降級為 Degraded。")]
public enum HealthProbeStatus
{
    [Display(Name = "正常", Description = "探針檢查通過。")]
    [StatusTone(StatusTones.Success)]
    Healthy = 0,

    [Display(Name = "降級", Description = "非關鍵相依異常或效能下降，服務仍可用。")]
    [StatusTone(StatusTones.Warning)]
    Degraded = 1,

    [Display(Name = "異常", Description = "關鍵相依失敗，服務可能無法正常運作。")]
    [StatusTone(StatusTones.Danger)]
    Unhealthy = 2
}

/// <summary>單一探針結果。<see cref="Description"/> 僅供授權端點顯示，匿名端點不得輸出。</summary>
public sealed record HealthProbeResult(
    HealthProbeStatus Status,
    string? Description = null,
    IReadOnlyDictionary<string, object>? Data = null)
{
    public static HealthProbeResult Healthy(string? description = null) => new(HealthProbeStatus.Healthy, description);
    public static HealthProbeResult Degraded(string description) => new(HealthProbeStatus.Degraded, description);
    public static HealthProbeResult Unhealthy(string description) => new(HealthProbeStatus.Unhealthy, description);
}

/// <summary>
/// 健康探針契約：Host 內建探針與各外掛模組皆以 DI 註冊此介面，由 Host 聚合器於執行期解析，
/// 避免「外掛於 Build 前才註冊」的時序問題。實作不得拋出未處理例外（聚合器仍會保護並視為 Unhealthy）。
/// </summary>
public interface IHealthProbe
{
    /// <summary>探針唯一名稱（例如 core-db）。</summary>
    string Name { get; }

    /// <summary>所屬標籤，見 <see cref="HealthProbeTags"/>。</summary>
    IReadOnlyCollection<string> Tags { get; }

    /// <summary>失敗時的狀態降級：true 表示失敗僅視為 Degraded（非關鍵相依）。</summary>
    bool FailureIsDegraded => false;

    Task<HealthProbeResult> CheckAsync(CancellationToken cancellationToken);
}
