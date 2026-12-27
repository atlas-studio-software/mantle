using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features.Unfold;
using Xunit;

namespace Mantle.Core.Tests.Features.Unfold;

/// <summary>The painter's thread with a canvas that only writes down what it is told, and the show gate.</summary>
public class UnfoldPainterTests
{
    sealed class Canvas : IUnfoldCanvas
    {
        public readonly List<UnfoldFrame> Frames = new();
        public readonly ManualResetEventSlim Gone = new();
        public int FailAt = int.MaxValue, StepMs = 4;
        public bool PrepareFails;
        public nint Prepare(ScreenPicture picture, double scale) => PrepareFails ? throw new UnfoldCanvasException("no picture") : 7;
        public double CostMs => 0;
        public void Draw(UnfoldFrame f, int refreshes)
        {
            lock (Frames) { if (Frames.Count >= FailAt) throw new UnfoldCanvasException("the card went"); Frames.Add(f); }
        }
        public bool WaitTurn(int ms) { Thread.Sleep(StepMs); return true; }
        public void Dispose() => Gone.Set();
        public UnfoldFrame[] All { get { lock (Frames) return Frames.ToArray(); } }
    }

    static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);
    static ScreenPicture Small() => new(4, 4, new byte[64]);
    static UnfoldPainter Painter(Canvas c, UnfoldFrame first) => new(() => c, Small(), 1, first, 4);

    [Fact]
    public void The_log_gets_our_own_words_and_only_the_kind_of_anybody_elses_error()
    {
        Assert.Equal("the card went", UnfoldCanvasException.ForLog(new UnfoldCanvasException("the card went")));
        Assert.Equal("the card went (0x887A0005)", UnfoldCanvasException.ForLog(new UnfoldCanvasException("the card went", "0x887A0005")));
        string foreign = UnfoldCanvasException.ForLog(new InvalidOperationException(@"C:\made-up\a name.png"));
        Assert.StartsWith("InvalidOperationException", foreign);
        Assert.DoesNotContain("made-up", foreign);
    }

    [Fact]
    public async Task The_first_frame_is_drawn_before_it_says_ready_and_nothing_moves_until_told()
    {
        var c = new Canvas();
        var p = Painter(c, UnfoldMotion.Opening(0));
        Assert.Equal(7, await p.Ready.WaitAsync(Soon));
        await Task.Delay(60);
        Assert.Equal(new[] { UnfoldMotion.Opening(0) }, c.All);
        Assert.NotNull(p.Prep);
        p.Stop();
        Assert.True(c.Gone.Wait(Soon));
    }

    [Fact]
    public async Task A_play_runs_to_its_last_frame_in_order_and_is_answered_once_with_its_numbers()
    {
        var c = new Canvas();
        var p = Painter(c, UnfoldMotion.Opening(0));
        await p.Ready.WaitAsync(Soon);
        var stats = await p.Run(200, (_, t) => UnfoldMotion.Opening(t)).WaitAsync(Soon);
        var all = c.All;
        Assert.Equal(UnfoldMotion.Opening(1), all[^1]);
        Assert.True(all.Zip(all.Skip(1)).All(z => z.Second.Open >= z.First.Open - 1e-6));
        Assert.Equal(all.Length - 1, stats!.Frames);
        Assert.InRange(all.Length, 5, 60);
        int count = all.Length;
        await Task.Delay(50);
        Assert.Equal(count, c.All.Length);   // it stays, and costs nothing
        p.Stop();
        Assert.True(c.Gone.Wait(Soon));
    }

    [Fact]
    public async Task Held_it_keeps_its_frame_and_answers()
    {
        var c = new Canvas();
        var p = Painter(c, UnfoldMotion.Opening(0));
        await p.Ready.WaitAsync(Soon);
        var play = p.Run(60_000, (_, t) => UnfoldMotion.Opening(t));
        await Task.Delay(60);
        p.Hold();
        await play.WaitAsync(Soon);
        int count = c.All.Length;
        await Task.Delay(50);
        Assert.Equal(count, c.All.Length);
        p.Stop();
        Assert.True(c.Gone.Wait(Soon));
    }

    [Fact]
    public async Task The_way_back_begins_where_the_cover_was()
    {
        var c = new Canvas();
        var p = Painter(c, UnfoldMotion.Covering(0));
        await p.Ready.WaitAsync(Soon);
        var cover = p.Run(400, (_, t) => UnfoldMotion.Covering(t));
        await Task.Delay(80);
        var back = p.Run(100, (was, t) => UnfoldMotion.Revealing(was, t));
        await cover.WaitAsync(Soon);
        await back.WaitAsync(Soon);
        var folds = c.All.Select(f => f.Fold).ToArray();
        int top = Array.IndexOf(folds, folds.Max());
        Assert.InRange(folds[top], .01, 1);
        Assert.True(folds.Take(top + 1).SequenceEqual(folds.Take(top + 1).Order()));
        Assert.True(folds.Skip(top).SequenceEqual(folds.Skip(top).OrderDescending()));
        Assert.Equal(0, c.All[^1].Stage);
        p.Stop();
        Assert.True(c.Gone.Wait(Soon));
    }

    [Fact]
    public async Task What_the_canvas_cannot_do_is_said_and_it_is_let_go()
    {
        var c = new Canvas { PrepareFails = true };
        var p = Painter(c, UnfoldMotion.Opening(0));
        Assert.Equal("no picture", (await Assert.ThrowsAsync<UnfoldCanvasException>(() => p.Ready.WaitAsync(Soon))).Message);
        Assert.True(c.Gone.Wait(Soon));
        await Assert.ThrowsAsync<UnfoldCanvasException>(() => p.Run(100, (_, t) => UnfoldMotion.Opening(t)).WaitAsync(Soon));

        c = new Canvas { FailAt = 4 };   // the card resets in the middle of a play
        p = Painter(c, UnfoldMotion.Opening(0));
        await p.Ready.WaitAsync(Soon);
        Assert.Equal("the card went", (await Assert.ThrowsAsync<UnfoldCanvasException>(() => p.Run(5000, (_, t) => UnfoldMotion.Opening(t)).WaitAsync(Soon))).Message);
        Assert.True(c.Gone.Wait(Soon));
    }

    [Fact]
    public async Task Stopped_at_any_moment_it_answers_everyone_and_lets_the_canvas_go()
    {
        for (int i = 0; i < 12; i++)
        {
            var c = new Canvas { StepMs = 1 };
            var p = Painter(c, UnfoldMotion.Opening(0));
            var play = p.Run(60_000, (_, t) => UnfoldMotion.Opening(t));
            if (i % 3 != 0) await Task.Delay(i * 3);
            p.Stop();
            p.Stop();
            await play.WaitAsync(Soon);
            await Task.WhenAny(p.Ready, Task.Delay(Soon));
            Assert.True(p.Ready.IsCompleted);
            Assert.True(c.Gone.Wait(Soon));
            Assert.Null(await p.Run(10, (_, t) => UnfoldMotion.Opening(t)).WaitAsync(Soon));
        }
    }

    [Fact]
    public void Dropped_frames_are_counted_against_the_displays_own_beat()
    {
        var pace = new UnfoldPace(16.667);
        Assert.Null(pace.Stats());
        double at = 0;
        foreach (double gap in new[] { 0, 16.7, 16.6, 33.4, 16.7, 16.7, 16.7, 16.7, 16.7, 16.7, 16.7, 16.7, 16.7, 16.7, 50.1, 16.7 }) pace.Frame(at += gap, 2.5);
        var s = pace.Stats()!;
        Assert.Equal((16, 3, 1, 50.1, 2.5), (s.Frames, s.Dropped, s.Early, s.Worst, s.DrawMax));
        Assert.InRange(s.WorstAt!.Value, 230, 260);
    }

    /* ---- the show gate ---- */

    [Fact]
    public void A_hide_on_another_thread_never_leaves_a_window_wanted_that_is_not_shown()
    {
        var gate = new UnfoldGate();
        int turn = gate.Show();
        Assert.True(gate.Wanted && gate.Holds(turn));
        gate.Off();
        Assert.True(!gate.Wanted && !gate.Holds(turn));   // the show that was on its way comes to nothing, and nothing is up

        for (int i = 0; i < 4000; i++)
        {
            var g = new UnfoldGate();
            int mine = 0;
            Parallel.Invoke(() => mine = g.Show(), () => g.Off());
            Assert.Equal(g.Wanted, g.Holds(mine));        // wanted exactly when that show will really show
        }
    }
}
