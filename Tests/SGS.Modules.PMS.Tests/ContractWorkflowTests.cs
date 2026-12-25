using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.PMS.Application.Rules;
using SGS.Modules.PMS.Application.Services;
using SGS.Modules.PMS.Infrastructure.Dbcontexts;
using SGS.Modules.PMS.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Governance;
using SGSFramework.Core.Calendars;
using SGSFramework.Core.Workflows;
using Xunit;

namespace SGS.Modules.PMS.Tests;

internal sealed class FakeGovernance(bool contractEnabled, bool separation = true, string enabledModule = WorkflowModuleKeys.PmsContract) : IWorkflowGovernanceSettings
{
    public Task<bool> IsContractSeparationRequiredAsync(CancellationToken cancellationToken = default) => Task.FromResult(separation);
    public Task<bool> IsCrDualSignoffRequiredAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    public Task<bool> IsDfmApprovalRequiredAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    public Task<bool> IsDfmWorkflowEnabledAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
    public Task<bool> IsWorkflowEnabledAsync(string moduleCode, CancellationToken cancellationToken = default) =>
        Task.FromResult(contractEnabled && moduleCode == enabledModule);
    public bool DefaultContractSeparationRequired => true;
    public bool DefaultCrDualSignoffRequired => true;
    public bool DefaultDfmApprovalRequired => true;
    public bool DefaultDfmWorkflowEnabled => false;
}

internal sealed class FakeLauncher : IWorkflowLauncher
{
    public bool StartSucceeds { get; set; } = true;
    public WorkflowProcessState State { get; set; } = WorkflowProcessState.Running;
    public List<WorkflowStartRequest> Started { get; } = [];
    public List<string> Withdrawn { get; } = [];

    public bool IsAvailable => true;
    public Task<bool> HasPublishedDefinitionAsync(string definitionKey, CancellationToken cancellationToken = default) => Task.FromResult(true);

    public Task<WorkflowStartResult> StartAsync(WorkflowStartRequest request, CancellationToken cancellationToken = default)
    {
        Started.Add(request);
        return Task.FromResult(StartSucceeds ? WorkflowStartResult.Ok(Guid.NewGuid()) : WorkflowStartResult.Fail("解析不到簽核人"));
    }

    public Task<bool> WithdrawAsync(string businessModule, string businessKey, string byUserId, string? reason, CancellationToken cancellationToken = default)
    {
        Withdrawn.Add(businessKey);
        return Task.FromResult(true);
    }

    public Task<WorkflowProcessState> GetStateAsync(string businessModule, string businessKey, CancellationToken cancellationToken = default) => Task.FromResult(State);
}

/// <summary>合約核決改走工作流程（M3-2）：起單內容、復原、結案回寫、雜湊防竄改與週期防護</summary>
public class ContractWorkflowTests
{
    private static readonly Guid Sales = Guid.NewGuid();
    private static readonly Guid Pm = Guid.NewGuid();
    private static readonly Guid Exec = Guid.NewGuid();
    private static readonly Guid Legal = Guid.NewGuid();

    private sealed record Env(ContractService Svc, ContractWorkflowCompletionHandler Handler, PMSDbContext Db, FakeLauncher Launcher, Guid ContractId);

    private static async Task<Env> CreateAsync(bool enabled = true, bool withLegal = false, bool deviation = false, bool separation = true)
    {
        var services = new ServiceCollection();
        var dbName = Guid.NewGuid().ToString();
        var launcher = new FakeLauncher();
        services.AddDbContext<PMSDbContext>(o => o.UseInMemoryDatabase(dbName).ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        services.AddSingleton<IWorkflowLauncher>(launcher);
        var sp = services.BuildServiceProvider();
        var db = sp.GetRequiredService<PMSDbContext>();

        var id = Guid.NewGuid();
        var c = new Contract
        {
            Id = id, ContractNo = "CT-2026-001", Title = "測試合約", CustomerName = "測試客戶", TotalAmount = 1_000_000m,
            DeliveryDate = new DateOnly(2027, 6, 30), Status = ContractStatus.Reviewing, CreatedBy = "seed"
        };
        c.Members.Add(new ContractMember { Id = Guid.NewGuid(), ContractId = id, UserId = Sales, Role = ContractMemberRole.Sales, CreatedBy = "seed" });
        c.Members.Add(new ContractMember { Id = Guid.NewGuid(), ContractId = id, UserId = Pm, Role = ContractMemberRole.Pm, CreatedBy = "seed" });
        c.Members.Add(new ContractMember { Id = Guid.NewGuid(), ContractId = id, UserId = Exec, Role = ContractMemberRole.Executive, CreatedBy = "seed" });
        if (withLegal) c.Members.Add(new ContractMember { Id = Guid.NewGuid(), ContractId = id, UserId = Legal, Role = ContractMemberRole.Legal, CreatedBy = "seed" });
        foreach (var spec in ContractRules.ReviewCatalog)
        {
            var isDeviation = deviation && spec == ContractRules.ReviewCatalog[0];
            c.ReviewItems.Add(new ContractReviewItem
            {
                Id = Guid.NewGuid(), ContractId = id, Code = spec.Code, Result = isDeviation ? ReviewResult.Deviation : ReviewResult.Compliant,
                Note = isDeviation ? "客戶堅持" : null, CreatedBy = "seed"
            });
        }

        db.Contracts.Add(c);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var svc = new ContractService(db, new HolidayService(new NullWorkCalendarProvider()), TimeProvider.System, new FakeGovernance(enabled, separation), sp);
        return new Env(svc, new ContractWorkflowCompletionHandler(svc), db, launcher, id);
    }

    private static WorkflowStepOutcome Step(string node, int order, WorkflowStepResult result, Guid by, string? comment = null) =>
        new(node, node, order, result, by.ToString(), $"user-{node}", comment, DateTimeOffset.UtcNow);

    private static WorkflowCompletedEvent Done(Env env, int cycle, WorkflowOutcome outcome, params WorkflowStepOutcome[] steps) =>
        new(Guid.NewGuid(), WorkflowModuleKeys.PmsContract, ContractService.WorkflowKey(env.ContractId, cycle), outcome,
            steps.LastOrDefault()?.DecidedByUserId, steps.LastOrDefault()?.DecidedByName, steps.LastOrDefault()?.Comment, DateTimeOffset.UtcNow, steps);

    [Fact]
    public async Task Submit_Starts_Workflow_With_Member_Approvers_And_Needs_Legal_False()
    {
        var env = await CreateAsync();
        var r = await env.Svc.SubmitAsync(Pm, "pm-user", env.ContractId, default);

        r.IsSuccess.Should().BeTrue(r.Error?.Detail);
        r.Value!.Status.Should().Be(ContractStatus.PendingApproval);
        r.Value.InWorkflow.Should().BeTrue();
        r.Value.Actions.CanDecide.Should().BeFalse();

        var req = env.Launcher.Started.Should().ContainSingle().Subject;
        req.DefinitionKey.Should().Be("pms.contract.approval");
        req.BusinessModule.Should().Be("PMS_CONTRACT");
        req.BusinessKey.Should().Be($"{env.ContractId:N}-1");
        req.InitiatorUserId.Should().Be(Pm.ToString());
        req.Variables["needsLegal"].Should().Be(false);
        ((string[])req.Variables["pmApprovers"]!).Should().Equal(Pm.ToString());
        ((string[])req.Variables["execApprovers"]!).Should().Equal(Exec.ToString());
        ((string[])req.Variables["legalApprovers"]!).Should().BeEmpty();
        req.Variables["allowSelfApproval"].Should().Be(false);
    }

    [Fact]
    public async Task Submit_With_Deviation_Needs_Legal_And_Separation_Off_Relaxes_Variables()
    {
        var env = await CreateAsync(withLegal: true, deviation: true, separation: false);
        (await env.Svc.SubmitAsync(Pm, "pm-user", env.ContractId, default)).IsSuccess.Should().BeTrue();

        var vars = env.Launcher.Started.Single().Variables;
        vars["needsLegal"].Should().Be(true);
        ((string[])vars["legalApprovers"]!).Should().Equal(Legal.ToString());
        vars["allowSelfApproval"].Should().Be(true);
        vars["allowRepeatApprover"].Should().Be(true);
    }

    [Fact]
    public async Task Submit_Without_Workflow_Switch_Uses_Builtin()
    {
        var env = await CreateAsync(enabled: false);
        env.Launcher.State = WorkflowProcessState.None; // 未起單，沒有進行中的流程
        var r = await env.Svc.SubmitAsync(Pm, "pm-user", env.ContractId, default);

        r.IsSuccess.Should().BeTrue();
        r.Value!.InWorkflow.Should().BeFalse();
        env.Launcher.Started.Should().BeEmpty();
    }

    [Fact]
    public async Task Start_Failure_Reverts_Submit()
    {
        var env = await CreateAsync();
        env.Launcher.StartSucceeds = false;

        var r = await env.Svc.SubmitAsync(Pm, "pm-user", env.ContractId, default);

        r.IsSuccess.Should().BeFalse();
        var c = await env.Db.Contracts.AsNoTracking().SingleAsync();
        c.Status.Should().Be(ContractStatus.Reviewing);
        c.ApprovalCycle.Should().Be(0);
        c.SnapshotHash.Should().BeNull();
        (await env.Db.ContractEvents.AsNoTracking().AnyAsync(e => e.Message.Contains("送審已復原"))).Should().BeTrue();
    }

    [Fact]
    public async Task Direct_Decision_Is_Blocked_While_Workflow_Running()
    {
        var env = await CreateAsync();
        await env.Svc.SubmitAsync(Pm, "pm-user", env.ContractId, default);

        var r = await env.Svc.ReviewDecisionAsync(Pm, "pm-user", env.ContractId,
            new SGS.Modules.PMS.Application.Contracts.ContractReviewDecisionRequest(ContractApprovalStep.Pm, ApprovalDecision.Approved, null), default);

        r.IsSuccess.Should().BeFalse();
        r.Error!.Code.Should().Be("PMS.IN_WORKFLOW");
    }

    [Fact]
    public async Task Withdraw_Also_Withdraws_Workflow_With_Cycle_Key()
    {
        var env = await CreateAsync();
        await env.Svc.SubmitAsync(Pm, "pm-user", env.ContractId, default);

        var r = await env.Svc.WithdrawAsync(Pm, "pm-user", env.ContractId, new SGS.Modules.PMS.Application.Contracts.ContractDecisionRequest(ApprovalDecision.Returned, "要改條款"), default);

        r.IsSuccess.Should().BeTrue(r.Error?.Detail);
        env.Launcher.Withdrawn.Should().Equal($"{env.ContractId:N}-1");
    }

    [Fact]
    public async Task Approved_Outcome_Records_Each_Step_And_Is_Idempotent()
    {
        var env = await CreateAsync();
        await env.Svc.SubmitAsync(Pm, "pm-user", env.ContractId, default);
        var evt = Done(env, 1, WorkflowOutcome.Approved,
            Step("pm", 1, WorkflowStepResult.Approved, Pm, "初審通過"), Step("exec", 2, WorkflowStepResult.Approved, Exec, "核可"));

        await env.Handler.OnCompletedAsync(evt, default);
        await env.Handler.OnCompletedAsync(evt, default);

        var approvals = await env.Db.ContractApprovals.AsNoTracking().OrderBy(a => a.DecidedAt).ToListAsync();
        approvals.Should().HaveCount(2);
        approvals.Select(a => a.Step).Should().BeEquivalentTo([ContractApprovalStep.Pm, ContractApprovalStep.Executive]);
        approvals.Should().OnlyContain(a => a.Decision == ApprovalDecision.Approved && a.Cycle == 1);
        approvals.Single(a => a.Step == ContractApprovalStep.Pm).DecidedBy.Should().Be(Pm);

        var dto = (await env.Svc.GetAsync(Pm, env.ContractId, default)).Value!;
        dto.Status.Should().Be(ContractStatus.PendingApproval, "全部核准後仍待業務登錄簽約");
        dto.NextStep.Should().BeNull();
        dto.Actions.CanSign.Should().BeTrue();
    }

    [Fact]
    public async Task Approved_Without_Matching_Nodes_Backfills_Required_Steps()
    {
        var env = await CreateAsync();
        await env.Svc.SubmitAsync(Pm, "pm-user", env.ContractId, default);

        await env.Handler.OnCompletedAsync(Done(env, 1, WorkflowOutcome.Approved, Step("custom", 1, WorkflowStepResult.Approved, Exec)), default);

        (await env.Db.ContractApprovals.AsNoTracking().CountAsync()).Should().Be(2, "PM 與高階主管兩個必要步驟皆補記");
        (await env.Svc.GetAsync(Pm, env.ContractId, default)).Value!.Actions.CanSign.Should().BeTrue();
    }

    [Fact]
    public async Task Pm_Rejection_Returns_To_Negotiating()
    {
        var env = await CreateAsync();
        await env.Svc.SubmitAsync(Pm, "pm-user", env.ContractId, default);

        await env.Handler.OnCompletedAsync(Done(env, 1, WorkflowOutcome.Rejected, Step("pm", 1, WorkflowStepResult.Rejected, Pm, "條款需調整")), default);

        var c = await env.Db.Contracts.AsNoTracking().SingleAsync();
        c.Status.Should().Be(ContractStatus.Negotiating);
        c.SnapshotHash.Should().BeNull();
        (await env.Db.ContractApprovals.AsNoTracking().SingleAsync()).Decision.Should().Be(ApprovalDecision.Returned);
    }

    [Fact]
    public async Task Executive_Rejection_Cancels_Contract()
    {
        var env = await CreateAsync();
        await env.Svc.SubmitAsync(Pm, "pm-user", env.ContractId, default);

        await env.Handler.OnCompletedAsync(Done(env, 1, WorkflowOutcome.Rejected,
            Step("pm", 1, WorkflowStepResult.Approved, Pm), Step("exec", 2, WorkflowStepResult.Rejected, Exec, "不承接")), default);

        (await env.Db.Contracts.AsNoTracking().SingleAsync()).Status.Should().Be(ContractStatus.Cancelled);
        var approvals = await env.Db.ContractApprovals.AsNoTracking().ToListAsync();
        approvals.Should().HaveCount(2);
        approvals.Single(a => a.Step == ContractApprovalStep.Executive).Decision.Should().Be(ApprovalDecision.Rejected);
    }

    [Fact]
    public async Task Tampered_Content_Voids_Approval_And_Returns_To_Negotiating()
    {
        var env = await CreateAsync();
        await env.Svc.SubmitAsync(Pm, "pm-user", env.ContractId, default);

        // 送審後直接改動審閱結果（繞過 API 鎖定），快照雜湊不再相符
        var item = await env.Db.ContractReviewItems.FirstAsync();
        item.Note = "被偷改";
        await env.Db.SaveChangesAsync();
        env.Db.ChangeTracker.Clear();

        await env.Handler.OnCompletedAsync(Done(env, 1, WorkflowOutcome.Approved,
            Step("pm", 1, WorkflowStepResult.Approved, Pm), Step("exec", 2, WorkflowStepResult.Approved, Exec)), default);

        (await env.Db.Contracts.AsNoTracking().SingleAsync()).Status.Should().Be(ContractStatus.Negotiating);
        (await env.Db.ContractApprovals.AsNoTracking().CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Stale_Cycle_Event_Is_Ignored()
    {
        var env = await CreateAsync();
        await env.Svc.SubmitAsync(Pm, "pm-user", env.ContractId, default);

        await env.Handler.OnCompletedAsync(Done(env, 0, WorkflowOutcome.Rejected, Step("pm", 1, WorkflowStepResult.Rejected, Pm, "舊週期")), default);

        (await env.Db.Contracts.AsNoTracking().SingleAsync()).Status.Should().Be(ContractStatus.PendingApproval);
    }

    [Fact]
    public async Task Withdrawn_Event_Does_Nothing()
    {
        var env = await CreateAsync();
        await env.Svc.SubmitAsync(Pm, "pm-user", env.ContractId, default);

        await env.Handler.OnCompletedAsync(Done(env, 1, WorkflowOutcome.Withdrawn), default);

        (await env.Db.Contracts.AsNoTracking().SingleAsync()).Status.Should().Be(ContractStatus.PendingApproval);
    }
}
