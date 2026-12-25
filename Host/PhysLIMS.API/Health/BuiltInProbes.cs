using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PhysLIMS.API.Dbcontexts;
using SGSFramework.Core.Health;
using SGSFramework.ModulePlugin.Abstractions;
using static SGSFramework.Core.Security.DataProtection.DataProtectionHostingExtensions;

namespace PhysLIMS.API.Health;

/// <summary>啟動完成旗標：由 ApplicationStarted 事件設定。</summary>
public sealed class StartupGate
{
    private int _started;
    public bool IsStarted => Volatile.Read(ref _started) == 1;
    public void MarkStarted() => Interlocked.Exchange(ref _started, 1);
}

/// <summary>行程存活：無外部相依。</summary>
internal sealed class SelfLiveProbe : IHealthProbe
{
    public string Name => "self";
    public IReadOnlyCollection<string> Tags { get; } = [HealthProbeTags.Live];
    public Task<HealthProbeResult> CheckAsync(CancellationToken ct) => Task.FromResult(HealthProbeResult.Healthy());
}

internal sealed class StartupProbe(StartupGate gate) : IHealthProbe
{
    public string Name => "startup";
    public IReadOnlyCollection<string> Tags { get; } = [HealthProbeTags.Startup, HealthProbeTags.Ready];
    public Task<HealthProbeResult> CheckAsync(CancellationToken ct) =>
        Task.FromResult(gate.IsStarted ? HealthProbeResult.Healthy() : HealthProbeResult.Unhealthy("應用程式尚未完成啟動"));
}

/// <summary>核心資料庫：連線 + SELECT 1 + 待套用 Migration 檢查。</summary>
internal sealed class CoreDbProbe(IServiceScopeFactory scopes) : IHealthProbe
{
    public string Name => "core-db";
    public IReadOnlyCollection<string> Tags { get; } = [HealthProbeTags.Ready];

    public async Task<HealthProbeResult> CheckAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PhysLIMSDbContext>();
        await db.Database.ExecuteSqlRawAsync("SELECT 1", ct).ConfigureAwait(false);
        var pending = await db.Database.GetPendingMigrationsAsync(ct).ConfigureAwait(false);
        return pending.Any()
            ? HealthProbeResult.Degraded($"尚有 {pending.Count()} 個待套用 Migration")
            : HealthProbeResult.Healthy();
    }
}

/// <summary>日誌庫（PhysLIMSLogDB）：日誌庫異常不影響業務主流程，故降級為 Degraded。</summary>
internal sealed class LogDbProbe(IConfiguration config) : IHealthProbe
{
    public string Name => "log-db";
    public IReadOnlyCollection<string> Tags { get; } = [HealthProbeTags.Ready];
    public bool FailureIsDegraded => true;

    public async Task<HealthProbeResult> CheckAsync(CancellationToken ct)
    {
        var cs = config["PersistentSettings:ConnectionStrings:LogConnection"];
        if (string.IsNullOrWhiteSpace(cs))
            return HealthProbeResult.Degraded("未設定 LogConnection");

        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1";
        await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return HealthProbeResult.Healthy();
    }
}

/// <summary>外掛載入狀態：任一模組相依性未滿足即降級。</summary>
internal sealed class PluginLoadProbe(IModuleRegistry registry) : IHealthProbe
{
    public string Name => "plugins";
    public IReadOnlyCollection<string> Tags { get; } = [HealthProbeTags.Ready];
    public bool FailureIsDegraded => true;

    public Task<HealthProbeResult> CheckAsync(CancellationToken ct)
    {
        var bad = registry.GetAllStatuses().Where(s => !s.IsDependenciesSatisfied).Select(s => s.ModuleName).ToList();
        return Task.FromResult(bad.Count == 0
            ? HealthProbeResult.Healthy()
            : HealthProbeResult.Degraded("相依性未滿足：" + string.Join(", ", bad)));
    }
}

/// <summary>Data Protection 金鑰目錄可寫（遺失金鑰 = 個資無法解密，須及早發現）。</summary>
internal sealed class DataProtectionKeysProbe(DataProtectionSetup setup) : IHealthProbe
{
    public string Name => "dp-keys";
    public IReadOnlyCollection<string> Tags { get; } = [HealthProbeTags.Ready];

    public async Task<HealthProbeResult> CheckAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(setup.KeysPath) || !Directory.Exists(setup.KeysPath))
            return HealthProbeResult.Unhealthy("金鑰目錄不存在");

        var probeFile = Path.Combine(setup.KeysPath, $".health-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(probeFile, "ok", ct).ConfigureAwait(false);
            return HealthProbeResult.Healthy();
        }
        finally
        {
            try { File.Delete(probeFile); } catch (IOException) { /* 清理失敗不影響結果 */ }
        }
    }
}
