using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

/// <summary>What the Screen time page shows for an answer of <c>usage.screentime.get</c>.</summary>
public enum ScreenTimeKind
{
    Loading,
    /// The whole feature is off in Mantle's features.
    FeatureOff,
    Failed,
    /// Screen time is off and nothing is kept: its default.
    Invite,
    /// It counts, and there is nothing yet.
    Empty,
    /// There is something to show; screen time itself may be off.
    Shown,
}

/// <summary>The Screen time page's words and numbers, without the page (the pure half of Electron's
/// ui/settings/sections/screentime.js). Of an app only its key, name, icon and seconds are ever read.</summary>
public static class ScreenTimeWords
{
    static double Num(double? v) => v is { } n && double.IsFinite(n) && n > 0 ? n : 0;

    /// 0 = "0 min", 40 = "under a minute", 480 = "8 min", 4320 = "1 h 12 min", 7200 = "2 h".
    public static string Duration(double? seconds)
    {
        double s = Num(seconds);
        if (s == 0) return "0 min";
        if (s < 60) return "under a minute";
        long m = (long)Math.Floor(s / 60 + 0.5);
        return m < 60 ? $"{m} min" : m % 60 is var r and > 0 ? $"{m / 60} h {r} min" : $"{m / 60} h";
    }

    static DateOnly? Date(string? s) => DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// Whole days from a date to today, or null.
    public static int? Ago(string? date, string? today) => Date(date) is { } a && Date(today) is { } b ? b.DayNumber - a.DayNumber : null;

    /// "Today", "Yesterday", "Mon 16 Nov".
    public static string DayName(string? date, string? today) => Ago(date, today) switch
    {
        0 => "Today",
        1 => "Yesterday",
        _ => DayAndDate(date) ?? (string.IsNullOrEmpty(date) ? "A day" : date),
    };
    static string? DayAndDate(string? date) => Date(date)?.ToString("ddd d MMM", CultureInfo.InvariantCulture);

    /// Under a column: "Today", else "Mon".
    public static string DayShort(string? date, string? today)
        => Ago(date, today) == 0 ? "Today" : Date(date)?.ToString("ddd", CultureInfo.InvariantCulture) ?? "?";

    /// 0 = "12 am", 13 = "1 pm".
    public static string Hour(int h)
    {
        h = ((h % 24) + 24) % 24;
        return $"{(h % 12 == 0 ? 12 : h % 12)} {(h < 12 ? "am" : "pm")}";
    }

    /// <summary>The apps of a day, most time first, none at 0 s. The share is of the whole day.</summary>
    /// <param name="of">The day in words, after "12% of ".</param>
    public static IReadOnlyList<ListItem> Apps(IReadOnlyList<Reading> apps, double? total, string of)
    {
        var all = apps.Select(a => (Key: a.Text("key") ?? "", Name: a.Text("name")?.Trim() is { Length: > 0 } n ? n : "An app",
                Icon: a.Text("icon") is { } i && i.StartsWith("data:image/", StringComparison.Ordinal) ? i : null, Seconds: Num(a.Num("seconds"))))
            .Where(a => a.Seconds > 0).OrderByDescending(a => a.Seconds).ThenBy(a => a.Name, StringComparer.InvariantCultureIgnoreCase).ToArray();
        double whole = Math.Max(Num(total), all.Sum(a => a.Seconds));
        return all.Select(a => new ListItem(a.Key, a.Name)
        {
            Icon = "apps", Picture = a.Icon, Value = Duration(a.Seconds), Share = a.Seconds / whole, ShareName = $"{Say.Percent(a.Seconds / whole * 100)} of {of}",
        }).ToArray();
    }

    /// The day whose apps are shown: the picked one while it is there, else today, else the newest.
    public static string? Day(IReadOnlyList<Reading> days, string? today, string? picked)
    {
        var all = days.Select(d => d.Text("date")).OfType<string>().ToArray();
        return all.Contains(picked) ? picked : all.Contains(today) ? today : all.LastOrDefault();
    }

    /// The last 7 days, oldest left, each to the biggest.
    public static ColumnsData Week(IReadOnlyList<Reading> days, string? today)
    {
        double most = days.Select(d => Num(d.Num("totalSec"))).DefaultIfEmpty().Max();
        return new(days.Where(d => d.Text("date") != null).Select(d =>
        {
            string date = d.Text("date")!, time = Duration(d.Num("totalSec"));
            string name = Ago(date, today) is 0 or 1 && DayAndDate(date) is { } full ? $"{DayName(date, today)}, {full}" : DayName(date, today);
            return new Column(date, DayShort(date, today), $"{name}, {time}", most > 0 ? Num(d.Num("totalSec")) / most : 0, time);
        }).ToArray());
    }

    /// Today by hour: 24 columns, each to the busiest; null = nothing by hour yet, so no flat chart.
    public static ColumnsData? Hours(IReadOnlyList<Reading> hours)
    {
        var s = Seconds(hours);
        double most = s.Max();
        return most == 0 ? null : new(s.Select((x, h) => new Column(h.ToString(CultureInfo.InvariantCulture), h % 6 == 0 ? Hour(h) : "", $"{Hour(h)}, {Duration(x)}", x / most)).ToArray());
    }
    /// The same in words: "Most between 2 pm and 3 pm, 48 min".
    public static string? Busiest(IReadOnlyList<Reading> hours)
    {
        var s = Seconds(hours);
        double most = s.Max();
        int h = Array.IndexOf(s, most);
        return most == 0 ? null : $"Most between {Hour(h)} and {Hour(h + 1)}, {Duration(most)}";
    }
    static double[] Seconds(IReadOnlyList<Reading> hours) => Enumerable.Range(0, 24).Select(i => i < hours.Count ? Num(hours[i].Num("")) : 0).ToArray();

    public static ScreenTimeKind Kind(Reading r)
    {
        if (r.IsWaiting) return ScreenTimeKind.Loading;
        if (!r.Ok) return r.Yes("off") ? ScreenTimeKind.FeatureOff : ScreenTimeKind.Failed;
        if (Num(r.Num("today.totalSec")) > 0 || r.List("days").Any(d => Num(d.Num("totalSec")) > 0)) return ScreenTimeKind.Shown;
        return Counting(r) ? ScreenTimeKind.Empty : ScreenTimeKind.Invite;
    }
    static bool Counting(Reading r) => !r.No("on") && r.Text("paused") != "off";

    /// The quiet line under the switch: nothing is recorded, a pause and why, or the app that counts now.
    public static string? Now(Reading r)
    {
        if (!r.Ok) return null;
        if (!Counting(r))
            return Kind(r) == ScreenTimeKind.Invite ? "Nothing is recorded until you turn it on." : "Nothing is being recorded. The history below stays until you clear it.";
        return r.Text("paused") switch
        {
            "locked" => "Paused: the PC is locked",
            "asleep" => "Paused: the PC is asleep",
            "idle" => $"Paused: no input for {Whole(r.Num("idleMin"), 5)} min",
            _ => r.Text("current.name")?.Trim() is { Length: > 0 } app ? "Recording now: " + app : "Recording",
        };
    }

    /// What "Clear history" did.
    public static string Cleared(Reading r) => r.Num("cleared") switch
    {
        null => "Cleared your screen time history",
        <= 0 => "There was no screen time to clear",
        var n => $"Cleared {Say.Plural((int)n, "day")} of screen time",
    };

    /// What is kept, where and for how long. Every sentence is what the feature (Features/Usage) does; change them together.
    public static string Privacy(Reading r)
        => "Recorded only on this PC and never sent anywhere or shared with other apps. "
           + $"Mantle keeps each app’s file name, product name, icon and time in front for {Whole(r.Num("keptDays"), 30)} days, then deletes them automatically, "
           + "plus an estimate of its processor and graphics power for 3 days while Power use is on. "
           + $"Never window titles or full paths. Time while the PC is locked, asleep, or idle (no input for {Whole(r.Num("idleMin"), 5)} min) doesn’t count.";

    static string Whole(double? v, int otherwise) => (Num(v) is > 0 and var n ? n : otherwise).ToString("0.##", CultureInfo.InvariantCulture);
}
