using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Timers;

namespace Mantle.Core.Features.TopBar;

// The top bar's timer button (lane daily-driver, docs/lanes/daily-driver-cut.md): ui/topbar/model.js timerCell on
// Electron master 6f5735bb (:276-286), ported as pure rules. The bar only DRAWS timer.state (TimerEngine.View, the
// event "timer.state"); the time itself is kept by the timer feature. No clock of its own: every call takes "now".

/// <summary>What the bar shows for a running or paused timer or stopwatch (model.js timerCell): the time, whether it
/// counts up, whether it is paused (the pause glyph, muted ink), and the tooltip.</summary>
public sealed record TimerCell(string Text, bool Up, bool Paused, string Title);

public static class TopBarTimer
{
    /// timer.state as the bar reads it: null = no state yet (the feature has not answered). Only the fields of its
    /// shape mean anything (TimerEngine.View: kind, paused, endAt, leftMs, totalMs, label, startAt, elapsedMs).
    public static TimerState? StateOf(JsonObject? v)
    {
        if (v == null) return null;
        string? kind = Str(v, "kind");
        bool paused = v["paused"] is JsonValue p && p.TryGetValue<bool>(out var pb) && pb;
        return kind switch
        {
            "timer" => new TimerState(TimerKind.Timer, paused, EndAt: Long(v, "endAt"), LeftMs: Long(v, "leftMs"), TotalMs: Long(v, "totalMs"), Label: Str(v, "label") ?? ""),
            "stopwatch" => new TimerState(TimerKind.Stopwatch, paused, StartAt: Long(v, "startAt"), ElapsedMs: Long(v, "elapsedMs")),
            _ => TimerState.Idle,
        };
    }

    /// TOP-161 / TOP-162 (TIMER-003..005): the cell, or null for the plain glyph (nothing runs). A timer counts down
    /// (TimerCore.FormatClock: CEIL), a stopwatch up (FLOOR); paused shows the frozen time. <paramref name="zone"/> is
    /// the "ends 9:14 PM" clock's zone (null: the PC's own; tests pass UTC).
    public static TimerCell? Cell(TimerState? st, long now, TimeZoneInfo? zone = null)
    {
        if (st == null || (st.Kind != TimerKind.Timer && st.Kind != TimerKind.Stopwatch)) return null;
        if (st.Kind == TimerKind.Timer)
        {
            long left = st.Paused ? st.LeftMs : TimerCore.LeftMs(st, now);
            string t = TimerCore.FormatClock(left);
            string name = st.Label.Length > 0 ? st.Label : "Timer";
            return new TimerCell(t, false, st.Paused,
                name + " timer · " + (st.Paused ? "paused with " + t + " left" : "ends " + TimerCore.TimeOfDay(st.EndAt, zone)));
        }
        string e = TimerCore.FormatClock(st.Paused ? st.ElapsedMs : TimerCore.ElapsedMs(st, now), up: true);
        return new TimerCell(e, true, st.Paused, "Stopwatch · " + e + (st.Paused ? " (paused)" : ""));
    }

    /// model.js TIMER_PRESETS (:265) and ADD_MS (:266).
    public static readonly int[] Presets = { 5, 15, 25, 50 };
    public const long AddMs = 5 * 60000;

    public const string NoAnswer = "The timer has not answered yet: it may be switched off in the tray or not running";
    public const string CancelAsk = "Click again to cancel the timer";
    public const string StopAsk = "Click again to stop the stopwatch";
    public const string CustomPlaceholder = "Minutes (12) or h:mm (1:30)";
    public const int CustomMax = 12;

    /// model.js presetItems (:270): "5 minutes" … "50 minutes", each timer.start {ms}.
    static List<TopBarItem> PresetItems() =>
        Presets.Select(m => new TopBarItem("item", m.ToString(System.Globalization.CultureInfo.InvariantCulture) + " minutes", Act: "timerStart", Ms: m * 60000L)).ToList();

    static TopBarItem Info(string text, bool bad = false) => new("info", text, Enabled: false, Bad: bad);
    static readonly TopBarItem Sep = new("sep");

    /// TOP-166 / TOP-168 / TOP-169 / TOP-170 (TIMER-010..025): the timer's dropdown (model.js timerMenu, :288-319).
    /// <paramref name="view"/> is timer.state (null = no answer yet: the idle rows plus a warn row). Info rows are plain
    /// words (never selectable); a stopwatch's info row holds still while it runs (the bar itself counts).
    public static IReadOnlyList<TopBarItem> Menu(JsonObject? view, long now, TimeZoneInfo? zone = null)
    {
        var st = StateOf(view);
        var cell = Cell(st, now, zone);
        var items = new List<TopBarItem>();
        if (st?.Kind == TimerKind.Timer && cell != null)
        {
            items.Add(Info(cell.Title));
            items.Add(st.Paused ? new TopBarItem("item", "Resume", Act: "timerResume") : new TopBarItem("item", "Pause", Act: "timerPause"));
            items.Add(new TopBarItem("item", "Add 5 minutes", Act: "timerAdd", Ms: AddMs));
            items.Add(new TopBarItem("item", "Cancel timer", Act: "timerCancel", Confirm: CancelAsk));
            items.Add(Sep);
            var again = PresetItems(); again.Add(Sep); again.Add(new TopBarItem("item", "Stopwatch", Act: "timerStopwatch"));
            items.Add(new TopBarItem("item", "Start another", Mn: "s", Items: again));
        }
        else if (st?.Kind == TimerKind.Stopwatch && cell != null)
        {
            items.Add(Info(st.Paused ? "Stopwatch · paused at " + cell.Text : "Stopwatch · running"));
            items.Add(st.Paused ? new TopBarItem("item", "Resume", Act: "timerResume") : new TopBarItem("item", "Pause", Act: "timerPause"));
            items.Add(new TopBarItem("item", "Reset to 0:00", Act: "timerStopwatch"));
            items.Add(new TopBarItem("item", "Stop stopwatch", Act: "timerCancel", Confirm: StopAsk));
            items.Add(Sep);
            items.Add(new TopBarItem("item", "Start a timer", Mn: "s", Items: PresetItems()));
        }
        else
        {
            items.AddRange(PresetItems());
            items.Add(Sep);
            items.Add(new TopBarItem("item", "Custom…", Act: "timerCustom", Key: "12 or 1:30", Mn: "c", Placeholder: CustomPlaceholder, MaxLength: CustomMax));
            items.Add(Sep);
            items.Add(new TopBarItem("item", "Stopwatch", Act: "timerStopwatch"));
        }
        if (view == null) items.Add(Info(NoAnswer, bad: true));
        if (view?["persist"] is JsonObject per && per["ok"] is JsonValue ok && ok.TryGetValue<bool>(out var okb) && !okb)
            items.Add(Info("Not kept across a restart: " + (Str(per, "reason") ?? "the settings file cannot be written"), bad: true));
        if (view?["done"] is JsonObject d && Str(d, "popup") == "failed")
            items.Add(Info("Timer done: " + (Str(d, "label") ?? "") + ". Its pop-up did not show: " + (Str(d, "reason") ?? "no reason came back"), bad: true));
        return items;
    }

    /// TIMER-025 (topbar.js:833): the bar's note for a finish whose pop-up did not come up, once for each finish (the next
    /// timer.state still carries it); null when there is nothing new to say.
    public static string? FailedNote(JsonObject? was, JsonObject? now)
    {
        if (now?["done"] is not JsonObject d || Str(d, "popup") != "failed") return null;
        if (was?["done"] is JsonObject b && Str(b, "popup") == "failed" && Long(b, "endAt") == Long(d, "endAt")) return null;
        return Str(d, "label") is { Length: > 0 } label ? "Timer done: " + label : "Timer done";
    }

    static string? Str(JsonObject o, string k) => o[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    static long Long(JsonObject o, string k)
    {
        if (o[k] is not JsonValue v) return 0;
        if (v.TryGetValue<long>(out var l)) return l;
        return v.TryGetValue<double>(out var d) && !double.IsNaN(d) && !double.IsInfinity(d) ? (long)Math.Round(d) : 0;
    }
}
