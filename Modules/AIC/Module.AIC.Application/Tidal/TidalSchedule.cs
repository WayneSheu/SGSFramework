using Microsoft.Extensions.Options;
using SGS.Modules.AIC.Application.Options;
using SGSFramework.Core.Calendars;
using SGSFramework.Core.Helpers;

namespace SGS.Modules.AIC.Application.Tidal;

/// <summary>離峰時段計算（純函式，傳入台灣時間）。</summary>
public static class TidalRules
{
    /// <summary>目前是否離峰；是則回傳連續離峰的結束時間（相鄰或重疊的時段會合併）。</summary>
    public static DateTime? OffPeakUntil(DateTime local, IEnumerable<AiTidalWindow> windows, Func<DateOnly, bool> isWorkday)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(isWorkday);
        var list = windows as IReadOnlyCollection<AiTidalWindow> ?? windows.ToList();
        var cursor = local;
        // 最多往後合併 14 天，全天離峰時不會無限延伸
        while (cursor < local.AddDays(14) && CoveringEnd(cursor, list, isWorkday) is { } end) cursor = end;
        return cursor == local ? null : cursor;
    }

    private static DateTime? CoveringEnd(DateTime at, IReadOnlyCollection<AiTidalWindow> windows, Func<DateOnly, bool> isWorkday)
    {
        DateTime? best = null;
        // 跨日時段屬於開始的那一天，因此也要檢查前一天
        for (var offset = -1; offset <= 0; offset++)
        {
            var day = DateOnly.FromDateTime(at).AddDays(offset);
            foreach (var w in windows)
            {
                if (w.Days != AiTidalDays.Any && w.Days == AiTidalDays.Workday != isWorkday(day)) continue;
                var start = day.ToDateTime(w.Start);
                var end = w.End <= w.Start ? day.AddDays(1).ToDateTime(w.End) : day.ToDateTime(w.End);
                if (at >= start && at < end && (best is null || end > best)) best = end;
            }
        }
        return best;
    }
}

/// <summary>潮汐時段（Singleton）：假日由背景服務自工作日曆載入，未載入前以週一至週五為工作日。</summary>
public sealed class TidalSchedule(IOptionsMonitor<AiComputeOptions> options, TimeProvider time)
{
    private volatile IReadOnlyDictionary<DateOnly, bool> _overrides = new Dictionary<DateOnly, bool>();

    public void SetOverrides(IEnumerable<CalendarDayOverride> overrides)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        var map = new Dictionary<DateOnly, bool>();
        foreach (var o in overrides) map[o.Date] = o.IsWorkday;
        _overrides = map;
    }

    /// <summary>目前離峰時段的結束時間（UTC）；尖峰時為 null。</summary>
    public DateTimeOffset? OffPeakUntil()
    {
        var windows = options.CurrentValue.Tidal.OffPeak;
        if (windows.Count == 0) return null;
        var now = DateTimeHelper.ConvertToTaiwanTime(time.GetUtcNow());
        return TidalRules.OffPeakUntil(now.DateTime, windows, IsWorkday) is { } end ? new DateTimeOffset(end, now.Offset).ToUniversalTime() : null;
    }

    private bool IsWorkday(DateOnly day) =>
        _overrides.TryGetValue(day, out var workday) ? workday : day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);
}
