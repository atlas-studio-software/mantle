using System;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Timers;
using Mantle.Core.Features.TopBar;
using Xunit;

namespace Mantle.Core.Tests.Features.TopBar;

/// <summary>
/// The top bar's timer button (lane daily-driver): ui/topbar/model.js timerCell on Electron master 6f5735bb (:276-286)
/// as the spec. TOP-161, TOP-162 (TIMER-003..005). Fake "now", UTC for the "ends" clock; nothing on screen.
/// </summary>
public sealed class TopBarTimerTests
{
    const long S = 1000, M = 60 * S;
    // 2026-11-29 21:14:00 UTC
    static readonly long At = new DateTimeOffset(2026, 11, 29, 21, 14, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    static JsonObject View(string kind, params (string K, JsonNode? V)[] kv)
    {
        var o = new JsonObject { ["kind"] = kind };
        foreach (var (k, v) in kv) o[k] = v;
        return o;
    }

    [Fact]
    public void No_state_or_idle_is_the_plain_glyph()
    {
        Assert.Null(TopBarTimer.StateOf(null));
        Assert.Null(TopBarTimer.Cell(null, At));
        Assert.Null(TopBarTimer.Cell(TopBarTimer.StateOf(View("idle")), At));
        Assert.Null(TopBarTimer.Cell(TopBarTimer.StateOf(View("something else")), At));
        Assert.Equal(TimerKind.Idle, TopBarTimer.StateOf(new JsonObject())!.Kind);
    }

    [Fact]
    public void A_running_timer_counts_down_rounding_up_and_says_when_it_ends()
    {
        long now = At - 18 * M - 42 * S + 300;   // 18:41.7 left: CEIL shows 18:42
        var st = TopBarTimer.StateOf(View("timer", ("endAt", At), ("leftMs", 18 * M), ("totalMs", 25 * M), ("label", "Tea"), ("paused", false)));
        var c = TopBarTimer.Cell(st, now, TimeZoneInfo.Utc)!;
        Assert.Equal("18:42", c.Text);
        Assert.False(c.Up);
        Assert.False(c.Paused);
        Assert.Equal("Tea timer · ends 9:14 PM", c.Title);
        // the live end wins over the view's leftMs, which was only true when the view was made
        Assert.Equal("0:01", TopBarTimer.Cell(st, At - 1, TimeZoneInfo.Utc)!.Text);
        Assert.Equal("0:00", TopBarTimer.Cell(st, At + 5 * S, TimeZoneInfo.Utc)!.Text);
    }

    [Fact]
    public void An_unnamed_timer_is_called_Timer()
    {
        var st = TopBarTimer.StateOf(View("timer", ("endAt", At), ("label", "")));
        Assert.Equal("Timer timer · ends 9:14 PM", TopBarTimer.Cell(st, At - M, TimeZoneInfo.Utc)!.Title);
        var none = TopBarTimer.StateOf(View("timer", ("endAt", At)));
        Assert.Equal("Timer timer · ends 9:14 PM", TopBarTimer.Cell(none, At - M, TimeZoneInfo.Utc)!.Title);
    }

    [Fact]
    public void A_paused_timer_shows_its_frozen_time_left()
    {
        var st = TopBarTimer.StateOf(View("timer", ("paused", true), ("leftMs", 4 * M + 30 * S), ("endAt", null), ("label", "Tea")));
        var c = TopBarTimer.Cell(st, At, TimeZoneInfo.Utc)!;
        Assert.Equal("4:30", c.Text);
        Assert.True(c.Paused);
        Assert.Equal("Tea timer · paused with 4:30 left", c.Title);
        Assert.Equal("4:30", TopBarTimer.Cell(st, At + 10 * M, TimeZoneInfo.Utc)!.Text);   // time does not move it
    }

    [Fact]
    public void A_stopwatch_counts_up_rounding_down()
    {
        var st = TopBarTimer.StateOf(View("stopwatch", ("startAt", At), ("paused", false)));
        var c = TopBarTimer.Cell(st, At + 65 * S + 999)!;
        Assert.Equal("1:05", c.Text);
        Assert.True(c.Up);
        Assert.False(c.Paused);
        Assert.Equal("Stopwatch · 1:05", c.Title);
        Assert.Equal("1:00:00", TopBarTimer.Cell(st, At + 60 * M)!.Text);
    }

    [Fact]
    public void A_paused_stopwatch_shows_where_it_stopped()
    {
        var st = TopBarTimer.StateOf(View("stopwatch", ("paused", true), ("elapsedMs", 2 * M + 3 * S + 500)));
        var c = TopBarTimer.Cell(st, At)!;
        Assert.Equal("2:03", c.Text);
        Assert.True(c.Paused);
        Assert.Equal("Stopwatch · 2:03 (paused)", c.Title);
    }

    static string Rows(System.Collections.Generic.IReadOnlyList<TopBarItem> items) =>
        string.Join(" | ", System.Linq.Enumerable.Select(items, it => it.T == "sep" ? "-" : it.T == "info" ? "(" + it.Label + (it.Bad ? " !" : "") + ")" : it.Label + (it.Items != null ? " >" : "")));

    [Fact]
    public void Idle_menu_is_the_presets_custom_and_the_stopwatch_TOP_166()
    {
        var m = TopBarTimer.Menu(View("idle", ("persist", new JsonObject { ["ok"] = true })), At);
        Assert.Equal("5 minutes | 15 minutes | 25 minutes | 50 minutes | - | Custom… | - | Stopwatch", Rows(m));
        Assert.Equal(new long?[] { 5 * M, 15 * M, 25 * M, 50 * M }, new[] { m[0].Ms, m[1].Ms, m[2].Ms, m[3].Ms });
        Assert.All(new[] { m[0], m[1], m[2], m[3] }, it => Assert.Equal("timerStart", it.Act));
        var custom = m[5];
        Assert.Equal(("timerCustom", "12 or 1:30", "c", "Minutes (12) or h:mm (1:30)", (int?)12), (custom.Act, custom.Key, custom.Mn, custom.Placeholder, custom.MaxLength));
        Assert.Equal("timerStopwatch", m[7].Act);
        Assert.Null(m[0].Mn);   // presets: the label's first letter, as model.js mn ''
    }

    [Fact]
    public void Running_timer_menu_says_when_it_ends_and_asks_before_cancelling_TOP_168()
    {
        var v = View("timer", ("endAt", At), ("label", "Tea"), ("paused", false), ("persist", new JsonObject { ["ok"] = true }));
        var m = TopBarTimer.Menu(v, At - 10 * M, TimeZoneInfo.Utc);
        Assert.Equal("(Tea timer · ends 9:14 PM) | Pause | Add 5 minutes | Cancel timer | - | Start another >", Rows(m));
        Assert.Equal(("timerPause", "timerAdd", (long?)300000, "timerCancel", "Click again to cancel the timer"), (m[1].Act, m[2].Act, m[2].Ms, m[3].Act, m[3].Confirm));
        Assert.False(m[0].Enabled);
        Assert.Equal("s", m[5].Mn);
        Assert.Equal("5 minutes | 15 minutes | 25 minutes | 50 minutes | - | Stopwatch", Rows(m[5].Items!));
        var paused = TopBarTimer.Menu(View("timer", ("paused", true), ("leftMs", 4 * M), ("label", "Tea")), At, TimeZoneInfo.Utc);
        Assert.Equal("(Tea timer · paused with 4:00 left) | Resume | Add 5 minutes | Cancel timer | - | Start another >", Rows(paused));
        Assert.Equal("timerResume", paused[1].Act);
    }

    [Fact]
    public void Stopwatch_menu_holds_its_words_still_and_asks_before_stopping_TOP_169()
    {
        var run = TopBarTimer.Menu(View("stopwatch", ("startAt", At)), At + 65 * S);
        Assert.Equal("(Stopwatch · running) | Pause | Reset to 0:00 | Stop stopwatch | - | Start a timer >", Rows(run));
        Assert.Equal(Rows(run), Rows(TopBarTimer.Menu(View("stopwatch", ("startAt", At)), At + 99 * S)));   // not every second
        Assert.Equal(("timerStopwatch", "timerCancel", "Click again to stop the stopwatch"), (run[2].Act, run[3].Act, run[3].Confirm));
        Assert.Equal("5 minutes | 15 minutes | 25 minutes | 50 minutes", Rows(run[5].Items!));
        var paused = TopBarTimer.Menu(View("stopwatch", ("paused", true), ("elapsedMs", 65 * S)), At);
        Assert.Equal("(Stopwatch · paused at 1:05) | Resume | Reset to 0:00 | Stop stopwatch | - | Start a timer >", Rows(paused));
    }

    [Fact]
    public void Warn_rows_for_no_answer_a_failed_save_and_a_failed_done_popup_TOP_170()
    {
        var none = TopBarTimer.Menu(null, At);
        Assert.Equal("(" + TopBarTimer.NoAnswer + " !)", Rows(new[] { none[^1] }));
        Assert.Equal("5 minutes", none[0].Label);   // still the idle rows: a press can try
        var bad = TopBarTimer.Menu(View("idle", ("persist", new JsonObject { ["ok"] = false, ["reason"] = "the disk is full" }),
            ("done", new JsonObject { ["label"] = "Tea", ["popup"] = "failed", ["reason"] = "the banner was refused" })), At);
        Assert.Equal("(Not kept across a restart: the disk is full !) | (Timer done: Tea. Its pop-up did not show: the banner was refused !)", Rows(new[] { bad[^2], bad[^1] }));
        var plain = TopBarTimer.Menu(View("idle", ("persist", new JsonObject { ["ok"] = false }), ("done", new JsonObject { ["popup"] = "failed" })), At);
        Assert.Equal("(Not kept across a restart: the settings file cannot be written !) | (Timer done: . Its pop-up did not show: no reason came back !)", Rows(new[] { plain[^2], plain[^1] }));
        Assert.DoesNotContain(TopBarTimer.Menu(View("idle", ("done", new JsonObject { ["popup"] = "shown" })), At), it => it.Bad);
    }

    [Fact]
    public void The_view_reads_numbers_written_as_doubles_too()
    {
        var st = TopBarTimer.StateOf(View("timer", ("endAt", (double)At), ("totalMs", 300000.0)))!;
        Assert.Equal(At, st.EndAt);
        Assert.Equal(5 * M, st.TotalMs);
    }
}
