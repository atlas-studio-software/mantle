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
    public void A_finish_whose_pop_up_failed_is_said_on_the_bar_once_TIMER_025()
    {
        JsonObject Done(string popup, long endAt, string? label = "Tea") => View("idle", ("done", new JsonObject { ["endAt"] = endAt, ["label"] = label, ["popup"] = popup }));
        Assert.Null(TopBarTimer.FailedNote(null, null));
        Assert.Null(TopBarTimer.FailedNote(null, View("idle", ("done", null))));
        Assert.Null(TopBarTimer.FailedNote(null, Done("shown", At)));
        Assert.Null(TopBarTimer.FailedNote(null, Done("held", At)));
        Assert.Equal("Timer done: Tea", TopBarTimer.FailedNote(null, Done("failed", At)));                  // failed before the bar was there
        Assert.Equal("Timer done: Tea", TopBarTimer.FailedNote(Done("shown", At), Done("failed", At)));
        Assert.Null(TopBarTimer.FailedNote(Done("failed", At), Done("failed", At)));                         // the next state does not say it again
        Assert.Equal("Timer done: Eggs", TopBarTimer.FailedNote(Done("failed", At), Done("failed", At + M, "Eggs")));   // another timer does
        Assert.Null(TopBarTimer.FailedNote(Done("failed", At), View("idle")));
        Assert.Equal("Timer done", TopBarTimer.FailedNote(null, Done("failed", At, null)));
    }

    [Fact]
    public void A_refused_timer_row_reads_Timer_and_the_reason_on_the_bar_TIMER_027()
    {
        var run = Open(View("timer", ("endAt", At), ("label", "Tea")), At - M);
        run.Activate(0, 3, At, null, null);
        var calls = new[] { run.Activate(0, 1, At, null, null).Call!, run.Activate(0, 2, At, null, null).Call!, Open(View("idle"), At).Activate(0, 0, At, null, null).Call! };
        Assert.All(calls, c => Assert.Equal("Timer: No timer or stopwatch is running", TopBarMenu.ResultNote(c.Label, false, "No timer or stopwatch is running", false)));
        Assert.All(calls, c => Assert.Null(TopBarMenu.ResultNote(c.Label, true, null, false)));
    }

    [Fact]
    public void Cancel_forgets_its_question_after_four_seconds_and_then_asks_again_TIMER_016()
    {
        var m = Open(View("timer", ("endAt", At), ("label", "Tea")), At - M);
        var cancel = m.Top.Items[3];
        Assert.Equal(MenuDo.Armed, m.Activate(0, 3, At, null, null).Do);
        Assert.Equal(4000, TopBarMenu.ArmMs);
        Assert.True(m.Disarm(cancel));                                                             // the App's 4 s are over
        Assert.Null(m.Armed);
        Assert.Equal("Cancel timer", TopBarMenu.Row(m.Top.Items[3], armed: false).Label);
        Assert.Equal(MenuDo.Armed, m.Activate(0, 3, At + TopBarMenu.ArmMs + 10, null, null).Do);   // asks again, cancels nothing
        Assert.Equal("timer.cancel ", A(m.Activate(0, 3, At + TopBarMenu.ArmMs + 10 + TopBarMenu.ArmMinMs, null, null).Call!));
    }

    // ---- the menu machine with the timer's rows (TopBarMenu.ForTool / CallFor / Commit / Key)
    static string A(MenuCall c) => c.Verb + " " + (c.Args?.ToJsonString() ?? "");
    static TopBarMenu Open(JsonObject? view, long now) => TopBarMenu.ForTool("timer", TopBarTimer.Menu(view, now, TimeZoneInfo.Utc), 1900);

    [Fact]
    public void The_timer_menu_hangs_from_the_buttons_right_edge_TOP_165()
    {
        var m = Open(View("idle"), At);
        Assert.Equal(("timer", -1), (m.Tool, m.Ti));
        Assert.Equal(1900 - 240, m.Top.X);
        Assert.Equal(TopBarMenu.EdgeGap, TopBarMenu.ForTool("timer", TopBarTimer.Menu(null, At), 100).Top.X);   // never off the left
        Assert.Equal(MenuDo.Nothing, m.Key("ArrowRight", At, null, null).Do);   // a tool never walks into the titles (TOP-089)
    }

    [Fact]
    public void Each_timer_row_calls_its_timer_command_TOP_165_168_169()
    {
        var idle = Open(View("idle"), At);
        var s = idle.Activate(0, 2, At, null, null);   // 25 minutes
        Assert.Equal((MenuDo.Call, "timer.start {\"ms\":1500000}", "Timer"), (s.Do, A(s.Call!), s.Call!.Label));
        Assert.Equal("timer.stopwatch ", A(idle.Activate(0, 7, At, null, null).Call!));

        var run = Open(View("timer", ("endAt", At), ("label", "Tea")), At - M);
        Assert.Equal("timer.pause ", A(run.Activate(0, 1, At, null, null).Call!));
        Assert.Equal("timer.add {\"ms\":300000}", A(run.Activate(0, 2, At, null, null).Call!));
        Assert.Equal(MenuDo.Armed, run.Activate(0, 3, At, null, null).Do);                       // Cancel asks first
        Assert.Equal("Click again to cancel the timer", TopBarMenu.Row(run.Top.Items[3], armed: true).Label);
        Assert.Equal(MenuDo.Nothing, run.Activate(0, 3, At + TopBarMenu.ArmMinMs - 1, null, null).Do);
        Assert.Equal("timer.cancel ", A(run.Activate(0, 3, At + TopBarMenu.ArmMinMs, null, null).Call!));
        Assert.Equal(MenuDo.OpenSub, run.Activate(0, 5, At, null, null).Do);                     // Start another ▸

        var paused = Open(View("timer", ("paused", true), ("leftMs", M)), At);
        Assert.Equal("timer.resume ", A(paused.Activate(0, 1, At, null, null).Call!));
        var sw = Open(View("stopwatch", ("startAt", At)), At + S);
        Assert.Equal("timer.stopwatch ", A(sw.Activate(0, 2, At, null, null).Call!));           // Reset to 0:00
        Assert.Equal(MenuDo.Nothing, sw.Activate(0, 0, At, null, null).Do);                      // the info row
    }

    [Fact]
    public void Custom_opens_a_box_that_checks_the_length_before_it_starts_TOP_167()
    {
        var m = Open(View("idle"), At);
        Assert.Equal(MenuDo.Render, m.Activate(0, 5, At, null, null).Do);
        Assert.Equal("", m.Edit!.Value.Value);
        m.Edit = (m.Edit.Value.Item, "abc");
        Assert.Null(m.Commit());                              // a typo keeps the box and says why
        Assert.NotNull(m.Edit);
        Assert.Equal((TimerCore.Junk, true), (m.Top.Info, m.Top.Bad));
        m.Edit = (m.Edit!.Value.Item, "0");
        Assert.Null(m.Commit());
        Assert.Equal(TimerCore.Zero, m.Top.Info);
        m.Edit = (m.Edit!.Value.Item, "1:30");
        var c = m.Commit()!;
        Assert.Equal(("timer.start {\"text\":\"1:30\"}", "Timer"), (A(c), c.Label));
        Assert.Null(m.Edit);
        // Escape in the box closes the box, not the menu
        m.Activate(0, 5, At, null, null);
        Assert.Equal(MenuDo.Render, m.Key("Escape", At, null, null).Do);
        Assert.Null(m.Edit);
    }

    [Fact]
    public void A_digit_typed_in_the_timer_menu_starts_Custom_with_it_TOP_167()
    {
        var m = Open(View("idle"), At);
        Assert.Equal(MenuDo.Render, m.Key("1", At, null, null).Do);
        Assert.Equal(("1", 5), (m.Edit!.Value.Value, m.Top.Sel));
        Assert.Equal(MenuDo.Render, m.Key("2", At, null, null).Do);   // a digit that missed the box adds to it
        Assert.Equal("12", m.Edit!.Value.Value);
        for (int i = 0; i < 20; i++) m.Key("9", At, null, null);
        Assert.Equal(TopBarTimer.CustomMax, m.Edit!.Value.Value.Length);
        Assert.Equal(MenuDo.Commit, m.Key("Enter", At, null, null).Do);
        // a running timer's menu has no Custom… row: a digit is just a key there
        var run = Open(View("timer", ("endAt", At)), At - M);
        Assert.Equal(MenuDo.Nothing, run.Key("5", At, null, null).Do);
        Assert.Null(run.Edit);
    }

    [Fact]
    public void A_new_timer_state_refreshes_the_open_menu_keeping_the_hovered_and_armed_rows_TOP_171()
    {
        var running = View("timer", ("endAt", At), ("label", "Tea"));
        var m = Open(running, At - 10 * M);
        Assert.False(m.RefreshTool(TopBarTimer.Menu(running, At - 9 * M, TimeZoneInfo.Utc)));   // the same rows a minute on: nothing to draw
        m.Top.Sel = 2;
        Assert.Equal(MenuDo.Armed, m.Activate(0, 3, At, null, null).Do);                    // Cancel armed
        Assert.True(m.PushSub(0, 5, 10, 200, 60, null).Pushed);                              // Start another ▸ open
        var paused = View("timer", ("paused", true), ("leftMs", 9 * M), ("label", "Tea"));
        Assert.True(m.RefreshTool(TopBarTimer.Menu(paused, At, TimeZoneInfo.Utc)));
        Assert.Equal("Resume", m.Top.Items[1].Label);
        Assert.Single(m.Stack);                                                               // the submenu closed
        Assert.Equal(2, m.Top.Sel);
        Assert.Equal(("timerCancel", At), (m.Armed!.Value.Item.Act, m.Armed.Value.At));      // the armed Cancel, by its action
        Assert.Same(m.Top.Items[3], m.Armed.Value.Item);
        var keepArmed = m.Armed;
        // the App's 4 s disarm holds the row it armed (the old copy): in a tool menu it still disarms the fresh one
        Assert.True(m.Disarm(new TopBarItem("item", "Cancel timer", Act: "timerCancel")));
        Assert.Null(m.Armed);
        m.Armed = keepArmed;
        // the timer ended: idle rows, the armed Cancel is gone, a selection past the end is dropped
        m.Top.Sel = 7;
        Assert.True(m.RefreshTool(TopBarTimer.Menu(View("idle"), At, TimeZoneInfo.Utc)));
        Assert.Null(m.Armed);
        Assert.Equal(7, m.Top.Sel);   // 8 idle rows: row 7 (Stopwatch) still exists
        Assert.True(m.RefreshTool(TopBarTimer.Menu(View("stopwatch", ("startAt", At)), At)));
        Assert.Equal(-1, m.Top.Sel);  // 6 stopwatch rows: 7 is past the end
    }

    [Fact]
    public void No_refresh_while_the_Custom_box_is_open_or_for_another_menu_TOP_171()
    {
        var m = Open(View("idle"), At);
        m.Activate(0, 5, At, null, null);   // Custom… box open
        Assert.False(m.RefreshTool(TopBarTimer.Menu(View("timer", ("endAt", At)), At - M, TimeZoneInfo.Utc)));
        Assert.Equal("5 minutes", m.Top.Items[0].Label);
        Assert.False(TopBarMenu.ForStat("cpu").RefreshTool(TopBarTimer.Menu(null, At)));
        Assert.False(TopBarMenu.ForTool("notes", TopBarTimer.Menu(null, At), 500).RefreshTool(TopBarTimer.Menu(View("idle"), At)));
    }

    [Fact]
    public void The_view_reads_numbers_written_as_doubles_too()
    {
        var st = TopBarTimer.StateOf(View("timer", ("endAt", (double)At), ("totalMs", 300000.0)))!;
        Assert.Equal(At, st.EndAt);
        Assert.Equal(5 * M, st.TotalMs);
    }
}
