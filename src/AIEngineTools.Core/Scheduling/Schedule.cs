using System.Globalization;

namespace AIEngineTools.Core.Scheduling;

public enum Frequency
{
    Hourly,
    Daily,
    Weekly,
    Monthly,
}

// "daily 09:00", "weekly mon 10:00", "monthly 1 12:00", "hourly :15". Local time of the machine.
public sealed record Schedule(Frequency Frequency, TimeOnly At, DayOfWeek Day = DayOfWeek.Monday, int DayOfMonth = 1)
{
    public static Schedule Parse(string text)
    {
        var parts = text.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        TimeOnly Time(string s) => TimeOnly.ParseExact(s.StartsWith(':') ? "00" + s : s, "HH:mm", CultureInfo.InvariantCulture);
        return parts switch
        {
            ["hourly", var t] => new Schedule(Frequency.Hourly, Time(t)),
            ["daily", var t] => new Schedule(Frequency.Daily, Time(t)),
            ["weekly", var d, var t] => new Schedule(Frequency.Weekly, Time(t), ParseDay(d)),
            ["monthly", var d, var t] => new Schedule(Frequency.Monthly, Time(t), DayOfMonth: Math.Clamp(int.Parse(d, CultureInfo.InvariantCulture), 1, 28)),
            _ => throw new FormatException($"invalid schedule: '{text}' (e.g., daily 09:00, weekly mon 10:00, monthly 1 12:00)"),
        };
    }

    private static DayOfWeek ParseDay(string d) => d[..3] switch
    {
        "sun" or "dom" => DayOfWeek.Sunday,
        "mon" or "seg" => DayOfWeek.Monday,
        "tue" or "ter" => DayOfWeek.Tuesday,
        "wed" or "qua" => DayOfWeek.Wednesday,
        "thu" or "qui" => DayOfWeek.Thursday,
        "fri" or "sex" => DayOfWeek.Friday,
        "sat" or "sab" => DayOfWeek.Saturday,
        _ => throw new FormatException($"invalid day: {d}"),
    };

    public DateTime LastOccurrenceAtOrBefore(DateTime now)
    {
        var candidate = Frequency switch
        {
            Frequency.Hourly => new DateTime(now.Year, now.Month, now.Day, now.Hour, At.Minute, 0, now.Kind),
            Frequency.Daily => now.Date + At.ToTimeSpan(),
            Frequency.Weekly => now.Date.AddDays(-(((int)now.DayOfWeek - (int)Day + 7) % 7)) + At.ToTimeSpan(),
            _ => new DateTime(now.Year, now.Month, DayOfMonth, 0, 0, 0, now.Kind) + At.ToTimeSpan(),
        };
        if (candidate <= now)
        {
            return candidate;
        }
        return Frequency switch
        {
            Frequency.Hourly => candidate.AddHours(-1),
            Frequency.Daily => candidate.AddDays(-1),
            Frequency.Weekly => candidate.AddDays(-7),
            _ => candidate.AddMonths(-1),
        };
    }

    public DateTime NextAfter(DateTime now)
    {
        var last = LastOccurrenceAtOrBefore(now);
        return Frequency switch
        {
            Frequency.Hourly => last.AddHours(1),
            Frequency.Daily => last.AddDays(1),
            Frequency.Weekly => last.AddDays(7),
            _ => last.AddMonths(1),
        };
    }

    // A run missed while the PC was off is due once, never once per missed slot.
    public bool IsDue(DateTime? lastRun, DateTime now) => lastRun is null || lastRun < LastOccurrenceAtOrBefore(now);
}

public static class Backoff
{
    public static TimeSpan Delay(int attempt, TimeSpan baseDelay, TimeSpan max) =>
        TimeSpan.FromTicks(Math.Min(max.Ticks, baseDelay.Ticks * (long)Math.Pow(2, Math.Max(0, attempt - 1))));
}
