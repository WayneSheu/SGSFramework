using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.WFL.Application.Contracts;
using SGS.Modules.WFL.Application.Services;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Entities;
using Xunit;

namespace SGS.Modules.WFL.Tests;

public sealed class WflM4ReportCalculatorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = T0.AddDays(10);

    [Fact]
    public void Percentile_Uses_Nearest_Rank()
    {
        double[] v = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
        WorkflowReportCalculator.Percentile(v, 90).Should().Be(9);
        WorkflowReportCalculator.Percentile(v, 100).Should().Be(10);
        WorkflowReportCalculator.Percentile([], 90).Should().Be(0);
        WorkflowReportCalculator.Percentile([5], 90).Should().Be(5);
    }

    [Fact]
    public void Summary_Counts_Statuses_And_Cycle_Time()
    {
        var p = new List<ReportProcessRow>
        {
            new(Guid.NewGuid(), ProcessStatus.Approved, T0, T0.AddHours(10), 0),
            new(Guid.NewGuid(), ProcessStatus.Rejected, T0, T0.AddHours(20), 1),
            new(Guid.NewGuid(), ProcessStatus.Running, T0, null, 0),
            new(Guid.NewGuid(), ProcessStatus.Withdrawn, T0, T0.AddHours(1), 0)
        };

        var s = WorkflowReportCalculator.Summarize(p, [], [], Now);
        s.ProcessTotal.Should().Be(4);
        (s.Running, s.Approved, s.Rejected, s.Withdrawn).Should().Be((1, 1, 1, 1));
        s.AvgCycleHours.Should().Be(15);
        s.P90CycleHours.Should().Be(20);
        s.ResubmitRate.Should().Be(0.25);
    }

    [Fact]
    public void Summary_Return_Rate_And_Overdue_Rate()
    {
        var stepA = Guid.NewGuid();
        var stepB = Guid.NewGuid();
        var steps = new List<ReportStepRow>
        {
            new(stepA, "d", "n1", "一", StepStatus.Approved, T0, T0.AddHours(5)),
            new(stepB, "d", "n2", "二", StepStatus.Returned, T0, T0.AddHours(8))
        };
        var tasks = new List<ReportTaskRow>
        {
            new(stepA, "u1", "甲", TaskAction.Approved, T0, T0.AddHours(5), T0.AddHours(6)),      // 準時
            new(stepB, "u2", "乙", TaskAction.Returned, T0, T0.AddHours(8), T0.AddHours(6)),      // 逾時完成
            new(Guid.NewGuid(), "u2", "乙", TaskAction.Pending, T0, null, T0.AddHours(1)),        // 仍待辦且已逾期
            new(Guid.NewGuid(), "u3", "丙", TaskAction.Pending, T0, null, Now.AddDays(1)),        // 待辦未逾期
            new(Guid.NewGuid(), "u3", "丙", TaskAction.Cancelled, T0, null, T0.AddHours(1))       // 取消不列入
        };

        var s = WorkflowReportCalculator.Summarize([new(Guid.NewGuid(), ProcessStatus.Running, T0, null, 0)], steps, tasks, Now);
        s.ReturnRate.Should().Be(0.5);
        s.OverdueRate.Should().Be(0.5, "4 筆有期限的待辦中 2 筆逾時");
        s.PendingTasks.Should().Be(2);
        s.OverduePendingTasks.Should().Be(1);
    }

    [Fact]
    public void ByStep_Groups_And_Orders_By_Slowest()
    {
        var s1 = Guid.NewGuid();
        var s2 = Guid.NewGuid();
        var s3 = Guid.NewGuid();
        var steps = new List<ReportStepRow>
        {
            new(s1, "d", "n1", "快", StepStatus.Approved, T0, T0.AddHours(2)),
            new(s2, "d", "n2", "慢", StepStatus.Approved, T0, T0.AddHours(30)),
            new(s3, "d", "n2", "慢", StepStatus.Rejected, T0, T0.AddHours(10))
        };

        var r = WorkflowReportCalculator.ByStep(steps, [], Now);
        r.Select(x => x.NodeId).Should().Equal("n2", "n1");
        r[0].Count.Should().Be(2);
        r[0].AvgHours.Should().Be(20);
        r[0].RejectRate.Should().Be(0.5);
    }

    [Fact]
    public void ByAssignee_Ranks_By_Average_Handling_Time_And_Limits_Top()
    {
        var tasks = new List<ReportTaskRow>
        {
            new(Guid.NewGuid(), "slow", "慢", TaskAction.Approved, T0, T0.AddHours(40), null),
            new(Guid.NewGuid(), "fast", "快", TaskAction.Approved, T0, T0.AddHours(1), null),
            new(Guid.NewGuid(), "fast", "快", TaskAction.Pending, T0, null, null)
        };

        var r = WorkflowReportCalculator.ByAssignee(tasks, Now, top: 1);
        r.Should().ContainSingle().Which.UserId.Should().Be("slow");
        WorkflowReportCalculator.ByAssignee(tasks, Now).Single(a => a.UserId == "fast").PendingCount.Should().Be(1);
    }
}

public sealed class WflM4ReportServiceTests
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }

    private static WFLDbContext NewDb()
    {
        var services = new ServiceCollection();
        services.AddDbContext<WFLDbContext>(o => o.UseInMemoryDatabase(Guid.NewGuid().ToString()));
        return services.BuildServiceProvider().GetRequiredService<WFLDbContext>();
    }

    [Fact]
    public async Task Rejects_Invalid_Ranges()
    {
        var svc = new WorkflowReportService(NewDb(), TimeProvider.System);
        var now = DateTimeOffset.UtcNow;
        (await svc.BuildAsync(new WorkflowReportRequest(now, now.AddDays(-1)), default)).IsSuccess.Should().BeFalse();
        (await svc.BuildAsync(new WorkflowReportRequest(now.AddDays(-400), now), default)).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task Builds_Report_For_Period_And_Filters_By_Module()
    {
        var db = NewDb();
        var now = new DateTimeOffset(2026, 12, 13, 0, 0, 0, TimeSpan.Zero);
        var pid = Guid.NewGuid();
        var other = Guid.NewGuid();
        db.Processes.Add(new WorkflowProcess { Id = pid, DefinitionKey = "d1", BusinessModule = "A", BusinessKey = "1", Title = "t", InitiatorUserId = "u", Status = ProcessStatus.Approved, CreatedAtUtc = now.AddDays(-2), CompletedAtUtc = now.AddDays(-1) });
        db.Processes.Add(new WorkflowProcess { Id = other, DefinitionKey = "d2", BusinessModule = "B", BusinessKey = "2", Title = "t", InitiatorUserId = "u", Status = ProcessStatus.Running, CreatedAtUtc = now.AddDays(-3) });
        var step = new ApprovalStep { Id = Guid.NewGuid(), ProcessId = pid, NodeId = "n1", StepName = "一關", Status = StepStatus.Approved, CreatedAtUtc = now.AddDays(-2), CompletedAtUtc = now.AddDays(-2).AddHours(4) };
        db.Steps.Add(step);
        db.Tasks.Add(new ApprovalTask { Id = Guid.NewGuid(), StepId = step.Id, ProcessId = pid, AssigneeUserId = "m1", AssigneeName = "甲", Action = TaskAction.Approved, CreatedAtUtc = step.CreatedAtUtc, CompletedAtUtc = step.CompletedAtUtc, DueAtUtc = step.CreatedAtUtc.AddHours(8) });
        await db.SaveChangesAsync();

        var svc = new WorkflowReportService(db, new FixedClock(now));
        var all = (await svc.BuildAsync(new WorkflowReportRequest(), default)).Value;
        all.Summary.ProcessTotal.Should().Be(2);

        var onlyA = (await svc.BuildAsync(new WorkflowReportRequest(BusinessModule: "A"), default)).Value;
        onlyA.Summary.ProcessTotal.Should().Be(1);
        onlyA.Summary.AvgCycleHours.Should().Be(24);
        onlyA.Steps.Should().ContainSingle().Which.AvgHours.Should().Be(4);
        onlyA.Assignees.Should().ContainSingle().Which.Name.Should().Be("甲");
        onlyA.Summary.OverdueRate.Should().Be(0);
    }
}
