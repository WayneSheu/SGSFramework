using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Application.Extensions;
using SGS.Modules.DFM.Application.Rules;
using SGS.Modules.DFM.Application.Services;
using SGS.Modules.DFM.Infrastructure.Dbcontexts;
using SGS.Modules.DFM.Infrastructure.Entities;
using SGSFramework.Core.Errors;
using SGSFramework.DynamicForms.Builder;
using SGSFramework.DynamicForms.Schema;
using Xunit;

namespace SGS.Modules.DFM.Tests;

/// <summary>DFM 服務層：版本流轉（Maker-Checker）、填寫管線（伺服器重算 / 清除隱藏 / 選項檢查 / 單號 / 擁有者）。</summary>
public sealed class DfmServiceTests : IAsyncDisposable
{
    private static readonly DfmActor Designer = new("u-designer", "designer", new HashSet<string>());
    private static readonly DfmActor Approver = new("u-approver", "approver", new HashSet<string>());
    private static readonly DfmActor Alice = new("u-alice", "alice", new HashSet<string>(["QC"]));
    private static readonly DfmActor Bob = new("u-bob", "bob", new HashSet<string>(["QC"]));
    private static readonly DfmActor Admin = new("u-admin", "admin", new HashSet<string>(), CanReadAllSubmissions: true, CanVoidSubmissions: true);

    private readonly ServiceProvider _sp;
    private readonly AsyncServiceScope _scope;

    public DfmServiceTests()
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
    private DFMDbContext Db => _scope.ServiceProvider.GetRequiredService<DFMDbContext>();

    private static FormBuilderModel OrderBuilder() => new()
    {
        Title = "檢驗申請",
        Steps =
        [
            new BuilderStep
            {
                Id = "basic",
                Title = "基本資料",
                Fields =
                [
                    new BuilderField { Key = "applicant", Label = "申請人", Component = FieldComponent.Text, Required = true, Indexed = true },
                    new BuilderField { Key = "category", Label = "類別", Component = FieldComponent.Select, Required = true,
                        Options = [new() { Value = "N", Label = "一般" }, new() { Value = "U", Label = "急件" }] },
                    new BuilderField
                    {
                        Key = "urgentReason", Label = "急件原因", Component = FieldComponent.TextArea, Required = true,
                        VisibleWhen = new ConditionGroup { Conditions = [new() { Field = "category", Operator = ConditionOperator.Equals, Value = JsonValue.Create("U") }] },
                    },
                ],
            },
            new BuilderStep
            {
                Id = "items",
                Title = "明細",
                Fields =
                [
                    new BuilderField
                    {
                        Key = "items", Label = "項目", Component = FieldComponent.Repeater, MinRows = 1,
                        Columns =
                        [
                            new BuilderField { Key = "name", Label = "品名", Component = FieldComponent.Text, Required = true },
                            new BuilderField { Key = "qty", Label = "數量", Component = FieldComponent.Number },
                            new BuilderField { Key = "price", Label = "單價", Component = FieldComponent.Number },
                            new BuilderField { Key = "amount", Label = "金額", Component = FieldComponent.Formula, FormulaText = "{qty} * {price}", Precision = 2 },
                        ],
                    },
                    new BuilderField { Key = "total", Label = "合計", Component = FieldComponent.Formula, FormulaText = "SUM({items.amount})", Indexed = true },
                ],
            },
        ],
    };

    /// <summary>建立表單 → 存草稿 → 送審 → 他人核准，回傳 (表單, 發佈版本)。</summary>
    private async Task<(FormDefinitionDto Form, Guid VersionId)> PublishedFormAsync(string code = "QC_ORDER", string? roles = null)
    {
        var form = (await Catalog.CreateAsync(new CreateFormRequest { Code = code, Name = "檢驗申請", AllowedRoles = roles }, Designer, default)).Value;
        var draft = (await Catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = OrderBuilder() }, Designer, default)).Value;
        (await Catalog.SubmitVersionAsync(draft.Summary.Id, new SubmitVersionRequest("v1"), Designer, default)).IsSuccess.Should().BeTrue();
        (await Catalog.ApproveAsync(draft.Summary.Id, new ReviewRequest("ok"), Approver, default)).IsSuccess.Should().BeTrue();
        return ((await Catalog.GetAsync(form.Id, default)).Value, draft.Summary.Id);
    }

    private static JsonObject OrderData(string category = "N") => new()
    {
        ["applicant"] = "王小明",
        ["category"] = category,
        ["urgentReason"] = "趕出貨",
        ["items"] = new JsonArray(new JsonObject { ["name"] = "A", ["qty"] = 2, ["price"] = 10.5, ["amount"] = 999 },
                                  new JsonObject { ["name"] = "B", ["qty"] = 1, ["price"] = 3, ["amount"] = 0 }),
        ["total"] = 123456,
        ["hacker"] = "x",
    };

    // ===================== 版本流轉 =====================

    [Fact]
    public async Task Submitter_Cannot_Approve_Own_Version()
    {
        var form = (await Catalog.CreateAsync(new CreateFormRequest { Code = "SELF_TEST", Name = "自核" }, Designer, default)).Value;
        var draft = (await Catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = OrderBuilder() }, Designer, default)).Value;
        (await Catalog.SubmitVersionAsync(draft.Summary.Id, new SubmitVersionRequest(null), Designer, default)).Value.Summary.Status
            .Should().Be(FormVersionStatus.PendingApproval);

        var self = await Catalog.ApproveAsync(draft.Summary.Id, new ReviewRequest(null), Designer, default);

        self.IsFailure.Should().BeTrue();
        self.Error.Type.Should().Be(ErrorType.Forbidden);
    }

    [Fact]
    public async Task Pending_Version_Cannot_Be_Edited_And_Reject_Requires_Comment()
    {
        var form = (await Catalog.CreateAsync(new CreateFormRequest { Code = "PEND_TEST", Name = "待審" }, Designer, default)).Value;
        var draft = (await Catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = OrderBuilder() }, Designer, default)).Value;
        await Catalog.SubmitVersionAsync(draft.Summary.Id, new SubmitVersionRequest(null), Designer, default);

        (await Catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = OrderBuilder() }, Designer, default)).Error.Type
            .Should().Be(ErrorType.Conflict);
        (await Catalog.RejectAsync(draft.Summary.Id, new ReviewRequest(" "), Approver, default)).Error.Type
            .Should().Be(ErrorType.Validation);
        (await Catalog.RejectAsync(draft.Summary.Id, new ReviewRequest("欄位不足"), Approver, default)).Value.Summary.Status
            .Should().Be(FormVersionStatus.Rejected);
    }

    [Fact]
    public async Task Approving_New_Version_Archives_Previous_Published()
    {
        var (form, v1) = await PublishedFormAsync();
        form.PublishedVersionId.Should().Be(v1);

        var builder = OrderBuilder();
        builder.Steps[0].Fields.Add(new BuilderField { Key = "remark", Label = "備註", Component = FieldComponent.Text });
        var v2 = (await Catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = builder }, Designer, default)).Value;
        v2.Summary.VersionNumber.Should().Be(2);
        await Catalog.SubmitVersionAsync(v2.Summary.Id, new SubmitVersionRequest(null), Designer, default);
        await Catalog.ApproveAsync(v2.Summary.Id, new ReviewRequest(null), Approver, default);

        (await Db.FormVersions.AsNoTracking().SingleAsync(v => v.Id == v1)).Status.Should().Be(FormVersionStatus.Archived);
        (await Catalog.GetAsync(form.Id, default)).Value.PublishedVersionId.Should().Be(v2.Summary.Id);
    }

    [Fact]
    public async Task Submit_Rejects_Invalid_Design_With_Field_Errors()
    {
        var form = (await Catalog.CreateAsync(new CreateFormRequest { Code = "BAD_TEST", Name = "錯誤" }, Designer, default)).Value;
        var builder = OrderBuilder();
        builder.Steps[1].Fields.Add(new BuilderField { Key = "loop", Label = "循環", Component = FieldComponent.Formula, FormulaText = "{loop} + 1" });
        var draft = (await Catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = builder }, Designer, default)).Value;

        var result = await Catalog.SubmitVersionAsync(draft.Summary.Id, new SubmitVersionRequest(null), Designer, default);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().BeOfType<ValidationError>();
    }

    // ===================== 填寫管線 =====================

    [Fact]
    public async Task Submit_Recalculates_Formulas_Clears_Hidden_And_Drops_Unknown_Keys()
    {
        var (_, versionId) = await PublishedFormAsync();

        var result = await Submissions.CreateAsync(new SaveSubmissionRequest { FormVersionId = versionId, Data = OrderData("N") }, submit: true, Alice, default);

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Message : null);
        var data = result.Value.Data;
        data["items"]![0]!["amount"]!.GetValue<decimal>().Should().Be(21m);
        data["total"]!.GetValue<decimal>().Should().Be(24m);
        data.ContainsKey("urgentReason").Should().BeTrue();
        data["urgentReason"].Should().BeNull("隱藏欄位的值必須被清除");
        data.ContainsKey("hacker").Should().BeFalse();
        data["category_label"]!.GetValue<string>().Should().Be("一般");
        result.Value.Status.Should().Be(SubmissionStatus.Submitted);
    }

    [Fact]
    public async Task Submit_Rejects_Value_Outside_Options_And_Missing_Required()
    {
        var (_, versionId) = await PublishedFormAsync();
        var data = OrderData("Z");
        data.Remove("applicant");

        var result = await Submissions.CreateAsync(new SaveSubmissionRequest { FormVersionId = versionId, Data = data }, submit: true, Alice, default);

        result.IsFailure.Should().BeTrue();
        var fields = ((ValidationError)result.Error).Errors.Select(e => e.Code).ToList();
        fields.Should().Contain("applicant").And.Contain("category");
    }

    [Fact]
    public async Task Draft_Skips_Validation_And_Has_No_Document_Number()
    {
        var (_, versionId) = await PublishedFormAsync();

        var result = await Submissions.CreateAsync(new SaveSubmissionRequest { FormVersionId = versionId, Data = new JsonObject() }, submit: false, Alice, default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(SubmissionStatus.Draft);
        result.Value.DocumentNo.Should().BeNull();
        result.Value.CanEdit.Should().BeTrue();
    }

    [Fact]
    public async Task Document_Numbers_Are_Sequential_And_Index_Is_Written()
    {
        var (_, versionId) = await PublishedFormAsync();

        var first = (await Submissions.CreateAsync(new SaveSubmissionRequest { FormVersionId = versionId, Data = OrderData() }, true, Alice, default)).Value;
        var second = (await Submissions.CreateAsync(new SaveSubmissionRequest { FormVersionId = versionId, Data = OrderData() }, true, Bob, default)).Value;

        first.DocumentNo.Should().MatchRegex(@"^QC_ORDER-\d{8}-0001$");
        second.DocumentNo.Should().MatchRegex(@"^QC_ORDER-\d{8}-0002$");
        var index = await Db.SubmissionIndex.AsNoTracking().Where(i => i.SubmissionId == first.Id).ToListAsync();
        index.Should().Contain(i => i.FieldKey == "applicant" && i.StringValue == "王小明");
        index.Should().Contain(i => i.FieldKey == "total" && i.NumberValue == 24m);
    }

    [Fact]
    public async Task Users_Only_See_Their_Own_Submissions_Without_ReadAll()
    {
        var (_, versionId) = await PublishedFormAsync();
        var alices = (await Submissions.CreateAsync(new SaveSubmissionRequest { FormVersionId = versionId, Data = OrderData() }, true, Alice, default)).Value;
        await Submissions.CreateAsync(new SaveSubmissionRequest { FormVersionId = versionId, Data = OrderData() }, true, Bob, default);

        (await Submissions.GetAsync(alices.Id, Bob, default)).Error.Type.Should().Be(ErrorType.NotFound);
        (await Submissions.GetAsync(alices.Id, Admin, default)).IsSuccess.Should().BeTrue();
        (await Submissions.SearchAsync(new SubmissionSearchRequest(), Bob, default)).Total.Should().Be(1);
        (await Submissions.SearchAsync(new SubmissionSearchRequest(), Admin, default)).Total.Should().Be(2);
    }

    [Fact]
    public async Task Role_Restricted_Form_Blocks_Other_Roles()
    {
        var (form, versionId) = await PublishedFormAsync("LAB_ONLY", roles: "LAB");

        (await Submissions.NewAsync(form.Id, Alice, default)).Error.Type.Should().Be(ErrorType.Forbidden);
        (await Submissions.CreateAsync(new SaveSubmissionRequest { FormVersionId = versionId, Data = OrderData() }, true, Alice, default))
            .Error.Type.Should().Be(ErrorType.Forbidden);
    }

    [Fact]
    public async Task Void_Requires_Permission_And_Reason()
    {
        var (_, versionId) = await PublishedFormAsync();
        var sub = (await Submissions.CreateAsync(new SaveSubmissionRequest { FormVersionId = versionId, Data = OrderData() }, true, Alice, default)).Value;

        (await Submissions.VoidAsync(sub.Id, new VoidSubmissionRequest("重複"), Alice, default)).Error.Type.Should().Be(ErrorType.Forbidden);
        (await Submissions.VoidAsync(sub.Id, new VoidSubmissionRequest(""), Admin, default)).Error.Type.Should().Be(ErrorType.Validation);
        (await Submissions.VoidAsync(sub.Id, new VoidSubmissionRequest("重複"), Admin, default)).Value.Status.Should().Be(SubmissionStatus.Voided);
    }

    [Fact]
    public async Task Void_By_User_Who_Cannot_See_The_Record_Is_NotFound_And_Does_Not_Change_It()
    {
        var (_, versionId) = await PublishedFormAsync();
        var sub = (await Submissions.CreateAsync(new SaveSubmissionRequest { FormVersionId = versionId, Data = OrderData() }, true, Alice, default)).Value;
        var voidOnly = new DfmActor("u-voider", "voider", new HashSet<string>(), CanReadAllSubmissions: false, CanVoidSubmissions: true);

        var r = await Submissions.VoidAsync(sub.Id, new VoidSubmissionRequest("越權"), voidOnly, default);

        r.Error.Type.Should().Be(ErrorType.NotFound);
        (await Submissions.GetAsync(sub.Id, Alice, default)).Value.Status.Should().Be(SubmissionStatus.Submitted);
    }

    [Fact]
    public async Task Void_With_Stale_RowVersion_Is_Conflict()
    {
        var (_, versionId) = await PublishedFormAsync();
        var sub = (await Submissions.CreateAsync(new SaveSubmissionRequest { FormVersionId = versionId, Data = OrderData() }, true, Alice, default)).Value;

        var stale = await Submissions.VoidAsync(sub.Id, new VoidSubmissionRequest("重複", Convert.ToBase64String([9, 9, 9])), Admin, default);

        stale.Error.Type.Should().Be(ErrorType.Conflict);
        (await Submissions.VoidAsync(sub.Id, new VoidSubmissionRequest("重複", sub.RowVersion), Admin, default)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task New_Submission_Must_Use_Current_Published_Version_But_Old_Draft_Can_Continue()
    {
        var (form, v1) = await PublishedFormAsync();
        var draft = (await Submissions.CreateAsync(new SaveSubmissionRequest { FormVersionId = v1, Data = OrderData() }, false, Alice, default)).Value;

        // 發佈 v2，v1 變成 Archived
        var v2 = (await Catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = OrderBuilder() }, Designer, default)).Value.Summary.Id;
        (await Catalog.SubmitVersionAsync(v2, new SubmitVersionRequest("v2"), Designer, default)).IsSuccess.Should().BeTrue();
        (await Catalog.ApproveAsync(v2, new ReviewRequest("ok"), Approver, default)).IsSuccess.Should().BeTrue();

        var request = new SaveSubmissionRequest { FormVersionId = v1, Data = OrderData() };
        var created = await Submissions.CreateAsync(request, true, Alice, default);
        created.Error.Code.Should().Be("DFM.VERSION_SUPERSEDED");
        (await Submissions.PrecheckAsync(request, null, Alice, default)).Error.Code.Should().Be("DFM.VERSION_SUPERSEDED");

        // 既有草稿仍可用原版本續填並送出
        (await Submissions.UpdateAsync(draft.Id, new SaveSubmissionRequest { FormVersionId = v1, Data = OrderData() }, true, Alice, default)).IsSuccess.Should().BeTrue();
        // 新版本可正常新建
        (await Submissions.CreateAsync(new SaveSubmissionRequest { FormVersionId = v2, Data = OrderData() }, true, Alice, default)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Submitted_Record_Cannot_Be_Edited()
    {
        var (_, versionId) = await PublishedFormAsync();
        var sub = (await Submissions.CreateAsync(new SaveSubmissionRequest { FormVersionId = versionId, Data = OrderData() }, true, Alice, default)).Value;

        var update = await Submissions.UpdateAsync(sub.Id, new SaveSubmissionRequest { FormVersionId = versionId, Data = OrderData() }, false, Alice, default);

        update.Error.Type.Should().Be(ErrorType.Conflict);
    }

    // ===================== 純函式規則 =====================

    [Theory]
    [InlineData("alice", "alice", true)]
    [InlineData("Alice", "alice", true)]
    [InlineData("alice", "bob", false)]
    [InlineData(null, "bob", false)]
    public void IsSelfApproval_Compares_Case_Insensitively(string? submitter, string reviewer, bool expected) =>
        DfmRules.IsSelfApproval(submitter, reviewer).Should().Be(expected);

    [Fact]
    public void FormatDocumentNo_Pads_Sequence()
    {
        var now = new DateTimeOffset(2026, 12, 8, 1, 0, 0, TimeSpan.Zero);
        DfmRules.FormatDocumentNo("QC", "yyyyMMdd", 4, now, 7).Should().Be("QC-20261208-0007");
    }
}
