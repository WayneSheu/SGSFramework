using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.RUL.Application.Contracts;
using SGS.Modules.RUL.Application.Services;
using SGS.Modules.RUL.Infrastructure.Dbcontexts;
using SGS.Modules.RUL.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Governance;
using SGSFramework.Core.Rules;
using SGSFramework.Core.Workflows;
using SGSFramework.RuleEngine;
using Xunit;

namespace SGS.Modules.RUL.Tests;

internal sealed class FakeGovernance(bool rulEnabled) : IWorkflowGovernanceSettings
{
    public Task<bool> IsContractSeparationRequiredAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    public Task<bool> IsCrDualSignoffRequiredAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    public Task<bool> IsDfmApprovalRequiredAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    public Task<bool> IsDfmWorkflowEnabledAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
    public Task<bool> IsWorkflowEnabledAsync(string moduleCode, CancellationToken cancellationToken = default) =>
        Task.FromResult(rulEnabled && moduleCode == WorkflowModuleKeys.Rul);
    public bool DefaultContractSeparationRequired => true;
    public bool DefaultCrDualSignoffRequired => true;
    public bool DefaultDfmApprovalRequired => true;
    public bool DefaultDfmWorkflowEnabled => false;
}

internal sealed class FakeLauncher : IWorkflowLauncher
{
    public bool Available { get; set; } = true;
    public bool Published { get; set; } = true;
    public bool StartSucceeds { get; set; } = true;
    public WorkflowProcessState State { get; set; } = WorkflowProcessState.Running;
    public List<WorkflowStartRequest> Started { get; } = [];
    public List<string> Withdrawn { get; } = [];

    public bool IsAvailable => Available;
    public Task<bool> HasPublishedDefinitionAsync(string definitionKey, CancellationToken cancellationToken = default) => Task.FromResult(Published);

    public Task<WorkflowStartResult> StartAsync(WorkflowStartRequest request, CancellationToken cancellationToken = default)
    {
        Started.Add(request);
        return Task.FromResult(StartSucceeds ? WorkflowStartResult.Ok(Guid.NewGuid()) : WorkflowStartResult.Fail("未設定簽核人"));
    }

    public Task<bool> WithdrawAsync(string businessModule, string businessKey, string byUserId, string? reason, CancellationToken cancellationToken = default)
    {
        Withdrawn.Add(businessKey);
        return Task.FromResult(true);
    }

    public Task<WorkflowProcessState> GetStateAsync(string businessModule, string businessKey, CancellationToken cancellationToken = default) => Task.FromResult(State);
}

/// <summary>RUL 變更核准改走工作流程（M3-1）：起單守門、結案回呼、抽單與開關關閉時維持內建審批</summary>
public class RuleWorkflowIntegrationTests
{
    private static (RuleAdminService Svc, RulWorkflowCompletionHandler Handler, RULDbContext Db, FakeLauncher Launcher) Create(bool enabled = true)
    {
        var services = new ServiceCollection();
        var dbName = Guid.NewGuid().ToString();
        var launcher = new FakeLauncher();
        services.AddMemoryCache();
        services.AddDbContext<RULDbContext>(o => o.UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        services.AddDynamicRuleEngine();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<RuleSnapshotProvider>();
        services.AddSingleton<IWorkflowGovernanceSettings>(new FakeGovernance(enabled));
        services.AddSingleton<IWorkflowLauncher>(launcher);
        var sp = services.BuildServiceProvider();
        var db = sp.GetRequiredService<RULDbContext>();
        var snap = new RuleSnapshotProvider(sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<IMemoryCache>(), TimeProvider.System);
        var svc = new RuleAdminService(db, sp.GetRequiredService<IRuleExpressionValidator>(), sp.GetRequiredService<IRuleTargetCatalog>(),
            sp.GetRequiredService<IRuleTester>(), snap, TimeProvider.System, sp);
        return (svc, new RulWorkflowCompletionHandler(svc), db, launcher);
    }

    private static RuleInput Pricing() => new()
    {
        Name = "VIP 85 折", Domain = RuleDomain.Pricing, Kind = RuleKind.Pricing, TargetEntity = "SampleRuleTarget",
        ConditionExpr = "user.Level >= 3 && target.TotalAmount >= 3000", ActionExpr = "0.85m", Priority = 10
    };

    private static SubmitChangeRequest NewRule() => new() { ChangeType = RuleChangeType.Create, Proposed = Pricing(), Reason = "新增 VIP 折扣" };

    private static WorkflowCompletedEvent Done(long id, WorkflowOutcome outcome, string? by = "Bob", string? comment = "同意") =>
        new(Guid.NewGuid(), "RUL", id.ToString(), outcome, "u-bob", by, comment, DateTimeOffset.UtcNow);

    [Fact]
    public async Task Submit_With_Workflow_Starts_Process_With_ChangeId_As_BusinessKey()
    {
        var (svc, _, _, launcher) = Create();
        var r = await svc.SubmitChangeAsync("alice", NewRule(), default, "u-alice");

        r.IsSuccess.Should().BeTrue();
        r.Value!.InWorkflow.Should().BeTrue();
        var req = launcher.Started.Should().ContainSingle().Subject;
        req.DefinitionKey.Should().Be("rul.change.approval");
        req.BusinessModule.Should().Be("RUL");
        req.BusinessKey.Should().Be(r.Value.Id.ToString());
        req.InitiatorUserId.Should().Be("u-alice");
        req.Title.Should().Contain("新增").And.Contain("VIP 85 折");
    }

    [Theory]
    [InlineData(false, true, true)]   // 開關關閉
    [InlineData(true, false, true)]   // 模組未安裝
    [InlineData(true, true, false)]   // 流程未發佈
    public async Task Submit_Falls_Back_To_Builtin_When_Workflow_Unavailable(bool enabled, bool available, bool published)
    {
        var (svc, _, _, launcher) = Create(enabled);
        launcher.Available = available;
        launcher.Published = published;

        var r = await svc.SubmitChangeAsync("alice", NewRule(), default, "u-alice");

        r.IsSuccess.Should().BeTrue();
        r.Value!.InWorkflow.Should().BeFalse();
        launcher.Started.Should().BeEmpty();
    }

    [Fact]
    public async Task Submit_Without_UserId_Uses_Builtin()
    {
        var (svc, _, _, launcher) = Create();
        (await svc.SubmitChangeAsync("alice", NewRule(), default)).IsSuccess.Should().BeTrue();
        launcher.Started.Should().BeEmpty();
    }

    [Fact]
    public async Task Start_Failure_Removes_Change_And_Reports_Error()
    {
        var (svc, _, db, launcher) = Create();
        launcher.StartSucceeds = false;

        var r = await svc.SubmitChangeAsync("alice", NewRule(), default, "u-alice");

        r.IsSuccess.Should().BeFalse();
        r.Error!.Detail.Should().Contain("無法啟動簽核流程");
        (await db.ChangeRequests.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Direct_Approve_And_Reject_Are_Blocked_While_In_Workflow()
    {
        var (svc, _, _, _) = Create();
        var c = (await svc.SubmitChangeAsync("alice", NewRule(), default, "u-alice")).Value!;

        (await svc.ApproveAsync("bob", c.Id, new ReviewRequest("ok"), default)).Error!.Code.Should().Be("RUL.IN_WORKFLOW");
        (await svc.RejectAsync("bob", c.Id, new ReviewRequest("no"), default)).Error!.Code.Should().Be("RUL.IN_WORKFLOW");
    }

    [Fact]
    public async Task Workflow_Approved_Creates_Rule_And_Is_Idempotent()
    {
        var (svc, handler, db, _) = Create();
        var c = (await svc.SubmitChangeAsync("alice", NewRule(), default, "u-alice")).Value!;

        await handler.OnCompletedAsync(Done(c.Id, WorkflowOutcome.Approved), default);
        await handler.OnCompletedAsync(Done(c.Id, WorkflowOutcome.Approved), default); // Outbox 重送

        (await db.Rules.CountAsync()).Should().Be(1);
        var change = await db.ChangeRequests.SingleAsync();
        change.Status.Should().Be(RuleChangeStatus.Approved);
        change.ReviewedBy.Should().Be("Bob");
        change.ReviewComment.Should().Contain("工作流程").And.Contain("同意");
        (await db.Versions.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Workflow_Approval_Does_Not_Compare_Names_With_Requester()
    {
        // 工作流程已排除申請人；回呼不再以顯示名稱比對，避免名稱巧合誤擋
        var (svc, handler, db, _) = Create();
        var c = (await svc.SubmitChangeAsync("same-name", NewRule(), default, "u-1")).Value!;

        await handler.OnCompletedAsync(Done(c.Id, WorkflowOutcome.Approved, by: "same-name"), default);

        (await db.ChangeRequests.SingleAsync()).Status.Should().Be(RuleChangeStatus.Approved);
    }

    [Fact]
    public async Task Workflow_Rejected_Without_Comment_Still_Records_Reason()
    {
        var (svc, handler, db, _) = Create();
        var c = (await svc.SubmitChangeAsync("alice", NewRule(), default, "u-alice")).Value!;

        await handler.OnCompletedAsync(Done(c.Id, WorkflowOutcome.Rejected, comment: null), default);

        var change = await db.ChangeRequests.SingleAsync();
        change.Status.Should().Be(RuleChangeStatus.Rejected);
        change.ReviewComment.Should().Contain("工作流程");
        (await db.Rules.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Cancel_Withdraws_Workflow_And_Later_Withdrawn_Event_Is_Ignored()
    {
        var (svc, handler, db, launcher) = Create();
        var c = (await svc.SubmitChangeAsync("alice", NewRule(), default, "u-alice")).Value!;

        (await svc.CancelAsync("alice", c.Id, default, "u-alice")).IsSuccess.Should().BeTrue();
        launcher.Withdrawn.Should().Contain(c.Id.ToString());

        await handler.OnCompletedAsync(Done(c.Id, WorkflowOutcome.Withdrawn), default);
        (await db.ChangeRequests.SingleAsync()).Status.Should().Be(RuleChangeStatus.Cancelled);
    }

    [Fact]
    public async Task Late_Approved_Event_After_Cancel_Does_Not_Apply_Rule()
    {
        var (svc, handler, db, _) = Create();
        var c = (await svc.SubmitChangeAsync("alice", NewRule(), default, "u-alice")).Value!;
        await svc.CancelAsync("alice", c.Id, default, "u-alice");

        await handler.OnCompletedAsync(Done(c.Id, WorkflowOutcome.Approved), default);

        (await db.Rules.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Builtin_Path_Unchanged_When_Not_In_Workflow()
    {
        var (svc, _, _, launcher) = Create(enabled: false);
        launcher.State = WorkflowProcessState.None;
        var c = (await svc.SubmitChangeAsync("alice", NewRule(), default, "u-alice")).Value!;

        (await svc.ApproveAsync("bob", c.Id, new ReviewRequest("ok"), default)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Search_Marks_Pending_Rows_In_Workflow()
    {
        var (svc, _, _, _) = Create();
        await svc.SubmitChangeAsync("alice", NewRule(), default, "u-alice");

        var page = await svc.SearchChangesAsync(new ChangeSearchRequest(), default);
        page.Items.Should().ContainSingle().Which.InWorkflow.Should().BeTrue();
    }
}
