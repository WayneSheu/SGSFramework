namespace SGSFramework.ModulePlugin.Systems.Module.Loaders;

/// <summary>
/// plugins 目錄內的「已卸載」標記檔（{模組組件名稱}.uninstalled）。
/// 供建置流程（Directory.Build.targets）判斷不再把已卸載的模組複製回 plugins；載入器只掃描 *.dll，不受影響。
/// </summary>
public static class ModuleUninstallMarker
{
    public const string Extension = ".uninstalled";

    public static void Mark(string pluginsDirectory, string assemblyName) =>
        File.WriteAllText(PathOf(pluginsDirectory, assemblyName), string.Empty);

    /// <summary>模組重新部署或已被載入時清除；標記不存在時不動作</summary>
    public static void Clear(string pluginsDirectory, string assemblyName) =>
        File.Delete(PathOf(pluginsDirectory, assemblyName));

    private static string PathOf(string pluginsDirectory, string assemblyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyName);

        // 防止路徑穿越：組件名稱不可含目錄成分
        if (!string.Equals(Path.GetFileName(assemblyName), assemblyName, StringComparison.Ordinal))
        {
            throw new ArgumentException("組件名稱不可包含目錄。", nameof(assemblyName));
        }

        return Path.Combine(pluginsDirectory, assemblyName + Extension);
    }
}
