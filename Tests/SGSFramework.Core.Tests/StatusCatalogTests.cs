using FluentAssertions;
using SGSFramework.Core.Abstractions.Statuses;
using Xunit;

namespace SGSFramework.Core.Tests;

public class StatusCatalogTests
{
    [Fact]
    public void 稽核指派狀態_含五個成員且依數值排序()
    {
        var dto = StatusCatalog.Find("org.labAudit");

        dto.Should().NotBeNull();
        dto!.Title.Should().Be("稽核指派狀態");
        dto.Items.Select(i => i.Value).Should().Equal("Upcoming", "Active", "Expired", "Revoked", "Suspended");
        dto.Items.Select(i => i.Number).Should().BeInAscendingOrder();
    }

    [Fact]
    public void 成員帶有中文標籤與色調()
    {
        var active = StatusCatalog.Find("org.labAudit")!.Items.Single(i => i.Value == "Active");

        active.Label.Should().Be("稽核中");
        active.Tone.Should().Be(StatusTones.Success);
        active.Description.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void 鍵值不分大小寫()
    {
        StatusCatalog.Find("ORG.LABAUDIT").Should().NotBeNull();
        StatusCatalog.Find("not.exists").Should().BeNull();
    }

    [Fact]
    public void 核心狀態列舉皆已納入目錄()
    {
        var keys = StatusCatalog.GetAll().Select(d => d.Key).ToList();

        keys.Should().Contain(["core.user", "core.role", "core.validity", "core.healthProbe", "core.systemAccount"]);
        keys.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void 所有成員都有標籤_沒有標籤的退回成員名稱不算合格()
    {
        foreach (var dto in StatusCatalog.GetAll())
        {
            dto.Items.Should().NotBeEmpty(dto.Key);
            foreach (var item in dto.Items)
            {
                item.Label.Should().NotBe(item.Value, $"{dto.Key}.{item.Value} 應有 [Display(Name)] 中文標籤");
            }
        }
    }
}
