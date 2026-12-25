using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SGS.Modules.PMS.Application.Services;
using SGS.Modules.PMS.Infrastructure.Dbcontexts;
using SGS.Modules.PMS.Infrastructure.Entities;
using SGSFramework.Core.Calendars;
using SGSFramework.Core.Workflows;
using Xunit;

namespace SGS.Modules.PMS.Tests;

/// <summary>M4：PMS 規則評估器（協力逾期、SSDLC 卡控）與風險登錄動作</summary>
public class PmsWorkflowM4Tests
{
    private static readonly Guid Pm = Guid.NewGuid();
    private static readonly Guid Be = Guid.NewGuid();
    private static readonly Guid Outsider = Guid.NewGuid();
    private static readonly byte[] Rv = [1, 2, 3, 4, 5, 6, 7, 8];

    private static PMSDbContext NewDb()
    {
        var services = new ServiceCollection();
        services.AddDbContext<PMSDbContext>(o => o.UseInMemoryDatabase(Guid.NewGuid().ToString()).ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        return services.BuildServiceProvider().GetRequiredService<PMSDbContext>();
    }

    private static WorkflowRuleContext RuleCtx(string key, IReadOnlyDictionary<string, object?> vars, string? arg = null) =>
        new(Guid.NewGuid(), "TST", "B", key, "n1", arg, Pm.ToString(), vars);

    private static WorkflowActionContext ActCtx(IReadOnlyDictionary<string, object?> vars, string? arg, Guid? processId = null) =>
        new(processId ?? Guid.NewGuid(), "TST", "B", "pms.risk.register", "n1", arg, "dk", Pm.ToString(), vars);

    private static async Task<Guid> SeedProjectAsync(PMSDbContext db)
    {
        var pid = Guid.NewGuid();
        var project = new Project { Id = pid, Code = "PRJ", Name = "測試專案", PmUserId = Pm, CreatedBy = "seed", RowVersion = Rv };
        project.Members.Add(new ProjectMember { Id = Guid.NewGuid(), ProjectId = pid, UserId = Pm, RaciRole = RaciRole.Pm, CreatedBy = "seed" });
        project.Members.Add(new ProjectMember { Id = Guid.NewGuid(), ProjectId = pid, UserId = Be, RaciRole = RaciRole.Be, CreatedBy = "seed" });
        db.Projects.Add(project);
        await db.SaveChangesAsync();
        return pid;
    }

    private static async Task<Guid> SeedContractWithCoopAsync(PMSDbContext db, int dueDaysAgo, bool completed = false)
    {
        var id = Guid.NewGuid();
        db.Contracts.Add(new Contract { Id = id, ContractNo = "C-1", Title = "合約", CustomerName = "客戶", CreatedBy = "seed", RowVersion = Rv });
        db.ContractCoopItems.Add(new ContractCoopItem
        {
            Id = Guid.NewGuid(), ContractId = id, Title = "提供測試環境",
            DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-dueDaysAgo)),
            Status = completed ? CoopStatus.Completed : CoopStatus.Pending, CreatedBy = "seed", RowVersion = Rv
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static CoopOverdueRuleEvaluator Coop(PMSDbContext db) => new(db, new HolidayService(new NullWorkCalendarProvider()), TimeProvider.System);

    [Fact]
    public async Task Coop_Overdue_Past_Notice_Deadline_Blocks()
    {
        var db = NewDb();
        var cid = await SeedContractWithCoopAsync(db, 30);
        var r = await Coop(db).EvaluateAsync(RuleCtx("pms.coop.overdue", new Dictionary<string, object?> { ["contractId"] = cid.ToString() }));
        r.Decision.Should().Be(WorkflowRuleDecision.Block);
        r.Outputs!["coopOverdueCount"].Should().Be(1);
    }

    [Fact]
    public async Task Coop_Not_Yet_Due_Passes()
    {
        var db = NewDb();
        var cid = await SeedContractWithCoopAsync(db, -5);
        (await Coop(db).EvaluateAsync(RuleCtx("pms.coop.overdue", new Dictionary<string, object?> { ["contractId"] = cid.ToString() }))).Decision
            .Should().Be(WorkflowRuleDecision.Pass);
    }

    [Fact]
    public async Task Coop_Completed_Items_Are_Ignored()
    {
        var db = NewDb();
        var cid = await SeedContractWithCoopAsync(db, 30, completed: true);
        (await Coop(db).EvaluateAsync(RuleCtx("pms.coop.overdue", new Dictionary<string, object?> { ["contractId"] = cid.ToString() }))).Decision
            .Should().Be(WorkflowRuleDecision.Pass);
    }

    [Fact]
    public async Task Coop_Missing_Variable_Or_Contract_Requires_Manual_Review()
    {
        var db = NewDb();
        (await Coop(db).EvaluateAsync(RuleCtx("pms.coop.overdue", new Dictionary<string, object?>()))).Decision.Should().Be(WorkflowRuleDecision.ManualReview);
        (await Coop(db).EvaluateAsync(RuleCtx("pms.coop.overdue", new Dictionary<string, object?> { ["contractId"] = Guid.NewGuid().ToString() }))).Decision
            .Should().Be(WorkflowRuleDecision.ManualReview);
    }

    [Fact]
    public async Task Gate_Blocks_When_Earlier_Gate_Not_Approved_And_Passes_When_All_Approved()
    {
        var db = NewDb();
        var pid = await SeedProjectAsync(db);
        db.ProjectGates.Add(new ProjectGate { Id = Guid.NewGuid(), ProjectId = pid, Gate = GateKind.Design, Status = GateStatus.Approved, CreatedBy = "seed" });
        db.ProjectGates.Add(new ProjectGate { Id = Guid.NewGuid(), ProjectId = pid, Gate = GateKind.Build, Status = GateStatus.Pending, CreatedBy = "seed" });
        await db.SaveChangesAsync();
        var eval = new SsdlcGateRuleEvaluator(db);
        var vars = new Dictionary<string, object?> { ["projectId"] = pid.ToString() };

        (await eval.EvaluateAsync(RuleCtx("pms.gate.ssdlc", vars, "Verification"))).Decision.Should().Be(WorkflowRuleDecision.Block);
        (await eval.EvaluateAsync(RuleCtx("pms.gate.ssdlc", vars, "Build"))).Decision.Should().Be(WorkflowRuleDecision.Pass);

        var build = await db.ProjectGates.FirstAsync(g => g.Gate == GateKind.Build);
        build.Status = GateStatus.Approved;
        await db.SaveChangesAsync();
        (await eval.EvaluateAsync(RuleCtx("pms.gate.ssdlc", vars, "Verification"))).Decision.Should().Be(WorkflowRuleDecision.Pass);
    }

    [Fact]
    public async Task Gate_Bad_Argument_Or_No_Records_Requires_Manual_Review()
    {
        var db = NewDb();
        var pid = await SeedProjectAsync(db);
        var eval = new SsdlcGateRuleEvaluator(db);
        var vars = new Dictionary<string, object?> { ["projectId"] = pid.ToString() };
        (await eval.EvaluateAsync(RuleCtx("pms.gate.ssdlc", vars, "Nope"))).Decision.Should().Be(WorkflowRuleDecision.ManualReview);
        (await eval.EvaluateAsync(RuleCtx("pms.gate.ssdlc", vars, "Build"))).Decision.Should().Be(WorkflowRuleDecision.ManualReview);
    }

    private static RiskRegisterActionHandler Risk(PMSDbContext db) => new(db, TimeProvider.System, NullLogger<RiskRegisterActionHandler>.Instance);

    [Fact]
    public async Task Risk_Register_Creates_Once_And_Is_Idempotent()
    {
        var db = NewDb();
        var pid = await SeedProjectAsync(db);
        var vars = new Dictionary<string, object?> { ["projectId"] = pid.ToString() };
        var processId = Guid.NewGuid();
        var arg = """{"title":"協力事項逾期","level":"High","mitigation":"寄送通知"}""";

        (await Risk(db).ExecuteAsync(ActCtx(vars, arg, processId))).Success.Should().BeTrue();
        (await Risk(db).ExecuteAsync(ActCtx(vars, arg, processId))).Success.Should().BeTrue();

        var risk = await db.RiskItems.AsNoTracking().SingleAsync();
        risk.Level.Should().Be(RiskLevel.High);
        risk.OwnerUserId.Should().Be(Pm, "未指定負責人時取專案 PM");
        risk.Title.Should().StartWith("協力事項逾期");
        risk.Mitigation.Should().Be("寄送通知");
    }

    [Fact]
    public async Task Risk_Register_Fails_On_Missing_Project_Bad_Json_Or_Outsider_Owner()
    {
        var db = NewDb();
        var pid = await SeedProjectAsync(db);
        var vars = new Dictionary<string, object?> { ["projectId"] = pid.ToString() };

        (await Risk(db).ExecuteAsync(ActCtx(new Dictionary<string, object?>(), null))).Success.Should().BeFalse();
        (await Risk(db).ExecuteAsync(ActCtx(vars, "{bad"))).Success.Should().BeFalse();
        (await Risk(db).ExecuteAsync(ActCtx(vars, $$"""{"ownerUserId":"{{Outsider}}"}"""))).Success.Should().BeFalse();
        (await db.RiskItems.AnyAsync()).Should().BeFalse();
    }
}
