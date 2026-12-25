using Microsoft.Extensions.Options;
using SGS.Modules.WFL.Application.Rules;
using SGSFramework.Core.Calendars;

namespace SGS.Modules.WFL.Application.Services;

/// <summary>
/// 工作小時換算：以 <see cref="IWorkCalendarProvider"/>（CAL 外掛；未安裝時為純週一至週五）提供的假日與補班，
/// 搭配 <see cref="WflOptions"/> 的工作日政策，計算待辦期限、提醒與升級時間。純運算在 <see cref="WorkHours"/>。
/// </summary>
public sealed class WorkdayCalendar(IWorkCalendarProvider calendar, IOptions<WflOptions> options)
{
    private WorkdayPolicy? _policy;

    public WorkdayPolicy Policy => _policy ??= BuildPolicy(options.Value);

    public int MaxReminders => Math.Max(options.Value.MaxReminders, 0);

    private static WorkdayPolicy BuildPolicy(WflOptions o) =>
        new(WorkdayPolicy.ResolveZone(o.TimeZoneId), Math.Clamp(o.WorkdayStartHour, 0, 23), Math.Clamp(o.WorkdayHours, 1, 24));

    /// <summary>載入起算日之後足以涵蓋 <paramref name="hours"/> 個工作小時的假日／補班例外表</summary>
    public async Task<IReadOnlyDictionary<DateOnly, bool>> LoadOverridesAsync(DateTimeOffset startUtc, int hours, CancellationToken ct)
    {
        var (from, to) = WorkHours.OverrideWindow(startUtc, hours, Policy);
        var items = await calendar.GetOverridesAsync(from, to, ct).ConfigureAwait(false);
        return items.GroupBy(o => o.Date).ToDictionary(g => g.Key, g => g.Last().IsWorkday);
    }

    public async Task<SlaTimes> ComputeAsync(DateTimeOffset startUtc, int dueHours, int escalateAfterHours, CancellationToken ct)
    {
        if (dueHours <= 0) return new SlaTimes(null, null, null);
        var overrides = await LoadOverridesAsync(startUtc, dueHours + Math.Max(escalateAfterHours, 0), ct).ConfigureAwait(false);
        return SlaSchedule.Compute(startUtc, dueHours, escalateAfterHours, overrides, Policy);
    }

    /// <summary>提醒後的下一次提醒時間（不再提醒時為 null）</summary>
    public async Task<DateTimeOffset?> NextReminderAsync(DateTimeOffset remindedAtUtc, int reminderHours, int remindCountAfter, CancellationToken ct)
    {
        if (reminderHours <= 0 || remindCountAfter >= MaxReminders) return null;
        var overrides = await LoadOverridesAsync(remindedAtUtc, reminderHours, ct).ConfigureAwait(false);
        return SlaSchedule.NextReminder(remindedAtUtc, reminderHours, remindCountAfter, MaxReminders, overrides, Policy);
    }
}
