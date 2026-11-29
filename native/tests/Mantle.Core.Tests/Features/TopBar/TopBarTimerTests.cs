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

    [Fact]
    public void The_view_reads_numbers_written_as_doubles_too()
    {
        var st = TopBarTimer.StateOf(View("timer", ("endAt", (double)At), ("totalMs", 300000.0)))!;
        Assert.Equal(At, st.EndAt);
        Assert.Equal(5 * M, st.TotalMs);
    }
}
