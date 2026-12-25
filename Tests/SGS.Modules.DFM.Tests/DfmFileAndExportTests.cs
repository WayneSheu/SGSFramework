using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Application.Extensions;
using SGS.Modules.DFM.Application.Services;
using SGS.Modules.DFM.Infrastructure.Dbcontexts;
using SGS.Modules.DFM.Infrastructure.Entities;
using SGSFramework.Core.Errors;
using SGSFramework.Core.FileManagement;
using SGSFramework.DynamicForms.Builder;
using SGSFramework.DynamicForms.Schema;
using Xunit;

namespace SGS.Modules.DFM.Tests;

/// <summary>DFM 附件 / 簽名歸屬檢查（FMS 以替身模擬）與 PDF / Excel 匯出。</summary>
public sealed class DfmFileAndExportTests : IAsyncDisposable
{
    private static readonly DfmActor Designer = new("u-designer", "designer", new HashSet<string>());
    private static readonly DfmActor Approver = new("u-approver", "approver", new HashSet<string>());
    private static readonly DfmActor Alice = new("u-alice", "alice", new HashSet<string>());
    private static readonly DfmActor Bob = new("u-bob", "bob", new HashSet<string>());
    private static readonly DfmActor Admin = new("u-admin", "admin", new HashSet<string>(), CanReadAllSubmissions: true);

    /// <summary>1x1 PNG（簽名上傳會驗證檔頭）。</summary>
    internal static readonly byte[] TinyPng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private readonly Dictionary<Guid, FileMetadataDto> _stored = [];
    private readonly ServiceProvider _sp;
    private readonly AsyncServiceScope _scope;

    public DfmFileAndExportTests() : this(withFms: true) { }

    private DfmFileAndExportTests(bool withFms)
    {
        var services = new ServiceCollection();
        var dbName = Guid.NewGuid().ToString();
        services.AddDbContext<DFMDbContext>(o => o.UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        services.AddLogging();
        services.AddModuleDfmApplication(new ConfigurationBuilder().Build());
        if (withFms) services.AddSingleton(FakeFms());
        _sp = services.BuildServiceProvider();
        _scope = _sp.CreateAsyncScope();
    }

    public async ValueTask DisposeAsync()
    {
        await _scope.DisposeAsync();
        await _sp.DisposeAsync();
    }

    private FormCatalogService Catalog => _scope.ServiceProvider.GetRequiredService<FormCatalogService>();
    private SubmissionService Submissions => _scope.ServiceProvider.GetRequiredService<SubmissionService>();
    private DfmFileService Files => _scope.ServiceProvider.GetRequiredService<DfmFileService>();
    private DFMDbContext Db => _scope.ServiceProvider.GetRequiredService<DFMDbContext>();

    /// <summary>FMS 替身：上傳時記錄中繼資料（分類 / 參照），下載回傳固定內容。</summary>
    private IFileManagementService FakeFms()
    {
        var fms = Substitute.For<IFileManagementService>();
        fms.UploadAsync(Arg.Any<FileUploadRequest>(), Arg.Any<FileAccessScope>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var r = ci.Arg<FileUploadRequest>();
                var meta = new FileMetadataDto(Guid.NewGuid(), r.FileName, Path.GetExtension(r.FileName),
                    r.FileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "application/pdf",
                    3, "00", r.Category!, StorageTarget.LocalPrivate, r.ReferenceType, r.ReferenceId, null, null, false, null, "test",
                    DateTimeOffset.UnixEpoch);
                _stored[meta.Id] = meta;
                return meta;
            });
        fms.GetAsync(Arg.Any<Guid>(), Arg.Any<bool>(), Arg.Any<FileAccessScope>(), Arg.Any<CancellationToken>())
            .Returns(ci => _stored.GetValueOrDefault(ci.Arg<Guid>()));
        fms.OpenDownloadAsync(Arg.Any<Guid>(), Arg.Any<FileAccessScope>(), Arg.Any<CancellationToken>())
            .Returns(ci => _stored.TryGetValue(ci.Arg<Guid>(), out var m)
                ? new FileDownload(m, new MemoryStream([1, 2, 3]), null, 0)
                : null);
        return fms;
    }

    private static FormBuilderModel FileBuilder() => new()
    {
        Title = "附件測試",
        Steps =
        [
            new BuilderStep
            {
                Id = "s1",
                Title = "資料",
                Fields =
                [
                    new BuilderField { Key = "title", Label = "主旨", Component = FieldComponent.Text },
                    new BuilderField { Key = "docs", Label = "附件", Component = FieldComponent.FileUpload },
                    new BuilderField { Key = "sign", Label = "簽名", Component = FieldComponent.Signature },
                ],
            },
        ],
    };

    private async Task<Guid> PublishedVersionAsync()
    {
        var form = (await Catalog.CreateAsync(new CreateFormRequest { Code = "FILE_FORM", Name = "附件表單" }, Designer, default)).Value;
        var draft = (await Catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = FileBuilder() }, Designer, default)).Value;
        (await Catalog.SubmitVersionAsync(draft.Summary.Id, new SubmitVersionRequest(null), Designer, default)).IsSuccess.Should().BeTrue();
        (await Catalog.ApproveAsync(draft.Summary.Id, new ReviewRequest(null), Approver, default)).IsSuccess.Should().BeTrue();
        return draft.Summary.Id;
    }

    private async Task<Guid> UploadAsync(DfmActor actor, string kind, string name)
    {
        var bytes = kind == "signature" ? TinyPng : Encoding.UTF8.GetBytes("abc");
        var r = await Files.UploadAsync(kind, new MemoryStream(bytes), name, actor, default);
        r.IsSuccess.Should().BeTrue();
        return r.Value.FileId;
    }

    private static SaveSubmissionRequest Request(Guid versionId, Guid[] docs, Guid? sign = null) => new()
    {
        FormVersionId = versionId,
        Data = new JsonObject
        {
            ["title"] = "測試",
            ["docs"] = new JsonArray([.. docs.Select(d => (JsonNode?)JsonValue.Create(d.ToString()))]),
            ["sign"] = sign?.ToString(),
        },
    };

    [Fact]
    public async Task Own_Upload_Is_Linked_And_Cannot_Be_Reused_By_Another_Submission()
    {
        var versionId = await PublishedVersionAsync();
        var doc = await UploadAsync(Alice, "attachment", "report.pdf");

        var first = await Submissions.CreateAsync(Request(versionId, [doc]), submit: false, Alice, default);
        first.IsSuccess.Should().BeTrue();
        first.Value.Files.Should().BeNull("存檔回應不查附件清單");
        (await Db.SubmissionFiles.SingleAsync()).Should().Match<FormSubmissionFile>(f => f.FileId == doc && f.SubmissionId == first.Value.Id && f.FileName == "report.pdf");

        var reused = await Submissions.CreateAsync(Request(versionId, [doc]), submit: false, Alice, default);
        reused.IsFailure.Should().BeTrue();
        reused.Error.Should().BeOfType<ValidationError>();
        ((ValidationError)reused.Error).Errors.Should().Contain(e => e.Code == "docs" && e.Message.Contains("其他填寫紀錄"));

        // 同一紀錄再次存檔仍可引用
        var again = await Submissions.UpdateAsync(first.Value.Id, Request(versionId, [doc]), submit: true, Alice, default);
        again.IsSuccess.Should().BeTrue();
        (await Submissions.GetAsync(first.Value.Id, Alice, default)).Value.Files.Should().ContainSingle(f => f.FileId == doc);
    }

    [Fact]
    public async Task Cannot_Reference_Someone_Elses_Upload()
    {
        var versionId = await PublishedVersionAsync();
        var aliceDoc = await UploadAsync(Alice, "attachment", "secret.pdf");

        var r = await Submissions.CreateAsync(Request(versionId, [aliceDoc]), submit: false, Bob, default);

        r.IsFailure.Should().BeTrue();
        ((ValidationError)r.Error).Errors.Should().Contain(e => e.Code == "docs" && e.Message.Contains("不是您上傳"));
        (await Db.SubmissionFiles.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Signature_Field_Rejects_Attachment_Category_And_Vice_Versa()
    {
        var versionId = await PublishedVersionAsync();
        var doc = await UploadAsync(Alice, "attachment", "a.pdf");
        var sig = await UploadAsync(Alice, "signature", "signature.png");

        var wrongSign = await Submissions.CreateAsync(Request(versionId, [], sign: doc), submit: false, Alice, default);
        ((ValidationError)wrongSign.Error).Errors.Should().Contain(e => e.Code == "sign");

        var wrongDoc = await Submissions.CreateAsync(Request(versionId, [sig]), submit: false, Alice, default);
        ((ValidationError)wrongDoc.Error).Errors.Should().Contain(e => e.Code == "docs");

        var ok = await Submissions.CreateAsync(Request(versionId, [doc], sign: sig), submit: true, Alice, default);
        ok.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Signature_Upload_Must_Be_A_Real_Png_And_Legacy_Office_Is_Not_Allowed()
    {
        var fake = await Files.UploadAsync("signature", new MemoryStream(Encoding.UTF8.GetBytes("<html>not a png</html>")), "signature.png", Alice, default);
        fake.IsFailure.Should().BeTrue();
        fake.Error.Message.Should().Contain("PNG");
        (await Files.UploadAsync("signature", new MemoryStream(TinyPng), "signature.png", Alice, default)).IsSuccess.Should().BeTrue();

        var allowed = new DfmFileCategories().GetCategories().Single(c => c.Code == DfmFileService.AttachmentCategory);
        allowed.AllowedExtensions.Should().NotContain([".doc", ".xls", ".ppt"]).And.Contain([".docx", ".xlsx", ".pptx"]);
        DfmFileService.IsPng(TinyPng).Should().BeTrue();
        DfmFileService.IsPng([1, 2, 3]).Should().BeFalse();
    }

    [Fact]
    public async Task Non_Guid_File_Value_Is_A_Field_Error()
    {
        var versionId = await PublishedVersionAsync();
        var request = Request(versionId, []);
        request.Data["docs"] = new JsonArray("../../etc/passwd");

        var r = await Submissions.CreateAsync(request, submit: false, Alice, default);

        ((ValidationError)r.Error).Errors.Should().Contain(e => e.Code == "docs" && e.Message.Contains("格式錯誤"));
    }

    [Fact]
    public async Task Download_Respects_Submission_Visibility()
    {
        var versionId = await PublishedVersionAsync();
        var doc = await UploadAsync(Alice, "attachment", "a.pdf");
        var pending = await UploadAsync(Alice, "attachment", "pending.pdf");
        (await Submissions.CreateAsync(Request(versionId, [doc]), submit: true, Alice, default)).IsSuccess.Should().BeTrue();

        (await Files.OpenAsync(doc, Alice, default)).IsSuccess.Should().BeTrue();
        (await Files.OpenAsync(doc, Admin, default)).IsSuccess.Should().BeTrue();
        (await Files.OpenAsync(doc, Bob, default)).Error.Type.Should().Be(ErrorType.NotFound);

        // 尚未連結的上傳：只有上傳者本人可取回
        (await Files.OpenAsync(pending, Alice, default)).IsSuccess.Should().BeTrue();
        (await Files.OpenAsync(pending, Admin, default)).Error.Type.Should().Be(ErrorType.NotFound);
    }

    [Fact]
    public async Task Removed_Attachment_Is_Unlinked_On_Save()
    {
        var versionId = await PublishedVersionAsync();
        var a = await UploadAsync(Alice, "attachment", "a.pdf");
        var b = await UploadAsync(Alice, "attachment", "b.pdf");
        var draft = (await Submissions.CreateAsync(Request(versionId, [a, b]), submit: false, Alice, default)).Value;

        var updated = await Submissions.UpdateAsync(draft.Id, Request(versionId, [b]), submit: false, Alice, default);

        updated.IsSuccess.Should().BeTrue();
        (await Db.SubmissionFiles.Select(f => f.FileId).ToListAsync()).Should().Equal(b);
    }

    [Fact]
    public async Task Without_Fms_File_References_Fail_With_DependencyFailure()
    {
        await using var noFms = new DfmFileAndExportTests(withFms: false);
        var versionId = await noFms.PublishedVersionAsync();

        var upload = await noFms.Files.UploadAsync("attachment", new MemoryStream([1]), "a.pdf", Alice, default);
        upload.Error.Type.Should().Be(ErrorType.DependencyFailure);

        var save = await noFms.Submissions.CreateAsync(Request(versionId, [Guid.NewGuid()]), submit: false, Alice, default);
        save.Error.Type.Should().Be(ErrorType.DependencyFailure);

        // 未引用檔案的表單不受影響
        (await noFms.Submissions.CreateAsync(Request(versionId, []), submit: true, Alice, default)).IsSuccess.Should().BeTrue();
    }

    // ===================== 匯出 =====================

    [Fact]
    public async Task Pdf_Export_Produces_A_Pdf_And_Hides_Others_Submissions()
    {
        var versionId = await PublishedVersionAsync();
        var created = (await Submissions.CreateAsync(Request(versionId, []), submit: true, Alice, default)).Value;
        var exports = _scope.ServiceProvider.GetRequiredService<SubmissionExportService>();

        var pdf = await exports.PdfAsync(created.Id, Alice, default);

        pdf.IsSuccess.Should().BeTrue();
        Encoding.ASCII.GetString(pdf.Value.Content, 0, 4).Should().Be("%PDF");
        pdf.Value.FileName.Should().Be(created.DocumentNo + ".pdf");
        (await exports.PdfAsync(created.Id, Bob, default)).Error.Type.Should().Be(ErrorType.NotFound);
    }

    [Theory]
    [InlineData("1250.5", null, null, "1,250.5")]
    [InlineData("1250.5", null, 2, "1,250.50")]
    [InlineData("800", null, 2, "800.00")]
    [InlineData("800", null, null, "800")]
    [InlineData("1234567.891", 2, 5, "1,234,567.89")]
    [InlineData("0.5", 0, null, "1")]
    [InlineData("-9876.1", null, null, "-9,876.1")]
    public void Number_Display_Uses_Thousands_Separator_And_Precision(string raw, int? precision, int? fallback, string expected)
    {
        DfmValueText.Number(decimal.Parse(raw, System.Globalization.CultureInfo.InvariantCulture), precision, fallback)
            .Should().Be(expected);
    }

    [Fact]
    public void Number_Field_Display_Applies_Field_Precision_And_Keeps_Text_Fields()
    {
        var price = new FormField { Key = "p", Label = "單價", Component = FieldComponent.Number, Precision = 2 };
        var name = new FormField { Key = "n", Label = "品名", Component = FieldComponent.Text };
        var row = new JsonObject { ["p"] = 1250.5, ["n"] = "12345" };

        DfmValueText.Display(price, row).Should().Be("1,250.50");
        DfmValueText.Display(name, row).Should().Be("12345");
    }

    [Fact]
    public async Task Excel_Export_Requires_Form_And_Writes_Workbook()
    {
        var versionId = await PublishedVersionAsync();
        await Submissions.CreateAsync(Request(versionId, []), submit: true, Alice, default);
        var formId = await Db.FormDefinitions.Select(f => f.Id).SingleAsync();
        var exports = _scope.ServiceProvider.GetRequiredService<SubmissionExportService>();

        (await exports.ExcelAsync(new SubmissionSearchRequest(), Admin, default)).Error.Type.Should().Be(ErrorType.Validation);

        var xlsx = await exports.ExcelAsync(new SubmissionSearchRequest { FormDefinitionId = formId }, Admin, default);
        xlsx.IsSuccess.Should().BeTrue();
        xlsx.Value.Content.Take(2).Should().Equal((byte)'P', (byte)'K'); // OpenXML = zip
    }

    [Fact]
    public void Excel_Sheets_Union_Fields_Label_From_Latest_Version_And_Block_Formula_Injection()
    {
        var v1 = new FormSchema
        {
            Steps = [new FormStep { Fields = [new FormField { Key = "a", Label = "舊名稱", Component = FieldComponent.Text }] }],
        };
        var v2 = new FormSchema
        {
            Steps =
            [
                new FormStep
                {
                    Fields =
                    [
                        new FormField { Key = "a", Label = "新名稱", Component = FieldComponent.Text },
                        new FormField { Key = "n", Label = "數量", Component = FieldComponent.Number },
                        new FormField
                        {
                            Key = "rows", Label = "明細/子表", Component = FieldComponent.Repeater,
                            Columns = [new FormField { Key = "x", Label = "X", Component = FieldComponent.Text }],
                        },
                    ],
                },
            ],
        };
        var rows = new List<SubmissionExcelExporter.ExportRow>
        {
            new(new FormSubmission { DocumentNo = "D-1", VersionNumber = 1, Status = SubmissionStatus.Submitted, OwnerName = "=cmd()" }, v1,
                new JsonObject { ["a"] = "=HYPERLINK(\"x\")" }),
            new(new FormSubmission { DocumentNo = "D-2", VersionNumber = 2, Status = SubmissionStatus.Voided, OwnerName = "bob" }, v2,
                new JsonObject { ["a"] = "ok", ["n"] = 3.5, ["rows"] = new JsonArray(new JsonObject { ["x"] = "@SUM(1)" }) }),
        };

        var sheets = SubmissionExcelExporter.BuildSheets("表單", rows, new Dictionary<Guid, string>(), DateTimeOffset.UnixEpoch, "admin");

        sheets.Keys.Should().Equal("填寫紀錄", "明細子表", "匯出資訊");
        var master = (List<Dictionary<string, object>>)sheets["填寫紀錄"];
        master[0].Keys.Should().Equal("單號", "狀態", "填寫人", "送出時間", "版本", "新名稱", "數量");
        master[0]["新名稱"].Should().Be("'=HYPERLINK(\"x\")");
        master[0]["填寫人"].Should().Be("'=cmd()");
        master[1]["狀態"].Should().Be("已作廢");
        master[1]["數量"].Should().Be(3.5m);
        var detail = (List<Dictionary<string, object>>)sheets["明細子表"];
        detail.Should().ContainSingle().Which["X"].Should().Be("'@SUM(1)");
    }

    [Fact]
    public void Display_Text_Prefers_Label_Snapshot_And_File_Names()
    {
        var id = Guid.NewGuid();
        var select = new FormField { Key = "c", Label = "類別", Component = FieldComponent.Select };
        var files = new FormField { Key = "f", Label = "附件", Component = FieldComponent.FileUpload };
        var check = new FormField { Key = "k", Label = "確認", Component = FieldComponent.Checkbox };
        var data = new JsonObject
        {
            ["c"] = "U", ["c_label"] = "急件",
            ["f"] = new JsonArray(id.ToString(), Guid.NewGuid().ToString()),
            ["k"] = true,
        };

        DfmValueText.Display(select, data).Should().Be("急件");
        DfmValueText.Display(files, data, new Dictionary<Guid, string> { [id] = "報告.pdf" }).Should().Be("報告.pdf、（檔案）");
        DfmValueText.Display(check, data).Should().Be("是");
    }
}
