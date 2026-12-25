using FluentAssertions;
using SGS.Modules.ORG.Application.Reports.Dtos;
using SGS.Modules.ORG.Application.Reports.Samples;
using SGS.Modules.ORG.Application.Services;
using Xunit;

namespace SGS.Modules.ORG.Tests;

public class MELaboratorySampleDataTests
{
    [Fact]
    public void No_Filter_Returns_All_Laboratories_With_Category_And_Manager()
    {
        var all = MELaboratorySampleData.FilterLaboratories(new LaboratoryQueryRequest());

        all.Should().HaveCountGreaterThan(5);
        all.Should().OnlyContain(l => l.Category != "" && l.Manager != "" && l.Location != "");
        MELaboratorySampleData.FilterLaboratories(null).Should().HaveCount(all.Count);
    }

    [Theory]
    [InlineData("me", "ME")]
    [InlineData("SL", "SL")]
    public void Category_Filter_Is_Case_Insensitive(string input, string expected) =>
        MELaboratorySampleData.FilterLaboratories(new LaboratoryQueryRequest { Category = input })
            .Should().NotBeEmpty().And.OnlyContain(l => l.Category == expected);

    [Fact]
    public void Status_Filter_Separates_Active_And_Inactive()
    {
        var active = MELaboratorySampleData.FilterLaboratories(new LaboratoryQueryRequest { Status = "active" });
        var inactive = MELaboratorySampleData.FilterLaboratories(new LaboratoryQueryRequest { Status = "Inactive" });

        active.Should().NotBeEmpty().And.OnlyContain(l => l.Status == "Active");
        inactive.Should().NotBeEmpty().And.OnlyContain(l => l.Status == "Inactive");
        (active.Count + inactive.Count).Should().Be(MELaboratorySampleData.Laboratories.Count);
    }

    [Theory]
    [InlineData("高雄")]      // 位置與名稱
    [InlineData("林志明")]    // 負責人
    [InlineData("me-wg01")]   // 代碼，不分大小寫
    public void Keyword_Matches_Code_Name_Location_And_Manager(string keyword) =>
        MELaboratorySampleData.FilterLaboratories(new LaboratoryQueryRequest { Keyword = keyword }).Should().NotBeEmpty();

    [Fact]
    public void Combined_Filters_Narrow_And_Unknown_Keyword_Returns_Empty()
    {
        MELaboratorySampleData.FilterLaboratories(new LaboratoryQueryRequest { Category = "ME", Status = "Active", Keyword = "高雄" })
            .Should().OnlyContain(l => l.Category == "ME" && l.Status == "Active" && (l.LabName.Contains("高雄") || l.Location.Contains("高雄")));
        MELaboratorySampleData.FilterLaboratories(new LaboratoryQueryRequest { Keyword = "不存在的關鍵字" }).Should().BeEmpty();
    }

    [Theory]
    [InlineData("ENV-2026-0012")]
    [InlineData("env-2026-0012")]
    [InlineData("  CFP-2026-0003  ")]
    public void FindReport_Is_Case_Insensitive_And_Trims(string reportNo) =>
        MELaboratorySampleData.FindReport(reportNo).Should().NotBeNull();

    [Theory]
    [InlineData("NOPE-1")]
    [InlineData("")]
    [InlineData(null)]
    public void FindReport_Returns_Null_For_Unknown_Or_Blank(string? reportNo) =>
        MELaboratorySampleData.FindReport(reportNo).Should().BeNull();

    [Fact]
    public void Sample_Reports_Include_Published_And_NonPublished_For_Download_Rules() =>
        MELaboratorySampleData.Reports.Select(r => r.Status).Distinct()
            .Should().Contain(["Published", "Draft", "Reviewing"]);

    [Fact]
    public void Sample_Contains_A_Long_Name_For_Layout_Testing() =>
        MELaboratorySampleData.Laboratories.Should().Contain(l => l.LabName.Length > 20);

    [Theory]
    [InlineData("ENV")]
    [InlineData("iso14064")]
    [InlineData("Carbon")]
    public void Reports_By_Category_Are_Case_Insensitive_And_Sorted_By_Date_Desc(string category)
    {
        var items = MELaboratorySampleData.ReportsByCategory(category);

        items.Should().NotBeEmpty();
        items.Should().OnlyContain(r => string.Equals(r.CategoryCode, category, StringComparison.OrdinalIgnoreCase));
        items.Select(r => r.ReportDate).Should().BeInDescendingOrder();
    }

    [Theory]
    [InlineData("FOOD")]
    [InlineData("")]
    [InlineData(null)]
    public void Unknown_Or_Blank_Category_Returns_Empty(string? category) =>
        MELaboratorySampleData.ReportsByCategory(category).Should().BeEmpty();

    [Fact]
    public void Every_Report_Category_Has_Samples_In_All_Three_Statuses_Or_At_Least_Two()
    {
        foreach (var (code, _) in MELaboratorySampleData.ReportCategories)
        {
            MELaboratorySampleData.ReportsByCategory(code).Select(r => r.Status).Distinct().Count().Should().BeGreaterThanOrEqualTo(2, code);
        }

        MELaboratorySampleData.Reports.Select(r => r.ReportNo).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Service_Uses_The_Same_Filter_For_Search_And_Pdf_Data()
    {
        var service = new LaboratoryQueryService();
        var request = new LaboratoryQueryRequest { Category = "ME", Status = "Active" };

        var search = await service.SearchLaboratoriesAsync(request);
        var report = await service.GetReportDataAsync("tester", "lab", request);

        report.Details.Select(d => d.LabCode).Should().Equal(search.Select(d => d.LabCode));
        report.OperatorName.Should().Be("tester");
        (await service.GetReportsByCategoryAsync("ENV")).Should().NotBeEmpty();
    }
}
