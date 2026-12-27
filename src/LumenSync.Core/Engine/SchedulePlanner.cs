using LumenSync.Core.Models;

namespace LumenSync.Core.Engine;

/// <summary>
/// Event-driven scheduler math for Weekday Schedules and Quiet Hours.
/// Computes the exact next wall-clock DateTime so LumenSync can arm a single one-shot OS timer
/// instead of polling DateTime.Now in the background.
/// </summary>
public static class SchedulePlanner
{
    /// <summary>
    /// Returns the earliest strictly upcoming local DateTime when any enabled ScheduleRule will trigger,
    /// or null if no enabled rule has any weekday selected.
    /// </summary>
    public static DateTime? GetNextScheduleTrigger(
        IReadOnlyList<ScheduleRule> rules,
        DateTime localNow,
        DateTime lastTriggeredMinute = default)
    {
        if (rules.Count == 0) return null;

        DateTime? earliest = null;
        DateTime today = localNow.Date;
        bool hasLastMin = lastTriggeredMinute != DateTime.MinValue;

        for (int i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            if (!rule.Enabled || rule.Days == WeekdayMask.None) continue;

            int hour = Math.Clamp(rule.Hour, 0, 23);
            int minute = Math.Clamp(rule.Minute, 0, 59);

            // Scan today + next 7 days (8 days covers same weekday next week if today's time already passed)
            for (int dayOffset = 0; dayOffset <= 7; dayOffset++)
            {
                DateTime day = today.AddDays(dayOffset);
                if (!rule.MatchesDay(day.DayOfWeek)) continue;

                DateTime candidate = day.AddHours(hour).AddMinutes(minute);
                if (candidate < localNow)
                {
                    // If we are inside the exact target minute and haven't triggered it yet, trigger immediately!
                    bool sameMinuteAsNow = candidate.Year == localNow.Year
                                        && candidate.Month == localNow.Month
                                        && candidate.Day == localNow.Day
                                        && candidate.Hour == localNow.Hour
                                        && candidate.Minute == localNow.Minute;
                    bool alreadyRanThisMinute = hasLastMin
                                             && lastTriggeredMinute.Year == candidate.Year
                                             && lastTriggeredMinute.Month == candidate.Month
                                             && lastTriggeredMinute.Day == candidate.Day
                                             && lastTriggeredMinute.Hour == candidate.Hour
                                             && lastTriggeredMinute.Minute == candidate.Minute;
                    if (!sameMinuteAsNow || alreadyRanThisMinute)
                        continue;

                    candidate = localNow;
                }
                else if (hasLastMin
                      && lastTriggeredMinute.Year == candidate.Year
                      && lastTriggeredMinute.Month == candidate.Month
                      && lastTriggeredMinute.Day == candidate.Day
                      && lastTriggeredMinute.Hour == candidate.Hour
                      && lastTriggeredMinute.Minute == candidate.Minute)
                {
                    continue;
                }

                if (!earliest.HasValue || candidate < earliest.Value)
                {
                    earliest = candidate;
                }
                break; // Earliest match for this rule found
            }
        }

        return earliest;
    }

    /// <summary>
    /// Returns all enabled rules matching the exact weekday, hour, and minute of <paramref name="localNow"/>.
    /// </summary>
    public static List<ScheduleRule> GetDueRules(IReadOnlyList<ScheduleRule> rules, DateTime localNow)
    {
        var due = new List<ScheduleRule>();
        for (int i = 0; i < rules.Count; i++)
        {
            var s = rules[i];
            if (s.Enabled
                && s.MatchesDay(localNow.DayOfWeek)
                && Math.Clamp(s.Hour, 0, 23) == localNow.Hour
                && Math.Clamp(s.Minute, 0, 59) == localNow.Minute)
            {
                due.Add(s);
            }
        }
        return due;
    }

    /// <summary>
    /// Returns the next local DateTime when Quiet Hours will either start or end,
    /// or null if Quiet Hours is disabled or degenerate (start == end).
    /// </summary>
    public static DateTime? GetNextQuietHoursTransition(QuietHoursConfig quiet, DateTime localNow)
    {
        if (!quiet.Enabled) return null;

        int startH = Math.Clamp(quiet.StartHour, 0, 23);
        int startM = Math.Clamp(quiet.StartMinute, 0, 59);
        int endH = Math.Clamp(quiet.EndHour, 0, 23);
        int endM = Math.Clamp(quiet.EndMinute, 0, 59);

        if (startH == endH && startM == endM) return null;

        DateTime today = localNow.Date;
        DateTime startToday = today.AddHours(startH).AddMinutes(startM);
        DateTime endToday = today.AddHours(endH).AddMinutes(endM);

        DateTime nextStart = startToday > localNow ? startToday : startToday.AddDays(1);
        DateTime nextEnd = endToday > localNow ? endToday : endToday.AddDays(1);
        return nextStart <= nextEnd ? nextStart : nextEnd;
    }

    /// <summary>
    /// Returns the earliest upcoming wall-clock wake time across both Weekday Schedules and Quiet Hours.
    /// </summary>
    public static DateTime? GetNextWakeTime(
        IReadOnlyList<ScheduleRule> rules,
        QuietHoursConfig quiet,
        DateTime localNow,
        DateTime lastTriggeredMinute = default)
    {
        DateTime? nextSched = GetNextScheduleTrigger(rules, localNow, lastTriggeredMinute);
        DateTime? nextQuiet = GetNextQuietHoursTransition(quiet, localNow);

        if (!nextSched.HasValue) return nextQuiet;
        if (!nextQuiet.HasValue) return nextSched;
        return nextSched.Value <= nextQuiet.Value ? nextSched : nextQuiet;
    }
}
