using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SGS.Modules.PMS.Application.Rules;
using SGS.Modules.PMS.Application.Services;
using SGS.Modules.PMS.Infrastructure.Dbcontexts;
using SGS.Modules.PMS.Infrastructure.Entities;
using SGSFramework.Core.Calendars;
using SGSFramework.Core.ProjectContracts;
using Xunit;

namespace SGS.Modules.PMS.Tests;

/// <summary>AI 需求分析（REQ）→ PMS：凍結基準工單雙層迴圈寫入甘特圖、範疇蔓延建立 CR（冪等、權限）</summary>
public class RequirementIntegrationTests
{
    private static readonly Guid Pm = Guid.NewGuid();
    private static readonly Guid Tl = Guid.NewGuid();
    private static readonly Guid Dev = Guid.NewGuid();
    private static readonly byte[] Rv = [1, 2, 3, 4, 5, 6, 7, 8];

    // 2026-12-19 為週六：工單應從下一個工作日 12-21（週一）開始
    private static readonly DateOnly Saturday = new(2026, 12, 19);
    private static readonly DateOnly Monday = new(2026, 12, 21);

    private sealed record Env(PMSDbContext Db, RequirementTaskWriteback Writeback, ChangeRequestIntake Intake, Guid ProjectId);

    private static async Task<Env> CreateAsync()
    {
        var options = new DbContextOptionsBuilder<PMSDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        var db = new PMSDbContext(options);

        var pid = Guid.NewGuid();
        var project = new Project { Id = pid, Code = "PRJ", Name = "測試專案", PmUserId = Pm, TechLeadUserId = Tl, CreatedBy = "seed", RowVersion = Rv };
        project.Members.Add(new ProjectMember { Id = Guid.NewGuid(), ProjectId = pid, UserId = Pm, RaciRole = RaciRole.Pm, CreatedBy = "seed" });
        project.Members.Add(new ProjectMember { Id = Guid.NewGuid(), ProjectId = pid, UserId = Tl, RaciRole = RaciRole.TechLead, CreatedBy = "seed" });
        project.Members.Add(new ProjectMember { Id = Guid.NewGuid(), ProjectId = pid, UserId = Dev, RaciRole = RaciRole.Be, CreatedBy = "seed" });
        db.Projects.Add(project);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var holidays = new HolidayService(new NullWorkCalendarProvider());
        var gantt = new GanttService(db, holidays, TimeProvider.System);
        var crs = new ChangeRequestService(db, holidays, TimeProvider.System, new FakeGovernance(false));
        return new Env(db, new RequirementTaskWriteback(gantt, holidays, db), new ChangeRequestIntake(crs, db), pid);
    }

    private static RequirementTicketItem Ticket(string id, int sp, params string[] blockedBy) =>
        new(id, $"工單 {id}", "說明", "BE", sp, blockedBy, ["REQ-001"]);

    private static RequirementTaskRequest Request(Guid projectId, Guid userId, Guid? baselineId = null, params RequirementEpicItem[] epics) =>
        new(projectId, baselineId ?? Guid.NewGuid(), "REQ-2026-001", 1, new string('a', 64), Saturday, userId, "tester",
            epics.Length > 0
                ? epics
                :
                [
                    new RequirementEpicItem("E-1", "會員管理", "Epic 說明", [Ticket("T-1", 3), Ticket("T-2", 2, "T-1")]),
                    new RequirementEpicItem("E-2", "訂單管理", null, [Ticket("T-3", 1, "T-1", "T-2"), Ticket("T-4", 1, "X-99")])
                ]);

    // ---------- 工單寫回 ----------

    [Fact]
    public async Task Writeback_dependent_ticket_skips_weekend()
    {
        var env = await CreateAsync();
        var epic = new RequirementEpicItem("E-1", "登入", null, [Ticket("T-1", 3), Ticket("T-2", 3, "T-1")]);
        (await env.Writeback.WriteAsync(Request(env.ProjectId, Pm, null, epic))).Succeeded.Should().BeTrue();

        // T-1 週一～週三；T-2 週四起 3 個工作天 → 跨週末到下週一
        var task = await env.Db.ProjectTasks.AsNoTracking().SingleAsync(t => t.Name == "工單 T-2");
        (task.StartDate, task.EndDate).Should().Be((Monday.AddDays(3), Monday.AddDays(7)));
    }

    [Fact]
    public async Task Writeback_creates_epics_tickets_and_dependencies_with_parent_links()
    {
        var env = await CreateAsync();
        var baseline = Guid.NewGuid();

        var r = await env.Writeback.WriteAsync(Request(env.ProjectId, Pm, baseline));

        r.Succeeded.Should().BeTrue(r.Error);
        var batch = r.Value!;
        batch.Tasks.Select(t => t.TempId).Should().Equal("E-1", "T-1", "T-2", "E-2", "T-3", "T-4");
        batch.Tasks.Should().OnlyContain(t => t.Succeeded && !t.AlreadyExisted);
        batch.DependenciesCreated.Should().Be(3);
        batch.DependencyErrors.Should().ContainSingle().Which.Should().Contain("X-99");

        var ids = batch.Tasks.ToDictionary(t => t.TempId, t => t.TaskId!.Value);
        var tasks = await env.Db.ProjectTasks.AsNoTracking().ToDictionaryAsync(t => t.Id);
        tasks.Should().HaveCount(6);
        tasks[ids["E-1"]].ParentId.Should().BeNull();
        tasks[ids["E-2"]].ParentId.Should().BeNull();
        tasks[ids["T-1"]].ParentId.Should().Be(ids["E-1"]);
        tasks[ids["T-2"]].ParentId.Should().Be(ids["E-1"]);
        tasks[ids["T-3"]].ParentId.Should().Be(ids["E-2"]);
        tasks[ids["T-4"]].ParentId.Should().Be(ids["E-2"]);

        // 3 SP＝3 個工作天，從週六後的第一個工作日開始
        tasks[ids["T-1"]].StartDate.Should().Be(Monday);
        tasks[ids["T-1"]].EndDate.Should().Be(Monday.AddDays(2));
        // 依賴 T-1 的 T-2 已連動順延到 T-1 結束後
        tasks[ids["T-2"]].StartDate.Should().BeAfter(tasks[ids["T-1"]].EndDate);
        tasks[ids["T-1"]].Description.Should().EndWith(RequirementTaskWriteback.Marker(baseline, "T-1"));
        tasks[ids["E-1"]].Description.Should().Contain("REQ-2026-001 v1").And.EndWith(RequirementTaskWriteback.Marker(baseline, "E-1"));

        var deps = await env.Db.ProjectTaskDependencies.AsNoTracking().Select(d => new { d.PredecessorId, d.SuccessorId }).ToListAsync();
        deps.Should().BeEquivalentTo(new[]
        {
            new { PredecessorId = ids["T-1"], SuccessorId = ids["T-2"] },
            new { PredecessorId = ids["T-1"], SuccessorId = ids["T-3"] },
            new { PredecessorId = ids["T-2"], SuccessorId = ids["T-3"] }
        });
    }

    [Fact]
    public async Task Writeback_resent_with_the_same_baseline_creates_nothing_new()
    {
        var env = await CreateAsync();
        var baseline = Guid.NewGuid();

        var first = await env.Writeback.WriteAsync(Request(env.ProjectId, Pm, baseline));
        var second = await env.Writeback.WriteAsync(Request(env.ProjectId, Pm, baseline));

        second.Succeeded.Should().BeTrue(second.Error);
        second.Value!.Tasks.Should().OnlyContain(t => t.AlreadyExisted && t.Succeeded);
        second.Value.Tasks.Select(t => t.TaskId).Should().Equal(first.Value!.Tasks.Select(t => t.TaskId));
        second.Value.DependenciesCreated.Should().Be(0);
        (await env.Db.ProjectTasks.CountAsync()).Should().Be(6);
        (await env.Db.ProjectTaskDependencies.CountAsync()).Should().Be(3);
    }

    [Fact]
    public async Task Writeback_with_another_baseline_creates_a_separate_set()
    {
        var env = await CreateAsync();

        await env.Writeback.WriteAsync(Request(env.ProjectId, Pm));
        var other = await env.Writeback.WriteAsync(Request(env.ProjectId, Tl));

        other.Value!.Tasks.Should().OnlyContain(t => !t.AlreadyExisted);
        (await env.Db.ProjectTasks.CountAsync()).Should().Be(12);
    }

    [Fact]
    public async Task Unknown_blocked_by_temp_id_is_reported_without_failing_the_batch()
    {
        var env = await CreateAsync();
        var epic = new RequirementEpicItem("E-1", "Epic", null, [Ticket("T-1", 1, "NOPE"), Ticket("T-2", 1, "T-1")]);

        var r = await env.Writeback.WriteAsync(Request(env.ProjectId, Pm, null, epic));

        r.Succeeded.Should().BeTrue();
        r.Value!.Tasks.Should().OnlyContain(t => t.Succeeded);
        r.Value.DependenciesCreated.Should().Be(1);
        r.Value.DependencyErrors.Should().ContainSingle().Which.Should().Contain("NOPE").And.Contain("T-1");
    }

    [Fact]
    public async Task Writeback_by_a_member_who_is_not_pm_or_tech_lead_is_forbidden()
    {
        var env = await CreateAsync();

        var r = await env.Writeback.WriteAsync(Request(env.ProjectId, Dev));

        r.StatusCode.Should().Be(403);
        (await env.Db.ProjectTasks.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Writeback_by_a_non_member_looks_like_a_missing_project()
    {
        var env = await CreateAsync();

        var r = await env.Writeback.WriteAsync(Request(env.ProjectId, Guid.NewGuid()));

        r.StatusCode.Should().Be(404, "非成員一律當作專案不存在（防 IDOR，與甘特圖一致）");
        (await env.Db.ProjectTasks.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Writeback_to_a_missing_project_is_not_found()
    {
        var env = await CreateAsync();

        var r = await env.Writeback.WriteAsync(Request(Guid.NewGuid(), Pm));

        r.StatusCode.Should().Be(404);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(14)]
    public async Task Story_points_outside_1_to_13_are_rejected_before_anything_is_written(int sp)
    {
        var env = await CreateAsync();
        var epic = new RequirementEpicItem("E-1", "Epic", null, [Ticket("T-1", sp)]);

        var r = await env.Writeback.WriteAsync(Request(env.ProjectId, Pm, null, epic));

        r.StatusCode.Should().Be(400);
        (await env.Db.ProjectTasks.CountAsync()).Should().Be(0);
    }

    [Fact]
    public void Validation_rejects_empty_epics_duplicate_temp_ids_long_titles_and_marker_breaking_ids()
    {
        var pid = Guid.NewGuid();
        RequirementTaskWriteback.Validate(new RequirementTaskRequest(pid, Guid.NewGuid(), "D", 1, "x", Saturday, Pm, "t", [])).Should().NotBeNull();
        RequirementTaskWriteback.Validate(Request(pid, Pm, null, new RequirementEpicItem("T-1", "E", null, [Ticket("T-1", 1)]))).Should().Contain("重複");
        RequirementTaskWriteback.Validate(Request(pid, Pm, null, new RequirementEpicItem("E-1", new string('字', 201), null, []))).Should().Contain("200");
        RequirementTaskWriteback.Validate(Request(pid, Pm, null, new RequirementEpicItem("E]1", "E", null, []))).Should().NotBeNull();
    }

    [Fact]
    public void Schedule_uses_story_points_as_working_days_and_skips_weekends()
    {
        var calendar = new WorkCalendar();

        RequirementTaskWriteback.Schedule(calendar, Saturday, 1).Should().Be((Monday, Monday));
        // 週一起 6 個工作天：跨週末到下週一
        RequirementTaskWriteback.Schedule(calendar, Monday, 6).Should().Be((Monday, Monday.AddDays(7)));
        var (start, end) = RequirementTaskWriteback.Schedule(calendar, Monday, 13);
        GanttRules.ValidateTask("x", start, end, false, 0).Should().BeNull();
    }

    [Fact]
    public void A_long_description_keeps_the_marker_within_the_pms_limit()
    {
        var request = Request(Guid.NewGuid(), Pm);
        var ticket = new RequirementTicketItem("T-1", "t", new string('字', 3000), "BE", 1, [], []);

        var text = RequirementTaskWriteback.BuildDescription(request, ticket);

        text.Length.Should().BeLessThanOrEqualTo(1000);
        text.Should().EndWith(RequirementTaskWriteback.Marker(request.BaselineId, "T-1"));
    }

    // ---------- 範疇蔓延 → CR ----------

    private static ChangeRequestIntakeRequest CrRequest(Guid projectId, Guid userId, Guid findingId) =>
        new(projectId, findingId, "新增匯出功能", "客戶要求新增 Excel 匯出（超出基準 REQ-2026-001 v1 條款 3.2，SHA-256 aaaa）", true, userId, "tester");

    [Fact]
    public async Task Intake_creates_a_received_customer_cr_with_a_project_number()
    {
        var env = await CreateAsync();
        var finding = Guid.NewGuid();

        var r = await env.Intake.CreateAsync(CrRequest(env.ProjectId, Pm, finding));

        r.Succeeded.Should().BeTrue(r.Error);
        r.Value!.AlreadyExisted.Should().BeFalse();
        r.Value.CrNo.Should().Be(CrNumbering.Format("PRJ", 1));
        var cr = await env.Db.ChangeRequests.AsNoTracking().SingleAsync();
        cr.Id.Should().Be(r.Value.ChangeRequestId);
        cr.Status.Should().Be(CrStatus.Received);
        cr.Kind.Should().Be(CrKind.Customer);
        cr.Description.Should().EndWith(ChangeRequestIntake.Marker(finding));
    }

    [Fact]
    public async Task Intake_resent_for_the_same_finding_returns_the_existing_cr()
    {
        var env = await CreateAsync();
        var finding = Guid.NewGuid();

        var first = await env.Intake.CreateAsync(CrRequest(env.ProjectId, Pm, finding));
        var second = await env.Intake.CreateAsync(CrRequest(env.ProjectId, Pm, finding));

        second.Succeeded.Should().BeTrue();
        second.Value!.AlreadyExisted.Should().BeTrue();
        second.Value.ChangeRequestId.Should().Be(first.Value!.ChangeRequestId);
        second.Value.CrNo.Should().Be(first.Value.CrNo);
        (await env.Db.ChangeRequests.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Baseline_cr_is_idempotent_until_cancelled_and_reports_state()
    {
        var env = await CreateAsync();
        var baseline = Guid.NewGuid();
        var request = CrRequest(env.ProjectId, Pm, baseline) with { Origin = ChangeRequestOrigin.BaselineChange };
        var first = (await env.Intake.CreateAsync(request)).Value ?? throw new InvalidOperationException();
        (await env.Intake.CreateAsync(request)).Value?.ChangeRequestId.Should().Be(first.ChangeRequestId);
        (await env.Intake.GetStateAsync(env.ProjectId, first.ChangeRequestId))?.Outcome.Should().Be(ChangeRequestOutcome.InProgress);
        (await env.Intake.GetStateAsync(Guid.NewGuid(), first.ChangeRequestId)).Should().BeNull("必須是同一專案的單");

        async Task SetAsync(CrStatus status)
        {
            (await env.Db.ChangeRequests.SingleAsync(c => c.Id == first.ChangeRequestId)).Status = status;
            await env.Db.SaveChangesAsync();
            env.Db.ChangeTracker.Clear();
        }
        await SetAsync(CrStatus.Approved);
        (await env.Intake.GetStateAsync(env.ProjectId, first.ChangeRequestId))?.Outcome.Should().Be(ChangeRequestOutcome.Approved);
        await SetAsync(CrStatus.Rejected);
        (await env.Intake.CreateAsync(request)).Value?.AlreadyExisted.Should().BeTrue("駁回的單不可靠重開繞過");
        await SetAsync(CrStatus.Cancelled);
        (await env.Intake.CreateAsync(request)).Value?.AlreadyExisted.Should().BeFalse();
    }

    [Fact]
    public async Task Intake_permissions_follow_cr_rules()
    {
        var env = await CreateAsync();

        (await env.Intake.CreateAsync(CrRequest(env.ProjectId, Tl, Guid.NewGuid()))).StatusCode.Should().Be(403, "僅 PM 可建立 CR");
        (await env.Intake.CreateAsync(CrRequest(env.ProjectId, Guid.NewGuid(), Guid.NewGuid()))).StatusCode.Should().Be(404);
        (await env.Intake.CreateAsync(CrRequest(Guid.NewGuid(), Pm, Guid.NewGuid()))).StatusCode.Should().Be(404);
        (await env.Db.ChangeRequests.CountAsync()).Should().Be(0);
    }
}
