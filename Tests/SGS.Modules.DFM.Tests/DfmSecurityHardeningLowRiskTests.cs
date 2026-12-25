using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Application.Rules;
using SGS.Modules.DFM.Application.Services;
using SGS.Modules.DFM.Infrastructure.Dbcontexts;
using SGS.Modules.DFM.Infrastructure.Entities;
using SGSFramework.Core.Errors;
using SGSFramework.DynamicForms.Builder;
using SGSFramework.DynamicForms.Schema;
using Xunit;

namespace SGS.Modules.DFM.Tests;

/// <summary>資安審查低風險修補：草稿上限（SEC-006）、選項限定表單宣告（SEC-007）、職責分離用 Id（SEC-008）、設計並行與規模（SEC-009）。</summary>
public sealed partial class DfmSecurityHardeningTests
{
    // ===================== SEC-006 =====================

    [Fact]
    public async Task Draft_Count_Per_User_Per_Form_Is_Limited_And_Unchanged_Resave_Adds_No_History()
    {
        await using var t = new DfmSecurityHardeningTests(new Dictionary<string, string?> { ["Dfm:MaxDraftsPerForm"] = "2" });
        var (_, versionId) = await t.PublishedAsync();

        var d1 = (await t.SaveAsync(versionId, Alice, submit: false, title: "a")).Value;
        (await t.SaveAsync(versionId, Alice, submit: false, title: "b")).IsSuccess.Should().BeTrue();
        (await t.SaveAsync(versionId, Alice, submit: false, title: "c")).Error.Code.Should().Be("DFM.DRAFT_LIMIT");
        (await t.SaveAsync(versionId, Bob, submit: false)).IsSuccess.Should().BeTrue("上限是每位使用者各自計算");
        (await t.SaveAsync(versionId, Alice, submit: true, title: "直接送出不佔草稿額度")).IsSuccess.Should().BeTrue();

        var db = t.Get<DFMDbContext>();
        var before = await db.SubmissionHistory.CountAsync(h => h.SubmissionId == d1.Id);
        var request = new SaveSubmissionRequest { FormVersionId = versionId, Data = new JsonObject { ["title"] = "a", ["docs"] = new JsonArray() } };
        (await t.Get<SubmissionService>().UpdateAsync(d1.Id, request, false, Alice, default)).IsSuccess.Should().BeTrue();
        (await db.SubmissionHistory.CountAsync(h => h.SubmissionId == d1.Id)).Should().Be(before, "內容沒變不應再新增歷程列");

        request.Data["title"] = "changed";
        (await t.Get<SubmissionService>().UpdateAsync(d1.Id, request, false, Alice, default)).IsSuccess.Should().BeTrue();
        (await db.SubmissionHistory.CountAsync(h => h.SubmissionId == d1.Id)).Should().Be(before + 1);
    }

    // ===================== SEC-007 =====================

    private async Task<Guid> PublishedWithLookupAsync(string code, string? roles = null)
    {
        var lookups = Get<LookupService>();
        await lookups.SaveAsync(null, new LookupItemInput { ListCode = "color", Value = "R", Label = "紅", IsEnabled = true }, Designer, default);
        await lookups.SaveAsync(null, new LookupItemInput { ListCode = "secret", Value = "S", Label = "機密項", IsEnabled = true }, Designer, default);
        var builder = new FormBuilderModel
        {
            Title = "選項",
            Steps = [new BuilderStep { Id = "s1", Title = "資料", Fields =
            [
                new BuilderField
                {
                    Key = "color", Label = "顏色", Component = FieldComponent.Select,
                    DataSource = new FieldDataSource { Code = "dfm.lookup", Parameters = new Dictionary<string, string> { ["list"] = "color" } },
                },
            ] }],
        };
        var catalog = Get<FormCatalogService>();
        var form = (await catalog.CreateAsync(new CreateFormRequest { Code = code, Name = "選項表單", AllowedRoles = roles }, Designer, default)).Value;
        var draft = (await catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = builder }, Designer, default)).Value;
        (await catalog.SubmitVersionAsync(draft.Summary.Id, new SubmitVersionRequest(null), Designer, default)).IsSuccess.Should().BeTrue();
        (await catalog.ApproveAsync(draft.Summary.Id, new ReviewRequest("ok"), Approver, default)).IsSuccess.Should().BeTrue();
        return draft.Summary.Id;
    }

    [Fact]
    public async Task Options_Are_Limited_To_Data_Sources_Declared_By_The_Form_Version()
    {
        var versionId = await PublishedWithLookupAsync("OPT_FORM");
        var svc = Get<SubmissionService>();
        var declared = new Dictionary<string, string> { ["list"] = "color" };

        var ok = await svc.OptionsForFormAsync("dfm.lookup", new DataSourceOptionsRequest { FormVersionId = versionId, Parameters = declared }, Alice, default);
        ok.Value.Should().ContainSingle().Which.Label.Should().Be("紅");

        // 竄改成其他清單：拒絕，不可藉此讀取未宣告的清單
        var other = await svc.OptionsForFormAsync("dfm.lookup",
            new DataSourceOptionsRequest { FormVersionId = versionId, Parameters = new Dictionary<string, string> { ["list"] = "secret" } }, Alice, default);
        other.Error.Code.Should().Be("DFM.DATASOURCE_NOT_DECLARED");

        // 該表單沒用到的資料來源
        (await svc.OptionsForFormAsync("dfm.forms", new DataSourceOptionsRequest { FormVersionId = versionId }, Alice, default))
            .Error.Code.Should().Be("DFM.DATASOURCE_NOT_DECLARED");

        // 沒帶版本、未知版本
        (await svc.OptionsForFormAsync("dfm.lookup", new DataSourceOptionsRequest { Parameters = declared }, Alice, default)).IsFailure.Should().BeTrue();
        (await svc.OptionsForFormAsync("dfm.lookup", new DataSourceOptionsRequest { FormVersionId = Guid.NewGuid(), Parameters = declared }, Alice, default)).IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task Options_Respect_Form_Role_Restriction()
    {
        var versionId = await PublishedWithLookupAsync("OPT_ROLE", roles: "LAB");
        var request = new DataSourceOptionsRequest { FormVersionId = versionId, Parameters = new Dictionary<string, string> { ["list"] = "color" } };

        (await Get<SubmissionService>().OptionsForFormAsync("dfm.lookup", request, Alice, default)).Error.Type.Should().Be(ErrorType.Forbidden);
        var lab = new DfmActor("u-lab", "lab", new HashSet<string>(["LAB"]));
        (await Get<SubmissionService>().OptionsForFormAsync("dfm.lookup", request, lab, default)).IsSuccess.Should().BeTrue();
    }

    // ===================== SEC-008 =====================

    [Theory]
    [InlineData("id-1", "same", "id-1", "other", true)]    // 同 Id、名稱不同（改名）→ 仍是自核
    [InlineData("id-1", "same", "id-2", "same", false)]    // 不同 Id、名稱相同（重名）→ 不是自核
    [InlineData(null, "same", "id-9", "SAME", true)]       // 舊資料無 Id：退回名稱比對
    [InlineData("", "a", "id-9", "b", false)]
    public void Self_Approval_Uses_User_Id_And_Falls_Back_To_Name(string? submittedById, string submittedBy, string reviewerId, string reviewerName, bool expected) =>
        DfmRules.IsSelfApproval(submittedById, submittedBy, reviewerId, reviewerName).Should().Be(expected);

    [Fact]
    public async Task Renamed_Submitter_Still_Cannot_Approve_Own_Version_And_Same_Name_Other_User_Can()
    {
        var catalog = Get<FormCatalogService>();
        var form = (await catalog.CreateAsync(new CreateFormRequest { Code = "SELF_ID", Name = "自核" }, Designer, default)).Value;
        var draft = (await catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = Builder() }, Designer, default)).Value;
        await catalog.SubmitVersionAsync(draft.Summary.Id, new SubmitVersionRequest(null), Designer, default);

        var renamedSelf = new DfmActor(Designer.UserId, "新名稱", new HashSet<string>());
        (await catalog.ApproveAsync(draft.Summary.Id, new ReviewRequest(null), renamedSelf, default)).Error.Type.Should().Be(ErrorType.Forbidden);

        var sameNameDifferentPerson = new DfmActor("u-someone-else", Designer.UserName, new HashSet<string>());
        (await catalog.ApproveAsync(draft.Summary.Id, new ReviewRequest("ok"), sameNameDifferentPerson, default)).IsSuccess.Should().BeTrue();
        (await Get<DFMDbContext>().FormVersions.SingleAsync(v => v.Id == draft.Summary.Id)).Should()
            .Match<FormVersion>(v => v.SubmittedById == Designer.UserId && v.ReviewedById == "u-someone-else");
    }

    // ===================== SEC-009 =====================

    [Fact]
    public async Task SaveDraft_With_Stale_RowVersion_Is_Conflict_And_Oversized_Design_Is_Rejected()
    {
        var catalog = Get<FormCatalogService>();
        var form = (await catalog.CreateAsync(new CreateFormRequest { Code = "CONC", Name = "並行" }, Designer, default)).Value;
        var first = (await catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = Builder() }, Designer, default)).Value;

        var stale = await catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = Builder(), RowVersion = Convert.ToBase64String([7, 7, 7]) }, Designer, default);
        stale.Error.Type.Should().Be(ErrorType.Conflict);
        (await catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = Builder(), RowVersion = first.RowVersion }, Designer, default)).IsSuccess.Should().BeTrue();

        var huge = new FormBuilderModel
        {
            Title = "大",
            Steps = [new BuilderStep { Id = "s1", Title = "s", Fields = [.. Enumerable.Range(0, 501).Select(i => new BuilderField { Key = $"f{i}", Label = "x", Component = FieldComponent.Text })] }],
        };
        var compiled = catalog.Compile(huge);
        compiled.Success.Should().BeFalse();
        compiled.Errors.Should().ContainSingle().Which.Message.Should().Contain("欄位數量");
        (await catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = huge }, Designer, default)).Error.Type.Should().Be(ErrorType.Validation);
    }
}
