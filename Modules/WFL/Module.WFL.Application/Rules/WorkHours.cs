namespace SGS.Modules.WFL.Application.Rules;

/// <summary>
/// 工作時間政策：每日 <see cref="StartHour"/> 點起連續 <see cref="HoursPerDay"/> 小時為工作時間（不處理午休與個人班表）。
/// </summary>
public sealed record WorkdayPolicy(TimeZoneInfo Zone, int StartHour = 9, int HoursPerDay = 8)
{
    public static readonly WorkdayPolicy Default = new(ResolveZone("Asia/Taipei"));

    /// <summary>依 ID 取得時區：先試 IANA、再試 Windows 名稱，皆失敗時退回固定 UTC+8（台灣無日光節約）</summary>
    public static TimeZoneInfo ResolveZone(string? id)
    {
        foreach (var candidate in new[] { id, "Asia/Taipei", "Taipei Standard Time" })
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(candidate);
            }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                // 試下一個
            }
        }

        return TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");
    }
}

/// <summary>工作小時運算（純函式）：假日／補班由呼叫端以 <c>日期 → 是否上班</c> 例外表提供，未列出者週一至週五上班。</summary>
public static class WorkHours
{
    private const int MaxDays = 3660;

    public static bool IsWorkday(DateOnly date, IReadOnlyDictionary<DateOnly, bool> overrides)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        if (overrides.TryGetValue(date, out var isWorkday)) return isWorkday;
        return date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);
    }

    /// <summary>計算需要載入的假日區間（起算日起，保守估計足以涵蓋）</summary>
    public static (DateOnly From, DateOnly To) OverrideWindow(DateTimeOffset startUtc, int hours, WorkdayPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var local = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(startUtc, policy.Zone).DateTime);
        var days = (Math.Max(hours, 0) / Math.Max(policy.HoursPerDay, 1) + 1) * 2 + 30;
        return (local, local.AddDays(days));
    }

    /// <summary>
    /// 從 <paramref name="startUtc"/> 起經過 <paramref name="hours"/> 個工作小時的時間點（UTC）。
    /// 起點落在非工作時間時，從下一個工作時段開始起算；hours ≤ 0 回傳起點本身。
    /// </summary>
    public static DateTimeOffset AddWorkingHours(DateTimeOffset startUtc, int hours, IReadOnlyDictionary<DateOnly, bool> overrides, WorkdayPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        ArgumentNullException.ThrowIfNull(policy);
        if (hours <= 0) return startUtc;

        var perDay = TimeSpan.FromHours(Math.Max(policy.HoursPerDay, 1));
        var local = TimeZoneInfo.ConvertTime(startUtc, policy.Zone).DateTime;
        var remaining = TimeSpan.FromHours(hours);

        for (var i = 0; i < MaxDays; i++)
        {
            var date = DateOnly.FromDateTime(local);
            if (!IsWorkday(date, overrides))
            {
                local = date.AddDays(1).ToDateTime(new TimeOnly(policy.StartHour, 0));
                continue;
            }

            var dayStart = date.ToDateTime(new TimeOnly(policy.StartHour, 0));
            var dayEnd = dayStart + perDay;
            if (local < dayStart) local = dayStart;
            if (local >= dayEnd)
            {
                local = date.AddDays(1).ToDateTime(new TimeOnly(policy.StartHour, 0));
                continue;
            }

            var available = dayEnd - local;
            if (remaining <= available)
            {
                return ToUtc(local + remaining, policy);
            }

            remaining -= available;
            local = date.AddDays(1).ToDateTime(new TimeOnly(policy.StartHour, 0));
        }

        // 理論上不會到這裡（連續 10 年無工作日）；退回日曆小時避免無限迴圈
        return startUtc.AddHours(hours);
    }

    private static DateTimeOffset ToUtc(DateTime local, WorkdayPolicy policy)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (policy.Zone.IsInvalidTime(unspecified)) unspecified = unspecified.AddHours(1);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(unspecified, policy.Zone), TimeSpan.Zero);
    }
}

/// <summary>待辦 SLA 時間點</summary>
public readonly record struct SlaTimes(DateTimeOffset? DueAtUtc, DateTimeOffset? NextRemindAtUtc, DateTimeOffset? EscalateAtUtc);

/// <summary>SLA 時程計算（純函式）：期限、首次提醒（＝期限）、升級時間。</summary>
public static class SlaSchedule
{
    public const int DefaultMaxReminders = 3;

    /// <param name="dueHours">簽核期限（工作小時，0 表不設）</param>
    /// <param name="escalateAfterHours">逾期後再過幾個工作小時升級（0 表不升級；需有期限）</param>
    public static SlaTimes Compute(DateTimeOffset startUtc, int dueHours, int escalateAfterHours, IReadOnlyDictionary<DateOnly, bool> overrides, WorkdayPolicy policy)
    {
        if (dueHours <= 0) return new SlaTimes(null, null, null);
        var due = WorkHours.AddWorkingHours(startUtc, dueHours, overrides, policy);
        var escalate = escalateAfterHours > 0 ? WorkHours.AddWorkingHours(due, escalateAfterHours, overrides, policy) : (DateTimeOffset?)null;
        return new SlaTimes(due, due, escalate);
    }

    /// <summary>提醒後的下一次提醒時間；不重複提醒（間隔 0）或已達上限時為 null</summary>
    public static DateTimeOffset? NextReminder(DateTimeOffset remindedAtUtc, int reminderHours, int remindCountAfter, int maxReminders,
        IReadOnlyDictionary<DateOnly, bool> overrides, WorkdayPolicy policy)
    {
        if (reminderHours <= 0 || remindCountAfter >= maxReminders) return null;
        return WorkHours.AddWorkingHours(remindedAtUtc, reminderHours, overrides, policy);
    }
}
