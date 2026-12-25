using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.DFM.Application.Abstractions;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Application.Extensions;
using SGS.Modules.DFM.Application.Services;
using SGS.Modules.DFM.Infrastructure.Dbcontexts;
using SGS.Modules.DFM.Infrastructure.Entities;
using SGSFramework.Core.Errors;
using SGSFramework.DynamicForms.Builder;
using SGSFramework.DynamicForms.Schema;
using Xunit;

namespace SGS.Modules.DFM.Tests;

/// <summary>
/// 內建擴充點（資料來源 dfm.forms、非同步函式 my_submissions_total / my_submissions_today）的端到端測試：
/// 從設計、發佈、填寫到送出時由伺服器執行擴充點，證明 IFormDataSourceProvider / IAsyncFormFunction 確實串得起來。
/// </summary>
public sealed class DfmBuiltInExtensionTests : IAsyncDisposable
{
    private static readonly DfmActor Designer = new("u-designer", "designer", new HashSet<string>());
    private static readonly DfmActor Approver = new("u-approver", "approver", new HashSet<string>());
    private static readonly DfmActor Alice = new("u-alice", "alice", new HashSet<string>());
    private static readonly DfmActor Bob = new("u-bob", "bob", new HashSet<string>());
    private static readonly DfmActor QcStaff = new("u-qc", "qc", new HashSet<string> { "QC" });

    private readonly ServiceProvider _sp;
    private readonly AsyncServiceScope _scope;

    public DfmBuiltInExtensionTests()
    {
        var services = new ServiceCollection();
        var dbName = Guid.NewGuid().ToString();
        services.AddDbContext<DFMDbContext>(o => o.UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        services.AddLogging();
        services.AddModuleDfmApplication(new ConfigurationBuilder().Build());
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
    private DataSourceService DataSources => _scope.ServiceProvider.GetRequiredService<DataSourceService>();
    private DFMDbContext Db => _scope.ServiceProvider.GetRequiredService<DFMDbContext>();

    private async Task<Guid> PublishAsync(string code, FormBuilderModel builder, string? category = null, string? allowedRoles = null)
    {
        var form = (await Catalog.CreateAsync(
            new CreateFormRequest { Code = code, Name = $"表單 {code}", CategoryCode = category, AllowedRoles = allowedRoles }, Designer, default)).Value;
        var draft = (await Catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = builder }, Designer, default)).Value;
        (await Catalog.SubmitVersionAsync(draft.Summary.Id, new SubmitVersionRequest(null), Designer, default)).IsSuccess.Should().BeTrue();
        (await Catalog.ApproveAsync(draft.Summary.Id, new ReviewRequest(null), Approver, default)).IsSuccess.Should().BeTrue();
        return draft.Summary.Id;
    }

    private static FormBuilderModel SimpleBuilder(string? ruleExpression = null, FieldDataSource? dataSource = null)
    {
        var builder = new FormBuilderModel
        {
            Title = "擴充點測試",
            Steps =
            [
                new BuilderStep
                {
                    Id = "s1",
                    Title = "資料",
                    Fields =
                    [
                        new BuilderField { Key = "title", Label = "主旨", Component = FieldComponent.Text },
                        .. dataSource is null
                            ? Array.Empty<BuilderField>()
                            : [new BuilderField { Key = "related", Label = "關聯表單", Component = FieldComponent.Select, DataSource = dataSource }],
                    ],
                },
            ],
        };
        if (ruleExpression is not null)
        {
            builder.ValidationRules.Add(new BuilderValidationRule
            {
                Id = "limit",
                TargetField = "title",
                ErrorWhen = ruleExpression,
                ErrorMessage = "已達填寫上限",
            });
        }
        return builder;
    }

    private static SaveSubmissionRequest Request(Guid versionId, string? related = null)
    {
        var data = new JsonObject { ["title"] = "測試" };
        if (related is not null) data["related"] = related;
        return new SaveSubmissionRequest { FormVersionId = versionId, Data = data };
    }

    // ===================== 登錄 =====================

    [Fact]
    public void BuiltIns_AreRegistered_AndListedForDesigner()
    {
        DataSources.ListDataSources().Select(d => d.Code).Should().Contain([LookupDataSourceProvider.ProviderCode, PublishedFormsDataSourceProvider.ProviderCode]);
        DataSources.ListAsyncFunctions().Select(f => f.Name).Should().Contain([MySubmissionsTotalFunction.FunctionName, MySubmissionsTodayFunction.FunctionName]);
    }

    // ===================== 資料來源 dfm.forms =====================

    [Fact]
    public async Task PublishedForms_ListsOnlyPublishedFormsTheActorCanFill()
    {
        await PublishAsync("OPEN_FORM", SimpleBuilder());
        await PublishAsync("QC_ONLY", SimpleBuilder(), allowedRoles: "QC");
        // 只建立、未發佈的表單不應出現
        await Catalog.CreateAsync(new CreateFormRequest { Code = "NOT_PUBLISHED", Name = "未發佈" }, Designer, default);

        var forAlice = (await DataSources.GetOptionsAsync(PublishedFormsDataSourceProvider.ProviderCode, new DataSourceOptionsRequest(), Alice, default)).Value;
        var forQc = (await DataSources.GetOptionsAsync(PublishedFormsDataSourceProvider.ProviderCode, new DataSourceOptionsRequest(), QcStaff, default)).Value;

        forAlice.Select(o => o.Value).Should().BeEquivalentTo(["OPEN_FORM"]);
        forQc.Select(o => o.Value).Should().BeEquivalentTo(["OPEN_FORM", "QC_ONLY"]);
    }

    [Fact]
    public async Task PublishedForms_CategoryParameter_FiltersByCategory()
    {
        await PublishAsync("LAB_A", SimpleBuilder(), category: "LAB");
        await PublishAsync("HR_A", SimpleBuilder(), category: "HR");

        var result = await DataSources.GetOptionsAsync(
            PublishedFormsDataSourceProvider.ProviderCode,
            new DataSourceOptionsRequest { Parameters = new Dictionary<string, string> { ["category"] = "LAB" } }, Alice, default);

        result.Value.Select(o => o.Value).Should().BeEquivalentTo(["LAB_A"]);
    }

    [Fact]
    public async Task SelectField_BoundToPublishedForms_AcceptsKnownCode_AndRejectsUnknown()
    {
        await PublishAsync("TARGET", SimpleBuilder());
        var versionId = await PublishAsync("APPLY",
            SimpleBuilder(dataSource: new FieldDataSource { Code = PublishedFormsDataSourceProvider.ProviderCode }));

        var ok = await Submissions.CreateAsync(Request(versionId, "TARGET"), submit: true, Alice, default);
        ok.IsSuccess.Should().BeTrue(ok.IsFailure ? ok.Error.Message : null);
        ok.Value.Data["related_label"]!.GetValue<string>().Should().Be("表單 TARGET");

        var bad = await Submissions.CreateAsync(Request(versionId, "NO_SUCH_FORM"), submit: true, Alice, default);
        bad.IsFailure.Should().BeTrue();
        ((ValidationError)bad.Error).Errors.Should().Contain(e => e.Code == "related");
    }

    // ===================== 非同步函式 =====================

    [Fact]
    public async Task MySubmissionsTotal_BlocksSecondSubmission_PerUser()
    {
        var versionId = await PublishAsync("ONCE", SimpleBuilder("ASYNC(\"my_submissions_total\") > 0"));

        (await Submissions.CreateAsync(Request(versionId), submit: true, Alice, default)).IsSuccess.Should().BeTrue();

        var second = await Submissions.CreateAsync(Request(versionId), submit: true, Alice, default);
        second.IsFailure.Should().BeTrue();
        ((ValidationError)second.Error).Errors.Should().Contain(e => e.Code == "title" && e.Message.Contains("上限"));

        // 其他使用者不受影響
        (await Submissions.CreateAsync(Request(versionId), submit: true, Bob, default)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task MySubmissionsTotal_DoesNotCountDraftsOrVoided()
    {
        var versionId = await PublishAsync("ONCE_DRAFT", SimpleBuilder("ASYNC(\"my_submissions_total\") > 0"));

        // 草稿不算（存草稿不跑驗證，也不會累計）
        (await Submissions.CreateAsync(Request(versionId), submit: false, Alice, default)).IsSuccess.Should().BeTrue();
        (await Submissions.CreateAsync(Request(versionId), submit: true, Alice, default)).IsSuccess.Should().BeTrue();

        // 作廢後不再占用名額
        var submitted = await Db.Submissions.SingleAsync(s => s.Status == SubmissionStatus.Submitted);
        submitted.Status = SubmissionStatus.Voided;
        await Db.SaveChangesAsync();

        (await Submissions.CreateAsync(Request(versionId), submit: true, Alice, default)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task MySubmissionsToday_CountsOnlyTodayInTaipei()
    {
        var versionId = await PublishAsync("DAILY", SimpleBuilder("ASYNC(\"my_submissions_today\") >= 1"));

        (await Submissions.CreateAsync(Request(versionId), submit: true, Alice, default)).IsSuccess.Should().BeTrue();
        (await Submissions.CreateAsync(Request(versionId), submit: true, Alice, default)).IsFailure.Should().BeTrue("今日已達上限");

        // 把已送出的紀錄改成三天前：今日名額釋放
        var submitted = await Db.Submissions.SingleAsync(s => s.Status == SubmissionStatus.Submitted);
        submitted.SubmittedAtUtc = DateTimeOffset.UtcNow.AddDays(-3);
        await Db.SaveChangesAsync();

        (await Submissions.CreateAsync(Request(versionId), submit: true, Alice, default)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Rule_UsingUnknownAsyncFunction_IsRejectedAtPublish()
    {
        var form = (await Catalog.CreateAsync(new CreateFormRequest { Code = "UNKNOWN_FN", Name = "未知函式" }, Designer, default)).Value;
        var saved = await Catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = SimpleBuilder("ASYNC(\"no_such_function\") > 0") }, Designer, default);
        var draftId = saved.Value.Summary.Id;

        var submit = await Catalog.SubmitVersionAsync(draftId, new SubmitVersionRequest(null), Designer, default);

        submit.IsFailure.Should().BeTrue("設計器只能引用已登記的非同步函式");
    }
}
