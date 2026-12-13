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

/// <summary>M5-2：協力逾期自動升級掃描（冪等、防擾民、條件缺漏略過）</summary>
public class PmsAutomationTests
{
    private static readonly byte[] Rv = [1, 2, 3, 4, 5, 6, 7, 8];
    private static readonly Guid Pm = Guid.NewGuid();

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeLauncher(bool available = true, bool published = true) : IWorkflowLauncher
    {
        public List<WorkflowStartRequest> Started { get; } = [];
        public bool IsAvailable => available;
        public Task<bool> HasPublishedDefinitionAsync(string definitionKey, CancellationToken cancellationToken = default) => Task.FromResult(published);
        public Task<WorkflowStartResult> StartAsync(WorkflowStartRequest request, CancellationToken cancellationToken = default)
        {
            Started.Add(request);
            return Task.FromResult(WorkflowStartResult.Ok(Guid.NewGuid()));
        }
        public Task<bool> WithdrawAsync(string businessModule, string businessKey, string byUserId, string? reason, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<WorkflowProcessState> GetStateAsync(string businessModule, string businessKey, CancellationToken cancellationToken = default) =>
            Task.FromResult(Started.Any(s => s.BusinessKey == businessKey) ? WorkflowProcessState.Running : WorkflowProcessState.None);
    }

    // 2026-12-16 為週三（工作日）
    private static readonly DateTimeOffset Wed = new(2026, 12, 16, 2, 0, 0, TimeSpan.Zero);

    private static (PmsAutomationService Svc, PMSDbContext Db) Build(FakeLauncher launcher, DateTimeOffset now)
    {
        var sc = new ServiceCollection();
        sc.AddDbContext<PMSDbContext>(o => o.UseInMemoryDatabase(Guid.NewGuid().ToString()).ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        sc.AddSingleton<IWorkflowLauncher>(launcher);
        var sp = sc.BuildServiceProvider();
        var db = sp.GetRequiredService<PMSDbContext>();
        var clock = new FixedClock(now);
        return (new PmsAutomationService(db, new HolidayService(new NullWorkCalendarProvider()), clock, sp, NullLogger<PmsAutomationService>.Instance), db);
    }

    private static async Task SeedAsync(PMSDbContext db, int dueDaysAgo, bool withPm = true, bool withProject = true, ContractStatus status = ContractStatus.Active)
    {
        var id = Guid.NewGuid();
        db.Contracts.Add(new Contract { Id = id, ContractNo = "C-1", Title = "合約", CustomerName = "客戶", Status = status, CreatedBy = "s", RowVersion = Rv });
        if (withPm) db.ContractMembers.Add(new ContractMember { Id = Guid.NewGuid(), ContractId = id, UserId = Pm, Role = ContractMemberRole.Pm, CreatedBy = "s" });
        if (withProject) db.ContractProjects.Add(new ContractProject { Id = Guid.NewGuid(), ContractId = id, ProjectId = Guid.NewGuid(), CreatedBy = "s" });
        db.ContractCoopItems.Add(new ContractCoopItem
        {
            Id = Guid.NewGuid(), ContractId = id, Title = "提供環境", DueDate = DateOnly.FromDateTime(Wed.UtcDateTime.AddDays(-dueDaysAgo)), CreatedBy = "s", RowVersion = Rv
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Overdue_Contract_Starts_Once_And_Is_Idempotent()
    {
        var launcher = new FakeLauncher();
        var (svc, db) = Build(launcher, Wed);
        await SeedAsync(db, 30);

        var first = await svc.ScanAsync(default);
        var second = await svc.ScanAsync(default);

        first.Started.Should().Be(1);
        second.Started.Should().Be(0);
        second.Skipped.Should().Be(1);
        launcher.Started.Should().ContainSingle();
        var req = launcher.Started[0];
        req.BusinessModule.Should().Be("PMS_AUTO");
        req.DefinitionKey.Should().Be("pms.coop.escalation");
        req.InitiatorUserId.Should().Be(Pm.ToString());
        req.Variables!.Should().ContainKeys("contractId", "projectId", "pmApprovers");
    }

    [Fact]
    public async Task Same_Week_Different_Day_Does_Not_Start_Again()
    {
        PmsAutomationService.BusinessKey(Guid.Empty, new DateOnly(2026, 12, 16))
            .Should().Be(PmsAutomationService.BusinessKey(Guid.Empty, new DateOnly(2026, 12, 18)));
        PmsAutomationService.BusinessKey(Guid.Empty, new DateOnly(2026, 12, 16))
            .Should().NotBe(PmsAutomationService.BusinessKey(Guid.Empty, new DateOnly(2026, 12, 23)));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Not_Yet_Due_Is_Ignored()
    {
        var launcher = new FakeLauncher();
        var (svc, db) = Build(launcher, Wed);
        await SeedAsync(db, -5);
        (await svc.ScanAsync(default)).Started.Should().Be(0);
        launcher.Started.Should().BeEmpty();
    }

    [Fact]
    public async Task Missing_Pm_Or_Project_Is_Skipped()
    {
        var launcher = new FakeLauncher();
        var (svc, db) = Build(launcher, Wed);
        await SeedAsync(db, 30, withPm: false);
        await SeedAsync(db, 30, withProject: false);
        var r = await svc.ScanAsync(default);
        r.Started.Should().Be(0);
        r.Skipped.Should().Be(2);
    }

    [Fact]
    public async Task Non_Watched_Status_Is_Ignored()
    {
        var launcher = new FakeLauncher();
        var (svc, db) = Build(launcher, Wed);
        await SeedAsync(db, 30, status: ContractStatus.Closed);
        (await svc.ScanAsync(default)).Started.Should().Be(0);
    }

    [Fact]
    public async Task Weekend_Does_Nothing()
    {
        var launcher = new FakeLauncher();
        var (svc, db) = Build(launcher, new DateTimeOffset(2026, 12, 13, 2, 0, 0, TimeSpan.Zero));
        await SeedAsync(db, 30);
        var r = await svc.ScanAsync(default);
        r.Started.Should().Be(0);
        r.Note.Should().Contain("不是工作日");
    }

    [Fact]
    public async Task Unpublished_Or_Missing_Workflow_Does_Nothing()
    {
        var (svc, db) = Build(new FakeLauncher(published: false), Wed);
        await SeedAsync(db, 30);
        (await svc.ScanAsync(default)).Note.Should().Contain("尚未發佈");

        var (svc2, _) = Build(new FakeLauncher(available: false), Wed);
        (await svc2.ScanAsync(default)).Note.Should().Contain("未安裝");
    }

    [Fact]
    public async Task Start_Cap_Per_Scan_Is_Enforced()
    {
        var launcher = new FakeLauncher();
        var (svc, db) = Build(launcher, Wed);
        for (var i = 0; i < PmsAutomationService.MaxStartsPerScan + 3; i++) await SeedAsync(db, 30);
        var r = await svc.ScanAsync(default);
        r.Started.Should().Be(PmsAutomationService.MaxStartsPerScan);
        r.Note.Should().Contain("上限");
    }
}
