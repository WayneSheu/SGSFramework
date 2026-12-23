using FluentAssertions;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.Entities.Controller;
using SGSFramework.Core.Abstractions.Menus;
using Xunit;

namespace SGSFramework.Identity.Tests;

/// <summary>選單管理不應列出已卸載模組殘留的節點</summary>
public sealed class UninstalledModuleMenuTests
{
    private const string Installed = "SGS.Modules.LOG";
    private const string Uninstalled = "SGS.Modules.WFL";

    private static readonly HashSet<string> InstalledModules =
        new(StringComparer.OrdinalIgnoreCase) { "SGSFramework.System", Installed };

    private static MenuItemDto Node(string title, MenuType type, string module, params MenuItemDto[] children) =>
        new() { Id = Guid.NewGuid(), Key = title, Title = title, Type = type, ModuleName = module, Children = [.. children] };

    private static List<string> Titles(IEnumerable<MenuItemDto> nodes) =>
        nodes.SelectMany(n => Titles(n.Children).Prepend(n.Title)).ToList();

    [Fact]
    public void 隱藏已卸載模組的區塊與群組_以及因此清空的領域標題()
    {
        var tree = new[]
        {
            Node("資訊", MenuType.Label, "System",
                Node("日誌", MenuType.Section, Installed, Node("日誌頁", MenuType.Page, Installed)),
                Node("流程", MenuType.Section, Uninstalled, Node("流程群組", MenuType.Group, Uninstalled))),
            Node("實驗室", MenuType.Label, "System", Node("組織", MenuType.Section, "SGS.Modules.ORG"))
        };

        Titles(MenuTreeFilter.KeepInstalled(tree, InstalledModules)).Should().Equal("資訊", "日誌", "日誌頁");
    }

    [Fact]
    public void 已卸載區塊下仍有可見節點時保留上層()
    {
        var tree = new[] { Node("流程", MenuType.Section, Uninstalled, Node("日誌頁", MenuType.Page, Installed), Node("流程頁", MenuType.Page, Uninstalled)) };

        Titles(MenuTreeFilter.KeepInstalled(tree, InstalledModules)).Should().Equal("流程", "日誌頁");
    }

    [Fact]
    public void 管理者新增的空區塊與自訂模組名稱不受影響()
    {
        var tree = new[] { Node("空區塊", MenuType.Section, "System"), Node("自訂", MenuType.Page, "MyModule") };

        Titles(MenuTreeFilter.KeepInstalled(tree, InstalledModules)).Should().Equal("空區塊", "自訂");
    }
}
