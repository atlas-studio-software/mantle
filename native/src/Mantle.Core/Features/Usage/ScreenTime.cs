using System;
using System.Collections.Generic;
using System.Linq;

namespace Mantle.Core.Features.Usage;

public sealed record ScreenAppRow(string Key, string Name, string? Icon, long Seconds);
/// <summary>Hours is null in the 7-day list (only today has them).</summary>
public sealed record ScreenDayView(string Date, long TotalSec, IReadOnlyList<long>? Hours, IReadOnlyList<ScreenAppRow> Apps);
public sealed record ScreenTimeView(int KeptDays, ScreenDayView Today, IReadOnlyList<ScreenDayView> Days, long? Since,
    (string Key, string Name)? Current, string? Paused);

/// <summary>
/// The foreground-time accumulator (lib/features/_usage-core.js ScreenTime). One open interval at most; it counts while an app
/// (not the shell) is in front, the screen is not locked, the PC is awake, the user is not idle and the switch is on. Time is
/// split at local midnight and on every local hour; 30 local days are kept. No clock here: every call takes now (UTC ms).
/// </summary>
public sealed class ScreenTime(UsageDays days, ScreenTimeData? data = null)
{
    public const int KeepDays = 30, TopDay = 8;

    sealed class Interval { public required UsageApp App; public long Since, StartedAt; }

    bool _off, _locked, _asleep, _idle;
    Interval? _open;
    long _floor;                                            // nothing is ever counted before this (the last stop)

    public ScreenTimeData Data { get; private set; } = data ?? new();
    public UsageApp? InFront { get; private set; }          // null = the shell
    public bool Dirty { get; set; }
    public long LastAt { get; private set; }
    /// <summary>+1 at every clear: an icon asked for before it is dropped.</summary>
    public int Gen { get; private set; }
    public long? OpenSince => _open?.Since;
    public string? OpenKey => _open?.App.Key;
    public bool Counting => InFront != null && !_off && !_locked && !_asleep && !_idle;
    public string? Paused => _off ? "off" : _asleep ? "asleep" : _locked ? "locked" : _idle ? "idle" : null;

    void Add(UsageApp app, long from, long to, ScreenTimeData into)
    {
        if (to <= from) return;
        var had = into.Apps.GetValueOrDefault(app.Key);
        // never the path (memory only)
        into.Apps[app.Key] = new ScreenApp { Name = app.Name, File = app.File, Icon = had?.Icon, IconKnown = had?.IconKnown ?? false };
        for (long t = from; t < to;) {
            long end = Math.Min(to, days.NextHour(t));
            string date = days.DateKey(t);
            if (!into.Days.TryGetValue(date, out var day)) into.Days[date] = day = new ScreenDay();
            double s = (end - t) / 1000.0;
            day.Apps[app.Key] = ScreenTimeData.R3(day.Apps.GetValueOrDefault(app.Key) + s);
            int h = days.HourOfDay(t);
            day.Hours[h] = ScreenTimeData.R3(day.Hours[h] + s);
            t = end;
        }
        if (ReferenceEquals(into, Data)) Dirty = true;
    }

    void Start(long at)
    {
        if (_open != null || !Counting) return;
        long since = Math.Max(at, _floor);
        _open = new Interval { App = InFront!, Since = since, StartedAt = since };
    }

    void Stop(long at)
    {
        if (_open is not { } o) return;
        long end = Math.Max(o.Since, at);
        Add(o.App, o.Since, end, Data);
        _floor = Math.Max(_floor, end);
        _open = null;
    }

    /// <summary>Count the open interval up to now - holdMs and keep it open. holdMs = the idle threshold: an idle event can
    /// still cut the interval back to the last input, so that much stays uncounted.</summary>
    public void Settle(long now, long holdMs)
    {
        long upto = now - Math.Max(0, holdMs);
        if (_open is { } o && upto > o.Since) { Add(o.App, o.Since, upto, Data); o.Since = upto; _floor = Math.Max(_floor, upto); }
        LastAt = Math.Max(LastAt, now);
    }

    /// <summary>Close the open interval at <paramref name="at"/> (a sleep the events missed, or stop); with
    /// <paramref name="now"/>, counting starts again then if nothing pauses it.</summary>
    public void Cut(long at, long? now = null) { Stop(at); if (now is { } n) Start(n); }

    /// <summary>One event at now. True when it changed anything.</summary>
    public bool Apply(UsageEvent ev, long now)
    {
        string kind = ev.Kind == "fg" && ev.App == null && UsageApps.ShellApp(ev) ? "shell" : ev.Kind;
        bool was = Counting;
        long stopAt = now, startAt = now;
        static long Back(double? ms) => ms is > 0 and double x && double.IsFinite(x) ? (long)x : 0;
        switch (kind) {
            case "fg":
                var app = ev.App ?? UsageApps.AppOf(ev);
                LastAt = Math.Max(LastAt, now);
                if (InFront?.Key == app.Key) { InFront = app; if (_open != null) _open.App = app; return false; }
                if (was) Stop(now);
                InFront = app;
                Start(now);
                return true;
            case "shell": InFront = null; break;
            case "lock": _locked = true; break;
            case "unlock": _locked = false; break;
            case "suspend": _asleep = true; break;
            case "resume": _asleep = false; break;
            case "idle": _idle = true; stopAt = now - Back(ev.IdleMs); break;
            case "active": _idle = false; startAt = now - Back(ev.AgoMs); break;
            default: return false;
        }
        LastAt = Math.Max(LastAt, now);
        bool isNow = Counting;
        if (was && !isNow) Stop(stopAt);
        else if (!was && isNow) Start(Math.Min(startAt, now));
        return was != isNow;
    }

    /// <summary>The switch: off closes the open interval at once; the history stays.</summary>
    public void SetOn(bool on, long now)
    {
        bool was = Counting;
        _off = !on;
        if (was && _off) Stop(now);
        else if (!was && Counting) Start(now);
    }

    /// <summary>Keep 30 local days (today included); forget apps no kept day names. How many went.</summary>
    public int Prune(long now)
    {
        string cutoff = days.DateBefore(now, KeepDays - 1);
        int gone = 0;
        foreach (string date in Data.Days.Keys.Where(d => string.CompareOrdinal(d, cutoff) < 0).ToArray()) { Data.Days.Remove(date); gone++; }
        var used = new HashSet<string>(Data.Days.Values.SelectMany(d => d.Apps.Keys), StringComparer.Ordinal);
        if (_open != null) used.Add(_open.App.Key);
        foreach (string k in Data.Apps.Keys.Where(k => !used.Contains(k)).ToArray()) { Data.Apps.Remove(k); gone++; }
        if (gone > 0) Dirty = true;
        return gone;
    }

    /// <summary>Has this app's icon been asked for (a picture, or none)?</summary>
    public bool IconKnown(string key) => Data.Apps.TryGetValue(key, out var r) && r.IconKnown;

    /// <summary>Keep an app's icon (too big or not a picture = none) with the app; the app counting now gets its record here
    /// if it has none yet. False when there is no such app.</summary>
    public bool SetIcon(string key, string? icon)
    {
        if (!Data.Apps.TryGetValue(key, out var rec)) {
            if (_open?.App is not { } a || a.Key != key) return false;
            Data.Apps[key] = rec = new ScreenApp { Name = a.Name, File = a.File };
        }
        rec.Icon = UsageApps.IconOf(icon);
        rec.IconKnown = true;
        return Dirty = true;
    }

    /// <summary>Clear history: every day, app and icon goes, and the open interval's past; an app in front counts on from now.
    /// How many days went.</summary>
    public int Clear(long now)
    {
        int had = Data.Days.Count;
        Gen++;
        Data = new();
        if (_open != null) _open.Since = _open.StartedAt = now;
        _floor = Math.Max(_floor, now);
        Dirty = true;
        return had;
    }

    static long Round(double x) => (long)Math.Floor(x + 0.5);

    ScreenDayView Day(string date, int top, bool hours, ScreenTimeData v)
    {
        var d = v.Days.GetValueOrDefault(date) ?? new ScreenDay();
        var apps = d.Apps.Select(p => {
            var a = v.Apps.GetValueOrDefault(p.Key);
            string? name = a?.Name ?? (_open?.App.Key == p.Key ? _open.App.Name : null);
            return new ScreenAppRow(p.Key, string.IsNullOrEmpty(name) ? p.Key : name, a?.Icon, Round(p.Value));
        }).Where(a => a.Seconds > 0).OrderByDescending(a => a.Seconds).ThenBy(a => a.Name, StringComparer.Ordinal);
        return new(date, Round(d.Apps.Values.Sum()), hours ? d.Hours.Select(Round).ToArray() : null, (top > 0 ? apps.Take(top) : apps).ToArray());
    }

    /// <summary>Today and the last 7 days, oldest first. The open interval is added to a copy, so the page sees the running
    /// minute and nothing stored changes.</summary>
    public ScreenTimeView View(long now)
    {
        LastAt = Math.Max(LastAt, now);
        var dates = Enumerable.Range(0, 7).Select(i => days.DateBefore(now, 6 - i)).ToArray();
        var v = new ScreenTimeData();
        foreach (var (k, a) in Data.Apps) v.Apps[k] = a;
        foreach (string d in dates)
            if (Data.Days.TryGetValue(d, out var x)) v.Days[d] = new ScreenDay { Apps = new(x.Apps, StringComparer.Ordinal), Hours = (double[])x.Hours.Clone() };
        if (_open is { } o) Add(o.App, o.Since, now, v);
        (string, string)? current = InFront is { } f && (Paused is null or "idle") ? (f.Key, f.Name) : null;
        return new(KeepDays, Day(days.DateKey(now), 0, true, v), dates.Select(d => Day(d, TopDay, false, v)).ToArray(), _open?.StartedAt, current, Paused);
    }
}
