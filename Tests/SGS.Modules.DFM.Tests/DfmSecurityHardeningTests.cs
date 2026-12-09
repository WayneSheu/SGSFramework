using System.Reflection;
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
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Logings;
using SGSFramework.Core.Errors;
using SGSFramework.Core.FileManagement;
using SGSFramework.Core.Results;
using SGSFramework.DynamicForms.Builder;
using SGSFramework.DynamicForms.Schema;
using Xunit;

namespace SGS.Modules.DFM.Tests;

/// <summary>資安審查修補：稽核日誌不含表單內容（SEC-003）、操作稽核事件（SEC-004）、匯出排除草稿與限量（SEC-005）。</summary>
public sealed partial class DfmSecurityHardeningTests : IAsyncDisposable
{
    private static readonly DfmActor Designer = new("u-designer", "designer", new HashSet<string>());
    private static readonly DfmActor Approver = new("u-approver", "approver", new HashSet<string>());
    private static readonly DfmActor Alice = new("u-alice", "alice", new HashSet<string>());
    private static readonly DfmActor Bob = new("u-bob", "bob", new HashSet<string>());
    private static readonly DfmActor Admin = new("u-admin-sec", "admin", new HashSet<string>(), CanReadAllSubmissions: true, CanVoidSubmissions: true);

    private readonly ISecurityLogger _logger = Substitute.For<ISecurityLogger>();
    private readonly Dictionary<Guid, FileMetadataDto> _stored = [];
    private readonly ServiceProvider _sp;
    private readonly AsyncServiceScope _scope;

    public DfmSecurityHardeningTests() : this(new Dictionary<string, string?>()) { }

    private DfmSecurityHardeningTests(Dictionary<string, string?> config)
    {
        var services = new ServiceCollection();
        services.AddDbContext<DFMDbContext>(o => o.UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        services.AddLogging();
        services.AddModuleDfmApplication(new ConfigurationBuilder().AddInMemoryCollection(config).Build());
        services.AddSingleton(_logger);
        services.AddSingleton(Fms());
        _sp = services.BuildServiceProvider();
        _scope = _sp.CreateAsyncScope();
    }

    public async ValueTask DisposeAsync()
    {
        await _scope.DisposeAsync();
        await _sp.DisposeAsync();
    }

    private T Get<T>() where T : notnull => _scope.ServiceProvider.GetRequiredService<T>();

    private IFileManagementService Fms()
    {
        var fms = Substitute.For<IFileManagementService>();
        fms.UploadAsync(Arg.Any<FileUploadRequest>(), Arg.Any<FileAccessScope>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var r = ci.Arg<FileUploadRequest>();
                var meta = new FileMetadataDto(Guid.NewGuid(), r.FileName, Path.GetExtension(r.FileName),
                    r.FileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "application/pdf", 3, "00",
                    r.Category!, StorageTarget.LocalPrivate, r.ReferenceType, r.ReferenceId, null, null, false, null, "test", DateTimeOffset.UnixEpoch);
                _stored[meta.Id] = meta;
                return meta;
            });
        fms.GetAsync(Arg.Any<Guid>(), Arg.Any<bool>(), Arg.Any<FileAccessScope>(), Arg.Any<CancellationToken>())
            .Returns(ci => _stored.GetValueOrDefault(ci.Arg<Guid>()));
        fms.OpenDownloadAsync(Arg.Any<Guid>(), Arg.Any<FileAccessScope>(), Arg.Any<CancellationToken>())
            .Returns(ci => _stored.TryGetValue(ci.Arg<Guid>(), out var m) ? new FileDownload(m, new MemoryStream(m.ContentType == "image/png" ? DfmFileAndExportTests.TinyPng : [1, 2, 3]), null, 0) : null);
        return fms;
    }

    private static FormBuilderModel Builder() => new()
    {
        Title = "稽核測試",
        Steps = [new BuilderStep { Id = "s1", Title = "資料", Fields =
        [
            new BuilderField { Key = "title", Label = "主旨", Component = FieldComponent.Text },
            new BuilderField { Key = "docs", Label = "附件", Component = FieldComponent.FileUpload },
        ] }],
    };

    private async Task<(Guid FormId, Guid VersionId)> PublishedAsync(string code = "AUDIT_FORM")
    {
        var catalog = Get<FormCatalogService>();
        var form = (await catalog.CreateAsync(new CreateFormRequest { Code = code, Name = "稽核表單" }, Designer, default)).Value;
        var draft = (await catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = Builder() }, Designer, default)).Value;
        (await catalog.SubmitVersionAsync(draft.Summary.Id, new SubmitVersionRequest(null), Designer, default)).IsSuccess.Should().BeTrue();
        (await catalog.ApproveAsync(draft.Summary.Id, new ReviewRequest("ok"), Approver, default)).IsSuccess.Should().BeTrue();
        return (form.Id, draft.Summary.Id);
    }

    private Task<Result<SubmissionDto>> SaveAsync(Guid versionId, DfmActor who, bool submit, string title = "T", Guid[]? docs = null) =>
        Get<SubmissionService>().CreateAsync(new SaveSubmissionRequest
        {
            FormVersionId = versionId,
            Data = new JsonObject
            {
                ["title"] = title,
                ["docs"] = new JsonArray([.. (docs ?? []).Select(d => (JsonNode?)JsonValue.Create(d.ToString()))]),
            },
        }, submit, who, default);

    private void ShouldHaveLogged(string eventCode, string userId) =>
        _logger.Received().LogSecurity(eventCode, DfmAuditActions.Category, userId, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<object?[]>());

    private void ShouldNotHaveLogged(string eventCode) =>
        _logger.DidNotReceive().LogSecurity(eventCode, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<object?[]>());

    // ===================== SEC-003 =====================

    [Fact]
    public void Submission_DataJson_Is_Excluded_From_The_Data_Audit_Log()
    {
        typeof(FormSubmission).GetProperty(nameof(FormSubmission.DataJson))!
            .IsDefined(typeof(AuditIgnoreAttribute), inherit: true).Should().BeTrue("表單內容可能含個資，不可複製進稽核日誌");
    }

    // ===================== SEC-004 =====================

    [Fact]
    public async Task Approve_Reject_And_Self_Approval_Attempt_Are_Audited()
    {
        var catalog = Get<FormCatalogService>();
        var form = (await catalog.CreateAsync(new CreateFormRequest { Code = "AUD_VER", Name = "版本稽核" }, Designer, default)).Value;
        var draft = (await catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = Builder() }, Designer, default)).Value;
        await catalog.SubmitVersionAsync(draft.Summary.Id, new SubmitVersionRequest(null), Designer, default);

        (await catalog.ApproveAsync(draft.Summary.Id, new ReviewRequest(null), Designer, default)).IsFailure.Should().BeTrue();
        _logger.Received().LogSecurity($"{DfmAuditActions.VersionApprove}-FAILED", DfmAuditActions.Category, "u-designer",
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<object?[]>());

        (await catalog.RejectAsync(draft.Summary.Id, new ReviewRequest("不行"), Approver, default)).IsSuccess.Should().BeTrue();
        ShouldHaveLogged(DfmAuditActions.VersionReject, "u-approver");

        var again = (await catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = Builder() }, Designer, default)).Value;
        await catalog.SubmitVersionAsync(again.Summary.Id, new SubmitVersionRequest(null), Designer, default);
        (await catalog.ApproveAsync(again.Summary.Id, new ReviewRequest("ok"), Approver, default)).IsSuccess.Should().BeTrue();
        ShouldHaveLogged(DfmAuditActions.VersionApprove, "u-approver");

        (await catalog.SetEnabledAsync(form.Id, false, Designer, default)).IsSuccess.Should().BeTrue();
        ShouldHaveLogged(DfmAuditActions.FormDisable, "u-designer");
    }

    [Fact]
    public async Task Void_And_Exports_Are_Audited_Without_Field_Values()
    {
        var (formId, versionId) = await PublishedAsync();
        var sub = (await SaveAsync(versionId, Alice, submit: true, title: "身分證A123456789")).Value;

        (await Get<SubmissionService>().VoidAsync(sub.Id, new VoidSubmissionRequest("重複"), Admin, default)).IsSuccess.Should().BeTrue();
        ShouldHaveLogged(DfmAuditActions.SubmissionVoid, "u-admin-sec");

        var exports = Get<SubmissionExportService>();
        (await exports.PdfAsync(sub.Id, Admin, default)).IsSuccess.Should().BeTrue();
        ShouldHaveLogged(DfmAuditActions.ExportPdf, "u-admin-sec");
        (await exports.ExcelAsync(new SubmissionSearchRequest { FormDefinitionId = formId }, Admin, default)).IsSuccess.Should().BeTrue();
        ShouldHaveLogged(DfmAuditActions.ExportExcel, "u-admin-sec");

        // 日誌參數不得含表單欄位值
        foreach (var call in _logger.ReceivedCalls().Where(c => c.GetMethodInfo().Name == nameof(ISecurityLogger.LogSecurity)))
        {
            var args = (object?[])call.GetArguments()[5]!;
            args.Select(a => a?.ToString()).Should().NotContain(a => a != null && a.Contains("A123456789"));
        }
    }

    [Fact]
    public async Task File_Download_Success_And_Denied_Are_Audited()
    {
        var (_, versionId) = await PublishedAsync();
        var files = Get<DfmFileService>();
        var fileId = (await files.UploadAsync("attachment", new MemoryStream([1]), "a.pdf", Alice, default)).Value.FileId;
        (await SaveAsync(versionId, Alice, submit: true, docs: [fileId])).IsSuccess.Should().BeTrue();

        (await files.OpenAsync(fileId, Alice, default)).IsSuccess.Should().BeTrue();
        ShouldHaveLogged(DfmAuditActions.FileDownload, "u-alice");

        (await files.OpenAsync(fileId, Bob, default)).IsFailure.Should().BeTrue();
        _logger.Received().LogSecurity($"{DfmAuditActions.FileDownload}-FAILED", DfmAuditActions.Category, "u-bob",
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<object?[]>());
    }

    [Fact]
    public async Task Audit_Failure_Does_Not_Break_The_Operation()
    {
        _logger.When(l => l.LogSecurity(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<object?[]>()))
            .Do(_ => throw new InvalidOperationException("log down"));
        var (formId, versionId) = await PublishedAsync();
        await SaveAsync(versionId, Alice, submit: true);

        (await Get<SubmissionExportService>().ExcelAsync(new SubmissionSearchRequest { FormDefinitionId = formId }, Admin, default))
            .IsSuccess.Should().BeTrue();
    }

    // ===================== SEC-005 =====================

    [Fact]
    public async Task Excel_Export_Excludes_Drafts_Of_Others()
    {
        var (formId, versionId) = await PublishedAsync();
        await SaveAsync(versionId, Alice, submit: true, title: "已送出");
        await SaveAsync(versionId, Alice, submit: false, title: "半成品草稿");

        var r = await Get<SubmissionService>().LoadForExportAsync(formId, new SubmissionSearchRequest(), Admin, 100, default);

        r.IsSuccess.Should().BeTrue();
        r.Value.Rows.Should().ContainSingle().Which.Submission.Status.Should().Be(SubmissionStatus.Submitted);
    }

    [Fact]
    public async Task Excel_Export_Is_Capped_By_Row_Limit_And_Data_Size()
    {
        await using var small = new DfmSecurityHardeningTests(new Dictionary<string, string?>
        {
            ["Dfm:MaxExportRows"] = "2",
            ["Dfm:MaxExportDataChars"] = "100000",
        });
        var (formId, versionId) = await small.PublishedAsync();
        for (int i = 0; i < 4; i++) await small.SaveAsync(versionId, Alice, submit: true, title: $"r{i}");

        var capped = await small.Get<SubmissionService>().LoadForExportAsync(formId, new SubmissionSearchRequest(), Admin, 2, default);
        capped.Value.Rows.Should().HaveCount(2);

        await using var tiny = new DfmSecurityHardeningTests(new Dictionary<string, string?> { ["Dfm:MaxExportDataChars"] = "10" });
        var (tinyForm, tinyVersion) = await tiny.PublishedAsync();
        await tiny.SaveAsync(tinyVersion, Alice, submit: true, title: "超過十個字元的內容用來觸發資料量上限");

        var tooBig = await tiny.Get<SubmissionExportService>().ExcelAsync(new SubmissionSearchRequest { FormDefinitionId = tinyForm }, Admin, default);

        tooBig.Error.Type.Should().Be(ErrorType.Validation);
        tooBig.Error.Message.Should().Contain("縮小");
    }

    [Fact]
    public async Task Excel_Export_Gate_Is_Released_After_Each_Export()
    {
        var (formId, versionId) = await PublishedAsync();
        await SaveAsync(versionId, Alice, submit: true);
        var exports = Get<SubmissionExportService>();
        var request = new SubmissionSearchRequest { FormDefinitionId = formId };

        (await exports.ExcelAsync(request, Admin, default)).IsSuccess.Should().BeTrue();
        (await exports.ExcelAsync(request, Admin, default)).IsSuccess.Should().BeTrue();
    }
}
