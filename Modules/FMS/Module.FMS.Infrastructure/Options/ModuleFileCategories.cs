using Microsoft.Extensions.Options;
using SGSFramework.Core.FileManagement;

namespace SGS.Modules.FMS.Infrastructure.Options;

/// <summary>模組擁有的分類（唯讀資訊，供配置頁顯示）</summary>
public sealed record ModuleCategoryInfo(string Code, string ModuleName, FileCategoryOptions Settings);

/// <summary>
/// 彙整各外掛模組以 <see cref="IFileCategoryContributor"/> 宣告的分類，並在組態繫結後補入選項（appsettings 已有同代碼者保留，視為維運覆寫）。
/// 模組擁有的分類不納入資料庫自訂配置，因此「檔案管理配置」頁只維護 FMS 自己的分類（General、Image 等）。
/// </summary>
public sealed class ModuleFileCategories(IEnumerable<IFileCategoryContributor> contributors) : IConfigureOptions<FileManagementOptions>
{
    private readonly Lazy<IReadOnlyList<ModuleCategoryInfo>> _all = new(() => Collect(contributors));

    public IReadOnlyList<ModuleCategoryInfo> All => _all.Value;

    /// <summary>模組擁有的分類代碼（不分大小寫）</summary>
    public IReadOnlySet<string> Codes => _codes ??= new HashSet<string>(All.Select(x => x.Code), StringComparer.OrdinalIgnoreCase);

    private IReadOnlySet<string>? _codes;

    public void Configure(FileManagementOptions options)
    {
        foreach (var info in All)
        {
            options.Categories.TryAdd(info.Code, info.Settings);
        }
    }

    private static List<ModuleCategoryInfo> Collect(IEnumerable<IFileCategoryContributor> contributors)
    {
        var result = new List<ModuleCategoryInfo>();
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var contributor in contributors)
        {
            foreach (var d in contributor.GetCategories())
            {
                if (seen.TryGetValue(d.Code, out var owner))
                    throw new InvalidOperationException($"檔案分類 {d.Code} 同時由模組 {owner} 與 {contributor.ModuleName} 宣告，分類代碼必須唯一。");

                seen[d.Code] = contributor.ModuleName;
                result.Add(new ModuleCategoryInfo(d.Code, contributor.ModuleName, new FileCategoryOptions
                {
                    Target = d.Target,
                    Container = d.Container,
                    AllowedExtensions = d.AllowedExtensions,
                    MaxFileSizeBytes = d.MaxFileSizeBytes,
                    AllowGenericApi = d.AllowGenericApi,
                    Encrypt = d.Encrypt,
                    ViewOnly = d.ViewOnly,
                    CacheMaxAgeSeconds = d.CacheMaxAgeSeconds
                }));
            }
        }

        return result;
    }
}
