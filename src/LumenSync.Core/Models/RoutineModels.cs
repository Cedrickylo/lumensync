namespace LumenSync.Core.Models;

[Flags]
public enum WeekdayMask
{
    None = 0,
    Monday = 1 << 0,
    Tuesday = 1 << 1,
    Wednesday = 1 << 2,
    Thursday = 1 << 3,
    Friday = 1 << 4,
    Saturday = 1 << 5,
    Sunday = 1 << 6,
    Weekdays = Monday | Tuesday | Wednesday | Thursday | Friday,
    Weekend = Saturday | Sunday,
    Everyday = Weekdays | Weekend
}

public sealed class ScheduleRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Evening Warmth";
    public bool Enabled { get; set; } = true;
    public WeekdayMask Days { get; set; } = WeekdayMask.Everyday;
    public int Hour { get; set; } = 20;
    public int Minute { get; set; } = 0;
    public string SceneId { get; set; } = string.Empty;
    public bool TurnOffInstead { get; set; } = false;
    public int FadeSeconds { get; set; } = 10;
    public string? TargetDeviceId { get; set; } // null = all active devices

    public bool MatchesDay(DayOfWeek dow) => dow switch
    {
        DayOfWeek.Monday => Days.HasFlag(WeekdayMask.Monday),
        DayOfWeek.Tuesday => Days.HasFlag(WeekdayMask.Tuesday),
        DayOfWeek.Wednesday => Days.HasFlag(WeekdayMask.Wednesday),
        DayOfWeek.Thursday => Days.HasFlag(WeekdayMask.Thursday),
        DayOfWeek.Friday => Days.HasFlag(WeekdayMask.Friday),
        DayOfWeek.Saturday => Days.HasFlag(WeekdayMask.Saturday),
        DayOfWeek.Sunday => Days.HasFlag(WeekdayMask.Sunday),
        _ => false
    };
}

public sealed class AppSceneRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public bool Enabled { get; set; } = true;
    public string ProcessName { get; set; } = string.Empty; // e.g. "vlc", "Code", "cs2"
    public string SceneId { get; set; } = string.Empty;
    public string? TargetDeviceId { get; set; }
}

public sealed class QuietHoursConfig
{
    public bool Enabled { get; set; } = false;
    public int StartHour { get; set; } = 23;
    public int StartMinute { get; set; } = 0;
    public int EndHour { get; set; } = 7;
    public int EndMinute { get; set; } = 0;
    public int MaxBrightnessPercent { get; set; } = 15;
    public bool SuppressTemporaryCues { get; set; } = true;

    public bool IsActiveAt(TimeOnly time)
    {
        if (!Enabled) return false;
        var start = new TimeOnly(StartHour, StartMinute);
        var end = new TimeOnly(EndHour, EndMinute);
        return start <= end
            ? time >= start && time < end
            : time >= start || time < end;
    }
}

public sealed class FocusTimerState
{
    public bool IsRunning { get; set; }
    public bool IsBreakPhase { get; set; }
    public int FocusMinutes { get; set; } = 25;
    public int BreakMinutes { get; set; } = 5;
    public TimeSpan Remaining { get; set; }
    public string FocusCueHex { get; set; } = "#38BDF8";
    public string BreakCueHex { get; set; } = "#4ADE80";
}

public sealed class TemporaryColorCue
{
    public RgbColor Color { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
    public ZoneSelectionKind Zone { get; init; } = ZoneSelectionKind.All;
    public string Reason { get; init; } = string.Empty;
}
