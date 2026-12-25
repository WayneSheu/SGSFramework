using SGS.Modules.HLT.Infrastructure.Entities;
using SGSFramework.Core.Health;

namespace SGS.Modules.HLT.Application.Services;

public enum AlertAction { None, Raise, Remind, Recover }

/// <summary>
/// 純函式：依前一次狀態與本次結果計算新狀態與告警動作。
/// 連續非 Healthy 達門檻才 Raise（一次）；已告警且持續異常超過提醒間隔才 Remind；
/// 恢復為 Healthy 時若曾告警才 Recover，避免告警洪水。
/// </summary>
public static class ProbeTransitionEvaluator
{
    public static (ProbeState State, AlertAction Action) Evaluate(
        ProbeState? previous, string probeName, HealthProbeStatus status, string? message, int failureThreshold, DateTimeOffset now,
        TimeSpan? reminderInterval = null)
    {
        var state = previous ?? new ProbeState { ProbeName = probeName, Status = HealthProbeStatus.Healthy, LastChangedAtUtc = now };
        var action = AlertAction.None;

        if (state.Status != status) state.LastChangedAtUtc = now;
        state.Status = status;
        state.LastCheckedAtUtc = now;
        state.LastMessage = message is { Length: > 500 } ? message[..500] : message;

        if (status == HealthProbeStatus.Healthy)
        {
            state.ConsecutiveFailures = 0;
            if (state.AlertSent)
            {
                state.AlertSent = false;
                state.LastAlertedAtUtc = null;
                action = AlertAction.Recover;
            }
        }
        else
        {
            state.ConsecutiveFailures++;
            if (state.ConsecutiveFailures >= failureThreshold && !state.AlertSent)
            {
                state.AlertSent = true;
                state.LastAlertedAtUtc = now;
                action = AlertAction.Raise;
            }
            else if (state.AlertSent && reminderInterval is { } interval && interval > TimeSpan.Zero
                     && state.LastAlertedAtUtc is { } last && now - last >= interval)
            {
                state.LastAlertedAtUtc = now;
                action = AlertAction.Remind;
            }
        }

        return (state, action);
    }
}
