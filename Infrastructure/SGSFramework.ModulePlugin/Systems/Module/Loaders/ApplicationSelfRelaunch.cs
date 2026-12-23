using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;

namespace SGSFramework.ModulePlugin.Systems.Module.Loaders;

/// <summary>
/// 部署模組後由 API 自行啟動新的程序。IIS 會自動拉起應用程式，但 Visual Studio / dotnet run 不會，
/// 故於本程序結束前（連接埠已釋放）以相同的參數與環境變數啟動下一個程序。
/// </summary>
public static class ApplicationSelfRelaunch
{
    // Visual Studio 注入的熱重載 / 瀏覽器連結設定只對原程序有效，帶入新程序會嘗試連回已結束的工作階段
    private static readonly string[] DebugSessionVariables =
    [
        "DOTNET_STARTUP_HOOKS", "DOTNET_MODIFIABLE_ASSEMBLIES", "DOTNET_HOTRELOAD_NAMEDPIPE_NAME",
        "ASPNETCORE_HOSTINGSTARTUPASSEMBLIES", "ASPNETCORE_AUTO_RELOAD_WS_ENDPOINT", "ASPNETCORE_AUTO_RELOAD_WS_KEY"
    ];

    private static volatile bool _requested;

    /// <summary>是否由 IIS / ASP.NET Core Module 託管（由其負責重新啟動，不可自行啟動程序）</summary>
    public static bool IsHostedByIis =>
        Environment.GetEnvironmentVariable("APP_POOL_ID") is { Length: > 0 } ||
        Environment.GetEnvironmentVariable("ASPNETCORE_IIS_PHYSICAL_PATH") is { Length: > 0 };

    /// <summary>要求於主程式結束時啟動新的程序；IIS 託管時不處理</summary>
    public static void Request()
    {
        if (!IsHostedByIis) _requested = true;
    }

    /// <summary>於主程式停止後呼叫：曾要求重新啟動時才啟動新的程序</summary>
    /// <returns>是否已啟動新的程序</returns>
    public static bool StartIfRequested()
    {
        if (!_requested) return false;
        _requested = false;

        var startInfo = CreateStartInfo(Environment.ProcessPath, Environment.GetCommandLineArgs(), Environment.CurrentDirectory);
        if (startInfo is null) return false;

        foreach (var name in DebugSessionVariables) Environment.SetEnvironmentVariable(name, null);

        try
        {
            using var process = Process.Start(startInfo);
            return process is not null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            // 日誌已關閉，僅能輸出至主控台
            Console.Error.WriteLine($"自動重新啟動失敗，請手動啟動 API：{ex.Message}");
            return false;
        }
    }

    /// <param name="processPath">目前程序的執行檔</param>
    /// <param name="commandLine">完整命令列；第一項為主組件</param>
    /// <param name="workingDirectory">工作目錄（appsettings 由此載入，須與原程序相同）</param>
    public static ProcessStartInfo? CreateStartInfo(string? processPath, IReadOnlyList<string> commandLine, string workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        if (string.IsNullOrWhiteSpace(processPath) || commandLine.Count == 0) return null;

        // 以 dotnet xxx.dll 執行時，執行檔是 dotnet，須補上主組件路徑
        bool viaDotnet = string.Equals(System.IO.Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase);

        // UseShellExecute：使用獨立的主控台視窗，原主控台關閉時不受影響；環境變數沿用本程序
        var startInfo = new ProcessStartInfo(processPath) { UseShellExecute = true, WorkingDirectory = workingDirectory };
        foreach (var argument in viaDotnet ? commandLine : commandLine.Skip(1)) startInfo.ArgumentList.Add(argument);
        return startInfo;
    }
}
