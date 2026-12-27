using System;
using Mantle.Core.Features.BarShell;
using Mantle.Core.Features.Corners;
using Xunit;

namespace Mantle.Core.Tests.BarShell;

/// lib/bar-intent.test.js: cursor traces through the bar's own hover loop (80 ms hidden, 60 ms shown), plus the hot
/// corners' squares and other scales. The place is a 1536x864 display with the 1120x48 pill 14 above the bottom.
public sealed class BarIntentTests
{
    const int X = 208, Top = 864 - 14 - 48, Slide = 350;
    static readonly BarPlace At100 = new(new BarBox(0, 0, 1536, 864), new BarBox(X, Top, X + 1120, Top + 48), 860, 1);

    sealed record Run(int Reveals, int Chases, int Hides, long FirstHideAt);

    /// BarWindow.HoverTick's reveal, keep and hide decisions over a trace; `Slide` ms to slide away.
    static Run Play(Func<long, (int X, int Y)> trace, long ms, CornerClaims? corners = null)
    {
        bool shown = false; long left = -1, outAt = -1, hiding = -1, first = -1;
        int reveals = 0, chases = 0, hides = 0;
        for (long t = 0; t <= ms; t += shown ? BarIntent.PollShownMs : BarIntent.PollHiddenMs)
        {
            var (x, y) = trace(t);
            if (hiding >= 0 && t - hiding >= Slide) { hiding = -1; shown = false; }
            if (!shown)
            {
                if (BarIntent.InBand(At100, x, y, corners)) { shown = true; reveals++; left = outAt = -1; }
                continue;
            }
            string zone = BarIntent.Zone(At100, x, y, corners);
            if (zone == "in" && hiding >= 0) { hiding = -1; left = outAt = -1; chases++; continue; }
            if (hiding >= 0) continue;
            if (BarIntent.ShownStep(zone, t, ref left, ref outAt) != null) { hiding = t; hides++; if (first < 0) first = t; }
        }
        return new Run(reveals, chases, hides, first);
    }

    /// The edge for the first 500 ms, then a rest `above` DIP over the pill's top.
    static Func<long, (int, int)> EdgeThenAbove(int above) => t => t < 500 ? (700, 862) : (700, Top - above);

    [Fact]
    public void Only_the_bottom_4_rows_reveal_a_hidden_bar_along_the_whole_edge()
    {
        Assert.True(BarIntent.InBand(At100, 0, 860));
        Assert.True(BarIntent.InBand(At100, 1535, 863));
        Assert.False(BarIntent.InBand(At100, 700, 859));
        Assert.False(BarIntent.InBand(At100, 1536, 862));   // the next display
        Assert.False(BarIntent.InBand(At100, 700, 864));
        Assert.Equal(new Run(0, 0, 0, -1), Play(_ => (700, Top - 4), 5000));   // the keep band never reveals
        Assert.Equal(new Run(0, 0, 0, -1), Play(_ => (700, Top + 20), 5000));  // nor the hidden pill's own place
        Assert.Equal(1, Play(_ => (700, 862), 0).Reveals);                     // the first tick in the band reveals: no dwell
    }

    [Theory]
    [InlineData(700, Top, "in")]
    [InlineData(700, Top - 8, "in")]
    [InlineData(700, Top - 9, "overshoot")]
    [InlineData(700, Top - 28, "overshoot")]
    [InlineData(700, Top - 29, "out")]
    [InlineData(700, 855, "in")]          // the air under the pill
    [InlineData(X - 8, Top + 10, "in")]
    [InlineData(X - 9, Top + 10, "overshoot")]
    [InlineData(X - 12, Top + 10, "overshoot")]
    [InlineData(X - 13, Top + 10, "out")]
    [InlineData(X + 1120 + 7, Top + 10, "in")]
    [InlineData(X + 1120 + 12, Top + 10, "out")]
    [InlineData(5, 862, "in")]            // the edge band, outside the pill's column
    [InlineData(5, 850, "out")]
    public void Zones_around_the_pill(int x, int y, string zone) => Assert.Equal(zone, BarIntent.Zone(At100, x, y));

    [Fact]
    public void Zones_scale_with_the_display()
    {
        var g = new BarPlace(new BarBox(0, 0, 2304, 1296), new BarBox(312, 1203, 1992, 1275), 1290, 1.5);
        Assert.Equal("in", BarIntent.Zone(g, 1000, 1203 - 12));
        Assert.Equal("overshoot", BarIntent.Zone(g, 1000, 1203 - 13));
        Assert.Equal("overshoot", BarIntent.Zone(g, 1000, 1203 - 42));
        Assert.Equal("out", BarIntent.Zone(g, 1000, 1203 - 43));
        Assert.Equal("kept while the cursor is below y 1191, for 500 ms below y 1161; revealed from y 1290", BarIntent.Describe(g));
    }

    [Theory]
    [InlineData(8, -1, -1)]      // in the keep band: up for as long as the cursor stays
    [InlineData(9, 500, 560)]    // the overshoot band is only for a pass
    [InlineData(28, 500, 560)]
    [InlineData(29, 180, 240)]   // outside: the short grace
    [InlineData(200, 180, 240)]
    public void Resting_above_the_pill_hides_after_its_own_time(int above, int atLeast, int atMost)
    {
        var r = Play(EdgeThenAbove(above), 6000);
        Assert.Equal(1, r.Reveals);
        Assert.Equal(0, r.Chases);
        if (atLeast < 0) { Assert.Equal(0, r.Hides); return; }
        Assert.Equal(1, r.Hides);
        long since = r.FirstHideAt - 540;   // the first 60 ms tick that saw the cursor up there
        Assert.InRange(since, atLeast, atMost);
    }

    [Fact]
    public void A_cursor_that_wanders_on_and_just_above_the_pill_never_makes_the_bar_run()
    {
        // up to 27 above the pill and back every 400 ms, sideways along it, for 20 s
        var r = Play(t => t < 300 ? (700, 862) : ((int)(400 + t / 40 % 700), Top + 20 - (int)(47 * Math.Abs(Math.Sin(t / 400.0 * Math.PI)))), 20000);
        Assert.Equal(new Run(1, 0, 0, -1), r);
    }

    [Fact]
    public void Coming_back_onto_the_pill_mid_slide_turns_it_round_once_and_the_overshoot_band_does_not()
    {
        Assert.Equal(1, Play(t => t < 500 ? (700, 862) : t < 860 ? (700, 300) : (700, Top + 20), 4000).Chases);
        var over = Play(t => t < 500 ? (700, 862) : t < 860 ? (700, 300) : (700, Top - 20), 4000);
        Assert.Equal((1, 0, 1), (over.Reveals, over.Chases, over.Hides));
    }

    [Fact]
    public void The_reasons_to_hide_are_said()
    {
        long l = -1, o = -1;
        Assert.Null(BarIntent.ShownStep("out", 1000, ref l, ref o));
        Assert.Null(BarIntent.ShownStep("out", 1179, ref l, ref o));
        Assert.Equal("the cursor has been away from the bar for 180 ms", BarIntent.ShownStep("out", 1180, ref l, ref o));
        Assert.Null(BarIntent.ShownStep("in", 1190, ref l, ref o));
        Assert.Equal((-1L, -1L), (l, o));
        Assert.Null(BarIntent.ShownStep("overshoot", 2000, ref l, ref o));
        Assert.Null(BarIntent.ShownStep("overshoot", 2499, ref l, ref o));
        Assert.Equal("the cursor rested in the overshoot band for 500 ms", BarIntent.ShownStep("overshoot", 2500, ref l, ref o));
    }

    [Fact]
    public void An_active_hot_corner_keeps_its_square_and_an_off_one_does_not()
    {
        var c = new CornerClaims();
        Assert.True(BarIntent.InBand(At100, 2, 862, c));   // no corners at all
        c.Set(new CornerTable("off", "off", "taskview", "off"));
        Assert.False(BarIntent.InBand(At100, 2, 862, c));
        Assert.True(BarIntent.InBand(At100, 10, 862, c));    // beside the square
        Assert.True(BarIntent.InBand(At100, 1534, 862, c));  // the right corner is off
        Assert.Equal(0, Play(_ => (2, 862), 3000, c).Reveals);
        c.Set(null);                                         // the corners stopped
        Assert.True(BarIntent.InBand(At100, 2, 862, c));
        // at 150 % the 6 DIP square is 9 px
        c.Set(new CornerTable("off", "off", "taskview", "off"));
        var g = new BarPlace(new BarBox(0, 0, 2304, 1296), new BarBox(312, 1203, 1992, 1275), 1290, 1.5);
        Assert.False(BarIntent.InBand(g, 8, 1292, c));
        Assert.True(BarIntent.InBand(g, 10, 1292, c));
    }
}
