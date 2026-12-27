using System;
using System.Linq;
using Mantle.Core.Features.Unfold;
using Xunit;

namespace Mantle.Core.Tests.Features.Unfold;

/// <summary>The unfold's movement, light and blur as numbers: nothing is drawn here.</summary>
public class UnfoldMotionTests
{
    static readonly double[] Times = Enumerable.Range(0, 1101).Select(i => i / 1100.0).ToArray();
    static UnfoldFrame Open(double t) => UnfoldMotion.Opening(t);

    [Fact]
    public void The_right_half_is_lit_in_70_ms_and_stays_sharp_and_full()
    {
        Assert.Equal(0, Open(0).Light);
        Assert.InRange(.065 * UnfoldTokens.FullMs, 70, 73);
        Assert.Equal(1, Open(.065).Light, 6);
        foreach (var t in Times.Where(t => t >= .065))
            Assert.Equal((0, 0, 1), UnfoldMotion.At(Open(t), 1400, 1920, 1));
    }

    [Fact]
    public void The_leaf_swings_by_the_hinges_sine_and_lands_at_62_percent_still_soft_and_dimmed()
    {
        Assert.Equal(0, Open(0).Open);
        Assert.Equal(Math.Sin(UnfoldMotion.Hinge(.5) * Math.PI / 2), Open(.31).Open, 9);
        var land = Open(.62);
        Assert.Equal((1, .55, 1), (Math.Round(land.Open, 9), Math.Round(land.Strength, 9), land.Shade));
        Assert.True(Open(.6).Open < 1);
        for (int i = 1; i < Times.Length; i++) Assert.True(Open(Times[i]).Open >= Open(Times[i - 1]).Open - 1e-6, $"the leaf closes at {Times[i]}");
    }

    [Fact]
    public void Blur_and_dimming_let_go_together_from_62_to_93_percent()
    {
        foreach (double x in new[] { 0, .25, .5, .8, 1 })
        {
            var f = Open(.62 + .31 * x);
            Assert.Equal(1 - x * (.85 + .15 * x), f.Shade, 6);
            Assert.Equal(.55 * f.Shade, f.Strength, 6);
        }
        foreach (double x in new[] { .5, 300.5, 959.5 }) Assert.Equal((0, 0, 1), UnfoldMotion.At(Open(.94), x, 1920, 1));
    }

    [Fact]
    public void From_86_percent_it_dissolves_into_the_live_screen()
    {
        Assert.Equal(1, Open(.86).Stage);
        Assert.InRange(Open(.93).Stage, .5, .9);
        Assert.Equal(0, Open(1).Stage);
        Assert.All(Times.Where(t => t <= .86), t => Assert.Equal(1, Open(t).Stage));
    }

    [Fact]
    public void No_two_frames_jump()
    {
        for (int i = 1; i < Times.Length; i++)   // one ms apart
        {
            UnfoldFrame a = Open(Times[i - 1]), b = Open(Times[i]);
            Assert.InRange(b.Open - a.Open, -1e-6, .012);
            Assert.InRange(Math.Abs(b.Strength - a.Strength), 0, .006);
            Assert.InRange(Math.Abs(b.Shade - a.Shade), 0, .006);
            Assert.InRange(b.Light - a.Light, -1e-6, .06);   // all of it is 70 ms
            Assert.InRange(a.Stage - b.Stage, -1e-6, .03);
        }
    }

    [Fact]
    public void The_leafs_blur_is_nothing_at_the_hinge_and_2_5_percent_of_the_width_at_its_free_edge()
    {
        Assert.Equal((0, 1), (UnfoldMotion.LeafBlur(0), UnfoldMotion.LeafBlur(1)));
        Assert.Equal((48, 96, 32), (UnfoldMotion.EdgeBlur(1920), UnfoldMotion.EdgeBlur(3840), UnfoldMotion.EdgeBlur(1280)));
        Assert.True(UnfoldMotion.EdgeBlur(20000) < UnfoldBlur.Widest);
        var f = Open(.3);
        double hinge = 960, w = f.Open * hinge;
        Assert.Equal(0, UnfoldMotion.At(f, hinge, 1920, 1).Blur);
        Assert.InRange(UnfoldMotion.At(f, hinge - .5, 1920, 1).Blur, 0, .1);
        Assert.Equal(48 * f.Strength, UnfoldMotion.At(f, hinge - w, 1920, 1).Blur, 6);
        double last = 0;
        for (double d = 0; d <= 1; d += .01) { double b = UnfoldMotion.LeafBlur(d); Assert.True(b >= last); last = b; }
    }

    [Fact]
    public void The_leaf_dims_lightly_then_falls_away_at_its_edge_and_is_never_black()
    {
        Assert.Equal(0, UnfoldMotion.LeafShade(0));
        Assert.InRange(UnfoldMotion.LeafShade(.4), .1, .15);
        Assert.InRange(UnfoldMotion.LeafShade(.75), .15, .25);
        Assert.Equal(.66, UnfoldMotion.LeafShade(1), 9);
        for (double d = .01; d <= 1; d += .01) Assert.InRange(UnfoldMotion.LeafShade(d) - UnfoldMotion.LeafShade(d - .01), 0, .035);
    }

    [Fact]
    public void The_dimming_goes_on_past_the_free_edge_without_a_bend()
    {
        // On a white picture, in colour steps: how much the slope changes within two pixels. The eye finds a line
        // where a slope turns at once, however soft both sides are; the hinge is a fold and may turn.
        for (double t = .1; t < .92; t += .02)
        {
            var f = Open(t);
            double White(double x) { var p = UnfoldMotion.At(f, x, 1920, 1); return 255 * (1 - p.Dim) * p.Lit; }
            for (double x = 4; x < 952; x++)
            {
                double turn = Math.Abs(White(x + 2) - 2 * White(x) + White(x - 2)) / 2;
                Assert.True(turn < .25, $"at {t:F2} the light turns by {turn:F2} a pixel at {x}");
            }
        }
        Assert.InRange(UnfoldMotion.LeafShade(1000), .66, .95);
    }

    [Fact]
    public void Past_the_free_edge_the_display_is_not_lit_yet()
    {
        var f = Open(.2);
        double w = f.Open * 960;
        Assert.InRange(w, 100, 900);
        var edge = UnfoldMotion.LeafEdge(f, 1920);
        Assert.Equal(w, edge.Width, 9);
        // what light there is past the leaf's end is its own blur: a Gaussian is over at two and a half times its size
        Assert.InRange(edge.Reach, w, w + 2.5 * UnfoldMotion.At(f, 960 - w, 1920, 1).Blur);
        Assert.Equal(0, UnfoldMotion.At(f, 960 - edge.Reach - 1, 1920, 1).Lit);
        Assert.Equal(1, UnfoldMotion.At(f, 960 - edge.Reach + edge.Soft + 1, 1920, 1).Lit);
        // the leaf that has landed is lit to the edge of the display
        foreach (double t in new[] { .62, .75, .9 }) Assert.Equal(1, UnfoldMotion.At(Open(t), .5, 1920, 1).Lit);
    }

    [Fact]
    public void Nowhere_on_the_leaf_is_there_a_hard_edge()
    {
        // From where the screen is fully lit and the leaf a quarter open. No pixel is 1 % of the light brighter than the next;
        // the picture beside the edge, as far out of focus as it is there, cannot be steeper than .4 / 48 = .8 % either.
        for (double t = .08; t < .86; t += .02)
        {
            var f = Open(t);
            double last = 1;
            for (int x = 960; x >= 0; x--)
            {
                var (_, dim, lit) = UnfoldMotion.At(f, x + .5, 1920, 1);
                double now = (1 - dim) * lit;
                Assert.True(last - now < .01, $"{last} to {now} at {x}, {t}");
                last = now;
            }
        }
    }

    [Fact]
    public void A_drawing_at_half_the_displays_rate_moves_evenly_too()
    {
        var beat = new UnfoldBeat(1000 / 60.0);
        double last = beat.Next(0);
        for (int i = 1; i < 30; i++)
        {
            double at = beat.Next(i * 2000 / 60.0 + (i % 2 == 0 ? 1.5 : -1.5));
            if (i > 1) Assert.InRange(at - last, 32, 35);
            last = at;
        }
        Assert.InRange(last, 29 * 2000 / 60.0 - 3, 29 * 2000 / 60.0 + 3);
    }

    [Fact]
    public void The_cover_starts_as_the_screen_itself_leads_at_the_edges_and_ends_even()
    {
        foreach (double x in new[] { 0.0, 500, 960, 1919 }) Assert.Equal((0, 0, 1), UnfoldMotion.At(UnfoldMotion.Covering(0), x, 1920, 1.25));
        var mid = UnfoldMotion.Covered(.5);
        Assert.True(UnfoldMotion.At(mid, 0, 1920, 1).Blur > 1.5 * UnfoldMotion.At(mid, 960, 1920, 1).Blur);
        Assert.Equal(UnfoldMotion.At(mid, 460, 1920, 1).Blur, UnfoldMotion.At(mid, 1460, 1920, 1).Blur, 9);
        foreach (double x in new[] { 0.0, 500, 960, 1919 })
        {
            var (blur, dim, lit) = UnfoldMotion.At(UnfoldMotion.Covering(1), x, 1920, 1.25);
            Assert.Equal((37.5, .24, 1), (Math.Round(blur, 6), Math.Round(dim, 6), lit));
        }
        Assert.Equal((420, 120), (UnfoldMotion.CoverMs(false), UnfoldMotion.CoverMs(true)));
    }

    [Fact]
    public void The_way_back_starts_from_wherever_the_cover_got_to()
    {
        var at = UnfoldMotion.Covering(.3);
        Assert.Equal(at, UnfoldMotion.Revealing(at, 0));
        Assert.Equal(1, UnfoldMotion.Revealing(at, .3).Stage);
        Assert.True(UnfoldMotion.Revealing(at, .5).Fold < at.Fold);
        var end = UnfoldMotion.Revealing(at, 1);
        Assert.Equal((0, 0), (end.Fold, end.Stage));
        Assert.Equal((200, 120), (UnfoldMotion.RevealMs(false), UnfoldMotion.RevealMs(true)));
    }

    [Fact]
    public void Without_animations_the_cover_is_a_plain_fade_of_the_frosted_picture()
    {
        foreach (double t in new[] { 0, .25, 1 }) Assert.Equal(UnfoldMotion.Covered(1, t), UnfoldMotion.Covering(t, reduced: true));
        var back = UnfoldMotion.Revealing(UnfoldMotion.Covered(1, .8), .5, reduced: true);
        Assert.Equal((1, .4), (back.Fold, Math.Round(back.Stage, 9)));
    }

    /* ---- the blur's steps ---- */

    [Fact]
    public void Twelve_steps_from_1_4_to_150_pixels_each_about_1_4_times_the_last_in_blur()
    {
        var (levels, width, height) = UnfoldBlur.Plan(1920, 1080);
        Assert.Equal(12, levels.Count);
        Assert.Equal((1.36, 150), (Math.Round(levels[0].Sigma, 2), Math.Round(levels[11].Sigma)));
        for (int i = 1; i < 12; i++) Assert.InRange((levels[i].Sigma + 2) / (levels[i - 1].Sigma + 2), 1.41, 1.42);
        Assert.Equal((1920, 1080), (levels[0].Width, levels[0].Height));
        // What the steps add comes to the whole of each blur.
        double sum = 0, scale = 1;
        foreach (var l in levels) { sum += Math.Pow(l.Add / scale, 2); scale = l.Scale; Assert.Equal(l.Sigma, Math.Sqrt(sum), 6); }
        Assert.InRange((double)width * height / (1920 * 1080), 1, 1.8);
    }

    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(3840, 2160)]
    [InlineData(1080, 1920)]
    [InlineData(5120, 1440)]
    [InlineData(640, 480)]
    public void No_two_steps_share_a_place(int w, int h)
    {
        var (levels, width, height) = UnfoldBlur.Plan(w, h);
        var shared = levels.Skip(1).ToArray();
        foreach (var a in shared)
        {
            Assert.True(a.X + a.Width <= width && a.Y + a.Height <= height, $"step {a.Index} lies outside");
            foreach (var b in shared.Where(b => b.Index > a.Index))
                Assert.True(a.X + a.Width + UnfoldBlur.Gutter <= b.X || b.X + b.Width + UnfoldBlur.Gutter <= a.X || a.Y + a.Height + UnfoldBlur.Gutter <= b.Y || b.Y + b.Height + UnfoldBlur.Gutter <= a.Y,
                    $"steps {a.Index} and {b.Index} touch");
        }
    }

    [Fact]
    public void The_weights_of_one_step_keep_the_light()
    {
        foreach (var l in UnfoldBlur.Plan(1920, 1080).Levels)
        {
            var w = UnfoldBlur.Weights(l);
            Assert.InRange(w.Length - 1, 1, 12);
            Assert.Equal(1, w[0] + 2 * w.Skip(1).Sum(), 5);
            Assert.True(w.Zip(w.Skip(1)).All(p => p.First > p.Second));
        }
    }

    [Fact]
    public void A_pixels_three_steps_change_without_a_corner()
    {
        var sharp = UnfoldBlur.Mix(0);
        Assert.Equal((0, 0), (sharp.A, sharp.B));
        Assert.Equal(1, sharp.Wa + sharp.Wb, 6);      // no blur is the picture itself
        double Sigma(double r)
        {
            var m = UnfoldBlur.Mix(r);
            double S(int k) => k == 0 ? 0 : UnfoldBlur.Sigma(k);
            Assert.Equal(1, m.Wa + m.Wb + m.Wc, 9);
            Assert.True(m.Wa >= -1e-12 && m.Wb >= 0 && m.Wc >= -1e-12);
            return m.Wa * S(m.A) + m.Wb * S(m.B) + m.Wc * S(m.C);
        }
        double last = 0, slope = double.NaN;
        for (double r = 0; r < 96; r += .005)
        {
            double s = Sigma(r + .005), up = (s - last) / .005;
            Assert.True(up > 0, $"the blur shrinks at {r}");
            if (!double.IsNaN(slope)) Assert.InRange(up - slope, -.02, .02);
            (last, slope) = (s, up);
        }
        Assert.InRange(Sigma(48), 44, 54);
    }

    /* ---- the beat ---- */

    [Fact]
    public void Frames_asked_for_a_little_early_or_late_are_drawn_an_even_step_apart()
    {
        var beat = new UnfoldBeat();
        double[] late = { 0, 3, -2, 4, 0, -3, 2, 5, -4, 1 };
        double last = beat.Next(0);
        for (int i = 1; i < 120; i++)
        {
            double now = i * 16.667 + late[i % late.Length], at = beat.Next(now);
            Assert.InRange(at - last, 15.4, 18.0);
            Assert.InRange(at - now, -9, 9);   // half a frame
            last = at;
        }
    }

    [Theory]
    [InlineData(6.944)]
    [InlineData(8.333)]
    [InlineData(16.667)]
    [InlineData(33.333)]
    public void It_finds_the_displays_own_beat_and_ends_on_time(double step)
    {
        var beat = new UnfoldBeat();
        double at = 0;
        for (int i = 0; i * step <= 1100; i++) at = beat.Next(i * step);
        Assert.InRange(at, 1100 - 2 * step - 6, 1100 + 6);
    }

    [Fact]
    public void After_a_hold_up_the_movement_goes_on_where_it_should_be_and_never_backwards()
    {
        var beat = new UnfoldBeat();
        for (int i = 0; i < 10; i++) beat.Next(i * 16.667);
        Assert.Equal(400, beat.Next(400));
        Assert.True(beat.Next(400.5) >= 400);
    }
}
