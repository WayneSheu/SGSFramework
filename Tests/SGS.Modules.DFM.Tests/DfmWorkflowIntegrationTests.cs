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
using SGSFramework.Core.Errors;
using SGSFramework.Core.Workflows;
using SGSFramework.DynamicForms.Builder;
using SGSFramework.DynamicForms.Schema;
using Xunit;

namespace SGS.Modules.DFM.Tests;

/// <summary>DFM 版本核准改走工作流程（WFL）：開關、起單、流程中擋直接核准、結案回呼冪等、撤回同步抽單。</summary>
public sealed class DfmWorkflowIntegrationTests
{
    private static readonly DfmActor Designer = new("u-designer", "designer", new HashSet<string>());
    private static readonly DfmActor Reviewer = new("u-reviewer", "reviewer", new HashSet<string>());

    private sealed record Harness(ServiceProvider Root, AsyncServiceScope Scope, IWorkflowLauncher Launcher) : IAsyncDisposable
    {
        public FormCatalogService Catalog => Scope.ServiceProvider.GetRequiredService<FormCatalogService>();

        public async ValueTask DisposeAsync()
        {
            await Scope.DisposeAsync();
            await Root.DisposeAsync();
        }
    }

    private static Harness Build(bool useWorkflow, bool launcherAvailable = true, bool published = true, WorkflowStartResult? startResult = null)
    {
        var services = new ServiceCollection();
        var dbName = Guid.NewGuid().ToString();
        services.AddDbContext<DFMDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddLogging();
        services.AddModuleDfmApplication(new ConfigurationBuilder().Build());

        var governance = Substitute.For<IWorkflowGovernanceSettings>();
        governance.IsDfmApprovalRequiredAsync(Arg.Any<CancellationToken>()).Returns(true);
        governance.IsDfmWorkflowEnabledAsync(Arg.Any<CancellationToken>()).Returns(useWorkflow);
        services.AddSingleton(governance);

        var launcher = Substitute.For<IWorkflowLauncher>();
        launcher.IsAvailable.Returns(launcherAvailable);
        launcher.HasPublishedDefinitionAsync(FormCatalogService.WorkflowDefinitionKey, Arg.Any<CancellationToken>()).Returns(published);
        launcher.StartAsync(Arg.Any<WorkflowStartRequest>(), Arg.Any<CancellationToken>()).Returns(startResult ?? WorkflowStartResult.Ok(Guid.NewGuid()));
        services.AddSingleton(launcher);

        var root = services.BuildServiceProvider();
        return new Harness(root, root.CreateAsyncScope(), launcher);
    }

    private static async Task<FormVersionDto> SubmitDraftAsync(FormCatalogService catalog, string code = "WF")
    {
        var form = (await catalog.CreateAsync(new CreateFormRequest { Code = code, Name = "流程" }, Designer, default)).Value!;
        var builder = new FormBuilderModel
        {
            Title = "流程",
            Steps = [new BuilderStep { Id = "s", Title = "s", Fields = [new BuilderField { Key = "a", Label = "A", Component = FieldComponent.Text }] }],
        };
        var draft = (await catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = builder }, Designer, default)).Value!;
        var submitted = await catalog.SubmitVersionAsync(draft.Summary.Id, new SubmitVersionRequest(null), Designer, default);
        submitted.IsSuccess.Should().BeTrue(submitted.IsSuccess ? null : submitted.Error.Message);
        return submitted.Value!;
    }

    private static WorkflowCompletedEvent Completed(Guid versionId, WorkflowOutcome outcome, string? comment = null) =>
        new(Guid.NewGuid(), "DFM", FormCatalogService.WorkflowKey(versionId), outcome, "u-boss", "主管", comment, DateTimeOffset.UtcNow);

    [Fact]
    public async Task Toggle_Off_Keeps_Builtin_Maker_Checker()
    {
        await using var h = Build(useWorkflow: false);
        var v = await SubmitDraftAsync(h.Catalog);
        v.Summary.Status.Should().Be(FormVersionStatus.PendingApproval);
        await h.Launcher.DidNotReceive().StartAsync(Arg.Any<WorkflowStartRequest>(), Arg.Any<CancellationToken>());
        (await h.Catalog.ApproveAsync(v.Summary.Id, new ReviewRequest(null), Reviewer, default)).Value!.Summary.Status.Should().Be(FormVersionStatus.Published);
    }

    [Fact]
    public async Task Toggle_On_Without_Published_Definition_Falls_Back()
    {
        await using var h = Build(useWorkflow: true, published: false);
        await SubmitDraftAsync(h.Catalog);
        await h.Launcher.DidNotReceive().StartAsync(Arg.Any<WorkflowStartRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Toggle_On_Starts_Workflow_And_Blocks_Direct_Approval()
    {
        await using var h = Build(useWorkflow: true);
        var v = await SubmitDraftAsync(h.Catalog);
        await h.Launcher.Received(1).StartAsync(
            Arg.Is<WorkflowStartRequest>(r => r.BusinessModule == "DFM" && r.BusinessKey == FormCatalogService.WorkflowKey(v.Summary.Id) && r.InitiatorUserId == Designer.UserId),
            Arg.Any<CancellationToken>());

        h.Launcher.GetStateAsync("DFM", FormCatalogService.WorkflowKey(v.Summary.Id), Arg.Any<CancellationToken>()).Returns(WorkflowProcessState.Running);
        var direct = await h.Catalog.ApproveAsync(v.Summary.Id, new ReviewRequest(null), Reviewer, default);
        direct.Error.Code.Should().Be("DFM.IN_WORKFLOW");
        (await h.Catalog.RejectAsync(v.Summary.Id, new ReviewRequest("x"), Reviewer, default)).Error.Code.Should().Be("DFM.IN_WORKFLOW");
    }

    [Fact]
    public async Task Failed_Workflow_Start_Reverts_To_Draft()
    {
        await using var h = Build(useWorkflow: true, startResult: WorkflowStartResult.Fail("解析不到簽核人"));
        var form = (await h.Catalog.CreateAsync(new CreateFormRequest { Code = "WF2", Name = "流程" }, Designer, default)).Value!;
        var builder = new FormBuilderModel
        {
            Title = "流程",
            Steps = [new BuilderStep { Id = "s", Title = "s", Fields = [new BuilderField { Key = "a", Label = "A", Component = FieldComponent.Text }] }],
        };
        var draft = (await h.Catalog.SaveDraftAsync(form.Id, new SaveDraftRequest { Builder = builder }, Designer, default)).Value!;
        var submitted = await h.Catalog.SubmitVersionAsync(draft.Summary.Id, new SubmitVersionRequest(null), Designer, default);
        submitted.IsSuccess.Should().BeFalse();
        submitted.Error.Type.Should().Be(ErrorType.Unprocessable);
        (await h.Catalog.GetVersionAsync(draft.Summary.Id, default)).Value!.Summary.Status.Should().Be(FormVersionStatus.Draft);
    }

    [Fact]
    public async Task Approved_Outcome_Publishes_Once_Idempotently()
    {
        await using var h = Build(useWorkflow: true);
        var v = await SubmitDraftAsync(h.Catalog);
        var evt = Completed(v.Summary.Id, WorkflowOutcome.Approved, "同意");

        await h.Catalog.ApplyWorkflowOutcomeAsync(evt, default);
        await h.Catalog.ApplyWorkflowOutcomeAsync(evt, default); // Outbox 重送
        var after = (await h.Catalog.GetVersionAsync(v.Summary.Id, default)).Value!;
        after.Summary.Status.Should().Be(FormVersionStatus.Published);
    }

    [Fact]
    public async Task Rejected_Outcome_Marks_Version_Rejected()
    {
        await using var h = Build(useWorkflow: true);
        var v = await SubmitDraftAsync(h.Catalog);
        await h.Catalog.ApplyWorkflowOutcomeAsync(Completed(v.Summary.Id, WorkflowOutcome.Rejected, "欄位不足"), default);
        (await h.Catalog.GetVersionAsync(v.Summary.Id, default)).Value!.Summary.Status.Should().Be(FormVersionStatus.Rejected);
    }

    [Fact]
    public async Task Stale_Event_Is_Ignored_When_A_New_Process_Is_Running()
    {
        await using var h = Build(useWorkflow: true);
        var v = await SubmitDraftAsync(h.Catalog);
        h.Launcher.GetStateAsync("DFM", FormCatalogService.WorkflowKey(v.Summary.Id), Arg.Any<CancellationToken>()).Returns(WorkflowProcessState.Running);
        await h.Catalog.ApplyWorkflowOutcomeAsync(Completed(v.Summary.Id, WorkflowOutcome.Withdrawn), default);
        (await h.Catalog.GetVersionAsync(v.Summary.Id, default)).Value!.Summary.Status.Should().Be(FormVersionStatus.PendingApproval);
    }

    [Fact]
    public async Task Cancel_By_Submitter_Withdraws_Workflow()
    {
        await using var h = Build(useWorkflow: true);
        var v = await SubmitDraftAsync(h.Catalog);
        (await h.Catalog.CancelVersionAsync(v.Summary.Id, Designer, default)).Value!.Summary.Status.Should().Be(FormVersionStatus.Draft);
        await h.Launcher.Received(1).WithdrawAsync("DFM", FormCatalogService.WorkflowKey(v.Summary.Id), Designer.UserId, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }
}
