using FluentAssertions;
using SGS.Modules.ORG.Application.Reports.Dtos;
using SGS.Modules.ORG.Application.Reports.Generators;
using SGS.Modules.ORG.Application.Reports.Samples;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace SGS.Modules.ORG.Tests;

/// <summary>
/// 報表 PDF 檔案大小：微軟正黑體（TTC）會整檔嵌入（單份 PDF 十幾 MB），Noto Sans TC 會被子集化（數十 KB）。
/// 報表引擎預設字型必須優先使用 Noto Sans TC；主機未安裝該字型時退回正黑體，此時略過大小檢查。
/// </summary>
public class LaboratoryListPdfSizeTests(ITestOutputHelper output)
{
    private static bool HasFont(string family)
    {
        using var typeface = SKTypeface.FromFamilyName(family);
        return typeface is not null && typeface.FamilyName.Equals(family, StringComparison.OrdinalIgnoreCase);
    }

    private static byte[] GeneratePdf()
    {
        var data = new LaboratoryListReportDto
        {
            OperatorName = "tester",
            QueryDate = "2026-12-07 10:00",
            Details = MELaboratorySampleData.Laboratories
        };
        var generator = new LaboratoryListReportGenerator(data.Details);
        generator.SetReportData(data);
        return generator.GeneratePdf();
    }

    [Fact]
    public void Lab_List_Pdf_Is_Valid_And_Reports_Size()
    {
        var pdf = GeneratePdf();

        output.WriteLine($"NotoSansTC installed: {HasFont("Noto Sans TC")}; JhengHei installed: {HasFont("Microsoft JhengHei")}; PDF size: {pdf.Length / 1024.0 / 1024.0:F2} MB");
        pdf.Should().NotBeEmpty();
        System.Text.Encoding.ASCII.GetString(pdf, 0, 5).Should().Be("%PDF-");
    }

    [Fact]
    public void Single_Report_Pdf_Is_Valid_And_Small_When_Noto_Sans_Tc_Is_Installed()
    {
        var report = MELaboratorySampleData.FindReport("ENV-2026-0012")!;
        var pdf = SGS.Modules.ORG.Application.Reports.Generators.MeReportPdfGenerator.Generate(report, "tester", "2026-12-07 11:00");

        output.WriteLine($"Single report PDF size: {pdf.Length / 1024.0:F0} KB");
        System.Text.Encoding.ASCII.GetString(pdf, 0, 5).Should().Be("%PDF-");
        if (HasFont("Noto Sans TC"))
        {
            pdf.Length.Should().BeLessThan(2 * 1024 * 1024);
        }
    }

    [Fact]
    public void Lab_List_Pdf_Is_Small_When_Noto_Sans_Tc_Is_Installed()
    {
        if (!HasFont("Noto Sans TC"))
        {
            output.WriteLine("此主機未安裝 Noto Sans TC，略過大小檢查。");
            return;
        }

        var pdf = GeneratePdf();
        output.WriteLine($"PDF size: {pdf.Length / 1024.0 / 1024.0:F2} MB");
        pdf.Length.Should().BeLessThan(2 * 1024 * 1024, "字型應被子集化，8 列清單的 PDF 不該是數十 MB");
    }
}
