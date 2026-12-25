using System.Buffers.Binary;
using System.ComponentModel.DataAnnotations;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using SGS.Modules.AGW.Application.Options;
using SGS.Modules.AGW.Application.Routing;
using SGS.Modules.AGW.Infrastructure.Dbcontexts;
using SGS.Modules.AGW.Infrastructure.Entities;
using SGSFramework.Core.Ai;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;

namespace SGS.Modules.AGW.Application.Services;

/// <summary>可於畫面修改的閘道參數。會影響資料能否外送的參數刻意不在此處。</summary>
public sealed record GatewaySettingValues : IValidatableObject
{
    public const int MaxSensitiveTerms = 200;

    [Required, StringLength(32)]
    public string RoutingStrategy { get; init; } = string.Empty;

    [Range(1, 3600)]
    public int FallbackQueueWaitSeconds { get; init; }

    [Range(2, 100)]
    public int BreakerMinimumFailures { get; init; }

    [Range(1, 3600)]
    public int BreakerBreakSeconds { get; init; }

    /// <summary>Off / Monitor / Block</summary>
    [Required, StringLength(16)]
    public string GuardMode { get; init; } = string.Empty;

    [Required, MaxLength(MaxSensitiveTerms)]
    public IReadOnlyList<string> SensitiveTerms { get; init; } = [];

    public bool CacheEnabled { get; init; }

    [Range(0.5, 1.0)]
    public double CacheSimilarityThreshold { get; init; }

    [Range(1, 10_080)]
    public int CacheTtlMinutes { get; init; }

    [Range(1, 3650)]
    public int UsageRetentionDays { get; init; }

    [Range(1, 400)]
    public int TraceRetentionDays { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!RoutingStrategyKeys.All.Contains(RoutingStrategy, StringComparer.Ordinal))
            yield return new ValidationResult($"路由策略必須是 {string.Join("、", RoutingStrategyKeys.All)}。", [nameof(RoutingStrategy)]);
        if (!Enum.GetNames<AgwGuardMode>().Contains(GuardMode, StringComparer.Ordinal))
            yield return new ValidationResult("提示防護模式必須是 Off、Monitor 或 Block。", [nameof(GuardMode)]);
        // 單一字元會命中幾乎所有內容
        if (SensitiveTerms.Any(t => t?.Trim() is not { Length: >= 2 and <= 100 }))
            yield return new ValidationResult("每個敏感詞須為 2 到 100 個字。", [nameof(SensitiveTerms)]);
        if (TraceRetentionDays > UsageRetentionDays)
            yield return new ValidationResult("追蹤步驟保留天數不得超過用量紀錄保留天數。", [nameof(TraceRetentionDays)]);
    }

    public IReadOnlyList<string> Errors()
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(this, new ValidationContext(this), results, validateAllProperties: true);
        return results.Select(r => r.ErrorMessage ?? "參數不正確。").ToList();
    }

    public static GatewaySettingValues From(AgwOptions o)
    {
        ArgumentNullException.ThrowIfNull(o);
        return new GatewaySettingValues
        {
            RoutingStrategy = o.Routing.Strategy,
            FallbackQueueWaitSeconds = o.Routing.FallbackQueueWaitSeconds,
            BreakerMinimumFailures = o.Routing.BreakerMinimumFailures,
            BreakerBreakSeconds = o.Routing.BreakerBreakSeconds,
            GuardMode = o.Guard.Mode.ToString(),
            SensitiveTerms = [.. o.Guard.SensitiveTerms],
            CacheEnabled = o.Cache.Enabled,
            CacheSimilarityThreshold = o.Cache.SimilarityThreshold,
            CacheTtlMinutes = o.Cache.TtlMinutes,
            UsageRetentionDays = o.Governance.UsageRetentionDays,
            TraceRetentionDays = o.Governance.TraceRetentionDays
        };
    }

    public void ApplyTo(AgwOptions o)
    {
        ArgumentNullException.ThrowIfNull(o);
        o.Routing.Strategy = RoutingStrategy;
        o.Routing.FallbackQueueWaitSeconds = FallbackQueueWaitSeconds;
        o.Routing.BreakerMinimumFailures = BreakerMinimumFailures;
        o.Routing.BreakerBreakSeconds = BreakerBreakSeconds;
        o.Guard.Mode = Enum.Parse<AgwGuardMode>(GuardMode);
        o.Guard.SensitiveTerms = [.. SensitiveTerms];
        o.Cache.Enabled = CacheEnabled;
        o.Cache.SimilarityThreshold = CacheSimilarityThreshold;
        o.Cache.TtlMinutes = CacheTtlMinutes;
        o.Governance.UsageRetentionDays = UsageRetentionDays;
        o.Governance.TraceRetentionDays = TraceRetentionDays;
    }
}

/// <summary>
/// 將資料庫中的覆寫值疊加在設定檔之上，並通知 <see cref="IOptionsMonitor{TOptions}"/> 重新計算，各層不需重啟即生效。
/// 覆寫值不合法時整組忽略並沿用設定檔，避免錯誤資料讓閘道停擺。
/// </summary>
public sealed class GatewaySettingsStore : IPostConfigureOptions<AgwOptions>, IOptionsChangeTokenSource<AgwOptions>
{
    private readonly object _sync = new();
    private CancellationTokenSource _change = new();
    private volatile AiGatewaySettings? _overrides;
    private ulong _version;

    public string Name => Microsoft.Extensions.Options.Options.DefaultName;

    /// <summary>設定檔的原始值（未疊加覆寫）；取得前須先讀取過一次選項。</summary>
    public GatewaySettingValues Defaults { get; private set; } = GatewaySettingValues.From(new AgwOptions());

    public IChangeToken GetChangeToken()
    {
        lock (_sync) return new CancellationChangeToken(_change.Token);
    }

    public void PostConfigure(string? name, AgwOptions options)
    {
        var defaults = Defaults = GatewaySettingValues.From(options);
        if (_overrides is { } row && Merge(row, defaults) is var merged && merged.Errors().Count == 0) merged.ApplyTo(options);
    }

    /// <summary>套用較新的版本；較舊的讀取結果（與儲存同時發生的背景重新載入）會被忽略。</summary>
    public bool Apply(AiGatewaySettings row)
    {
        ArgumentNullException.ThrowIfNull(row);
        CancellationTokenSource previous;
        lock (_sync)
        {
            var version = Version(row.RowVersion);
            if (_overrides is not null && version <= _version) return false;
            _overrides = row;
            _version = version;
            previous = _change;
            _change = new CancellationTokenSource();
        }
        // 先換新再觸發：訂閱者收到通知時會立即取得下一個 token。不 Dispose，仍可能有人持有舊 token
        previous.Cancel();
        return true;
    }

    public async Task ReloadAsync(IServiceScopeFactory scopes, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        try
        {
            using var scope = scopes.CreateScope();
            var row = await scope.ServiceProvider.GetRequiredService<AGWDbContext>().GatewaySettings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == AiGatewaySettings.SingletonId, ct).ConfigureAwait(false);
            if (row is null || !Apply(row)) return;
            if (Merge(row, Defaults).Errors().Count > 0) logger.LogError("[AGW] 資料庫中的閘道參數不合法，已忽略並沿用設定檔，請至參數配置重新儲存。");
            else logger.LogInformation("[AGW] 已套用閘道參數（最後修改：{UpdatedAtUtc:o}）。", row.UpdatedAtUtc ?? row.CreatedAtUtc);
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException or TimeoutException or CryptographicException or JsonException)
        {
            logger.LogWarning("[AGW] 無法載入閘道參數（{ExceptionType}），沿用目前的值。", ex.GetType().Name);
        }
    }

    public static GatewaySettingValues Merge(AiGatewaySettings row, GatewaySettingValues defaults)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(defaults);
        return new GatewaySettingValues
        {
            RoutingStrategy = row.RoutingStrategy ?? defaults.RoutingStrategy,
            FallbackQueueWaitSeconds = row.FallbackQueueWaitSeconds ?? defaults.FallbackQueueWaitSeconds,
            BreakerMinimumFailures = row.BreakerMinimumFailures ?? defaults.BreakerMinimumFailures,
            BreakerBreakSeconds = row.BreakerBreakSeconds ?? defaults.BreakerBreakSeconds,
            GuardMode = row.GuardMode ?? defaults.GuardMode,
            SensitiveTerms = row.SensitiveTerms is null ? defaults.SensitiveTerms : ParseTerms(row.SensitiveTerms),
            CacheEnabled = row.CacheEnabled ?? defaults.CacheEnabled,
            CacheSimilarityThreshold = row.CacheSimilarityThreshold ?? defaults.CacheSimilarityThreshold,
            CacheTtlMinutes = row.CacheTtlMinutes ?? defaults.CacheTtlMinutes,
            UsageRetentionDays = row.UsageRetentionDays ?? defaults.UsageRetentionDays,
            TraceRetentionDays = row.TraceRetentionDays ?? defaults.TraceRetentionDays
        };
    }

    // 內容毀損時回傳不合法的值，由 Errors() 判定後整組忽略
    private static IReadOnlyList<string> ParseTerms(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [string.Empty];
        }
    }

    private static ulong Version(byte[] rowVersion) => rowVersion.Length == 8 ? BinaryPrimitives.ReadUInt64BigEndian(rowVersion) : 0;
}

/// <summary>只能由設定檔或環境變數管理的參數（檢視用）。</summary>
public sealed record GatewayFixedSettings(bool Enabled, bool MaskPii, bool CloudEnabled, IReadOnlyList<string> CloudAllowedHosts, decimal CloudMonthlyCostLimit,
    string? EmbeddingModel, IReadOnlyList<GatewayFixedTarget> Targets);

/// <summary>金鑰只回報是否已設定。</summary>
public sealed record GatewayFixedTarget(string Name, bool IsCloud, string Model, string BaseUrl, bool HasApiKey);

/// <param name="Values">目前生效的值。</param>
/// <param name="Defaults">設定檔的值；與 <paramref name="Values"/> 相同者代表未覆寫。</param>
public sealed record GatewaySettingsDto(GatewaySettingValues Values, GatewaySettingValues Defaults, GatewayFixedSettings Fixed, string? UpdatedBy, DateTimeOffset? UpdatedAtUtc, string? RowVersion);

/// <summary>整組儲存；<see cref="RowVersion"/> 為載入時的版本，從未儲存過時為 null。</summary>
public sealed record GatewaySettingsSaveRequest
{
    [Required]
    public GatewaySettingValues Values { get; init; } = new();

    [StringLength(64)]
    public string? RowVersion { get; init; }
}

/// <summary>閘道參數維護；與設定檔相同的值不寫入覆寫，日後調整設定檔仍會生效。</summary>
public sealed class GatewaySettingsService(AGWDbContext db, GatewaySettingsStore store, SemanticCache cache, TargetCatalog catalog,
    IOptionsMonitor<AgwOptions> options, IOptionsMonitor<AiGatewayOptions> core, TimeProvider time)
{
    private static Error Stale => Error.Conflict("AGW.SETTINGS_STALE", "參數已被其他人修改，請重新整理後再試。");

    public async Task<GatewaySettingsDto> GetAsync(CancellationToken ct = default)
    {
        var row = await db.GatewaySettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == AiGatewaySettings.SingletonId, ct).ConfigureAwait(false);
        return Map(row);
    }

    public async Task<Result<GatewaySettingsDto>> SaveAsync(GatewaySettingsSaveRequest request, string actor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var values = request.Values with { SensitiveTerms = request.Values.SensitiveTerms.Select(t => (t ?? string.Empty).Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList() };
        if (values.Errors() is { Count: > 0 } errors) return Error.Validation("AGW.SETTINGS_INVALID", string.Join(" ", errors));

        _ = options.CurrentValue; // 確保已讀取設定檔，Defaults 才是實際值
        var defaults = store.Defaults;
        var row = await db.GatewaySettings.FirstOrDefaultAsync(s => s.Id == AiGatewaySettings.SingletonId, ct).ConfigureAwait(false);
        var version = Convert.ToBase64String(row?.RowVersion ?? []);
        if (!string.Equals(version, request.RowVersion ?? string.Empty, StringComparison.Ordinal)) return Stale;
        if (row is null)
        {
            row = new AiGatewaySettings { CreatedBy = actor, CreatedAtUtc = time.GetUtcNow() };
            db.GatewaySettings.Add(row);
        }
        else
        {
            row.UpdatedBy = actor;
            row.UpdatedAtUtc = time.GetUtcNow();
        }
        Override(row, values, defaults);
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Stale;
        }
        catch (DbUpdateException)
        {
            // 兩人同時第一次儲存時由主鍵擋下
            var id = row.Id;
            db.Entry(row).State = EntityState.Detached;
            if (row.RowVersion.Length == 0 && await db.GatewaySettings.AnyAsync(s => s.Id == id, ct).ConfigureAwait(false)) return Stale;
            throw;
        }
        db.Entry(row).State = EntityState.Detached; // 交給 Singleton 保存，不再追蹤
        store.Apply(row);
        // 關閉快取後不應繼續在記憶體保留回答內容
        if (!values.CacheEnabled) cache.Clear();
        return Map(row);
    }

    private static void Override(AiGatewaySettings row, GatewaySettingValues v, GatewaySettingValues d)
    {
        static T? Diff<T>(T value, T @default) where T : struct => EqualityComparer<T>.Default.Equals(value, @default) ? null : value;
        row.RoutingStrategy = v.RoutingStrategy == d.RoutingStrategy ? null : v.RoutingStrategy;
        row.FallbackQueueWaitSeconds = Diff(v.FallbackQueueWaitSeconds, d.FallbackQueueWaitSeconds);
        row.BreakerMinimumFailures = Diff(v.BreakerMinimumFailures, d.BreakerMinimumFailures);
        row.BreakerBreakSeconds = Diff(v.BreakerBreakSeconds, d.BreakerBreakSeconds);
        row.GuardMode = v.GuardMode == d.GuardMode ? null : v.GuardMode;
        row.SensitiveTerms = v.SensitiveTerms.SequenceEqual(d.SensitiveTerms, StringComparer.Ordinal) ? null : JsonSerializer.Serialize(v.SensitiveTerms);
        row.CacheEnabled = Diff(v.CacheEnabled, d.CacheEnabled);
        row.CacheSimilarityThreshold = Diff(v.CacheSimilarityThreshold, d.CacheSimilarityThreshold);
        row.CacheTtlMinutes = Diff(v.CacheTtlMinutes, d.CacheTtlMinutes);
        row.UsageRetentionDays = Diff(v.UsageRetentionDays, d.UsageRetentionDays);
        row.TraceRetentionDays = Diff(v.TraceRetentionDays, d.TraceRetentionDays);
    }

    private GatewaySettingsDto Map(AiGatewaySettings? row)
    {
        var current = options.CurrentValue;
        var gateway = core.CurrentValue;
        var values = row is null ? GatewaySettingValues.From(current) : GatewaySettingsStore.Merge(row, store.Defaults);
        var fixedSettings = new GatewayFixedSettings(gateway.Enabled, gateway.MaskPii, gateway.Cloud.Enabled, [.. gateway.Cloud.AllowedHosts], current.Governance.CloudMonthlyCostLimit,
            current.Cache.EmbeddingModel,
            catalog.Current.Targets.Select(t => new GatewayFixedTarget(t.Name, t.IsCloud, t.Endpoint.Model, t.Endpoint.BaseUrl, !string.IsNullOrEmpty(t.Endpoint.ApiKey))).ToList());
        return new GatewaySettingsDto(values, store.Defaults, fixedSettings, row?.UpdatedBy ?? row?.CreatedBy, row?.UpdatedAtUtc ?? row?.CreatedAtUtc,
            row is null ? null : Convert.ToBase64String(row.RowVersion));
    }
}
