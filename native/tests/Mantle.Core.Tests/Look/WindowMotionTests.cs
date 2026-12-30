using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Look.Levitate;
using Xunit;

namespace Mantle.Core.Tests.Look;

/// How Mantle's own windows come and go (WindowMotion, WindowFades): whole, on the looks' own times, and never by two motions at once.
public class WindowMotionTests
{
    static readonly IntPtr A = new(0x1234), B = new(0x5678);

    [Theory]
    [InlineData(true, false, 40, 240)]
    [InlineData(false, false, 0, 200)]
    [InlineData(true, true, 0, 120)]
    [InlineData(false, true, 0, 120)]
    public void The_window_fades_on_the_looks_own_times(bool inward, bool reduced, double delay, double ms)
    {
        var t = WindowMotion.Fade(inward, reduced);
        Assert.Equal(("opacity", inward ? 0.0 : 1.0, inward ? 1.0 : 0.0, delay, ms), (t.Property, t.From, t.To, t.DelayMs, t.DurMs));
        Assert.Equal(delay + ms, WindowMotion.FadeMs(inward, reduced));
    }

    [Fact]
    public void The_island_lifts_in_and_never_fades_by_itself()
    {
        Assert.Equal(new[] { "translateY", "scale" }, WindowMotion.Island.Select(t => t.Property));
        Assert.All(WindowMotion.Island, t => Assert.Contains(t, Motion.LiftIn));
    }

    /// It is hidden when it always was (300 ms), and by then nothing of it has been there for a while.
    [Fact]
    public void It_has_faded_before_it_is_hidden()
    {
        Assert.Equal(300, WindowMotion.EndMs(false, false));
        Assert.Equal(170, WindowMotion.EndMs(false, true));
        foreach (bool reduced in new[] { false, true }) {
            Assert.True(WindowMotion.EndMs(false, reduced) - WindowMotion.FadeMs(false, reduced) >= 50);
            Assert.Equal(WindowMotion.FadeMs(true, reduced), WindowMotion.EndMs(true, reduced));
        }
    }

    [Theory]
    [InlineData(true, false)] [InlineData(true, true)] [InlineData(false, false)] [InlineData(false, true)]
    public void It_only_ever_goes_one_way_and_ends_where_it_should(bool inward, bool reduced)
    {
        double from = inward ? 0 : 1, last = from;
        for (double ms = 0; ms <= 500; ms += 4) {
            double at = WindowMotion.At(inward, reduced, from, ms);
            Assert.InRange(at, 0, 1);
            Assert.True(inward ? at >= last - 1e-9 : at <= last + 1e-9, $"{ms} ms: {last} -> {at}");
            last = at;
        }
        Assert.Equal(inward ? 1 : 0, last);
    }

    [Fact]
    public void Closed_while_it_still_comes_in_it_goes_on_from_there()
    {
        Assert.Equal(0.4, WindowMotion.At(false, false, 0.4, 0), 9);
        Assert.InRange(WindowMotion.At(false, false, 0.4, 100), 0.001, 0.399);
        Assert.Equal(0, WindowMotion.At(false, false, 0.4, 200));
    }

    [Theory]
    [InlineData(0, 0)] [InlineData(1, 255)] [InlineData(0.5, 128)] [InlineData(-1, 0)] [InlineData(1.02, 255)] [InlineData(double.NaN, 255)]
    public void The_byte_Windows_takes(double at, byte want) => Assert.Equal(want, WindowMotion.Alpha(at));

    [Fact]
    public void A_new_window_is_not_there_until_it_is_played_in()
    {
        var wrote = new List<(IntPtr, byte)>();
        var f = new WindowFades((h, a) => wrote.Add((h, a)));
        f.Add(A, quiet: false);
        int t = f.Begin(A, out double at);
        Assert.Equal(0, at);
        Assert.True(f.Put(A, t, 1));
        Assert.Equal(new[] { (A, (byte)0), (A, (byte)255) }, wrote);
    }

    /// The close overtakes the open: from there on the open writes nothing, and it does not say it is the last one either.
    [Fact]
    public void An_overtaken_motion_writes_nothing_more()
    {
        var wrote = new List<byte>();
        var f = new WindowFades((_, a) => wrote.Add(a));
        f.Add(A, quiet: false);
        int opening = f.Begin(A, out _);
        f.Put(A, opening, 0.6);
        int closing = f.Begin(A, out double at);
        Assert.Equal(0.6, at);
        Assert.False(f.Put(A, opening, 1));
        Assert.False(f.Is(A, opening));
        Assert.True(f.Is(A, closing));
        Assert.True(f.Put(A, closing, 0));
        Assert.Equal(new byte[] { 0, 153, 0 }, wrote);
    }

    /// Windows gives the number of a window that is gone to a new one: the old one's motion must not reach it.
    [Fact]
    public void The_motion_of_a_window_that_went_never_reaches_the_next_one_with_its_number()
    {
        byte last = 7;
        var f = new WindowFades((_, a) => last = a);
        f.Add(A, quiet: false);
        int old = f.Begin(A, out _);
        f.Forget(A);
        Assert.False(f.Put(A, old, 1));
        Assert.Equal(0, f.Begin(A, out _));
        Assert.False(f.Put(A, 0, 1));
        f.Add(A, quiet: false);
        Assert.False(f.Put(A, old, 1));
        Assert.Equal(0, last);
    }

    [Fact]
    public void A_tests_window_stays_unseen_whatever_is_played_and_others_are_their_own()
    {
        var wrote = new List<(IntPtr, byte)>();
        var f = new WindowFades((h, a) => wrote.Add((h, a)));
        f.Add(A, quiet: true);
        f.Add(B, quiet: false);
        int a = f.Begin(A, out _), b = f.Begin(B, out _);
        Assert.True(f.Put(A, a, 1));
        Assert.True(f.Put(B, b, 1));
        Assert.True(f.Is(A, a));
        Assert.Equal(new[] { (A, (byte)0), (B, (byte)0), (B, (byte)255) }, wrote);
    }

    /// Two threads, as in the app: once the next turn has begun, nothing of the one before is written over it.
    [Fact]
    public async Task No_older_value_lands_on_a_newer_one()
    {
        int last = -1;
        var f = new WindowFades((_, a) => Volatile.Write(ref last, a));
        f.Add(A, quiet: false);
        int opening = f.Begin(A, out _);
        var run = Task.Run(() => { while (f.Put(A, opening, 1)) { } });
        SpinWait.SpinUntil(() => Volatile.Read(ref last) == 255, 5000);
        Assert.True(f.Put(A, f.Begin(A, out _), 0));
        await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, last);
    }
}
