using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Application.Extensions;
using SGS.Modules.DFM.Application.Services;
using SGS.Modules.DFM.Infrastructure.Dbcontexts;
using SGSFramework.DynamicForms.Builder;
using SGSFramework.DynamicForms.Schema;
using Xunit;

namespace SGS.Modules.DFM.Tests;

/// <summary>預設值 @today：新表單由伺服器 TimeProvider 帶入；唯讀時草稿續存與送出都不可被前端改寫。</summary>
public sealed class DfmSystemDefaultTests : IAsyncDisposable
{
    private static readonly DfmActor Designer = new("u-designer", "designer", new HashSet<string>());
    private static readonly DfmActor Approver = new("u-approver", "approver", new HashSet<string>());
    private static readonly DfmActor Alice = new("u-alice", "alice", new HashSet<string>());

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    // 2026-12-08 16:30 UTC ＝ 台北 2026-12-09 00:30
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 12, 8, 16, 30, 0, TimeSpan.Zero));
    private readonly ServiceProvider _sp;
    private readonly AsyncServiceScope _scope;

    public DfmSystemDefaultTests()
    {
        var services = new ServiceCollection();
        var dbName = Guid.NewGuid().ToString();
        services.AddDbContext<DFMDbContext>(o => o.UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        services.AddLogging();
        services.AddSingleton<TimeProvider>(_clock);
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

    private async Task<(Guid FormId, Guid VersionId)> PublishedAsync()
    {
        var builder = new FormBuilderModel
        {
            Title = "請購單",
            Steps =
            [
                new BuilderStep
                {
                    Id = "s1", Title = "基本",
                    Fields =
                    [
                        new BuilderField { Key = "name", Label = "請購者", Component = FieldComponent.Text },
                        new BuilderField { Key = "createdDate", Label = "建立日期", Component = FieldComponent.Date, Readonly = true, DefaultValue = JsonValue.Create("@today") },
                    ],
                },
            ],
        };
        var form = (await Catalog.CreateAsync(new CreateFormRequest { Code = "SYS_DEFAULT", Name = "請購單" }, Designer, default)).Value;
        var draft = (await Catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = builder }, Designer, default)).Value;
        (await Catalog.SubmitVersionAsync(draft.Summary.Id, new SubmitVersionRequest(null), Designer, default)).IsSuccess.Should().BeTrue();
        (await Catalog.ApproveAsync(draft.Summary.Id, new ReviewRequest("ok"), Approver, default)).IsSuccess.Should().BeTrue();
        return (form.Id, draft.Summary.Id);
    }

    private static string? DateOf(JsonObject data) => data["createdDate"]?.GetValue<string>();

    [Fact]
    public async Task New_submission_gets_server_date_in_taipei_time()
    {
        var (formId, _) = await PublishedAsync();

        var result = await Submissions.NewAsync(formId, Alice, default);

        result.IsSuccess.Should().BeTrue();
        DateOf(result.Value.Data).Should().Be("2026-12-09");
    }

    [Fact]
    public async Task Readonly_date_cannot_be_tampered_on_draft_save_and_stays_original_on_later_days()
    {
        var (_, versionId) = await PublishedAsync();
        var first = await Submissions.CreateAsync(new SaveSubmissionRequest
        {
            FormVersionId = versionId,
            Data = new JsonObject { ["name"] = "A", ["createdDate"] = "1999-01-01" },
        }, submit: false, Alice, default);
        first.IsSuccess.Should().BeTrue();
        DateOf(first.Value.Data).Should().Be("2026-12-09");

        _clock.Now = _clock.Now.AddDays(5); // 幾天後續填，並再次嘗試竄改
        var second = await Submissions.UpdateAsync(first.Value.Id, new SaveSubmissionRequest
        {
            FormVersionId = versionId,
            RowVersion = first.Value.RowVersion,
            Data = new JsonObject { ["name"] = "B", ["createdDate"] = "2030-05-05" },
        }, submit: true, Alice, default);

        second.IsSuccess.Should().BeTrue();
        DateOf(second.Value.Data).Should().Be("2026-12-09");
        second.Value.Data["name"]!.GetValue<string>().Should().Be("B");
    }

    [Fact]
    public async Task Precheck_shows_the_original_date_of_an_existing_draft()
    {
        var (_, versionId) = await PublishedAsync();
        var draft = await Submissions.CreateAsync(new SaveSubmissionRequest
        {
            FormVersionId = versionId,
            Data = new JsonObject { ["name"] = "A" },
        }, submit: false, Alice, default);
        _clock.Now = _clock.Now.AddDays(3);

        var precheck = await Submissions.PrecheckAsync(new SaveSubmissionRequest
        {
            FormVersionId = versionId,
            Data = new JsonObject { ["name"] = "A", ["createdDate"] = "2031-01-01" },
        }, draft.Value.Id, Alice, default);

        precheck.IsSuccess.Should().BeTrue();
        DateOf(precheck.Value.Data).Should().Be("2026-12-09");
    }
}
