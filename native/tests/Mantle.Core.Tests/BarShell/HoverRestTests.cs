using System.Collections.Generic;
using Mantle.Core.Features.BarShell;
using Xunit;

namespace Mantle.Core.Tests.BarShell;

/// BAR-027's rest: the hidden bar's poll stops while the pointer is still. Every time here is an argument (no real clock).
public sealed class HoverRestTests
{
    /// The app's loop with a pointer, a hook that tells of moves (or not), and a clock. Returns the looks made.
    sealed class Loop
    {
        public readonly HoverRest Rest = new();
        public readonly List<long> Looks = new();
        public readonly List<string> Said = new();
        public long Now;
        public int X = 500, Y = 300;
        public bool Busy, Deaf;
        public ParkEnd? Forced;

        /// Run to <paramref name="until"/>; the pointer moves to (x, y) at <paramref name="moveAt"/>.
        public void Run(long until, long moveAt = long.MaxValue, int x = 0, int y = 0)
        {
            while (Now < until) {
                if (Rest.MayPark(Now)) {
                    ParkEnd end = Forced ?? ParkEnd.Safety;
                    long wake = Forced == null ? Now + HoverRest.SafetyMs : Now;
                    if (Forced == null && !Deaf && moveAt > Now && moveAt <= wake) { wake = moveAt; end = ParkEnd.Moved; }
                    Now = wake;
                    if (Rest.Woke(end, Now) is { } s) Said.Add(s);
                }
                else Now += BarIntent.PollHiddenMs;
                if (Now >= moveAt) { X = x; Y = y; }
                Looks.Add(Now);
                if (Rest.Look(X, Y, Busy, Now) is { } m) Said.Add(m);
            }
        }
    }

    [Fact]
    public void A_still_pointer_is_looked_at_twice_a_second_and_not_twelve_times()
    {
        var l = new Loop();
        l.Run(2000);
        l.Looks.Clear();
        l.Run(62_000);
        Assert.InRange(l.Looks.Count, 119, 121);   // 60 s: it was 750
        Assert.Contains("waited for, not polled", Assert.Single(l.Said));
    }

    [Fact]
    public void The_first_move_is_looked_at_at_once_and_polling_goes_on_until_the_pointer_is_still_again()
    {
        var l = new Loop();
        l.Run(5000);
        l.Looks.Clear();
        long at = l.Now + 130;
        l.Run(at + 900, at, 500, 860);
        Assert.Equal(at, l.Looks[0]);
        Assert.Equal(at + BarIntent.PollHiddenMs, l.Looks[1]);
        Assert.False(l.Rest.MayPark(at + HoverRest.StillMs - 1));
        Assert.True(l.Rest.MayPark(at + HoverRest.StillMs));
    }

    [Fact]
    public void In_the_band_or_with_the_bar_up_it_never_waits()
    {
        var l = new Loop { Busy = true };
        l.Run(30_000);
        Assert.InRange(l.Looks.Count, 374, 376);
        Assert.False(l.Rest.MayPark(l.Now));
        Assert.Empty(l.Said);
    }

    [Fact]
    public void It_never_waits_before_the_first_look() => Assert.False(new HoverRest().MayPark(1_000_000));

    [Fact]
    public void A_move_no_event_told_about_is_found_within_the_safety_look_and_puts_the_poll_back()
    {
        var l = new Loop { Deaf = true };
        l.Run(5000);
        l.Looks.Clear();
        long at = l.Now + 10;
        l.Run(at + HoverRest.SafetyMs, at, 500, 860);
        Assert.InRange(l.Looks[0] - at, 0, HoverRest.SafetyMs);
        long found = l.Looks[0];
        Assert.False(l.Rest.MayPark(found + HoverRest.DistrustMs - 1));
        Assert.True(l.Rest.MayPark(found + HoverRest.DistrustMs));
        Assert.Contains("Windows did not say so", l.Said[^1]);
        l.Run(found + 3 * HoverRest.DistrustMs, l.Now + 2 * HoverRest.DistrustMs, 10, 10);
        Assert.Equal(2, l.Said.Count);   // said once
    }

    [Fact]
    public void A_flood_of_other_events_puts_the_poll_back_for_ten_seconds_without_a_word()
    {
        var l = new Loop();
        l.Run(960);
        l.Forced = ParkEnd.Busy;
        while (!l.Rest.MayPark(l.Now)) l.Run(l.Now + 1);
        long t = l.Now;
        l.Run(t + 1);
        Assert.False(l.Rest.MayPark(t + HoverRest.BusyMs - 1));
        Assert.True(l.Rest.MayPark(t + HoverRest.BusyMs));
        Assert.Empty(l.Said);
    }

    [Fact]
    public void A_refused_hook_leaves_the_80_ms_poll_for_good_and_says_so_once()
    {
        var l = new Loop { Forced = ParkEnd.Refused };
        l.Run(600_000);
        Assert.InRange(l.Looks.Count, 7400, 7501);
        Assert.Contains("refused", Assert.Single(l.Said));
    }
}
