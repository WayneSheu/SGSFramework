using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using MiniExcelLibs;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Application.Services;
using SGS.Modules.DFM.Infrastructure.Dbcontexts;
using SGSFramework.Core.Errors;
using Xunit;

namespace SGS.Modules.DFM.Tests;

/// <summary>M5：Excel 報告版型（上傳檢查、佔位符比對、填值、權限與稽核）。</summary>
public sealed partial class DfmSecurityHardeningTests
{
    private static readonly DfmActor Reporter = new("u-report-admin", "reporter", new HashSet<string>(), CanReadAllSubmissions: true);

    /// <summary>
    /// 建立範本（以 ClosedXML 製作，涵蓋報告常見版面）：A1:B1 合併的標題、欄寬、粗體底色、明細列、公式合計與圖片（LOGO）。
    /// </summary>
    private static byte[] MakeTemplate(params (string A, string B)[] extraRows)
    {
        using var wb = new ClosedXML.Excel.XLWorkbook();
        var ws = wb.AddWorksheet("報告");
        ws.Column(1).Width = 32;
        ws.Column(2).Width = 14;
        ws.Cell("A1").Value = "{{_formName}}";
        ws.Range("A1:B1").Merge().Style.Font.SetBold().Fill.SetBackgroundColor(ClosedXML.Excel.XLColor.LightBlue);
        ws.Cell("A2").Value = "單號";
        ws.Cell("B2").Value = "{{_documentNo}}";
        ws.Cell("A3").Value = "主旨";
        ws.Cell("B3").Value = "{{title}}";
        ws.Cell("A4").Value = "品名";
        ws.Cell("B4").Value = "數量";
        ws.Range("A4:B4").Style.Font.SetBold();
        ws.Cell("A5").Value = "{{items.name}}";
        ws.Cell("B5").Value = "{{items.qty}}";
        ws.Cell("B5").Style.NumberFormat.Format = "#,##0.00";
        ws.Range("A5:B5").Style.Border.OutsideBorder = ClosedXML.Excel.XLBorderStyleValues.Thin;
        ws.Cell("A6").Value = "填寫人";
        ws.Cell("B6").Value = "{{_owner}}";
        ws.Cell("A7").Value = "合計";
        ws.Cell("B7").FormulaA1 = "SUM(B5:B5)";
        var row = 8;
        foreach (var (a, b) in extraRows) { ws.Cell(row, 1).Value = a; ws.Cell(row, 2).Value = b; row++; }
        ws.PageSetup.PageOrientation = ClosedXML.Excel.XLPageOrientation.Landscape;
        ws.AddPicture(new MemoryStream(DfmFileAndExportTests.TinyPng)).MoveTo(ws.Cell("D1"));

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static byte[] ZipWith(string extraEntry)
    {
        var good = MakeTemplate();
        using var input = new MemoryStream(good);
        using var output = new MemoryStream();
        using (var src = new ZipArchive(input, ZipArchiveMode.Read))
        using (var dst = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var e in src.Entries)
            {
                using var rs = e.Open();
                using var ws = dst.CreateEntry(e.FullName).Open();
                rs.CopyTo(ws);
            }
            using var extra = dst.CreateEntry(extraEntry).Open();
            extra.Write([1, 2, 3]);
        }
        return output.ToArray();
    }

    private async Task<(Guid FormId, Guid SubmissionId)> ReportFormWithSubmissionAsync(string code, bool submit = true, bool withSignature = false)
    {
        var catalog = Get<FormCatalogService>();
        var form = (await catalog.CreateAsync(new CreateFormRequest { Code = code, Name = "請購單" }, Designer, default)).Value;
        var draft = (await catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = RichBuilder() }, Designer, default)).Value;
        await catalog.SubmitVersionAsync(draft.Summary.Id, new SubmitVersionRequest(null), Designer, default);
        await catalog.ApproveAsync(draft.Summary.Id, new ReviewRequest("ok"), Approver, default);

        string? signatureId = null;
        if (withSignature)
            signatureId = (await Get<DfmFileService>().UploadAsync("signature", new MemoryStream(DfmFileAndExportTests.TinyPng), "sig.png", Alice, default)).Value.FileId.ToString();

        var created = await Get<SubmissionService>().CreateAsync(new SaveSubmissionRequest
        {
            FormVersionId = draft.Summary.Id,
            Data = new JsonObject
            {
                ["title"] = "辦公用品",
                ["date"] = "2026-12-01",
                ["type"] = "u",
                ["reason"] = "補充庫存",
                ["items"] = new JsonArray(
                    new JsonObject { ["name"] = "=cmd|' /C calc'!A0", ["qty"] = 3 },
                    new JsonObject { ["name"] = "原子筆", ["qty"] = 2.5 }),
                ["docs"] = new JsonArray(),
                ["sign"] = signatureId,
            },
        }, submit, Alice, default);
        created.IsSuccess.Should().BeTrue(string.Join(";", created.IsSuccess ? [] : [created.Error.Message]));
        return (form.Id, created.Value.Id);
    }

    private static List<IDictionary<string, object?>> ReadRows(byte[] xlsx)
    {
        using var ms = new MemoryStream(xlsx);
        return [.. ms.Query(useHeaderRow: false).Cast<IDictionary<string, object?>>()];
    }

    [Fact]
    public async Task Report_Fills_Template_Rows_Numbers_And_Keeps_Layout()
    {
        var (formId, subId) = await ReportFormWithSubmissionAsync("REPORT_OK");
        var reports = Get<ReportTemplateService>();
        var uploaded = await reports.UploadAsync(formId, "標準版", "std.xlsx", MakeTemplate(("未知", "{{nope}}")), Reporter, default);
        uploaded.IsSuccess.Should().BeTrue();
        uploaded.Value.IsDefault.Should().BeTrue("第一個版型自動成為預設");
        uploaded.Value.Placeholders.Should().Contain(["title", "items.name", "_documentNo"]);
        uploaded.Value.Warnings.Should().ContainSingle().Which.Should().Contain("nope");

        var report = await Get<SubmissionExportService>().ReportAsync(subId, null, Alice, default);
        report.IsSuccess.Should().BeTrue();
        report.Value.FileName.Should().EndWith("_report.xlsx");
        ShouldHaveLogged(DfmAuditActions.ExportReport, "u-alice");

        var rows = ReadRows(report.Value.Content);
        rows[0]["A"].Should().Be("請購單");
        rows[1]["B"].Should().NotBeNull();
        rows[2]["B"].Should().Be("辦公用品");
        // 明細列依筆數複製；數值保持數字
        Convert.ToDouble(rows[4]["B"]).Should().Be(3);
        rows[5]["A"].Should().Be("原子筆");
        Convert.ToDouble(rows[5]["B"]).Should().Be(2.5);
        rows[6]["A"].Should().Be("填寫人");
        rows[6]["B"].Should().Be("alice");
        rows[7]["A"].Should().Be("合計");

        // 版面保留：合併儲存格、欄寬、列印方向、圖片（LOGO）、公式、數字格式
        using var wb = new ClosedXML.Excel.XLWorkbook(new MemoryStream(report.Value.Content));
        var ws = wb.Worksheet(1);
        ws.MergedRanges.Select(m => m.RangeAddress.ToString()).Should().Contain("A1:B1");
        ws.Column(1).Width.Should().BeApproximately(32, 1);
        ws.PageSetup.PageOrientation.Should().Be(ClosedXML.Excel.XLPageOrientation.Landscape);
        ws.Pictures.Count.Should().Be(1);
        // 公式注入：以 = 開頭的填寫內容必須是純文字儲存格（不可成為公式）
        ws.Cell("A5").HasFormula.Should().BeFalse();
        ws.Cell("A5").DataType.Should().Be(ClosedXML.Excel.XLDataType.Text);
        ws.Cell("B8").HasFormula.Should().BeTrue("合計列因明細多一列而下移");
        ws.Cell("B5").Style.NumberFormat.Format.Should().Be("#,##0.00");
        ws.Cell("B6").Style.NumberFormat.Format.Should().Be("#,##0.00", "複製出的明細列沿用範本樣式");
        ws.Cell("A6").Style.Border.TopBorder.Should().Be(ClosedXML.Excel.XLBorderStyleValues.Thin);
        // 找不到對應欄位的佔位符不會殘留在報告上
        wb.Worksheets.SelectMany(w => w.CellsUsed()).Select(c => c.GetString()).Should().NotContain(t => t.Contains("{{"));

        var dump = Environment.GetEnvironmentVariable("DFM_DUMP_DIR");
        if (!string.IsNullOrEmpty(dump)) File.WriteAllBytes(Path.Combine(dump, "report.xlsx"), report.Value.Content);
    }

    [Fact]
    public async Task Upload_Rejects_Unsafe_Or_Invalid_Templates()
    {
        var (formId, _) = await ReportFormWithSubmissionAsync("REPORT_BAD");
        var reports = Get<ReportTemplateService>();

        (await reports.UploadAsync(formId, null, "x.xlsm", MakeTemplate(), Reporter, default)).Error.Code.Should().Be("DFM.REPORT_TEMPLATE_INVALID");
        (await reports.UploadAsync(formId, null, "x.xlsx", Encoding.UTF8.GetBytes("not a zip at all"), Reporter, default)).Error.Code.Should().Be("DFM.REPORT_TEMPLATE_INVALID");
        (await reports.UploadAsync(formId, null, "x.xlsx", [], Reporter, default)).IsFailure.Should().BeTrue();
        (await reports.UploadAsync(formId, null, "x.xlsx", ZipWith("xl/vbaProject.bin"), Reporter, default)).Error.Message.Should().Contain("巨集");
        (await reports.UploadAsync(formId, null, "x.xlsx", ZipWith("xl/externalLinks/externalLink1.xml"), Reporter, default)).IsFailure.Should().BeTrue();
        (await reports.UploadAsync(formId, null, "x.xlsx", new byte[ReportTemplateRenderer.MaxTemplateBytes + 1], Reporter, default)).IsFailure.Should().BeTrue();
        (await reports.UploadAsync(Guid.NewGuid(), null, "x.xlsx", MakeTemplate(), Reporter, default)).Error.Type.Should().Be(ErrorType.NotFound);
        (await Get<DFMDbContext>().ReportTemplates.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Template_Selection_Default_Disabled_And_Visibility_Rules()
    {
        var (formId, subId) = await ReportFormWithSubmissionAsync("REPORT_SEL");
        var (_, draftId) = await ReportFormWithSubmissionAsync("REPORT_DRAFT", submit: false);
        var reports = Get<ReportTemplateService>();
        var exports = Get<SubmissionExportService>();

        // 尚無版型
        (await exports.ReportAsync(subId, null, Alice, default)).Error.Code.Should().Be("DFM.REPORT_TEMPLATE_NONE");

        var a = (await reports.UploadAsync(formId, "A 版", "a.xlsx", MakeTemplate(), Reporter, default)).Value;
        var b = (await reports.UploadAsync(formId, "B 版", "b.xlsx", MakeTemplate(), Reporter, default)).Value;
        (await reports.UploadAsync(formId, "A 版", "dup.xlsx", MakeTemplate(), Reporter, default)).Error.Code.Should().Be("DFM.REPORT_TEMPLATE_DUPLICATE");
        a.IsDefault.Should().BeTrue();
        b.IsDefault.Should().BeFalse();

        // 改預設：舊預設自動取消，同表單只會有一個預設
        (await reports.UpdateAsync(b.Id, new ReportTemplateUpdateRequest(null, null, true), Reporter, default)).Value.IsDefault.Should().BeTrue();
        (await reports.ListAsync(formId, true, default)).Value.Count(t => t.IsDefault).Should().Be(1);

        // 停用的版型不能匯出、不能設預設
        (await reports.UpdateAsync(a.Id, new ReportTemplateUpdateRequest(null, false, null), Reporter, default)).IsSuccess.Should().BeTrue();
        (await exports.ReportAsync(subId, a.Id, Alice, default)).Error.Code.Should().Be("DFM.REPORT_TEMPLATE_DISABLED");
        (await reports.UpdateAsync(a.Id, new ReportTemplateUpdateRequest(null, null, true), Reporter, default)).IsFailure.Should().BeTrue();
        (await exports.ReportAsync(subId, b.Id, Alice, default)).IsSuccess.Should().BeTrue();

        // 版型不屬於該表單 → NotFound（不可借他表單的版型）
        var (otherForm, _) = await ReportFormWithSubmissionAsync("REPORT_OTHER");
        var foreign = (await reports.UploadAsync(otherForm, "別的表單", "f.xlsx", MakeTemplate(), Reporter, default)).Value;
        (await exports.ReportAsync(subId, foreign.Id, Alice, default)).Error.Type.Should().Be(ErrorType.NotFound);

        // 他人紀錄不可見（404）；草稿不能出報告
        (await exports.ReportAsync(subId, null, Bob, default)).IsFailure.Should().BeTrue();
        (await exports.ReportAsync(draftId, b.Id, Alice, default)).Error.Code.Should().NotBe(string.Empty);

        // 可用清單：只含啟用中者，預設在前
        var available = await reports.AvailableAsync(formId, default);
        available.Select(x => x.Id).Should().Equal(b.Id);
        available[0].IsDefault.Should().BeTrue();

        // 刪除版型
        (await reports.DeleteAsync(b.Id, Reporter, default)).IsSuccess.Should().BeTrue();
        (await reports.DeleteAsync(b.Id, Reporter, default)).Error.Type.Should().Be(ErrorType.NotFound);
    }

    [Fact]
    public async Task Placeholder_Reference_Lists_Fields_Repeater_Columns_And_System_Fields()
    {
        var (formId, _) = await ReportFormWithSubmissionAsync("REPORT_REF");
        var list = (await Get<ReportTemplateService>().PlaceholdersAsync(formId, default)).Value;
        list.Select(p => p.Token).Should().Contain(["{{title}}", "{{items.name}}", "{{items.qty}}", "{{items._no}}", "{{_documentNo}}", "{{_exportedBy}}"]);
        list.Should().NotContain(p => p.Token == "{{items}}");
    }

    [Fact]
    public async Task Report_Embeds_Signature_Image_In_Its_Cell_And_Leaves_It_Blank_When_Unsigned()
    {
        var (formId, subId) = await ReportFormWithSubmissionAsync("REPORT_SIG", withSignature: true);
        var (formId2, subId2) = await ReportFormWithSubmissionAsync("REPORT_NOSIG");
        var reports = Get<ReportTemplateService>();
        // 簽名欄在版型最後一列（插入明細列後下移到第 9 列）；另有「簽名」混在文字中的格子：標記不可殘留
        var template = MakeTemplate(("簽名", "{{sign}}"), ("備註", "簽名：{{sign}}"));
        await reports.UploadAsync(formId, "含簽名", "s.xlsx", template, Reporter, default);
        await reports.UploadAsync(formId2, "含簽名", "s.xlsx", template, Reporter, default);

        var signed = await Get<SubmissionExportService>().ReportAsync(subId, null, Alice, default);
        signed.IsSuccess.Should().BeTrue(signed.IsSuccess ? string.Empty : signed.Error.Message);
        using (var wb = new ClosedXML.Excel.XLWorkbook(new MemoryStream(signed.Value.Content)))
        {
            var ws = wb.Worksheet(1);
            ws.Pictures.Count.Should().Be(2, "LOGO + 簽名圖");
            ws.Pictures.Should().Contain(p => p.TopLeftCell.Address.ToString() == "B9");
            ws.Cell("B9").GetString().Should().BeEmpty();
            ws.Row(9).Height.Should().BeGreaterThanOrEqualTo(48);
            ws.Cell("B10").GetString().Should().Be("簽名：");
            wb.Worksheets.SelectMany(w => w.CellsUsed()).Select(c => c.GetString()).Should().NotContain(x => x.Contains('') || x.Contains("{{"));
        }

        var unsigned = await Get<SubmissionExportService>().ReportAsync(subId2, null, Alice, default);
        using (var wb = new ClosedXML.Excel.XLWorkbook(new MemoryStream(unsigned.Value.Content)))
        {
            wb.Worksheet(1).Pictures.Count.Should().Be(1, "只有 LOGO");
            wb.Worksheet(1).Cell("B9").GetString().Should().BeEmpty();
        }
    }

    // ===================== 範本版本化 =====================

    private static string Marker(byte[] reportXlsx) => ReadRows(reportXlsx).Single(r => r.TryGetValue("A", out var a) && a?.ToString() == "標記")["B"]!.ToString()!;

    [Fact]
    public async Task Template_Versions_Archive_Old_Content_And_Export_Can_Reproduce_The_Version_In_Effect_At_Submission()
    {
        var (formId, oldSubmissionId) = await ReportFormWithSubmissionAsync("REPORT_VER"); // 送出時尚無任何版型
        var reports = Get<ReportTemplateService>();
        var exports = Get<SubmissionExportService>();

        var v1 = (await reports.UploadAsync(formId, "版面", "t.xlsx", MakeTemplate(("標記", "V1")), Reporter, default)).Value;
        v1.VersionNumber.Should().Be(1);
        await Task.Delay(40);

        // 版型建立之後才送出的紀錄
        var versionId = await Get<DFMDbContext>().FormVersions.Where(v => v.FormDefinitionId == formId).Select(v => v.Id).SingleAsync();
        var created = await Get<SubmissionService>().CreateAsync(new SaveSubmissionRequest
        {
            FormVersionId = versionId,
            Data = new JsonObject { ["title"] = "第二筆", ["items"] = new JsonArray(new JsonObject { ["name"] = "A", ["qty"] = 1 }), ["docs"] = new JsonArray() },
        }, true, Alice, default);
        created.IsSuccess.Should().BeTrue();
        var newSubmissionId = created.Value.Id;
        await Task.Delay(40);

        var v2 = await reports.AddVersionAsync(v1.Id, "t2.xlsx", MakeTemplate(("標記", "V2")), "改版面", Reporter, default);
        v2.IsSuccess.Should().BeTrue();
        v2.Value.VersionNumber.Should().Be(2);
        await Task.Delay(40);
        (await reports.AddVersionAsync(v1.Id, "t3.xlsx", MakeTemplate(("標記", "V3")), null, Reporter, default)).Value.VersionNumber.Should().Be(3);

        // 預設：最新版
        Marker((await exports.ReportAsync(newSubmissionId, null, Alice, default)).Value.Content).Should().Be("V3");
        // 指定版本
        Marker((await exports.ReportBySelectionAsync(newSubmissionId, new ReportSelection(v1.Id, Version: 1), Alice, default)).Value.Content).Should().Be("V1");
        Marker((await exports.ReportBySelectionAsync(newSubmissionId, new ReportSelection(v1.Id, Version: 2), Alice, default)).Value.Content).Should().Be("V2");
        (await exports.ReportBySelectionAsync(newSubmissionId, new ReportSelection(v1.Id, Version: 99), Alice, default)).Error.Code.Should().Be("DFM.REPORT_TEMPLATE_VERSION_NOT_FOUND");
        // 重現送出當時：v1 生效期間送出 → v1；比所有版本都早送出 → 最早的版本
        Marker((await exports.ReportBySelectionAsync(newSubmissionId, new ReportSelection(v1.Id, AsOfSubmission: true), Alice, default)).Value.Content).Should().Be("V1");
        Marker((await exports.ReportBySelectionAsync(oldSubmissionId, new ReportSelection(v1.Id, AsOfSubmission: true), Alice, default)).Value.Content).Should().Be("V1");

        // 歷程：目前版本 + 兩個封存版本，新到舊
        var list = (await reports.ListVersionsAsync(v1.Id, default)).Value;
        list.Select(v => v.VersionNumber).Should().Equal(3, 2, 1);
        list[0].IsCurrent.Should().BeTrue();
        list[0].SupersededAtUtc.Should().BeNull();
        list[1].Note.Should().Be("改版面");
        list[2].SupersededAtUtc.Should().NotBeNull();
        (await Get<DFMDbContext>().ReportTemplateVersions.CountAsync()).Should().Be(2);

        // 可選清單帶出所有版本
        var option = (await reports.AvailableAsync(formId, default)).Single();
        option.VersionNumber.Should().Be(3);
        option.Versions!.Select(v => v.VersionNumber).Should().Equal(3, 2, 1);

        // 下載指定版本（含目前版本）
        (await reports.DownloadVersionAsync(v1.Id, 1, default)).IsSuccess.Should().BeTrue();
        (await reports.DownloadVersionAsync(v1.Id, 3, default)).IsSuccess.Should().BeTrue();
        (await reports.DownloadVersionAsync(v1.Id, 7, default)).Error.Type.Should().Be(ErrorType.NotFound);

        // 還原 v1：建立新的第 4 版，內容等同 v1，舊版本不改寫
        (await reports.RestoreVersionAsync(v1.Id, 4, Reporter, default)).IsFailure.Should().BeTrue("目前版本是第 3 版；第 4 版不存在");
        (await reports.RestoreVersionAsync(v1.Id, 3, Reporter, default)).IsFailure.Should().BeTrue("目前版本不需還原");
        var restored = (await reports.RestoreVersionAsync(v1.Id, 1, Reporter, default)).Value;
        restored.VersionNumber.Should().Be(4);
        Marker((await exports.ReportAsync(newSubmissionId, null, Alice, default)).Value.Content).Should().Be("V1");
        (await reports.ListVersionsAsync(v1.Id, default)).Value[0].Note.Should().Be("還原自 v1");
        (await Get<DFMDbContext>().ReportTemplateVersions.CountAsync()).Should().Be(3);
    }

    [Fact]
    public async Task New_Version_Must_Pass_The_Same_Safety_Checks_As_Upload()
    {
        var (formId, _) = await ReportFormWithSubmissionAsync("REPORT_VER_BAD");
        var reports = Get<ReportTemplateService>();
        var t = (await reports.UploadAsync(formId, "版面", "t.xlsx", MakeTemplate(), Reporter, default)).Value;

        (await reports.AddVersionAsync(t.Id, "x.xlsm", MakeTemplate(), null, Reporter, default)).Error.Code.Should().Be("DFM.REPORT_TEMPLATE_INVALID");
        (await reports.AddVersionAsync(t.Id, "x.xlsx", ZipWith("xl/vbaProject.bin"), null, Reporter, default)).IsFailure.Should().BeTrue();
        (await reports.AddVersionAsync(t.Id, "x.xlsx", MakeTemplate(), new string('字', 501), Reporter, default)).Error.Type.Should().Be(ErrorType.Validation);
        (await reports.AddVersionAsync(Guid.NewGuid(), "x.xlsx", MakeTemplate(), null, Reporter, default)).Error.Type.Should().Be(ErrorType.NotFound);

        // 失敗不得留下半套歷史版本，版本號不變
        (await Get<DFMDbContext>().ReportTemplateVersions.CountAsync()).Should().Be(0);
        (await reports.ListVersionsAsync(t.Id, default)).Value.Should().ContainSingle().Which.VersionNumber.Should().Be(1);
    }
}
