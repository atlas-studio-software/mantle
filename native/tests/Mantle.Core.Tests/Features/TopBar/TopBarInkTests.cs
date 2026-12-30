using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Features.TopBar;
using Mantle.Core.Look;
using Mantle.Core.Look.Levitate;
using Xunit;

namespace Mantle.Core.Tests.Features.TopBar;

/// <summary>
/// Per-item ink on the bare top bar (look-sync CONTRACT topbar-ink 09fce99 on 9905d43; the EM t_be24e4). The inks are the
/// contract's, full strength: light #EEF6F7, dark #0F1E21; warn #E3C47E (light side), #4C3300 (dark side). The figure is
/// the worst tenth of at least 8 x 3 samples of the picture at Dim; the 0.5:1 hysteresis is between figures; InkPlan
/// decides again only on a new picture, Dim, layout or Brightness check, never for a theme flip. Fake grounds; the expected
/// figures in the resolve table were worked out separately (a plain node script, the same sRGB / WCAG formulas).
/// </summary>
public class TopBarInkTests
{
    static Rgb Grey(double v) => new(v, v, v);
    const double Dim = 0.20;
    const int W = 200;

    static InkPick PickOver(InkGround g, bool warn = false, InkSide? prev = null, int x0 = 0, int x1 = W)
        => TopBarInk.Pick(g.Under(x0, x1, Dim), TopBarInk.For(warn), prev);

    static void Near(double want, double got, string what) =>
        Assert.True(Math.Abs(want - got) < 1e-3, $"{what}: want {want:0.0000}, got {got:0.0000}");

    [Fact]
    public void The_inks_are_the_contracts_full_strength_four()
    {
        Assert.Equal(new Rgba(0xEE, 0xF6, 0xF7, 1), TopBarInk.InkOf(InkSide.Light, warn: false));
        Assert.Equal(new Rgba(0x0F, 0x1E, 0x21, 1), TopBarInk.InkOf(InkSide.Dark, warn: false));
        Assert.Equal(new Rgba(0xE3, 0xC4, 0x7E, 1), TopBarInk.InkOf(InkSide.Light, warn: true));
        Assert.Equal(new Rgba(0x4C, 0x33, 0x00, 1), TopBarInk.InkOf(InkSide.Dark, warn: true));
        // no ink-2 anywhere: a plain item's inks are the one full-strength ink per side
        Assert.Equal(new[] { TopBarInk.LightInk }, TopBarInk.For(false).Light.ToArray());
        Assert.Equal(new[] { TopBarInk.DarkInk }, TopBarInk.For(false).Dark.ToArray());
        Assert.Equal(new[] { TopBarInk.LightInk, TopBarInk.LightWarn }, TopBarInk.For(true).Light.ToArray());
        Assert.Equal(new[] { TopBarInk.DarkInk, TopBarInk.DarkWarn }, TopBarInk.For(true).Dark.ToArray());
        Assert.All(TopBarInk.For(true).Light.Concat(TopBarInk.For(true).Dark), i => Assert.Equal(1.0, i.A));
    }

    /// (iv) A handful of grounds at Dim 0.20 (each flat, so the figure is the one contrast over it): the side and both figures.
    [Theory]
    [InlineData(0, 0, 0, "Light", 18.9342, 1.2135)]
    [InlineData(40, 40, 40, "Light", 14.5215, 1.0745)]
    [InlineData(128, 128, 128, "Light", 5.0561, 3.0861)]
    [InlineData(148, 148, 148, "Light", 4.0073, 3.8938)]     // just under the switch
    [InlineData(150, 150, 150, "Dark", 3.9180, 3.9825)]      // just over it
    [InlineData(200, 200, 200, "Dark", 2.3300, 6.6967)]
    [InlineData(255, 255, 255, "Dark", 1.4363, 10.8636)]
    [InlineData(30, 60, 120, "Light", 11.4273, 1.3655)]     // a deep blue sky
    [InlineData(235, 205, 150, "Dark", 2.1479, 7.2646)]     // sand
    public void Resolve_table_each_ground_has_its_side_and_figure(int r, int g, int b, string side, double light, double dark)
    {
        var p = PickOver(InkGround.Flat(new Rgb(r, g, b), W));
        Assert.Equal(Enum.Parse<InkSide>(side), p.Side);
        Near(light, p.LightWorst, $"rgb({r},{g},{b}) light figure");
        Near(dark, p.DarkWorst, $"rgb({r},{g},{b}) dark figure");
        Near(p.Side == InkSide.Light ? light : dark, p.Worst, "the worn side's figure");
    }

    /// The warn pair on both sides: a warn word's figure is the worse of the side's ink and its warn ink.
    [Theory]
    [InlineData(0, "Light", 12.3160, 1.2135)]      // light side: #E3C47E over the ground of a black picture
    [InlineData(148, "Dark", 2.6066, 2.6850)]      // the plain item here is light (4.01 vs 3.89); the warn word goes dark
    [InlineData(255, "Dark", 1.0704, 7.4911)]      // dark side: #4C3300 over the ground of a white picture
    public void The_warn_pair_counts_on_both_sides(int v, string side, double light, double dark)
    {
        var p = PickOver(InkGround.Flat(Grey(v), W), warn: true);
        Assert.Equal(Enum.Parse<InkSide>(side), p.Side);
        Near(light, p.LightWorst, $"grey {v} warn light figure");
        Near(dark, p.DarkWorst, $"grey {v} warn dark figure");
        var ground = InkGround.Flat(Grey(v), W).Under(0, W, Dim);
        Near(Math.Min(TopBarInk.Figure(ground, new[] { TopBarInk.LightInk }), TopBarInk.Figure(ground, new[] { TopBarInk.LightWarn })), p.LightWorst, "light = min(ink, warn)");
        Near(Math.Min(TopBarInk.Figure(ground, new[] { TopBarInk.DarkInk }), TopBarInk.Figure(ground, new[] { TopBarInk.DarkWarn })), p.DarkWorst, "dark = min(ink, warn)");
    }

    /// (i) One bright pixel in an otherwise dark item range does not flip the ink: the single worst sample would have
    /// (dark beats light's single worst by more than 0.5:1), the worst tenth does not.
    [Fact]
    public void One_bright_pixel_in_a_dark_item_range_does_not_flip_the_ink()
    {
        const int w = 8, rows = 3;   // the least item: 8 across by 3 down = 24 samples
        var grid = Enumerable.Range(0, rows).Select(y => (IReadOnlyList<Rgb>)Enumerable.Range(0, w).Select(x => x == 5 && y == 1 ? Grey(255) : Grey(110)).ToArray()).ToArray();
        var g = InkGround.FromGrid(grid);
        var under = g.Under(0, w, Dim);
        Assert.Equal(24, under.Count);
        double lightSingle = TopBarInk.Contrasts(under, TopBarInk.For(false).Light).Min(), darkSingle = TopBarInk.Contrasts(under, TopBarInk.For(false).Dark).Min();
        Assert.True(darkSingle - lightSingle >= TopBarInk.Hyst, $"the test ground does not tempt the single-worst rule: light {lightSingle:0.00}, dark {darkSingle:0.00}");
        foreach (InkSide? prev in new InkSide?[] { null, InkSide.Light })
        {
            var p = TopBarInk.Pick(under, TopBarInk.For(false), prev);
            Assert.Equal(InkSide.Light, p.Side);
            Assert.True(p.LightWorst > 6, $"the light figure is the dark ground's, not the stray pixel's: {p.LightWorst:0.00}");
        }
        // and the same ground with no bright pixel gives the same figures
        var clean = InkGround.Flat(Grey(110), w).Under(0, w, Dim);
        Near(TopBarInk.Figure(clean, TopBarInk.For(false).Light), TopBarInk.Figure(under, TopBarInk.For(false).Light), "light figure, with and without the pixel");
    }

    [Fact]
    public void The_figure_is_the_highest_of_the_lowest_tenth()
    {
        Assert.Equal(0, TopBarInk.TenthIndex(1));
        Assert.Equal(0, TopBarInk.TenthIndex(10));
        Assert.Equal(1, TopBarInk.TenthIndex(11));
        Assert.Equal(2, TopBarInk.TenthIndex(24));
        Assert.Equal(51, TopBarInk.TenthIndex(512));   // the lowest 52 of 512
        // 3 bad samples in 24: the tenth is 3 samples, so the figure is a bad one; 2 bad in 24: a good one
        var bad = Grey(255); var good = Grey(0);
        List<Rgb> Mix(int nBad) => Enumerable.Range(0, 24).Select(i => i < nBad ? bad : good).ToList();
        double badC = TopBarInk.Figure(new List<Rgb> { bad }, new[] { TopBarInk.LightInk }), goodC = TopBarInk.Figure(new List<Rgb> { good }, new[] { TopBarInk.LightInk });
        Assert.Equal(badC, TopBarInk.Figure(Mix(3), new[] { TopBarInk.LightInk }), 9);
        Assert.Equal(goodC, TopBarInk.Figure(Mix(2), new[] { TopBarInk.LightInk }), 9);
        Assert.True(double.IsNaN(TopBarInk.Figure(new List<Rgb>(), new[] { TopBarInk.LightInk })));
    }

    [Fact]
    public void Every_item_is_read_at_least_8_across_by_3_down_and_at_most_64_by_8()
    {
        var thin = InkGround.Flat(Grey(100), 40, rows: 1);
        Assert.Equal(TopBarInk.Across * TopBarInk.Down, thin.Under(10, 12, Dim).Count);   // a 2 px item, a 1 row band: 8 x 3
        var band = InkGround.Flat(Grey(100), 1000, rows: 33);
        Assert.Equal(20 * 8, band.Under(0, 20, Dim).Count);                             // one per column, 8 of the 33 rows
        Assert.Equal(TopBarInk.MaxAcross * TopBarInk.MaxDown, band.Under(0, 450, Dim).Count);
        Assert.Empty(band.Under(1000, 1040, Dim));                                       // off the picture
        Assert.Equal(10 * 8, band.Under(990, 1040, Dim).Count);                          // clipped to the picture: 10 columns
    }

    /// (ii) With the Brightness check off, the bar keeps the light ink, even over white.
    [Fact]
    public void Check_off_gives_the_light_ink()
    {
        var white = InkGround.Flat(Grey(255), W);
        var items = new[] { new InkItem("topbar.title.app", 0, 60, false), new InkItem("topbar.stat.cpu", 100, 140, true) };
        var plan = new InkPlan();
        var off = plan.Decide(white, Dim, checkOn: false, items);
        Assert.True(off.Decided);
        Assert.Equal((2, 0), (off.Light, off.Dark));
        Assert.All(items, i => Assert.Equal(InkSide.Light, plan.SideOf(i.Id)));
        Assert.True(off.Changed);    // a first decision always re-draws: the items may have been drawn on the plain fill (t_cc3a28)
        Assert.Equal(2, off.Below.Count);   // the figures are still worked out, for the log (no promise)
        var on = plan.Decide(white, Dim, checkOn: true, items);
        Assert.True(on.Decided && on.Changed);
        Assert.All(items, i => Assert.Equal(InkSide.Dark, plan.SideOf(i.Id)));
        var offAgain = plan.Decide(white, Dim, checkOn: false, items);
        Assert.True(offAgain.Changed);
        Assert.All(items, i => Assert.Equal(InkSide.Light, plan.SideOf(i.Id)));
    }

    /// (iii) A theme flip changes nothing: the bar's theme change asks the plan again over the same picture, Dim, layout
    /// and check, and nothing is read or re-drawn (nothing in InkPlan or Pick takes the theme). A Dim change does decide.
    [Fact]
    public void A_theme_flip_changes_nothing()
    {
        var g = InkGround.Flat(Grey(200), W);
        var items = new[] { new InkItem("topbar.title.mantle", 0, 30, false), new InkItem("topbar.tool.timer", 150, 180, false) };
        var plan = new InkPlan();
        var first = plan.Decide(g, Dim, true, items);
        Assert.True(first.Decided && first.Changed);
        var before = plan.Sides.ToList();
        Assert.All(before, kv => Assert.Equal(InkSide.Dark, kv.Value));
        var flip = plan.Decide(g, Dim, true, items);   // "the theme changed": same ground
        Assert.False(flip.Decided);
        Assert.False(flip.Changed);
        Assert.Equal(before, plan.Sides.ToList());
        Assert.True(plan.Decide(g, 0.30, true, items).Decided);   // Dim moved: decided again
        Assert.True(plan.Decide(InkGround.Flat(Grey(200), W), 0.30, true, items).Decided);   // a new picture
        Assert.True(plan.Decide(g, 0.30, true, new[] { items[0] with { X1 = 40 }, items[1] }).Decided);   // the layout moved
        Assert.True(plan.Decide(g, 0.30, true, new[] { items[0] with { X1 = 40 }, items[1] with { Warn = true } }).Decided);   // a warn flip
    }

    [Fact]
    public void A_redrawn_item_starts_on_its_last_ink_and_a_plain_fill_forgets()
    {
        var plan = new InkPlan();
        var item = new[] { new InkItem("topbar.stat.mem", 0, 50, false) };
        plan.Decide(InkGround.Flat(Grey(255), W), Dim, true, item);
        Assert.Equal(InkSide.Dark, plan.SideOf("topbar.stat.mem"));
        Assert.Null(plan.SideOf("topbar.stat.gpu"));   // never decided: the bar draws it light over a picture
        Assert.True(plan.Forget());                    // the picture went: the theme's ink over the plain fill
        Assert.Null(plan.SideOf("topbar.stat.mem"));
        Assert.False(plan.Forget());
        Assert.True(plan.Decide(InkGround.Flat(Grey(255), W), Dim, true, item).Decided);   // and a picture again decides
    }

    [Fact]
    public void Half_white_half_black_under_one_item_takes_the_better_figure_over_both_halves()
    {
        var row = Enumerable.Range(0, W).Select(x => x < W / 2 ? Grey(0) : Grey(255)).ToArray();
        var g = InkGround.FromGrid(new IReadOnlyList<Rgb>[] { row, row, row });
        var p = PickOver(g);
        Assert.True(p.LightWorst < TopBarInk.Need && p.DarkWorst < TopBarInk.Need, $"light {p.LightWorst:0.00}, dark {p.DarkWorst:0.00}");
        Assert.Equal(p.LightWorst >= p.DarkWorst ? InkSide.Light : InkSide.Dark, p.Side);
        Assert.Equal(InkSide.Light, PickOver(g, x0: 0, x1: W / 2).Side);
        Assert.Equal(InkSide.Dark, PickOver(g, x0: W / 2, x1: W).Side);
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
            var p = PickOver(InkGround.Flat(Grey(v), W), prev: side);
            if (side != null && p.Side != side) changes.Add((v, p.Side));
            side = p.Side;
        }
        Assert.Equal(3, changes.Count);
        Assert.Equal(InkSide.Dark, changes[0].To);
        Assert.Equal(InkSide.Light, changes[1].To);
        Assert.Equal(InkSide.Dark, changes[2].To);
        Assert.True(changes[0].V > changes[1].V, $"no hysteresis band: up at {changes[0].V}, down at {changes[1].V}");
        Assert.Equal(changes[0].V, changes[2].V);
    }

    [Fact]
    public void The_other_side_must_be_better_by_half_a_ratio_point()
    {
        double? small = null, big = null;
        for (int v = 0; v <= 255; v++)
        {
            var p = PickOver(InkGround.Flat(Grey(v), W));
            double d = p.DarkWorst - p.LightWorst;
            if (small == null && d > 0.05 && d < 0.45) small = v;
            if (big == null && d > 0.55) big = v;
        }
        Assert.NotNull(small); Assert.NotNull(big);
        Assert.Equal(InkSide.Light, PickOver(InkGround.Flat(Grey(small!.Value), W), prev: InkSide.Light).Side);
        Assert.Equal(InkSide.Dark, PickOver(InkGround.Flat(Grey(small.Value), W)).Side);
        Assert.Equal(InkSide.Dark, PickOver(InkGround.Flat(Grey(big!.Value), W), prev: InkSide.Light).Side);
    }

    [Fact]
    public void With_no_ground_the_item_keeps_its_last_side_or_the_light_ink()
    {
        var g = InkGround.Flat(Grey(255), W);
        var off = TopBarInk.Pick(g.Under(W + 10, W + 40, Dim), TopBarInk.For(false), InkSide.Dark);
        Assert.True(off.NoGround);
        Assert.Equal(InkSide.Dark, off.Side);
        Assert.Equal(InkSide.Light, TopBarInk.Pick(new List<Rgb>(), TopBarInk.For(false), null).Side);
        // the theme's side is for the plain fill (no picture) only
        Assert.Equal(InkSide.Light, TopBarInk.ThemeSide(dark: true));
        Assert.Equal(InkSide.Dark, TopBarInk.ThemeSide(dark: false));
    }

    [Fact]
    public void The_ground_is_the_band_rows_of_the_picture_at_Dim_over_the_wash()
    {
        // 4 x 4 BGRA: rows 1..2 are the band; row 0 and row 3 are outside it and white
        int w = 4, h = 4;
        var px = new byte[w * h * 4];
        void Set(int x, int y, byte r, byte gg, byte b) { int i = (y * w + x) * 4; px[i] = b; px[i + 1] = gg; px[i + 2] = r; px[i + 3] = 255; }
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) Set(x, y, 100, 100, 100);
        for (int x = 0; x < w; x++) { Set(x, 0, 255, 255, 255); Set(x, 3, 255, 255, 255); }
        Set(1, 1, 200, 10, 30);
        var g = InkGround.FromBgra(px, w, h, 1, 3);
        Assert.Equal((4, 2), (g.Width, g.Rows));
        var s = g.Under(0, 4, 0.25);
        Assert.Equal(8 * 3, s.Count);
        Assert.DoesNotContain(s, c => c.R > 160 && c.G > 160);                            // rows 0 and 3's white never read
        Assert.Contains(s, c => Math.Abs(c.R - 152.25) < 1e-9 && Math.Abs(c.G - 10) < 1e-9 && Math.Abs(c.B - 25.25) < 1e-9);   // BGRA -> RGB, x 0.75 + (9, 10, 11) x 0.25
        Assert.All(s.Where(c => c.R < 100), c => Assert.Equal(77.25, c.R, 9));
    }

    [Fact]
    public void The_below_log_says_each_change_at_most_once_a_minute_and_names_ids_only()
    {
        var log = new InkBelowLog();
        Assert.Null(log.Next(Array.Empty<(string, double)>(), 0));
        string? a = log.Next(new[] { ("topbar.stat.cpu", 3.1), ("topbar.title.app", 2.4) }, 1_000);
        Assert.Equal("ink: 2 item(s) under 4.5:1 over their ground (no layer is painted to fix it): topbar.stat.cpu 3.10:1, topbar.title.app 2.40:1", a);
        Assert.Null(log.Next(new[] { ("topbar.title.app", 2.5), ("topbar.stat.cpu", 3.0) }, 30_000));
        Assert.NotNull(log.Next(new[] { ("topbar.stat.cpu", 3.0) }, 31_000));
        Assert.Null(log.Next(new[] { ("topbar.stat.cpu", 3.0) }, 60_000));
        Assert.NotNull(log.Next(new[] { ("topbar.stat.cpu", 3.0) }, 91_000));
        Assert.Equal("ink: every item reads 4.5:1 or more over its ground again", log.Next(Array.Empty<(string, double)>(), 92_000));
        Assert.Null(log.Next(Array.Empty<(string, double)>(), 200_000));
    }

    /// The light theme over a dark picture (the CEO's review of rebuild 1's topbar-ink-dark-light.png, t_cc3a28): the
    /// items were first drawn on the plain fill in the light theme's own ink (dark), then the picture was laid and the
    /// plan picked the light ink for all of them. The bar re-draws only when the round says Changed, so the first
    /// decision MUST say it, or every item keeps the dark ink on a dark ground. Fails on a5ad27ac: Changed was false
    /// there for a first decision that picked only the light ink ("undecided items already wear the light ink").
    [Fact]
    public void Light_theme_over_a_dark_picture_every_item_redraws_into_the_side_with_the_higher_worst_contrast()
    {
        var dark = InkGround.Flat(Grey(40), W);   // night-fjord's top band is luma 18-68; the bar lays it x (1 - 0.20)
        var items = new[] { new InkItem("topbar.title.m0", 0, 60, false), new InkItem("topbar.stat.cpu", 100, 140, false), new InkItem("topbar.tool.timer", 160, 190, false) };
        InkSide drawn = TopBarInk.ThemeSide(dark: false);   // the plain fill's ink in the light theme, before the picture
        Assert.Equal(InkSide.Dark, drawn);
        var plan = new InkPlan();
        var r = plan.Decide(dark, Dim, checkOn: true, items);
        foreach (var it in items)
        {
            var pick = TopBarInk.Pick(dark.Under(it.X0, it.X1, Dim), TopBarInk.For(it.Warn), null);
            var better = pick.LightWorst > pick.DarkWorst ? InkSide.Light : InkSide.Dark;
            Assert.Equal(InkSide.Light, better);
            Assert.True(pick.LightWorst - pick.DarkWorst > 3, $"{it.Id}: light {pick.LightWorst:0.00} vs dark {pick.DarkWorst:0.00}");
            Assert.Equal(better, plan.SideOf(it.Id));
            Assert.NotEqual(drawn, plan.SideOf(it.Id));
        }
        Assert.Equal((3, 0), (r.Light, r.Dark));
        Assert.True(r.Changed, "every item moved off the dark ink it was drawn in, so the bar must re-draw");
        Assert.False(plan.Decide(dark, Dim, true, items).Decided);   // and at rest nothing is decided again
    }
}
