using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Features.Unfold;
using Xunit;

namespace Mantle.Core.Tests.Features.Unfold;

/// <summary>The rate a slow drawing takes, on a made-up display with a made-up clock: nothing here waits for real time.</summary>
public class UnfoldRateTests
{
    /// <summary>
    /// A display that takes a new picture every <c>refresh</c> ms and lets two wait, and a drawing that is worked on behind the
    /// caller's back and is ready so many ms later: what the swap chain does with the processor's drawing.
    /// </summary>
    sealed class Screen : IUnfoldCanvas
    {
        readonly double _refresh, _cost;
        readonly Random _some = new(7);
        double _now, _ready;
        public Screen(double hz, double cost, double? said = null) { _refresh = 1000 / hz; _cost = cost; CostMs = said ?? cost; }
        public double CostMs { get; }
        /// When each frame came on the screen, and for how many refreshes it was meant.
        public readonly List<(double At, int Refreshes)> Shown = new();
        public double Now() => _now;
        public nint Prepare(ScreenPicture picture, double scale) { _now += 40; return 1; }
        public bool WaitTurn(int ms)
        {
            if (Shown.Count >= 2) _now = Math.Max(_now, Shown[^2].At + .1 + _some.NextDouble());   // woken a little late, never the same
            return true;
        }
        public void Draw(UnfoldFrame f, int refreshes)
        {
            Assert.InRange(Shown.Count, 0, 2000);   // a movement that never ends
            _now += .3;
            _ready = Math.Max(_now, _ready) + _cost * (.9 + .2 * _some.NextDouble());
            double from = Shown.Count == 0 ? _ready : Math.Max(_ready, Shown[^1].At + refreshes * _refresh - .001);
            Shown.Add((Math.Ceiling(from / _refresh) * _refresh, refreshes));
        }
        public void Dispose() { }
    }

    /// <summary>One movement: for each frame when it was on the screen, since the first, and the moment of the movement it shows.</summary>
    static async Task<((double At, double Moment)[] Frames, UnfoldStats Stats)> Play(Screen s, UnfoldPainter p, int ms)
    {
        await p.Ready.WaitAsync(TimeSpan.FromSeconds(20));   // the first frame is drawn on the painter's own thread
        int had = s.Shown.Count;
        var moments = new List<double>();
        var stats = await p.Run(ms, (_, t) => { moments.Add(t * ms); return UnfoldMotion.Opening(t); }).WaitAsync(TimeSpan.FromSeconds(20));
        var shown = s.Shown.Skip(had).Select(x => x.At).ToArray();
        Assert.Equal(moments.Count, shown.Length);
        return (shown.Zip(moments, (at, m) => (at - shown[0], m)).ToArray(), stats!);
    }

    static UnfoldPainter Painter(Screen s, double hz) => new(() => s, new ScreenPicture(4, 4, new byte[64]), 1, UnfoldMotion.Opening(0), 1000 / hz, s.Now);

    [Theory]
    [InlineData(.5, 1, 1, 1)]     // the card
    [InlineData(5, 1, 1, 2)]
    [InlineData(16, 2, 3, 4)]
    [InlineData(22, 2, 4, 4)]
    public async Task Whatever_a_frame_costs_the_movement_is_even_and_ends_at_the_same_time(double cost, int at60, int at120, int at144)
    {
        const int Ms = UnfoldTokens.FullMs;
        foreach (var (hz, every) in new[] { (60.0, at60), (120.0, at120), (144.0, at144) })
        {
            var s = new Screen(hz, cost);
            var p = Painter(s, hz);
            var (frames, stats) = await Play(s, p, Ms);
            p.Stop();
            double step = every * 1000 / hz;
            string what = $"{cost} ms at {hz} Hz: " + string.Join(" ", frames.Select(f => $"{f.At:0}/{f.Moment:0}"));

            Assert.True(stats.Every == every && s.Shown.Skip(1).All(x => x.Refreshes == every), what);
            Assert.True(stats.Dropped == 0, what);
            for (int i = 1; i < frames.Length; i++) Assert.True(frames[i].Moment >= frames[i - 1].Moment, "a step back, " + what);
            // from the fourth frame on (the first ones fill the display's queue) each stays equally long and moves equally far
            for (int i = 4; i < frames.Length - 2; i++)
            {
                Assert.True(Math.Abs(frames[i].At - frames[i - 1].At - step) < .01, $"frame {i} is not even, " + what);
                Assert.True(Math.Abs(frames[i].Moment - frames[i - 1].Moment - step) < .15 * step, $"frame {i} moves unevenly, " + what);
            }
            Assert.True(frames[^1].Moment == Ms && frames[^1].At > Ms - 2 * step && frames[^1].At < Ms + 50, $"ends at {frames[^1].At:0}, " + what);
        }
    }

    [Fact]
    public async Task A_drawing_that_turns_out_slower_goes_one_step_down_stays_there_and_still_ends_on_time()
    {
        var s = new Screen(60, 24, said: 4);
        var p = Painter(s, 60);
        var (frames, stats) = await Play(s, p, UnfoldTokens.FullMs);
        string what = string.Join(" ", frames.Select(f => $"{f.At:0}/{f.Moment:0}"));
        int[] took = s.Shown.Select(x => x.Refreshes).ToArray();
        Assert.True(took.SequenceEqual(took.Order()) && took[^1] == 2 && Array.IndexOf(took, 2) < 16, string.Join(" ", took));
        Assert.Equal(2, stats.Every);
        Assert.True(frames.Zip(frames.Skip(1)).All(z => z.Second.Moment >= z.First.Moment), what);
        Assert.InRange(frames[^1].At, UnfoldTokens.FullMs - 70, UnfoldTokens.FullMs + 70);
        var late = frames.Zip(frames.Skip(1), (a, b) => b.At - a.At).Skip(20).ToArray();
        Assert.True(late.All(g => Math.Abs(g - 2000 / 60.0) < .01), what);

        (_, stats) = await Play(s, p, UnfoldTokens.FoldMs);   // the next movement begins with what was learnt
        Assert.Equal((2, 0), (stats.Every, stats.Dropped));
        p.Stop();
    }

    [Fact]
    public void Only_an_uneven_beat_makes_it_slower_never_a_display_slower_than_it_says_and_never_below_a_quarter()
    {
        var s = new UnfoldStride(0, 16.667);
        for (int i = 0; i < 100; i++) Assert.False(s.Slower(33.3 + i % 2));          // a display that saves power
        for (int i = 0; i < 100; i++) Assert.False(s.Slower(i % 12 == 0 ? 33.3 : 16.7));   // a hitch now and then
        Assert.Equal(1, s.Refreshes);
        for (int i = 0; i < 100; i++) s.Slower(i % 2 == 0 ? 90 : 5);
        Assert.Equal(UnfoldStride.Most, s.Refreshes);
        Assert.Equal(UnfoldStride.Most, new UnfoldStride(500, 6.944).Refreshes);
    }
}
