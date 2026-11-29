using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Features.TopBar;
using Mantle.Core.Look;
using Mantle.Core.Look.Levitate;
using Xunit;

namespace Mantle.Core.Tests.Features.TopBar;

/// <summary>
/// Lane r19-topbar-stats: per-item ink on the bare top bar (look-sync CONTRACT DRAFT, topbar-ink 9905d43). The pick (the
/// higher worst contrast over the item's ground), the 0.5:1 hysteresis, the warn pair, the ground as the bar lays it
/// (picture x (1 - Dim)) and the below-4.5 log, on fake grounds. The inks are the bar's LvBar* values as the UI tests read
/// them (TopBarIslandsTests): light theme text #FF0F1E21, text-2 #C20F1E21, warn #FF4C3300; dark theme text #FFEEF6F7,
/// text-2 #C2E6F2F4, warn #FFE3C47E.
/// </summary>
public class TopBarInkTests
{
    static Rgba C(uint argb) => new(((argb >> 16) & 0xFF), ((argb >> 8) & 0xFF), (argb & 0xFF), ((argb >> 24) & 0xFF) / 255.0);

    static readonly Rgba LightInk = C(0xFFEEF6F7), LightInk2 = C(0xC2E6F2F4), LightWarn = C(0xFFE3C47E);   // the dark theme's
    static readonly Rgba DarkInk = C(0xFF0F1E21), DarkInk2 = C(0xC20F1E21), DarkWarn = C(0xFF4C3300);      // the light theme's

    static readonly InkSet Plain = new(new[] { LightInk, LightInk2 }, new[] { DarkInk, DarkInk2 });
    static readonly InkSet Warn = new(new[] { LightInk, LightInk2, LightWarn }, new[] { DarkInk, DarkInk2, DarkWarn });

    static Rgb Grey(double v) => new(v, v, v);
    const double Dim = 0.20;
    const int W = 200;

    static InkPick PickOver(InkGround g, InkSet inks, InkSide? prev = null, InkSide fallback = InkSide.Light, int x0 = 0, int x1 = W)
        => TopBarInk.Pick(g.Under(x0, x1, Dim), inks, prev, fallback);

    [Fact]
    public void White_ground_takes_the_dark_ink()
    {
        var p = PickOver(InkGround.Flat(Grey(255), W), Plain);
        Assert.Equal(InkSide.Dark, p.Side);
        Assert.True(p.DarkWorst > p.LightWorst);
        Assert.True(p.Worst >= TopBarInk.Need, $"dark ink over white x 0.8 reads {p.Worst:0.00}");
    }

    [Fact]
    public void Black_ground_takes_the_light_ink()
    {
        var p = PickOver(InkGround.Flat(Grey(0), W), Plain, fallback: InkSide.Dark);
        Assert.Equal(InkSide.Light, p.Side);
        Assert.True(p.LightWorst > p.DarkWorst);
        Assert.True(p.Worst >= TopBarInk.Need);
    }

    [Fact]
    public void Mid_grey_takes_whichever_worst_is_higher_and_makes_no_promise()
    {
        foreach (double v in new[] { 110.0, 128, 150, 170 })
        {
            var p = PickOver(InkGround.Flat(Grey(v), W), Plain);
            Assert.Equal(Math.Max(p.LightWorst, p.DarkWorst), p.Worst, 9);
            Assert.Equal(p.LightWorst >= p.DarkWorst ? InkSide.Light : InkSide.Dark, p.Side);
        }
    }

    [Fact]
    public void Half_white_half_black_under_one_item_takes_the_better_worst_over_both_halves()
    {
        var lo = Enumerable.Range(0, W).Select(x => x < W / 2 ? Grey(0) : Grey(255)).ToArray();
        var g = InkGround.FromColumns(lo, lo);
        var p = PickOver(g, Plain);
        // each ink's worst is over the half it does not suit, so both are poor; the pick is still the higher one
        Assert.True(p.LightWorst < TopBarInk.Need && p.DarkWorst < TopBarInk.Need, $"light {p.LightWorst:0.00}, dark {p.DarkWorst:0.00}");
        Assert.Equal(p.LightWorst >= p.DarkWorst ? InkSide.Light : InkSide.Dark, p.Side);
        // two items, one over each half, take opposite sides
        Assert.Equal(InkSide.Light, PickOver(g, Plain, x0: 0, x1: W / 2).Side);
        Assert.Equal(InkSide.Dark, PickOver(g, Plain, x0: W / 2, x1: W).Side);
    }

    [Fact]
    public void A_slow_sweep_changes_side_once_each_way_never_flickers()
    {
        InkSide? side = null;
        var changes = new List<(double V, InkSide To)>();
        var up = Enumerable.Range(0, 256).Select(i => (double)i);
        var down = Enumerable.Range(0, 256).Select(i => 255.0 - i);
        foreach (var v in up.Concat(down).Concat(up))
        {
            var p = PickOver(InkGround.Flat(Grey(v), W), Plain, side);
            if (side != null && p.Side != side) changes.Add((v, p.Side));
            side = p.Side;
        }
        Assert.Equal(3, changes.Count);   // up: light -> dark; down: dark -> light; up again: light -> dark
        Assert.Equal(InkSide.Dark, changes[0].To);
        Assert.Equal(InkSide.Light, changes[1].To);
        Assert.Equal(InkSide.Dark, changes[2].To);
        Assert.True(changes[0].V > changes[1].V, $"no hysteresis band: up at {changes[0].V}, down at {changes[1].V}");
        Assert.Equal(changes[0].V, changes[2].V);
        // a step back and forth by one grey level next to a change point never changes side
        double at = changes[0].V;
        InkSide s = InkSide.Dark;
        foreach (var v in new[] { at, at - 1, at, at - 1, at - 2, at })
        {
            var p = PickOver(InkGround.Flat(Grey(v), W), Plain, s);
            Assert.Equal(InkSide.Dark, p.Side);
            s = p.Side;
        }
    }

    [Fact]
    public void The_other_side_must_be_better_by_half_a_ratio_point()
    {
        // find a grey where dark is better than light by a little, and one where by more than 0.5
        double? small = null, big = null;
        for (int v = 0; v <= 255; v++)
        {
            var p = PickOver(InkGround.Flat(Grey(v), W), Plain);
            double d = p.DarkWorst - p.LightWorst;
            if (small == null && d > 0.05 && d < 0.45) small = v;
            if (big == null && d > 0.55) big = v;
        }
        Assert.NotNull(small); Assert.NotNull(big);
        Assert.Equal(InkSide.Light, PickOver(InkGround.Flat(Grey(small!.Value), W), Plain, InkSide.Light).Side);
        Assert.Equal(InkSide.Dark, PickOver(InkGround.Flat(Grey(small.Value), W), Plain, null).Side);
        Assert.Equal(InkSide.Dark, PickOver(InkGround.Flat(Grey(big!.Value), W), Plain, InkSide.Light).Side);
    }

    [Fact]
    public void A_warn_word_counts_the_warn_pair_in_its_worst()
    {
        foreach (double v in new[] { 0.0, 60, 128, 200, 255 })
        {
            var ground = InkGround.Flat(Grey(v), W).Under(0, W, Dim);
            Assert.Equal(Math.Min(TopBarInk.Worst(ground, Plain.Light), TopBarInk.Worst(ground, new[] { LightWarn })), TopBarInk.Worst(ground, Warn.Light), 9);
            Assert.Equal(Math.Min(TopBarInk.Worst(ground, Plain.Dark), TopBarInk.Worst(ground, new[] { DarkWarn })), TopBarInk.Worst(ground, Warn.Dark), 9);
            var p = TopBarInk.Pick(ground, Warn, null, InkSide.Light);
            Assert.Equal(p.LightWorst >= p.DarkWorst ? InkSide.Light : InkSide.Dark, p.Side);
        }
    }

    [Fact]
    public void With_no_ground_the_item_keeps_its_last_side_or_the_themes()
    {
        var g = InkGround.Flat(Grey(255), W);
        var off = TopBarInk.Pick(g.Under(W + 10, W + 40, Dim), Plain, InkSide.Light, InkSide.Dark);
        Assert.True(off.NoGround);
        Assert.Equal(InkSide.Light, off.Side);
        Assert.Equal(InkSide.Dark, TopBarInk.Pick(new List<Rgb>(), Plain, null, InkSide.Dark).Side);
        Assert.Equal(InkSide.Light, TopBarInk.ThemeSide(dark: true));
        Assert.Equal(InkSide.Dark, TopBarInk.ThemeSide(dark: false));
    }

    [Fact]
    public void The_ground_is_the_picture_times_one_minus_Dim_from_each_columns_extremes()
    {
        // 4 x 3 BGRA: column 1 has a white pixel in row 1 and black elsewhere; row 0 is outside the text rows [1, 3)
        int w = 4, h = 3;
        var px = new byte[w * h * 4];
        void Set(int x, int y, byte v) { int i = (y * w + x) * 4; px[i] = px[i + 1] = px[i + 2] = v; px[i + 3] = 255; }
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) Set(x, y, 100);
        Set(1, 1, 255); Set(1, 2, 0); Set(2, 0, 255);
        var g = InkGround.FromBgra(px, w, h, 1, 3);
        Assert.Equal(4, g.Width);
        var col1 = g.Under(1, 2, 0.25);
        Assert.Equal(2, col1.Count);
        Assert.Equal(0, col1[0].R, 9);           // darkest x 0.75
        Assert.Equal(255 * 0.75, col1[1].R, 9);  // brightest x 0.75
        var col2 = g.Under(2, 3, 0);
        Assert.All(col2, c => Assert.Equal(100, c.R, 9));   // row 0's white is above the text rows
        Assert.Empty(g.Under(9, 12, 0));
    }

    [Fact]
    public void The_below_log_says_each_change_at_most_once_a_minute_and_names_ids_only()
    {
        var log = new InkBelowLog();
        Assert.Null(log.Next(Array.Empty<(string, double)>(), 0));
        string? a = log.Next(new[] { ("topbar.stat.cpu", 3.1), ("topbar.title.app", 2.4) }, 1_000);
        Assert.Equal("ink: 2 item(s) under 4.5:1 over their ground (no layer is painted to fix it): topbar.stat.cpu 3.10:1, topbar.title.app 2.40:1", a);
        Assert.Null(log.Next(new[] { ("topbar.title.app", 2.5), ("topbar.stat.cpu", 3.0) }, 30_000));   // same set, inside a minute
        Assert.NotNull(log.Next(new[] { ("topbar.stat.cpu", 3.0) }, 31_000));                            // the set changed
        Assert.Null(log.Next(new[] { ("topbar.stat.cpu", 3.0) }, 60_000));
        Assert.NotNull(log.Next(new[] { ("topbar.stat.cpu", 3.0) }, 91_000));                            // a minute on
        Assert.Equal("ink: every item reads 4.5:1 or more over its ground again", log.Next(Array.Empty<(string, double)>(), 92_000));
        Assert.Null(log.Next(Array.Empty<(string, double)>(), 200_000));
    }
}
