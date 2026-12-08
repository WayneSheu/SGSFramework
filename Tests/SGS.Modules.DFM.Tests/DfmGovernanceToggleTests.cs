using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Application.Extensions;
using SGS.Modules.DFM.Application.Services;
using SGS.Modules.DFM.Infrastructure.Dbcontexts;
using SGS.Modules.DFM.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Governance;
using SGSFramework.DynamicForms.Builder;
using SGSFramework.DynamicForms.Schema;
using Xunit;

namespace SGS.Modules.DFM.Tests;

/// <summary>系統配置「動態表單：版本發佈核准」動態開關（core.SystemSettings，經 IWorkflowGovernanceSettings 取得）。</summary>
public sealed class DfmGovernanceToggleTests
{
    private static readonly DfmActor Designer = new("u-designer", "designer", new HashSet<string>());

    private static async Task<FormVersionStatus> SubmitAsync(bool? approvalRequired)
    {
        var services = new ServiceCollection();
        var dbName = Guid.NewGuid().ToString();
        services.AddDbContext<DFMDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddLogging();
        services.AddModuleDfmApplication(new ConfigurationBuilder().Build());
        if (approvalRequired is { } required)
        {
            var governance = Substitute.For<IWorkflowGovernanceSettings>();
            governance.IsDfmApprovalRequiredAsync(Arg.Any<CancellationToken>()).Returns(required);
            services.AddSingleton(governance);
        }

        await using var sp = services.BuildServiceProvider();
        await using var scope = sp.CreateAsyncScope();
        var catalog = scope.ServiceProvider.GetRequiredService<FormCatalogService>();
        var form = (await catalog.CreateAsync(new CreateFormRequest { Code = "GOV", Name = "開關" }, Designer, default)).Value;
        var builder = new FormBuilderModel
        {
            Title = "開關",
            Steps = [new BuilderStep { Id = "s", Title = "s", Fields = [new BuilderField { Key = "a", Label = "A", Component = FieldComponent.Text }] }],
        };
        var draft = (await catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = builder }, Designer, default)).Value;
        return (await catalog.SubmitVersionAsync(draft.Summary.Id, new SubmitVersionRequest(null), Designer, default)).Value.Summary.Status;
    }

    [Fact]
    public async Task Disabled_Toggle_Publishes_Immediately() =>
        (await SubmitAsync(approvalRequired: false)).Should().Be(FormVersionStatus.Published);

    [Fact]
    public async Task Enabled_Toggle_Requires_Approval() =>
        (await SubmitAsync(approvalRequired: true)).Should().Be(FormVersionStatus.PendingApproval);

    [Fact]
    public async Task Without_Governance_Service_Falls_Back_To_Options_Default() =>
        (await SubmitAsync(approvalRequired: null)).Should().Be(FormVersionStatus.PendingApproval);
}
