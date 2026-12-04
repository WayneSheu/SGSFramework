using FluentAssertions;
using SGS.Modules.HLT.Application.Services;
using SGS.Modules.HLT.Infrastructure.Entities;
using SGSFramework.Core.Health;

namespace SGS.Modules.HLT.Tests;

public class ProbeTransitionEvaluatorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);

    private static (ProbeState State, AlertAction Action) Step(ProbeState? prev, HealthProbeStatus status, int threshold = 3) =>
        ProbeTransitionEvaluator.Evaluate(prev, "core-db", status, null, threshold, T0);

    [Fact]
    public void 連續失敗未達門檻_不告警()
    {
        var (s1, a1) = Step(null, HealthProbeStatus.Unhealthy);
        var (s2, a2) = Step(s1, HealthProbeStatus.Unhealthy);
        a1.Should().Be(AlertAction.None);
        a2.Should().Be(AlertAction.None);
        s2.ConsecutiveFailures.Should().Be(2);
    }

    [Fact]
    public void 達門檻_只告警一次()
    {
        var s = Step(null, HealthProbeStatus.Unhealthy).State;
        s = Step(s, HealthProbeStatus.Unhealthy).State;
        var (s3, a3) = Step(s, HealthProbeStatus.Unhealthy);
        var (_, a4) = Step(s3, HealthProbeStatus.Unhealthy);
        a3.Should().Be(AlertAction.Raise);
        s3.AlertSent.Should().BeTrue();
        a4.Should().Be(AlertAction.None);
    }

    [Fact]
    public void 曾告警後恢復_發出恢復通知並清除計數()
    {
        var s = Step(null, HealthProbeStatus.Unhealthy, threshold: 1).State;
        var (healthy, action) = Step(s, HealthProbeStatus.Healthy, threshold: 1);
        action.Should().Be(AlertAction.Recover);
        healthy.ConsecutiveFailures.Should().Be(0);
        healthy.AlertSent.Should().BeFalse();
    }

    [Fact]
    public void 未告警就恢復_不發通知()
    {
        var s = Step(null, HealthProbeStatus.Degraded).State;
        Step(s, HealthProbeStatus.Healthy).Action.Should().Be(AlertAction.None);
    }

    [Fact]
    public void 瞬斷後恢復_計數歸零重新累計()
    {
        var s = Step(null, HealthProbeStatus.Unhealthy).State;
        s = Step(s, HealthProbeStatus.Healthy).State;
        Step(s, HealthProbeStatus.Unhealthy).State.ConsecutiveFailures.Should().Be(1);
    }

    private static readonly TimeSpan Remind6h = TimeSpan.FromHours(6);

    private static (ProbeState State, AlertAction Action) StepAt(ProbeState? prev, HealthProbeStatus status, TimeSpan offset, TimeSpan? reminder) =>
        ProbeTransitionEvaluator.Evaluate(prev, "core-db", status, null, 1, T0 + offset, reminder);

    [Fact]
    public void 持續異常超過提醒間隔_提醒一次並重設計時()
    {
        var s = StepAt(null, HealthProbeStatus.Unhealthy, TimeSpan.Zero, Remind6h).State;
        StepAt(s, HealthProbeStatus.Unhealthy, TimeSpan.FromHours(5), Remind6h).Action.Should().Be(AlertAction.None);

        var (s2, a2) = StepAt(s, HealthProbeStatus.Unhealthy, TimeSpan.FromHours(6), Remind6h);
        a2.Should().Be(AlertAction.Remind);
        s2.LastAlertedAtUtc.Should().Be(T0 + TimeSpan.FromHours(6));
        StepAt(s2, HealthProbeStatus.Unhealthy, TimeSpan.FromHours(7), Remind6h).Action.Should().Be(AlertAction.None);
    }

    [Fact]
    public void 提醒間隔為空_不提醒()
    {
        var s = StepAt(null, HealthProbeStatus.Unhealthy, TimeSpan.Zero, null).State;
        StepAt(s, HealthProbeStatus.Unhealthy, TimeSpan.FromDays(3), null).Action.Should().Be(AlertAction.None);
    }

    [Fact]
    public void 恢復後清除告警時間()
    {
        var s = StepAt(null, HealthProbeStatus.Unhealthy, TimeSpan.Zero, Remind6h).State;
        var (healthy, action) = StepAt(s, HealthProbeStatus.Healthy, TimeSpan.FromHours(1), Remind6h);
        action.Should().Be(AlertAction.Recover);
        healthy.LastAlertedAtUtc.Should().BeNull();
    }

    [Fact]
    public void 過長訊息_截斷為500字()
    {
        var (s, _) = ProbeTransitionEvaluator.Evaluate(null, "p", HealthProbeStatus.Unhealthy, new string('x', 900), 3, T0);
        s.LastMessage!.Length.Should().Be(500);
    }
}
