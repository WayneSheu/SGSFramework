using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Reflection;

namespace SGSFramework.Core.Abstractions.Statuses;

/// <summary>狀態成員</summary>
/// <param name="Value">狀態代碼（成員名稱，亦為 API 傳遞值）</param>
/// <param name="Number">列舉底層數值</param>
/// <param name="Label">顯示名稱（取自 [Display(Name)]，未標記時為成員名稱）</param>
/// <param name="Description">說明（取自 [Display(Description)]）；未標記為 null</param>
/// <param name="Tone">UI 色調：neutral / info / success / warning / danger</param>
public sealed record StatusItemDto(string Value, long Number, string Label, string? Description, string Tone);

/// <summary>狀態類別</summary>
/// <param name="Key">目錄鍵值（全域唯一）</param>
/// <param name="Title">類別顯示名稱</param>
/// <param name="Description">補充說明；沒有為 null</param>
/// <param name="Module">所屬組件簡稱（例如 PMS、ORG；核心為 Core），僅供分類</param>
/// <param name="Items">成員清單（依列舉數值排序）</param>
public sealed record StatusEnumDto(string Key, string Title, string? Description, string Module, IReadOnlyList<StatusItemDto> Items);

/// <summary>
/// 狀態目錄：掃描已載入組件中標記 <see cref="StatusEnumAttribute"/> 的列舉，提供統一的狀態清單。
/// 外掛模組載入 / 卸載後組件數量會變，因此以「符合條件的已載入組件數」作為快取失效依據。
/// </summary>
public static class StatusCatalog
{
    private static readonly string AttributeFullName = typeof(StatusEnumAttribute).FullName!;
    private static readonly string ToneFullName = typeof(StatusToneAttribute).FullName!;

    private static readonly object Gate = new();
    private static int _cachedAssemblyCount = -1;
    private static IReadOnlyList<StatusEnumDto> _cache = [];

    /// <summary>取得所有狀態類別（依 Key 排序）</summary>
    public static IReadOnlyList<StatusEnumDto> GetAll()
    {
        var assemblies = AppDomain.CurrentDomain.GetAssemblies().Where(IsCandidate).ToArray();

        lock (Gate)
        {
            if (assemblies.Length == _cachedAssemblyCount) return _cache;

            var byKey = new Dictionary<string, StatusEnumDto>(StringComparer.OrdinalIgnoreCase);
            foreach (var type in assemblies.SelectMany(SafeGetEnumTypes))
            {
                var dto = TryBuild(type);
                // 同一鍵值只留第一份（外掛 ALC 內可能有重複載入的型別）
                if (dto is not null) byKey.TryAdd(dto.Key, dto);
            }

            _cache = byKey.Values.OrderBy(d => d.Key, StringComparer.OrdinalIgnoreCase).ToList();
            _cachedAssemblyCount = assemblies.Length;
            return _cache;
        }
    }

    /// <summary>以鍵值取得單一狀態類別（不分大小寫）；找不到為 null</summary>
    public static StatusEnumDto? Find(string key) =>
        GetAll().FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase));

    private static bool IsCandidate(Assembly assembly)
    {
        if (assembly.IsDynamic) return false;
        var name = assembly.GetName().Name;
        return name is not null && (name.StartsWith("SGS", StringComparison.Ordinal) || name.StartsWith("PhysLIMS", StringComparison.Ordinal));
    }

    private static IEnumerable<Type> SafeGetEnumTypes(Assembly assembly)
    {
        Type?[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types;
        }
        catch (Exception)
        {
            yield break;
        }

        foreach (var type in types)
        {
            if (type is { IsEnum: true }) yield return type;
        }
    }

    private static StatusEnumDto? TryBuild(Type enumType)
    {
        // 以型別全名比對屬性：外掛 ALC 若載入了自己的 Core 副本，型別身分不同但名稱相同
        var data = enumType.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType.FullName == AttributeFullName);
        if (data is null || data.ConstructorArguments.Count < 2) return null;

        var key = data.ConstructorArguments[0].Value as string;
        var title = data.ConstructorArguments[1].Value as string;
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(title)) return null;

        var description = data.NamedArguments.FirstOrDefault(n => n.MemberName == nameof(StatusEnumAttribute.Description)).TypedValue.Value as string;

        var items = new List<StatusItemDto>();
        foreach (var field in enumType.GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var number = Convert.ToInt64(field.GetRawConstantValue(), System.Globalization.CultureInfo.InvariantCulture);
            var display = field.GetCustomAttribute<DisplayAttribute>();
            var tone = field.GetCustomAttributesData()
                .FirstOrDefault(a => a.AttributeType.FullName == ToneFullName)?
                .ConstructorArguments.FirstOrDefault().Value as string;

            items.Add(new StatusItemDto(field.Name, number, display?.GetName() ?? field.Name, display?.GetDescription(), tone ?? StatusTones.Neutral));
        }

        var module = enumType.Assembly.GetName().Name ?? string.Empty;
        return new StatusEnumDto(key, title, description, ModuleName(module), items.OrderBy(i => i.Number).ToList());
    }

    /// <summary>SGS.Modules.PMS.Infrastructure → PMS；SGSFramework.Core → Core；其他取最後一段</summary>
    private static string ModuleName(string assemblyName)
    {
        var parts = assemblyName.Split('.');
        var modulesIndex = Array.IndexOf(parts, "Modules");
        if (modulesIndex >= 0 && modulesIndex + 1 < parts.Length) return parts[modulesIndex + 1];
        return parts.Length > 1 ? parts[1].Replace("SGSFramework", "Core", StringComparison.Ordinal) : assemblyName;
    }
}
