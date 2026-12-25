using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace SGS.Modules.DFM.Tests;

/// <summary>
/// 路由範本防呆：控制器根路由已有 <c>api/v{version:apiVersion}</c>，動作路由或查詢參數若再用 <c>version</c> 當名稱，
/// API 會在啟動時以 "route parameter name 'version' appears more than one time" 失敗。
/// 測試專案不引用控制器專案，因此直接掃描原始碼。
/// </summary>
public sealed partial class DfmRouteSafetyTests
{
    private static string ControllersDir([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "Modules", "DFM", "Module.DFM", "Controllers"));

    // 動作路由字串（HttpGet/HttpPost/... 與 Route）中的 {name} 或 {name:constraint}
    [GeneratedRegex(@"\[(?:Http(?:Get|Post|Put|Delete|Patch)|Route)\(""(?<template>[^""]*)""")]
    private static partial Regex RouteAttribute();

    [GeneratedRegex(@"\{(?<name>[A-Za-z_]\w*)(?::[^}]*)?\}")]
    private static partial Regex Parameter();

    [Fact]
    public void No_Route_Template_Repeats_A_Parameter_Name_Including_The_Api_Version()
    {
        var files = Directory.GetFiles(ControllersDir(), "*.cs", SearchOption.AllDirectories);
        files.Should().NotBeEmpty("應能掃描到 DFM 控制器原始碼");

        var problems = new List<string>();
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            var classRoute = Regex.Match(text, "\\[Route\\(\"(?<t>[^\"]*)\"\\)\\]").Groups["t"].Value;
            var classParams = Parameter().Matches(classRoute).Select(m => m.Groups["name"].Value).ToList();

            foreach (Match attr in RouteAttribute().Matches(text))
            {
                var template = attr.Groups["template"].Value;
                if (template == classRoute) continue; // 類別層級 Route 本身
                var names = Parameter().Matches(template).Select(m => m.Groups["name"].Value);
                foreach (var name in names.Where(n => classParams.Contains(n, StringComparer.OrdinalIgnoreCase)))
                    problems.Add($"{Path.GetFileName(file)}：路由 \"{template}\" 的參數 {{{name}}} 與類別路由重複");
                foreach (var dup in names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                    problems.Add($"{Path.GetFileName(file)}：路由 \"{template}\" 的參數 {{{dup.Key}}} 出現多次");
            }
        }

        problems.Should().BeEmpty();
    }
}
