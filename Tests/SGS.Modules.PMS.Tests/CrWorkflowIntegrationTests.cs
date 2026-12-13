using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.PMS.Application.Contracts;
using SGS.Modules.PMS.Application.Services;
using SGS.Modules.PMS.Infrastructure.Dbcontexts;
using SGS.Modules.PMS.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Governance;
using SGSFramework.Core.Calendars;
using SGSFramework.Core.Workflows;
using Xunit;

namespace SGS.Modules.PMS.Tests;

/// <summary>CR 內部簽核改走工作流程（M3-3）：決策後起單、駁回退回待決策、結案寫入簽核紀錄、客戶 CR 仍待客戶簽核</summary>
public class CrWorkflowIntegrationTests
{
    private static readonly Guid Pm = Guid.NewGuid();
    private static readonly Guid Tl = Guid.NewGuid();
    private static readonly byte[] Rv = [1, 2, 3, 4, 5, 6, 7, 8];
    private static readonly string RvText = Convert.ToBase64String(Rv);

    private sealed record Env(ChangeRequestService Svc, CrWorkflowCompletionHandler Handler, PMSDbContext Db, FakeLauncher Launcher, Guid CrId);

    private static async Task<Env> CreateAsync(bool enabled = true, CrKind kind = CrKind.Internal)
    {
        var services = new ServiceCollection();
        var dbName = Guid.NewGuid().ToString();
        var launcher = new FakeLauncher();
        services.AddDbContext<PMSDbContext>(o => o.UseInMemoryDatabase(dbName).ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        services.AddSingleton<IWorkflowLauncher>(launcher);
        var sp = services.BuildServiceProvider();
        var db = sp.GetRequiredService<PMSDbContext>();

        var pid = Guid.NewGuid();
        var project = new Project { Id = pid, Code = "PRJ", Name = "測試專案", PmUserId = Pm, TechLeadUserId = Tl, CreatedBy = "seed", RowVersion = Rv };
        project.Members.Add(new ProjectMember { Id = Guid.NewGuid(), ProjectId = pid, UserId = Pm, RaciRole = RaciRole.Pm, CreatedBy = "seed" });
        project.Members.Add(new ProjectMember { Id = Guid.NewGuid(), ProjectId = pid, UserId = Tl, RaciRole = RaciRole.TechLead, CreatedBy = "seed" });
        db.Projects.Add(project);

        var crId = Guid.NewGuid();
        db.ChangeRequests.Add(new ChangeRequest
        {
            Id = crId, ProjectId = pid, CrNo = "PRJ-CR-001", Kind = kind, Status = CrStatus.PendingDecision, Title = "調整", Description = "說明",
            RequesterUserId = Pm, ReceivedAt = DateTimeOffset.UtcNow, EvalDueAt = DateTimeOffset.UtcNow.AddDays(2), CreatedBy = "seed", RowVersion = Rv,
            Assessment = new CrImpactAssessment
            {
                Id = Guid.NewGuid(), ChangeRequestId = crId, AffectedLayers = "Application", EvaluatedBy = Tl, EvaluatedAt = DateTimeOffset.UtcNow,
                HoursBe = 8, HoursFe = 4, HoursVerify = 2, CreatedBy = "seed"
            }
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var svc = new ChangeRequestService(db, new HolidayService(new NullWorkCalendarProvider()), TimeProvider.System,
            new FakeGovernance(enabled, enabledModule: WorkflowModuleKeys.PmsCr), sp);
        return new Env(svc, new CrWorkflowCompletionHandler(svc), db, launcher, crId);
    }

    private static DecideCrRequest Swap() => new(CrDecision.B_Swap, false, null, null, "移出任務 X", "資源調配", RvText);

    private static WorkflowStepOutcome Step(string node, int order, WorkflowStepResult result, Guid by, string? comment = null) =>
        new(node, node, order, result, by.ToString(), $"user-{node}", comment, DateTimeOffset.UtcNow);

    private static async Task<WorkflowCompletedEvent> DoneAsync(Env env, WorkflowOutcome outcome, params WorkflowStepOutcome[] steps)
    {
        var hash = (await env.Db.ChangeRequests.AsNoTracking().FirstAsync(c => c.Id == env.CrId)).ContentHash ?? "x";
        return new(Guid.NewGuid(), WorkflowModuleKeys.PmsCr, ChangeRequestService.WorkflowKey(env.CrId, hash), outcome,
            steps.LastOrDefault()?.DecidedByUserId, steps.LastOrDefault()?.DecidedByName, steps.LastOrDefault()?.Comment, DateTimeOffset.UtcNow, steps);
    }

    [Fact]
    public async Task Decide_Starts_Workflow_With_Approver_Variables()
    {
        var env = await CreateAsync();
        var r = await env.Svc.DecideAsync(Pm, "pm", env.CrId, Swap(), default);

        r.IsSuccess.Should().BeTrue();
        r.Value!.Status.Should().Be(CrStatus.PendingSign);
        r.Value.InWorkflow.Should().BeTrue();
        r.Value.Actions.CanSign.Should().BeFalse();
        var req = env.Launcher.Started.Single();
        req.DefinitionKey.Should().Be("pms.cr.approval");
        req.BusinessModule.Should().Be(WorkflowModuleKeys.PmsCr);
        ((string[])req.Variables["pmApprovers"]!).Should().Equal(Pm.ToString());
        ((string[])req.Variables["techLeadApprovers"]!).Should().Equal(Tl.ToString());
    }

    [Fact]
    public async Task Decide_Without_Switch_Uses_Builtin()
    {
        var env = await CreateAsync(enabled: false);
        env.Launcher.State = WorkflowProcessState.None;
        var r = await env.Svc.DecideAsync(Pm, "pm", env.CrId, Swap(), default);

        r.IsSuccess.Should().BeTrue();
        env.Launcher.Started.Should().BeEmpty();
        r.Value!.InWorkflow.Should().BeFalse();
    }

    [Fact]
    public async Task Start_Failure_Reverts_Decision()
    {
        var env = await CreateAsync();
        env.Launcher.StartSucceeds = false;
        var r = await env.Svc.DecideAsync(Pm, "pm", env.CrId, Swap(), default);

        r.IsSuccess.Should().BeFalse();
        var cr = await env.Db.ChangeRequests.AsNoTracking().FirstAsync();
        cr.Status.Should().Be(CrStatus.PendingDecision);
        cr.Decision.Should().BeNull();
        cr.ContentHash.Should().BeNull();
    }

    [Fact]
    public async Task Direct_Sign_Is_Blocked_While_In_Workflow()
    {
        var env = await CreateAsync();
        var decided = await env.Svc.DecideAsync(Pm, "pm", env.CrId, Swap(), default);
        var r = await env.Svc.SignAsync(Pm, "pm", env.CrId, new SignCrRequest(decided.Value!.ContentHash!, null, RvText), default);

        r.IsSuccess.Should().BeFalse();
        r.Error!.Code.Should().Be("PMS.IN_WORKFLOW");
    }

    [Fact]
    public async Task Approved_Records_Both_Signoffs_And_Approves_Internal_Cr()
    {
        var env = await CreateAsync();
        await env.Svc.DecideAsync(Pm, "pm", env.CrId, Swap(), default);
        env.Db.ChangeTracker.Clear();
        var done = await DoneAsync(env, WorkflowOutcome.Approved, Step("pm", 1, WorkflowStepResult.Approved, Pm), Step("tl", 2, WorkflowStepResult.Approved, Tl));

        await env.Handler.OnCompletedAsync(done);
        await env.Handler.OnCompletedAsync(done); // 冪等

        var cr = await env.Db.ChangeRequests.Include(c => c.Signoffs).AsNoTracking().FirstAsync();
        cr.Status.Should().Be(CrStatus.Approved);
        cr.Signoffs.Select(s => s.Role).Should().BeEquivalentTo([CrSignRole.Pm, CrSignRole.TechLead]);
        cr.Signoffs.Should().OnlyContain(s => s.ContentHash == cr.ContentHash);
    }

    [Fact]
    public async Task Customer_Cr_Stays_PendingSign_Awaiting_Customer()
    {
        var env = await CreateAsync(kind: CrKind.Customer);
        await env.Svc.DecideAsync(Pm, "pm", env.CrId, new DecideCrRequest(CrDecision.B_Swap, false, 1000m, null, "移出任務 X", "資源調配", RvText), default);
        env.Db.ChangeTracker.Clear();
        var done = await DoneAsync(env, WorkflowOutcome.Approved, Step("pm", 1, WorkflowStepResult.Approved, Pm), Step("tl", 2, WorkflowStepResult.Approved, Tl));

        await env.Handler.OnCompletedAsync(done);

        var cr = await env.Db.ChangeRequests.Include(c => c.Signoffs).AsNoTracking().FirstAsync();
        cr.Status.Should().Be(CrStatus.PendingSign);
        cr.Signoffs.Should().HaveCount(2);
    }

    [Fact]
    public async Task Rejected_Returns_To_PendingDecision()
    {
        var env = await CreateAsync();
        await env.Svc.DecideAsync(Pm, "pm", env.CrId, Swap(), default);
        env.Db.ChangeTracker.Clear();
        var done = await DoneAsync(env, WorkflowOutcome.Rejected, Step("pm", 1, WorkflowStepResult.Rejected, Pm, "範圍不合理"));

        await env.Handler.OnCompletedAsync(done);

        var cr = await env.Db.ChangeRequests.Include(c => c.Events).AsNoTracking().FirstAsync();
        cr.Status.Should().Be(CrStatus.PendingDecision);
        cr.Decision.Should().BeNull();
        cr.ContentHash.Should().BeNull();
        cr.Events.Should().Contain(e => e.Detail != null && e.Detail.Contains("範圍不合理"));
    }

    [Fact]
    public async Task Stale_Hash_Or_Withdrawn_Is_Ignored()
    {
        var env = await CreateAsync();
        await env.Svc.DecideAsync(Pm, "pm", env.CrId, Swap(), default);
        env.Db.ChangeTracker.Clear();

        var stale = new WorkflowCompletedEvent(Guid.NewGuid(), WorkflowModuleKeys.PmsCr, ChangeRequestService.WorkflowKey(env.CrId, "deadbeefdeadbeef"),
            WorkflowOutcome.Approved, null, null, null, DateTimeOffset.UtcNow, [Step("pm", 1, WorkflowStepResult.Approved, Pm)]);
        await env.Handler.OnCompletedAsync(stale);
        await env.Handler.OnCompletedAsync(await DoneAsync(env, WorkflowOutcome.Withdrawn));

        (await env.Db.ChangeRequests.AsNoTracking().FirstAsync()).Status.Should().Be(CrStatus.PendingSign);
    }
}
