using SGSFramework.Core.Paginations;
using System.ComponentModel.DataAnnotations;

namespace SGSFramework.Core.Configurations.Management
{
    /// <summary>配置範圍類型</summary>
    public enum ConfigScopeType
    {
        /// <summary>主系統參數</summary>
        System = 0,

        /// <summary>外掛模組參數</summary>
        Plugin = 1
    }

    /// <summary>配置生效階段</summary>
    public enum ConfigEffectiveStage
    {
        /// <summary>部署時寫入，執行期唯讀</summary>
        Deploy = 0,

        /// <summary>啟動 / 重載後生效</summary>
        Startup = 1,

        /// <summary>儲存後於執行期動態套用</summary>
        Runtime = 2
    }

    /// <summary>外掛宣告的預設參數（由模組於啟動時交給 <see cref="IPluginConfigurationSeeder"/>）</summary>
    public sealed record PluginConfigDefinition(
        string ParamName,
        string Category,
        string Description,
        string? DefaultValue = null,
        bool IsMasked = false,
        bool IsRequired = false,
        bool IsReadOnly = false,
        ConfigEffectiveStage EffectiveStage = ConfigEffectiveStage.Runtime,
        string? SetupGuide = null);

    /// <summary>外掛預設參數同步（冪等）</summary>
    public interface IPluginConfigurationSeeder
    {
        /// <summary>
        /// 同步模組的預設參數：新增缺少的列（遮蔽型預設值加密後寫入 ParamValue）；
        /// 既有列保留 ParamValue 與 Version，僅同步定義欄位。重複呼叫結果相同。
        /// </summary>
        Task SeedAsync(string moduleCode, IReadOnlyCollection<PluginConfigDefinition> definitions, CancellationToken ct = default);
    }

    /// <summary>外掛設定讀取器：實例綁定單一模組，僅能讀取該模組（ScopeType = Plugin）的參數</summary>
    public interface IPluginConfigAccessor
    {
        string ModuleCode { get; }

        /// <summary>取得參數值（已解密、已轉型）；參數不存在或值為空時回傳 <paramref name="defaultValue"/></summary>
        Task<T?> GetValueAsync<T>(string paramName, T? defaultValue = default, CancellationToken ct = default);
    }

    /// <summary>建立綁定模組的 <see cref="IPluginConfigAccessor"/></summary>
    public interface IPluginConfigAccessorFactory
    {
        IPluginConfigAccessor For(string moduleCode);
    }

    /// <summary>敏感設定值加解密（包裝 FieldEncryptor，採同一組 Data Protection 金鑰環）</summary>
    public interface IConfigurationProtector
    {
        string Protect(string plainText);
        string Unprotect(string storedValue);
    }

    /// <summary>設定快取失效（本機 + 通知其他節點）</summary>
    public interface IConfigurationCacheInvalidator
    {
        Task InvalidateAsync(ConfigScopeType scopeType, string moduleCode, string paramName, CancellationToken ct = default);
    }

    /// <summary>跨節點快取失效事件發佈端（預設為 no-op，由 DB Version 輪詢兜底；可替換為 Redis Pub/Sub）</summary>
    public interface IConfigurationCacheEventPublisher
    {
        Task PublishAsync(ConfigScopeType scopeType, string moduleCode, string paramName, CancellationToken ct = default);
    }

    public interface ISystemConfigurationQueryService
    {
        Task<PagedResult<ConfigItemDto>> SearchAsync(ConfigSearchRequest request, CancellationToken ct = default);
        Task<ConfigItemDto?> GetAsync(Guid id, CancellationToken ct = default);
        Task<IReadOnlyList<string>> GetModuleCodesAsync(CancellationToken ct = default);
    }

    public interface ISystemConfigurationUpdateService
    {
        /// <exception cref="ConfigurationNotFoundException">參數不存在</exception>
        /// <exception cref="ConfigurationReadOnlyException">唯讀或部署階段參數</exception>
        /// <exception cref="ConfigurationConflictException">ExpectedVersion 與目前版本不符</exception>
        /// <exception cref="ArgumentException">必填參數為空</exception>
        Task<ConfigItemDto> UpdateAsync(Guid id, ConfigUpdateRequest request, string? clientIp, CancellationToken ct = default);
    }

    public sealed class ConfigurationNotFoundException(string message) : Exception(message);

    public sealed class ConfigurationReadOnlyException(string message) : Exception(message);

    public sealed class ConfigurationConflictException(string message, long currentVersion) : Exception(message)
    {
        public long CurrentVersion { get; } = currentVersion;
    }

    /// <summary>查詢請求（POST search Body）；每頁上限 100</summary>
    public sealed class ConfigSearchRequest
    {
        public const int MaxPageSize = 100;

        public ConfigScopeType? ScopeType { get; set; }
        public string? ModuleCode { get; set; }
        public string? Category { get; set; }

        /// <summary>參數名稱或說明關鍵字</summary>
        [StringLength(100)]
        public string? Keyword { get; set; }

        [Range(1, int.MaxValue)]
        public int PageIndex { get; set; } = 1;

        [Range(1, MaxPageSize)]
        public int PageSize { get; set; } = 20;
    }

    /// <summary>更新請求；<see cref="Value"/> 為遮罩符號且參數為遮蔽型時視為「未修改」</summary>
    public sealed class ConfigUpdateRequest
    {
        [StringLength(4000)]
        public string? Value { get; set; }

        /// <summary>前端載入時的版本（樂觀鎖）</summary>
        [Range(1, long.MaxValue)]
        public long ExpectedVersion { get; set; }
    }

    /// <summary>配置項目。遮蔽型只回傳 <see cref="MaskedValue"/> 與 <see cref="HasValue"/>，不含明文或密文。</summary>
    public sealed class ConfigItemDto
    {
        /// <summary>前端遮蔽顯示用符號；回傳此值表示「未修改」</summary>
        public const string MaskSymbol = "********";

        public Guid Id { get; set; }
        public ConfigScopeType ScopeType { get; set; }
        public string ModuleCode { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string? SetupGuide { get; set; }
        public ConfigEffectiveStage EffectiveStage { get; set; }
        public string ParamName { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string? DefaultValue { get; set; }

        /// <summary>非遮蔽型的目前值；遮蔽型恆為 null</summary>
        public string? Value { get; set; }

        /// <summary>遮蔽型有值時為 <see cref="MaskSymbol"/>，否則 null</summary>
        public string? MaskedValue { get; set; }

        public bool HasValue { get; set; }
        public bool IsMasked { get; set; }
        public bool IsRequired { get; set; }
        public bool IsReadOnly { get; set; }

        /// <summary>實際是否可編輯（非唯讀且非 Deploy 階段）</summary>
        public bool IsEditable { get; set; }

        public long Version { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public string? UpdatedBy { get; set; }

        /// <summary>儲存後是否需重啟 / 重載才生效（Startup 階段）</summary>
        public bool RequiresReload { get; set; }
    }

    /// <summary>配置管理組態（appsettings 區段 ConfigurationManagement）</summary>
    public sealed class ConfigurationManagementOptions
    {
        public const string SectionName = "ConfigurationManagement";

        /// <summary>本機快取存活秒數（亦為漏訊兜底 TTL）</summary>
        [Range(5, 3600)]
        public int CacheSeconds { get; set; } = 300;

        /// <summary>DB 版本輪詢間隔秒數（多節點快取同步）</summary>
        [Range(2, 300)]
        public int PollIntervalSeconds { get; set; } = 10;
    }

    /// <summary>配置管理的 SignalR 廣播與異動紀錄常數</summary>
    public static class ConfigurationManagementKeys
    {
        /// <summary>沿用系統配置的推播原因代碼，前端 SessionHeartbeatService 據此引發 SystemSettingsChanged（以 Category 區分）</summary>
        public const string ChangedReason = "system-settings-changed";
        public const string Category = "system-configurations";
    }
}
