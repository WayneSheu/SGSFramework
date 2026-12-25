using FluentAssertions;
using SGS.Modules.WFL.Application.Rules;
using SGS.Modules.WFL.Infrastructure.Entities;
using Xunit;

namespace SGS.Modules.WFL.Tests;

/// <summary>M2 純函式規則：後加簽閘門、加簽／轉辦檢核、工作小時與 SLA 時程</summary>
public sealed class WflM2RulesTests
{
    private static TaskSnapshot T(int seq, TaskAction action, TaskType type = TaskType.Normal) => new(Guid.NewGuid(), seq, action, type);

    // ---------------- SignModeEvaluator ----------------

    [Fact]
    public void PostSign_Pending_Blocks_Approval_In_Every_Mode()
    {
        foreach (var mode in new[] { SignMode.Single, SignMode.Or, SignMode.ParallelAnd })
        {
            var tasks = new[] { T(1, TaskAction.Approved), T(2, TaskAction.Pending, TaskType.PostSign) };
            SignModeEvaluator.Evaluate(mode, tasks).Kind.Should().Be(StepDecisionKind.Pending, mode.ToString());
        }
    }

    [Fact]
    public void PostSign_All_Approved_Lets_Step_Pass()
    {
        var tasks = new[] { T(1, TaskAction.Approved), T(2, TaskAction.Approved, TaskType.PostSign), T(3, TaskAction.Approved, TaskType.PostSign) };
        SignModeEvaluator.Evaluate(SignMode.Single, tasks).Kind.Should().Be(StepDecisionKind.Approved);
    }

    [Fact]
    public void PostSign_Reject_Rejects_Step_Immediately()
    {
        var tasks = new[] { T(1, TaskAction.Approved), T(2, TaskAction.Rejected, TaskType.PostSign), T(3, TaskAction.Pending, TaskType.PostSign) };
        SignModeEvaluator.Evaluate(SignMode.ParallelAnd, tasks).Kind.Should().Be(StepDecisionKind.Rejected);
    }

    [Fact]
    public void PostSign_Pending_Blocks_Sequential_Activation()
    {
        var tasks = new[] { T(1, TaskAction.Approved), T(2, TaskAction.Queued), T(3, TaskAction.Pending, TaskType.PostSign) };
        SignModeEvaluator.Evaluate(SignMode.Sequential, tasks).Kind.Should().Be(StepDecisionKind.Pending);

        var done = new[] { tasks[0], tasks[1], T(3, TaskAction.Approved, TaskType.PostSign) };
        SignModeEvaluator.Evaluate(SignMode.Sequential, done).Kind.Should().Be(StepDecisionKind.ActivateNext);
    }

    [Fact]
    public void PreSign_And_Escalation_Do_Not_Affect_Step_Result()
    {
        // 原待辦等待前加簽時不得整關通過；前加簽回覆（同意/駁回）與升級待辦本身都不參與計算
        var waiting = new[] { T(1, TaskAction.WaitingPreSign), T(2, TaskAction.Approved, TaskType.PreSign) };
        SignModeEvaluator.Evaluate(SignMode.Single, waiting).Kind.Should().Be(StepDecisionKind.Pending);

        var preRejected = new[] { T(1, TaskAction.Pending), T(2, TaskAction.Rejected, TaskType.PreSign), T(3, TaskAction.Approved, TaskType.Escalation) };
        SignModeEvaluator.Evaluate(SignMode.Single, preRejected).Kind.Should().Be(StepDecisionKind.Pending);
    }

    [Fact]
    public void Cancelled_PostSign_Is_Ignored()
    {
        var tasks = new[] { T(1, TaskAction.Approved), T(2, TaskAction.Cancelled, TaskType.PostSign) };
        SignModeEvaluator.Evaluate(SignMode.Single, tasks).Kind.Should().Be(StepDecisionKind.Approved);
    }

    // ---------------- AddSignRules ----------------

    private static AdjustmentContext Ctx(AdjustmentKind kind = AdjustmentKind.PreSign, string[]? targets = null, string[]? existing = null,
        bool allowAddSign = true, bool allowTransfer = true, TaskType type = TaskType.Normal, TaskAction action = TaskAction.Pending,
        int addSignCount = 0, bool allowSelf = false) =>
        new(kind, "actor", "applicant", allowSelf, allowAddSign, allowTransfer, type, action,
            targets ?? ["x1"], existing ?? ["actor"], addSignCount);

    [Fact]
    public void AddSign_Valid_Request_Passes()
    {
        AddSignRules.Validate(Ctx(targets: ["x1", "x2"])).Should().BeNull();
        AddSignRules.Validate(Ctx(AdjustmentKind.Transfer, ["x1"])).Should().BeNull();
    }

    [Theory]
    [InlineData("actor", "WFL.ADJUST_SELF")]
    [InlineData("applicant", "WFL.SOD")]
    [InlineData("m2", "WFL.ADJUST_DUPLICATE")]
    public void AddSign_Rejects_Self_Initiator_And_Existing_Assignee(string target, string code)
    {
        AddSignRules.Validate(Ctx(targets: [target], existing: ["actor", "m2"]))!.Value.Code.Should().Be(code);
    }

    [Fact]
    public void AddSign_Initiator_Allowed_When_Node_Allows_Self_Approval()
    {
        AddSignRules.Validate(Ctx(targets: ["applicant"], allowSelf: true)).Should().BeNull();
    }

    [Fact]
    public void AddSign_Respects_Node_Switches_And_Task_State()
    {
        AddSignRules.Validate(Ctx(allowAddSign: false))!.Value.Code.Should().Be("WFL.ADJUST_NOT_ALLOWED");
        AddSignRules.Validate(Ctx(AdjustmentKind.Transfer, allowTransfer: false))!.Value.Code.Should().Be("WFL.ADJUST_NOT_ALLOWED");
        AddSignRules.Validate(Ctx(allowAddSign: false, allowTransfer: true, kind: AdjustmentKind.Transfer)).Should().BeNull("加簽與轉辦開關各自獨立");
        AddSignRules.Validate(Ctx(type: TaskType.PreSign))!.Value.Code.Should().Be("WFL.ADJUST_TASK_TYPE");
        AddSignRules.Validate(Ctx(type: TaskType.Escalation))!.Value.Code.Should().Be("WFL.ADJUST_TASK_TYPE");
        AddSignRules.Validate(Ctx(action: TaskAction.WaitingPreSign))!.Value.Code.Should().Be("WFL.TASK_CLOSED");
    }

    [Fact]
    public void AddSign_Enforces_Count_Limits()
    {
        AddSignRules.Validate(Ctx(targets: ["a", "b", "c", "d", "e", "f"]))!.Value.Code.Should().Be("WFL.ADJUST_TARGET");
        AddSignRules.Validate(Ctx(targets: ["a", "b", "c"], addSignCount: 8))!.Value.Code.Should().Be("WFL.ADJUST_LIMIT");
        AddSignRules.Validate(Ctx(AdjustmentKind.Transfer, ["a", "b"]))!.Value.Code.Should().Be("WFL.ADJUST_TARGET");
        AddSignRules.Validate(Ctx(targets: []))!.Value.Code.Should().Be("WFL.ADJUST_TARGET");
    }

    [Fact]
    public void AddSign_Normalize_Removes_Blank_And_Duplicates()
    {
        AddSignRules.Normalize([" a ", "A", "", "  ", "b"]).Should().Equal("a", "b");
        AddSignRules.Normalize(null).Should().BeEmpty();
    }

    // ---------------- WorkHours / SlaSchedule ----------------

    // 固定 UTC+8，避免測試依賴機器時區資料庫；每日 09:00 起 8 小時（09:00～17:00）
    private static readonly WorkdayPolicy Policy = new(TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8"));
    private static readonly IReadOnlyDictionary<DateOnly, bool> NoOverrides = new Dictionary<DateOnly, bool>();

    private static DateTimeOffset Local(int year, int month, int day, int hour, int minute = 0) =>
        new DateTimeOffset(year, month, day, hour, minute, 0, TimeSpan.FromHours(8)).ToUniversalTime();

    [Fact]
    public void WorkHours_Within_Same_Day()
    {
        // 2026-12-14 是星期一
        WorkHours.AddWorkingHours(Local(2026, 12, 14, 10), 4, NoOverrides, Policy).Should().Be(Local(2026, 12, 14, 14));
    }

    [Fact]
    public void WorkHours_Rolls_Over_To_Next_Workday()
    {
        // 星期一 10:00 + 10 工時 = 當日剩 7h，隔日 09:00 起再 3h → 星期二 12:00
        WorkHours.AddWorkingHours(Local(2026, 12, 14, 10), 10, NoOverrides, Policy).Should().Be(Local(2026, 12, 15, 12));
    }

    [Fact]
    public void WorkHours_Skips_Weekend()
    {
        // 星期五 16:00 + 2 工時：當日剩 1h，跳過週末，星期一 09:00 起再 1h → 10:00
        WorkHours.AddWorkingHours(Local(2026, 12, 18, 16), 2, NoOverrides, Policy).Should().Be(Local(2026, 12, 21, 10));
    }

    [Fact]
    public void WorkHours_Start_Outside_Working_Time_Begins_At_Next_Slot()
    {
        WorkHours.AddWorkingHours(Local(2026, 12, 14, 7), 2, NoOverrides, Policy).Should().Be(Local(2026, 12, 14, 11), "早於上班時間從 09:00 起算");
        WorkHours.AddWorkingHours(Local(2026, 12, 14, 19), 2, NoOverrides, Policy).Should().Be(Local(2026, 12, 15, 11), "晚於下班時間從隔日 09:00 起算");
        WorkHours.AddWorkingHours(Local(2026, 12, 19, 10), 2, NoOverrides, Policy).Should().Be(Local(2026, 12, 21, 11), "週六從下週一起算");
    }

    [Fact]
    public void WorkHours_Honors_Holiday_And_MakeupWorkday()
    {
        var holiday = new Dictionary<DateOnly, bool> { [new DateOnly(2026, 12, 15)] = false };
        WorkHours.AddWorkingHours(Local(2026, 12, 14, 16), 2, holiday, Policy).Should().Be(Local(2026, 12, 16, 10), "週二放假順延到週三");

        var makeup = new Dictionary<DateOnly, bool> { [new DateOnly(2026, 12, 19)] = true };
        WorkHours.AddWorkingHours(Local(2026, 12, 18, 16), 2, makeup, Policy).Should().Be(Local(2026, 12, 19, 10), "週六補班算工作日");
    }

    [Fact]
    public void WorkHours_NonPositive_Returns_Start()
    {
        var start = Local(2026, 12, 14, 10);
        WorkHours.AddWorkingHours(start, 0, NoOverrides, Policy).Should().Be(start);
    }

    [Fact]
    public void SlaSchedule_Computes_Due_Remind_And_Escalate()
    {
        var t = SlaSchedule.Compute(Local(2026, 12, 14, 10), dueHours: 4, escalateAfterHours: 4, NoOverrides, Policy);
        t.DueAtUtc.Should().Be(Local(2026, 12, 14, 14));
        t.NextRemindAtUtc.Should().Be(Local(2026, 12, 14, 14), "首次提醒＝期限");
        t.EscalateAtUtc.Should().Be(Local(2026, 12, 15, 10), "期限後再 4 工時：當日剩 3h，隔日再 1h");
    }

    [Fact]
    public void SlaSchedule_Without_Due_Has_No_Times()
    {
        SlaSchedule.Compute(Local(2026, 12, 14, 10), 0, 4, NoOverrides, Policy).Should().Be(new SlaTimes(null, null, null));
        SlaSchedule.Compute(Local(2026, 12, 14, 10), 4, 0, NoOverrides, Policy).EscalateAtUtc.Should().BeNull();
    }

    [Fact]
    public void SlaSchedule_NextReminder_Stops_At_Limit_Or_When_Not_Repeating()
    {
        var at = Local(2026, 12, 14, 14);
        SlaSchedule.NextReminder(at, 0, 1, 3, NoOverrides, Policy).Should().BeNull("間隔 0 只提醒一次");
        SlaSchedule.NextReminder(at, 2, 3, 3, NoOverrides, Policy).Should().BeNull("達上限");
        SlaSchedule.NextReminder(at, 2, 1, 3, NoOverrides, Policy).Should().Be(Local(2026, 12, 14, 16));
    }

    [Fact]
    public void WorkdayPolicy_Falls_Back_To_Fixed_Offset_For_Unknown_Zone()
    {
        WorkdayPolicy.ResolveZone("Not/AZone").Should().NotBeNull();
    }
}
