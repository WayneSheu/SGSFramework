using System.Runtime.CompilerServices;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using SGS.Modules.QTN.Application.Services;
using SGS.Modules.QTN.Infrastructure.Dbcontexts;
using SGS.Modules.QTN.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Abstractions.Governance;
using SGSFramework.Core.ProjectContracts;
using SGSFramework.Core.Workflows;
using Xunit;

namespace SGS.Modules.QTN.Tests;

/// <summary>報價審批改走工作流程（M3-4）：結案回寫審批關卡、雜湊防竄改、輪次防護與冪等</summary>
public class QuoteWorkflowCompletionTests
{
    private static readonly Guid Tl = Guid.NewGuid();
    private static readonly Guid Sm = Guid.NewGuid();
    private static readonly Guid Pmo = Guid.NewGuid();
    private static readonly byte[] Rv = [1, 2, 3, 4, 5, 6, 7, 8];

    private sealed record Env(QuoteService Svc, QuoteWorkflowCompletionHandler Handler, QTNDbContext Db, Guid QuoteId);

    private static async Task<Env> CreateAsync(params ApprovalRole[] route)
    {
        var options = new DbContextOptionsBuilder<QTNDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        var db = new QTNDbContext(options);

        var oppId = Guid.NewGuid();
        var quoteId = Guid.NewGuid();
        var custId = Guid.NewGuid();
        db.Customers.Add(new Customer { Id = custId, Code = "C1", Name = "客戶", CreatedBy = "seed", RowVersion = Rv });
        db.Opportunities.Add(new Opportunity { Id = oppId, CustomerId = custId, OpportunityNo = "OPP-1", Title = "商機", CreatedBy = "seed", RowVersion = Rv });
        var q = new QuoteVersion
        {
            Id = quoteId, OpportunityId = oppId, QuoteNo = "QT-1", VersionLabel = "v1.0", Status = QuoteStatus.PendingApproval, IsLocked = true,
            ApprovalCycle = 1, Title = "報價", SubmittedBy = Guid.NewGuid(), CreatedBy = "seed", RowVersion = Rv
        };
        var seq = 0;
        foreach (var role in route)
            q.ApprovalSteps.Add(new ApprovalStep { Id = Guid.NewGuid(), QuoteVersionId = quoteId, Cycle = 1, Seq = ++seq, Role = role, State = ApprovalStepState.Pending, CreatedBy = "seed" });
        db.QuoteVersions.Add(q);
        await db.SaveChangesAsync();

        // 凍結內容雜湊（與送審時相同的演算法）
        var loaded = await db.QuoteVersions.Include(x => x.Opportunity!).ThenInclude(o => o.Members)
            .Include(x => x.WbsItems).ThenInclude(w => w.Allocations)
            .Include(x => x.Expenses).Include(x => x.Milestones).Include(x => x.Clauses).Include(x => x.SlaLevels)
            .Include(x => x.ApprovalSteps).Include(x => x.Attachments).AsSplitQuery().FirstAsync(x => x.Id == quoteId);
        loaded.ContentHash = QuoteCalculator.ComputeHash(loaded);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var userManager = (UserManager<ApplicationUser>)RuntimeHelpers.GetUninitializedObject(typeof(UserManager<ApplicationUser>));
        var notifier = new QtnMailNotifier(userManager, TimeProvider.System, NullLogger<QtnMailNotifier>.Instance);
        var svc = new QuoteService(db, new QtnAccess(db), notifier, new NullQuoteContractIntegration(), TimeProvider.System);
        return new Env(svc, new QuoteWorkflowCompletionHandler(svc), db, quoteId);
    }

    private static WorkflowStepOutcome Step(string node, int order, WorkflowStepResult result, Guid by, string? comment = null) =>
        new(node, node, order, result, by.ToString(), $"user-{node}", comment, DateTimeOffset.UtcNow);

    private static WorkflowCompletedEvent Done(Env env, int cycle, WorkflowOutcome outcome, params WorkflowStepOutcome[] steps) =>
        new(Guid.NewGuid(), WorkflowModuleKeys.Qtn, QuoteService.WorkflowKey(env.QuoteId, cycle), outcome,
            steps.LastOrDefault()?.DecidedByUserId, steps.LastOrDefault()?.DecidedByName, steps.LastOrDefault()?.Comment, DateTimeOffset.UtcNow, steps);

    private static Task<QuoteVersion> ReloadAsync(Env env) =>
        env.Db.QuoteVersions.AsNoTracking().Include(x => x.ApprovalSteps).FirstAsync(x => x.Id == env.QuoteId);

    [Fact]
    public void Node_Ids_Cover_All_Roles_And_Key_Includes_Cycle()
    {
        Enum.GetValues<ApprovalRole>().Select(QuoteService.NodeOf).Distinct().Should().HaveCount(6);
        QuoteService.WorkflowKey(Guid.Parse("11111111-1111-1111-1111-111111111111"), 3).Should().EndWith("-3");
    }

    [Fact]
    public async Task Approved_Marks_Every_Step_And_Approves_Quote()
    {
        var env = await CreateAsync(ApprovalRole.TechLead, ApprovalRole.SalesManager, ApprovalRole.PmoDirector);
        var done = Done(env, 1, WorkflowOutcome.Approved,
            Step("tl", 1, WorkflowStepResult.Approved, Tl), Step("sm", 2, WorkflowStepResult.Approved, Sm), Step("pmo", 3, WorkflowStepResult.Approved, Pmo));

        await env.Handler.OnCompletedAsync(done);
        await env.Handler.OnCompletedAsync(done); // 冪等

        var q = await ReloadAsync(env);
        q.Status.Should().Be(QuoteStatus.Approved);
        q.ApprovedAt.Should().NotBeNull();
        q.ApprovalSteps.Should().OnlyContain(s => s.State == ApprovalStepState.Approved && s.ContentHash == q.ContentHash);
        q.ApprovalSteps.Single(s => s.Role == ApprovalRole.SalesManager).DecidedBy.Should().Be(Sm);
        (await env.Db.ApprovalLogs.CountAsync(l => l.Action == QuoteLogAction.FullyApproved)).Should().Be(1);
    }

    [Fact]
    public async Task Rejected_At_Second_Step_Keeps_First_Approved_And_Cancels_Rest()
    {
        var env = await CreateAsync(ApprovalRole.TechLead, ApprovalRole.SalesManager, ApprovalRole.PmoDirector);
        var done = Done(env, 1, WorkflowOutcome.Rejected,
            Step("tl", 1, WorkflowStepResult.Approved, Tl), Step("sm", 2, WorkflowStepResult.Rejected, Sm, "毛利太低"));

        await env.Handler.OnCompletedAsync(done);

        var q = await ReloadAsync(env);
        q.Status.Should().Be(QuoteStatus.Rejected);
        var steps = q.ApprovalSteps.OrderBy(s => s.Seq).ToList();
        steps[0].State.Should().Be(ApprovalStepState.Approved);
        steps[1].State.Should().Be(ApprovalStepState.Rejected);
        steps[1].Comment.Should().Contain("毛利太低");
        steps[2].State.Should().Be(ApprovalStepState.Cancelled);
    }

    [Fact]
    public async Task Tampered_Content_Voids_Approval()
    {
        var env = await CreateAsync(ApprovalRole.TechLead, ApprovalRole.SalesManager);
        var tampered = await env.Db.QuoteVersions.FirstAsync();
        tampered.ContentHash = "not-the-real-hash";
        await env.Db.SaveChangesAsync();
        env.Db.ChangeTracker.Clear();

        await env.Handler.OnCompletedAsync(Done(env, 1, WorkflowOutcome.Approved,
            Step("tl", 1, WorkflowStepResult.Approved, Tl), Step("sm", 2, WorkflowStepResult.Approved, Sm)));

        var q = await ReloadAsync(env);
        q.Status.Should().Be(QuoteStatus.Rejected);
        q.ApprovalSteps.Should().OnlyContain(s => s.State == ApprovalStepState.Cancelled);
    }

    [Fact]
    public async Task Old_Cycle_And_Withdrawn_Events_Are_Ignored()
    {
        var env = await CreateAsync(ApprovalRole.TechLead);

        await env.Handler.OnCompletedAsync(Done(env, 0, WorkflowOutcome.Approved, Step("tl", 1, WorkflowStepResult.Approved, Tl)));
        await env.Handler.OnCompletedAsync(Done(env, 1, WorkflowOutcome.Withdrawn));

        (await ReloadAsync(env)).Status.Should().Be(QuoteStatus.PendingApproval);
    }

    [Fact]
    public async Task Missing_Step_Node_Is_Completed_By_Final_Decider()
    {
        var env = await CreateAsync(ApprovalRole.TechLead, ApprovalRole.SalesManager);

        await env.Handler.OnCompletedAsync(Done(env, 1, WorkflowOutcome.Approved, Step("tl", 1, WorkflowStepResult.Approved, Tl)));

        var q = await ReloadAsync(env);
        q.Status.Should().Be(QuoteStatus.Approved);
        q.ApprovalSteps.Should().OnlyContain(s => s.State == ApprovalStepState.Approved);
    }
}
