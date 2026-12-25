using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SGSFramework.Core.Abstractions.Attributes;

namespace SGSFramework.Core.SystemSettings;

/// <summary>
/// 以 Option Pattern（<see cref="IOptionsMonitor{TOptions}"/>）為基礎的唯讀配置類別：
/// 讀取「目前生效」的選項值（含熱更新後的結果），並把敏感欄位遮蔽後回傳。
/// 模組只需一行 <c>AddSystemSettingCategory&lt;TOptions&gt;(...)</c> 即可把自己的 appsettings 區段登錄到系統配置目錄。
/// </summary>
public sealed partial class OptionsSettingCategory<TOptions> : ISystemSettingCategoryContributor
    where TOptions : class
{
    /// <summary>遮蔽後顯示的固定字串（不洩漏長度）</summary>
    public const string MaskedValue = "******";

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    private readonly IOptionsMonitor<TOptions> _options;
    private readonly string? _ownerModule;
    private readonly SystemSettingFieldDescriptor[] _fields;
    private readonly HashSet<string> _sensitiveTopLevel;

    public OptionsSettingCategory(
        IOptionsMonitor<TOptions> options,
        string code,
        string title,
        string? ownerModule,
        string? configSection,
        SystemSettingSource source = SystemSettingSource.AppSettings,
        string? editEndpoint = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        _options = options;
        _ownerModule = ownerModule;
        Code = code;
        Title = title;
        ConfigSection = configSection;
        Source = source;
        Endpoint = editEndpoint;

        var properties = typeof(TOptions)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetMethod is not null && p.GetIndexParameters().Length == 0)
            .ToArray();

        _sensitiveTopLevel = properties
            .Where(IsSensitive)
            .Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name))
            .ToHashSet(StringComparer.Ordinal);

        _fields = properties
            .Select(p =>
            {
                var name = JsonNamingPolicy.CamelCase.ConvertName(p.Name);
                return new SystemSettingFieldDescriptor(name, null, _sensitiveTopLevel.Contains(name) || SensitiveName().IsMatch(name));
            })
            .ToArray();
    }

    public string Code { get; }
    public string Title { get; }
    public string? OwnerModule => _ownerModule;
    public string? ConfigSection { get; }
    public SystemSettingSource Source { get; }
    /// <summary>有提供專屬編輯端點（如 FMS 的 files/settings）才可編輯；其餘為唯讀</summary>
    public bool Editable => Endpoint is not null;
    public string? Endpoint { get; }
    public IReadOnlyList<SystemSettingFieldDescriptor> Fields => _fields;

    public Task<JsonObject?> GetEffectiveAsync(CancellationToken cancellationToken = default)
    {
        var node = JsonSerializer.SerializeToNode(_options.CurrentValue, SerializerOptions) as JsonObject;
        if (node is not null)
        {
            Mask(node, topLevel: true);
        }

        return Task.FromResult(node);
    }

    private void Mask(JsonNode? node, bool topLevel)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).ToList())
                {
                    var sensitive = SensitiveName().IsMatch(key) || (topLevel && _sensitiveTopLevel.Contains(key));
                    if (sensitive && obj[key] is not null and not JsonObject and not JsonArray)
                    {
                        obj[key] = MaskedValue;
                    }
                    else
                    {
                        Mask(obj[key], topLevel: false);
                    }
                }

                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    Mask(item, topLevel: false);
                }

                break;
        }
    }

    private static bool IsSensitive(PropertyInfo property) =>
        property.GetCustomAttribute<SensitiveDataAttribute>() is not null
        || property.GetCustomAttribute<EncryptedAttribute>() is not null;

    /// <summary>名稱含 password / secret / token / apikey / privatekey / connectionstring 等字樣者視為敏感</summary>
    [GeneratedRegex("pass(word|phrase)|secret|token|api[-_]?key|private[-_]?key|connection[-_]?string|credential|vapid|access[-_]?key|account[-_]?key|sas", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveName();
}

public static class SystemSettingCategoryServiceCollectionExtensions
{
    /// <summary>
    /// 把外掛模組的 Option 類別登錄為「唯讀」系統配置類別；所屬模組卸載或停用時，目錄會自動隱藏此類別。
    /// </summary>
    /// <param name="code">類別代碼（kebab-case，全系統唯一）</param>
    /// <param name="ownerModule">所屬模組名稱（如 SGS.Modules.DFM）；null 表示核心配置，永遠可用</param>
    /// <param name="configSection">appsettings 區段路徑</param>
    /// <param name="editEndpoint">模組自有的編輯端點（相對於 /api/v1）；null 表示唯讀</param>
    public static IServiceCollection AddSystemSettingCategory<TOptions>(
        this IServiceCollection services,
        string code,
        string title,
        string? ownerModule,
        string configSection,
        SystemSettingSource source = SystemSettingSource.AppSettings,
        string? editEndpoint = null)
        where TOptions : class
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<ISystemSettingCategoryContributor>(sp => new OptionsSettingCategory<TOptions>(
            sp.GetRequiredService<IOptionsMonitor<TOptions>>(),
            code,
            title,
            ownerModule,
            configSection,
            source,
            editEndpoint));
        return services;
    }
}
