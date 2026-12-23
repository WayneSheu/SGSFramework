using SGSFramework.AuthTokenBucket.Controllers.V1.DTOs.PermissionTree;

namespace SGSFramework.AuthTokenBucket.Services;

/// <summary>
/// 權限樹的模組可見性過濾：只保留已安裝模組的功能。
/// 以「模組是否安裝」而非「是否有對應的系統功能列」判斷，因為類別層級的讀取權限本來就沒有功能列。
/// </summary>
public static class PermissionTreeFilter
{
    /// <summary>
    /// 移除未安裝模組的功能，以及因此不再有任何功能的節點。
    /// 選單檢視的節點可含多個模組的功能，故逐功能以其實際模組判斷；來源為共用快取物件，一律不改動原物件。
    /// </summary>
    public static List<PermissionModuleDto> KeepInstalled(IEnumerable<PermissionModuleDto> tree, IReadOnlySet<string> installedModules)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(installedModules);

        var result = new List<PermissionModuleDto>();
        foreach (var module in tree)
        {
            var functions = module.Functions
                .Where(f => installedModules.Contains(string.IsNullOrEmpty(f.ModuleName) ? module.ModuleName : f.ModuleName))
                .ToList();
            if (functions.Count == 0) continue;

            result.Add(functions.Count == module.Functions.Count
                ? module
                : new PermissionModuleDto
                {
                    ModuleName = module.ModuleName,
                    ModuleTitle = module.ModuleTitle,
                    SectionTitle = module.SectionTitle,
                    MenuItemCount = module.MenuItemCount,
                    Description = module.Description,
                    IsModuleActive = module.IsModuleActive,
                    Functions = functions
                });
        }

        return result;
    }
}
