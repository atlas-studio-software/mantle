using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Features;
using Mantle.Core.Features.BarShell;
using Mantle.Core.Features.GameMode;
using Mantle.Core.Look;
using Xunit;

namespace Mantle.Core.Tests.Look;

/// WIN-008: what Mantle says unasked in its result pop-up, one at a time, never over a game or a full-screen video.
public class ToastQueueTests
{
    /// The host loop's delay with a clock that is stepped by hand; <see cref="Drawn"/> stands in for the pop-up.
    sealed class Rig
    {
        public readonly List<string> Shown = new(), Log = new();
        readonly List<(long Due, Action Run)> _timers = new();
        public long Now;
        public string? Busy;
        public bool PopUp = true, Fails;
        public readonly ToastQueue Q;

        public Rig() => Q = new ToastQueue(() => Fails ? throw new InvalidOperationException("no") : Busy, t => { Shown.Add($"{Now / 1000}: {t.Text}"); if (PopUp) t.Seen = true; },
            (after, run) => _timers.Add((Now + (long)after.TotalMilliseconds, run)), Log.Add);

        public void Pass(int seconds)
        {
            for (int i = 0; i < seconds; i++)
            {
                Now += 1000;
                foreach (var t in _timers.Where(t => t.Due <= Now).ToArray()) { _timers.Remove(t); t.Run(); }
            }
            Assert.True(_timers.Count <= 1, $"{_timers.Count} timers run at once");
        }

        public int Waiting => _timers.Count;
    }

    static LookToast T(string text) => new(text, "why");

    [Fact]
    public void One_waits_while_a_game_runs_says_so_once_and_is_shown_when_the_screen_is_free()
    {
        var r = new Rig { Busy = "a game runs" };
        r.Q.Say(T("a"));
        r.Pass(62);
        Assert.Empty(r.Shown);
        Assert.Equal(new[] { "a pop-up waits: a game runs" }, r.Log);
        r.Busy = null;
        r.Pass(5);
        Assert.Equal(new[] { "65: a" }, r.Shown);
        r.Pass(30);
        Assert.Single(r.Shown);
        Assert.Equal(0, r.Waiting);   // nothing left to do: nothing keeps asking
    }

    [Fact]
    public void One_that_is_no_longer_true_when_the_game_ends_is_never_shown()
    {
        var r = new Rig { Busy = "a full-screen window is in front" };
        var t = T("a");
        r.Q.Say(t);
        r.Pass(7);
        t.Withdrawn = true;
        r.Busy = null;
        r.Pass(30);
        Assert.Empty(r.Shown);
        Assert.Equal(0, r.Waiting);
    }

    [Fact]
    public void Two_at_once_come_one_after_the_other_each_for_its_whole_time()
    {
        var r = new Rig();
        r.Q.Say(T("a")); r.Q.Say(T("b"));
        r.Pass(9);
        Assert.Equal(new[] { "0: a" }, r.Shown);
        r.Pass(30);
        Assert.Equal(new[] { "0: a", "10: b" }, r.Shown);   // the first is up for 9 s
        Assert.True(10_000 >= LookFallback.HoldMs);
    }

    [Fact]
    public void One_nobody_drew_is_said_the_other_way_exactly_once()
    {
        var r = new Rig { PopUp = false };
        int tray = 0;
        r.Q.Say(T("crash"), () => tray++);
        r.Pass(2);
        Assert.Equal(0, tray);
        r.Pass(60);
        Assert.Equal(1, tray);
        Assert.Single(r.Shown);
        Assert.Null(r.Q.Owed);   // the tray said it: a pop-up that starts now does not say it again
        Assert.Contains("the pop-up did not draw a message, so the tray icon says it", r.Log);

        r = new Rig();
        r.Q.Say(T("crash"), () => tray++);
        r.Pass(60);
        Assert.Equal(1, tray);   // drawn: the tray stays quiet
    }

    [Fact]
    public void A_pop_up_that_starts_later_gets_the_one_it_missed_but_not_over_a_game()
    {
        var r = new Rig { PopUp = false };
        r.Q.Say(T("a"));
        Assert.Equal("a", r.Q.Owed?.Text);   // at once
        r.Pass(20);
        Assert.Equal("a", r.Q.Owed?.Text);   // and long after
        r.Busy = "a game is in front";
        r.PopUp = true;
        Assert.Null(r.Q.Owed);
        r.Pass(10);
        Assert.Single(r.Shown);
        r.Busy = null;
        r.Pass(5);
        Assert.Equal(2, r.Shown.Count);
        Assert.Null(r.Q.Owed);
    }

    [Fact]
    public void A_question_that_fails_does_not_hold_the_message_back()
    {
        var r = new Rig { Fails = true };
        r.Q.Say(T("a"));
        Assert.Single(r.Shown);
        Assert.Contains("InvalidOperationException", r.Log.Single());
    }

    [Fact]
    public void What_counts_as_in_the_way_names_no_app()
    {
        GameNow off = GameNow.None, hold = off with { HoldPopups = true };
        foreach (var games in new[] { off, hold })
        {
            Assert.Null(ToastQueue.Busy(new FrontWindow(7, "sample.exe", "A title"), games));
            Assert.Null(ToastQueue.Busy(new FrontWindow(7, "sample.exe", "A title", Self: true, Fullscreen: true), games));
            Assert.Null(ToastQueue.Busy(new FrontWindow(0), games));
            Assert.Null(ToastQueue.Busy(new FrontWindow(7, "steam.exe", "A title"), games));   // a launcher is never a game
            Assert.Equal("a full-screen window is in front", ToastQueue.Busy(new FrontWindow(7, "sample.exe", "A title", Fullscreen: true), games));
        }
        Assert.Null(ToastQueue.Busy(new FrontWindow(7, "cs2.exe", "A title"), off));   // a game in a window holds nothing unless asked
        Assert.Equal("a game is in front", ToastQueue.Busy(new FrontWindow(7, "cs2.exe", "A title"), hold));
    }
}
