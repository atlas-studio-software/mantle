using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Features.Usage;
using Xunit;

namespace Mantle.Core.Tests.Features.Usage;

// The local calendar of Screen time and Power use. Every zone is named here, never the PC's.
public class UsageDaysTests
{
    internal static readonly UsageDays East = new(TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"));
    static readonly UsageDays India = new(TimeZoneInfo.FindSystemTimeZoneById("India Standard Time"));             // +5:30, no clock change
    static readonly UsageDays Adelaide = new(TimeZoneInfo.FindSystemTimeZoneById("Cen. Australia Standard Time"));  // +9:30 / +10:30
    static readonly UsageDays LordHowe = new(TimeZoneInfo.FindSystemTimeZoneById("Lord Howe Standard Time"));       // +10:30 / +11
    const long Min = 60_000;

    static long Utc(int month, int d, int h, int m = 0) => new DateTimeOffset(2026, month, d, h, m, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    /// Every hour piece of a local day: the hour the clock shows, and its length in minutes.
    static List<(int Hour, long Minutes)> Pieces(UsageDays days, long noon)
    {
        long t = days.DayStart(noon), end = days.Ms(days.Wall(noon).Date.AddDays(1));
        var all = new List<(int, long)>();
        while (t < end && all.Count < 50) { long n = days.NextHour(t); all.Add((days.HourOfDay(t), (n - t) / Min)); t = n; }
        Assert.Equal(end, t);
        return all;
    }

    [Fact]
    public void The_day_the_clock_goes_forward_has_23_hours()
    {
        long noon = Utc(3, 8, 16);
        Assert.Equal(23 * UsageDays.Hour, East.DayStart(noon + 24 * UsageDays.Hour) - East.DayStart(noon));
        var p = Pieces(East, noon);
        Assert.Equal(Enumerable.Range(0, 24).Where(h => h != 2), p.Select(x => x.Hour));
        Assert.All(p, x => Assert.Equal(60, x.Minutes));
    }

    [Fact]
    public void The_day_the_clock_goes_back_has_25_hours()
    {
        long noon = Utc(11, 1, 17);
        Assert.Equal(25 * UsageDays.Hour, East.DayStart(noon + 24 * UsageDays.Hour) - East.DayStart(noon));
        var p = Pieces(East, noon);
        Assert.Equal(new[] { 0, 1 }.Concat(Enumerable.Range(1, 23)), p.Select(x => x.Hour));
        Assert.All(p, x => Assert.Equal(60, x.Minutes));
    }

    [Fact]
    public void An_hour_that_happens_twice_ends_at_its_second_start()
    {
        Assert.Equal(Utc(11, 1, 6), East.NextHour(Utc(11, 1, 5, 30)));       // 1:30 summer time -> 1:00 winter time
        Assert.Equal(Utc(11, 1, 7), East.NextHour(Utc(11, 1, 6, 30)));       // 1:30 winter time -> 2:00
        Assert.Equal(Utc(11, 1, 5), East.Ms(new DateTime(2026, 11, 1, 1, 0, 0)));      // a time that happens twice = the first
        Assert.Equal(Utc(3, 8, 7, 30), East.Ms(new DateTime(2026, 3, 8, 2, 30, 0)));   // a skipped one moves on
    }

    [Fact]
    public void A_half_hour_zone_has_its_hours_on_the_half()
    {
        Assert.Equal(Utc(11, 18, 4, 30), India.NextHour(Utc(11, 18, 3, 50)));          // 9:20 -> 10:00
        Assert.Equal(Utc(11, 18, 5, 30), India.NextHour(Utc(11, 18, 4, 30)));          // never t itself
        Assert.Equal(Utc(11, 18, 3, 30), India.HourStart(Utc(11, 18, 3, 50)));
        Assert.Equal(Utc(11, 17, 18, 30), India.DayStart(Utc(11, 18, 3, 50)));
        Assert.Equal(Enumerable.Repeat(60L, 24), Pieces(India, Utc(11, 18, 6)).Select(x => x.Minutes));
    }

    [Fact]
    public void A_half_hour_zone_keeps_its_hours_when_the_clock_goes_back()
    {
        // 5 April 2026, 3:00 -> 2:00. The old fallback cut the first 2:xx at a whole UTC hour = 2:30 here.
        Assert.Equal(Utc(4, 4, 16, 30), Adelaide.NextHour(Utc(4, 4, 15, 40)));
        var p = Pieces(Adelaide, Utc(4, 5, 2));
        Assert.Equal(new[] { 0, 1, 2 }.Concat(Enumerable.Range(2, 22)), p.Select(x => x.Hour));
        Assert.All(p, x => Assert.Equal(60, x.Minutes));
    }

    [Fact]
    public void A_half_hour_clock_change_makes_one_hour_longer_or_shorter()
    {
        // 5 April 2026, 2:00 -> 1:30: the hour 1 lasts 90 minutes. 4 October, 2:00 -> 2:30: the hour 2 lasts 30.
        var back = Pieces(LordHowe, Utc(4, 5, 2));
        Assert.Equal(Enumerable.Range(0, 24).Select(h => (h, h == 1 ? 90L : 60L)), back);
        Assert.Equal(Utc(4, 4, 15, 30), LordHowe.NextHour(Utc(4, 4, 15, 10)));
        var on = Pieces(LordHowe, Utc(10, 4, 2));
        Assert.Equal(Enumerable.Range(0, 24).Select(h => (h, h == 2 ? 30L : 60L)), on);
    }

    [Fact]
    public void Dates_and_hours_before_count_on_the_calendar_not_in_24_hour_steps()
    {
        long t = Utc(11, 2, 4, 30);                                                     // 1 November, 23:30
        Assert.Equal("2026-11-01", East.DateKey(t));
        Assert.Equal("2026-10-31", East.DateBefore(t, 1));
        Assert.Equal("2026-11-02", East.DateBefore(t, -1));
        Assert.Equal(Utc(11, 1, 4), East.HourBefore(t, 23));                            // 0:00 that day, 24.5 hours of real time back
    }

    [Theory]
    [InlineData("2026-11-18", true)]
    [InlineData("2026-1-18", false)]
    [InlineData("nov 18", false)]
    [InlineData("2026/11/18", false)]
    public void A_day_key_is_a_date_in_shape(string s, bool ok) => Assert.Equal(ok, UsageDays.IsDate(s));
}
