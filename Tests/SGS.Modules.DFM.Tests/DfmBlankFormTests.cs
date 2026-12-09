using System.Text;
using FluentAssertions;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Application.Services;
using SGSFramework.Core.Errors;
using SGSFramework.DynamicForms.Builder;
using SGSFramework.DynamicForms.Schema;
using Xunit;

namespace SGS.Modules.DFM.Tests;

/// <summary>M5：空白表單 PDF（紙本填寫用）。</summary>
public sealed partial class DfmSecurityHardeningTests
{
    internal static FormBuilderModel RichBuilder() => new()
    {
        Title = "請購單",
        Description = "請於領料前填妥並簽名",
        Steps =
        [
            new BuilderStep { Id = "s1", Title = "基本資料", Fields =
            [
                new BuilderField { Key = "title", Label = "主旨", Component = FieldComponent.Text, Required = true },
                new BuilderField { Key = "date", Label = "請購日期", Component = FieldComponent.Date },
                new BuilderField { Key = "type", Label = "類別", Component = FieldComponent.Radio, Options = [new FieldOption { Value = "n", Label = "一般" }, new FieldOption { Value = "u", Label = "急件" }] },
                new BuilderField { Key = "reason", Label = "原因", Component = FieldComponent.TextArea },
            ] },
            new BuilderStep { Id = "s2", Title = "明細與簽名", Fields =
            [
                new BuilderField { Key = "items", Label = "品項明細", Component = FieldComponent.Repeater, Columns =
                [
                    new BuilderField { Key = "name", Label = "品名", Component = FieldComponent.Text },
                    new BuilderField { Key = "qty", Label = "數量", Component = FieldComponent.Number },
                ] },
                new BuilderField { Key = "docs", Label = "附件", Component = FieldComponent.FileUpload },
                new BuilderField { Key = "sign", Label = "簽名", Component = FieldComponent.Signature },
            ] },
        ],
    };

    [Fact]
    public async Task Blank_Pdf_Is_Generated_From_Published_Schema_And_Respects_Fill_Rules()
    {
        var catalog = Get<FormCatalogService>();
        var form = (await catalog.CreateAsync(new CreateFormRequest { Code = "BLANK_FORM", Name = "請購單", AllowedRoles = "QC" }, Designer, default)).Value;

        var exports = Get<SubmissionExportService>();
        var qc = new DfmActor("u-qc", "qc", new HashSet<string>(["QC"]));

        // 尚未發佈：不可列印
        (await exports.BlankPdfAsync(form.Id, qc, default)).Error.Type.Should().Be(ErrorType.Conflict);

        var draft = (await catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = RichBuilder() }, Designer, default)).Value;
        await catalog.SubmitVersionAsync(draft.Summary.Id, new SubmitVersionRequest(null), Designer, default);
        await catalog.ApproveAsync(draft.Summary.Id, new ReviewRequest("ok"), Approver, default);

        var pdf = await exports.BlankPdfAsync(form.Id, qc, default);
        pdf.IsSuccess.Should().BeTrue();
        Encoding.ASCII.GetString(pdf.Value.Content, 0, 4).Should().Be("%PDF");
        pdf.Value.FileName.Should().Be("BLANK_FORM_v1_blank.pdf");
        ShouldHaveLogged(DfmAuditActions.ExportBlank, "u-qc");

        // 角色不符：與填寫相同，被拒
        (await exports.BlankPdfAsync(form.Id, Alice, default)).Error.Type.Should().Be(ErrorType.Forbidden);

        var dir = Environment.GetEnvironmentVariable("DFM_DUMP_DIR");
        if (!string.IsNullOrEmpty(dir)) File.WriteAllBytes(Path.Combine(dir, "blank.pdf"), pdf.Value.Content);
    }
}
