using System;
using System.Globalization;

namespace Mantle.Core.Features.Usage;

/// <summary>
/// The local calendar of Screen time and Power use (lib/features/_usage-core.js dateKey .. dateBefore). Times are UTC ms; the
/// time zone is given, never read from the PC here, so a day with a clock change (23 or 25 hours) is testable.
/// A wall time is read as JavaScript's Date reads it: one that happens twice is the FIRST, one that is skipped moves on.
/// </summary>
public sealed class UsageDays(TimeZoneInfo zone)
{
    public const long Hour = 3_600_000;

    public TimeZoneInfo Zone { get; } = zone;

    public DateTime Wall(long t) => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(t), Zone).DateTime;

    public long Ms(DateTime wall)
    {
        wall = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        TimeSpan off;
        if (Zone.IsAmbiguousTime(wall)) {
            off = TimeSpan.MinValue;
            foreach (var o in Zone.GetAmbiguousTimeOffsets(wall)) if (o > off) off = o;      // the larger offset = the earlier moment
        } else {
            off = Zone.GetUtcOffset(wall);                                                   // skipped: the offset before the change
        }
        return new DateTimeOffset(wall, off).ToUnixTimeMilliseconds();
    }

    static DateTime HourOf(DateTime w) => w.Date.AddHours(w.Hour);
    static string Key(DateTime w) => w.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public string DateKey(long t) => Key(Wall(t));
    public long DayStart(long t) => Ms(Wall(t).Date);
    public long HourStart(long t) => Ms(HourOf(Wall(t)));
    public int HourOfDay(long t) => Wall(t).Hour;

    /// <summary>The next moment the local clock starts an hour: what is left of the hour the clock shows, in real time, so a
    /// half-hour zone and an hour that happens twice come out right (the old fallback stepped in whole UTC hours). Never t itself;
    /// more than an hour on only where a half-hour clock change makes the hour itself longer.</summary>
    public long NextHour(long t)
    {
        var from = HourOf(Wall(t));
        long n = t;
        do n += Hour - Wall(n).TimeOfDay.Ticks % TimeSpan.TicksPerHour / TimeSpan.TicksPerMillisecond;
        while (Wall(n) is var w && w != from && HourOf(w) == from);      // set back half an hour: still inside the same hour
        return n;
    }

    /// <summary>The local date <paramref name="days"/> before t's date (negative = after).</summary>
    public string DateBefore(long t, int days) => Key(Wall(t).Date.AddDays(-days));

    /// <summary>The wall-clock hour <paramref name="hours"/> before t's hour (the start of "Last 24 h").</summary>
    public long HourBefore(long t, int hours) => Ms(HourOf(Wall(t)).AddHours(-hours));

    /// <summary>'YYYY-MM-DD' in shape (the old rule: digits only, no calendar check).</summary>
    public static bool IsDate(string s)
    {
        if (s.Length != 10) return false;
        for (int i = 0; i < 10; i++) if (i is 4 or 7 ? s[i] != '-' : !char.IsAsciiDigit(s[i])) return false;
        return true;
    }
}
