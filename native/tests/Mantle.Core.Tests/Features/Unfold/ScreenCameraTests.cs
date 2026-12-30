using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Unfold;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.Unfold;

// lib/features/unfold.test.js stripChecks, the black picture and the priority.
public class ScreenCameraTests
{
    [Theory]
    [InlineData(1920, 1080, 4)]
    [InlineData(800, 600, 2)]
    [InlineData(3840, 2160, 8)]
    public void The_strips_grow_with_the_display(int w, int h, int n) => Assert.Equal(n, ScreenCamera.StripsFor(w, h));

    [Fact]
    public void A_picture_over_the_line_cap_is_taken_in_strips_at_once_and_from_then_on() => Lab.Run(async l =>
    {
        l.R.Platform.Handle("backdrop", a => a.GetProperty("h").GetInt32() == 1080
            ? PlatformReply.Fail(PlatformOutcome.Failed, "the answer is over the 4 MB line cap") : Lab.Picture(a, 60 + a.GetProperty("y").GetInt32() / 10));
        await l.Lock();
        await l.Unlock();
        var shots = l.Calls("backdrop");
        Assert.Equal(new[] { "0 1080", "0 270", "270 270", "540 270", "810 270" }, shots.Select(s => $"{s.GetProperty("y")} {s.GetProperty("h")}"));
        var p = l.W.Last(UnfoldOp.Play);
        Assert.Equal((1920, 1080, 60), (p.Picture!.Width, p.Picture.Height, p.Grey));
        Assert.Single(l.Lines("the picture of a 1920x1080 display was too big for one sidecar answer, so it is taken in 4 strips from now on"));
        Assert.Equal((1, 0), (await l.Count("plays"), await l.Count("skips")));
        await l.Pass(4000);
        await l.Lock();
        await l.Unlock();
        Assert.Equal((9, 2), (l.Calls("backdrop").Count, await l.Count("plays")));
        Assert.Single(l.Lines("too big for one sidecar answer"));

        l.R.Platform.Handle("backdrop", a => Lab.Picture(a, h: a.GetProperty("y").GetInt32() == 270 ? 200 : null));
        await l.Pass(4000);
        await l.Lock();
        await l.Unlock();
        Assert.Equal("a strip of the picture came back 1920x200, not 1920x270", await l.LastSkip());
    }, before: l => l.W.Displays[0] = new UnfoldDisplay("1", 0, 0, 1920, 1080));

    [Fact]
    public void A_display_without_pixels_is_not_pictured_and_says_so() => Lab.Run(async l =>
    {
        await l.Lock();
        await l.Unlock();
        Assert.Empty(l.Calls("backdrop"));
        Assert.Equal("the display's pixels could not be worked out (0x1080)", await l.LastSkip());
        Assert.False(l.W.Up);
    }, before: l => l.W.Displays[0] = new UnfoldDisplay("1", 0, 0, 0, 1080));

    [Fact]
    public void Only_a_picture_with_no_bright_patch_is_black()
    {
        var px = new byte[64 * 64 * 4];
        System.Array.Fill(px, (byte)7);
        Assert.True(ScreenCamera.IsBlack(new ScreenPicture(64, 64, px)));
        for (int y = 48; y < 64; y++) for (int x = 48; x < 64; x++) px[(y * 64 + x) * 4 + 1] = 40;   // one patch, green
        Assert.False(ScreenCamera.IsBlack(new ScreenPicture(64, 64, px)));
    }

    [Theory]
    [InlineData(ProcessPriorityClass.Normal, true)]
    [InlineData(ProcessPriorityClass.BelowNormal, true)]
    [InlineData(ProcessPriorityClass.AboveNormal, false)]
    [InlineData(ProcessPriorityClass.High, false)]
    public void The_priority_is_never_raised_past_its_cap(ProcessPriorityClass from, bool raised)
    {
        var now = from;
        var p = new PlayPriority(ProcessPriorityClass.AboveNormal, () => now, v => now = v);
        Assert.Equal(raised, p.Raise());
        Assert.Equal(raised, now != from);
        p.Restore();
        Assert.Equal(from, now);
    }

    [Fact]
    public void A_priority_somebody_else_set_meanwhile_is_left_alone()
    {
        var now = ProcessPriorityClass.Normal;
        var p = new PlayPriority(ProcessPriorityClass.AboveNormal, () => now, v => now = v);
        p.Raise();
        now = ProcessPriorityClass.High;
        p.Restore();
        Assert.Equal(ProcessPriorityClass.High, now);
    }

    /// The host thread, held for as long as nobody runs what waits for it.
    sealed class Held : SynchronizationContext
    {
        readonly Queue<(SendOrPostCallback Do, object? With)> _waiting = new();
        public override void Post(SendOrPostCallback d, object? state) => _waiting.Enqueue((d, state));
        public int Run() { int n = 0; while (_waiting.TryDequeue(out var w)) { w.Do(w.With); n++; } return n; }
    }

    [Fact]
    public void A_host_thread_that_is_held_shows_as_the_longest_wait_of_that_play_alone()
    {
        var time = new ManualTime();
        var host = new Held();
        var lag = new LoopLag(new HostClock(time, host));
        lag.Start();
        time.AdvanceMs(10); host.Run();
        time.AdvanceMs(80); host.Run();      // due after 10, came after 80
        time.AdvanceMs(10); host.Run();
        Assert.Equal(70, lag.Stop());
        Assert.Null(lag.Stop());
        time.AdvanceMs(500);
        Assert.Equal(0, host.Run());          // nothing runs outside a play
        lag.Start();
        time.AdvanceMs(10); host.Run();
        Assert.Equal(0, lag.Stop());          // the last play's wait is not this one's
    }

    [Theory]
    [InlineData(3, 0, 0L, "the drawing's own thread was busy (long tasks)", 2)]
    [InlineData(3, 2, 0L, "Mantle was short of processor time", 0)]
    [InlineData(3, 0, 80L, "Mantle was short of processor time", 0)]
    [InlineData(3, 1, 10L, "the frames waited on the GPU itself, not on processor time", 0)]
    public void The_verdict_follows_the_numbers(int dropped, int late, long lag, string verdict, int tasks) =>
        Assert.EndsWith("so: " + verdict, UnfoldWords.Diagnosis(new UnfoldPlay("x") { Stats = new(60, 20, dropped, 1, 50, 10, late, 3, 2, tasks, tasks * 60), LoopLagMs = lag }));
}
