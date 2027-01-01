using System;
using System.Linq;
using Mantle.Core.Features.Clips;
using Mantle.Core.Features.Corners;
using Mantle.Core.Features.Osd;
using Mantle.Core.Features.Toasts;
using Xunit;

namespace Mantle.Core.Tests.Features.Toasts;

/// <summary>
/// BAR-125..131: everything that stands in the bar's corner is placed as if the bar were absent and lifted by one rule
/// (lib/bar-follow.js): the banners, the volume pop-up with the small results at its place, the record panel, and the
/// screenshot card, which uses the same two numbers.
/// </summary>
public class BarFollowTests
{
    // a 1536 x 864 screen, the native bar: 44 DIP of pill, 12 under it
    const double PillH = 44;
    static readonly OsdRect Work = new(0, 0, 1536, 864);
    static readonly OsdRect Bar = new(208, 808, 1120, 56);
    static readonly ClipsRect CWork = new(0, 0, 1536, 864);

    static OsdSpot Osd(OsdRect? bar, OsdRect? on = null) => OsdModel.PlaceLow(bar, on ?? Work, 324, 82, on ?? Work, OsdModel.ReachOver, PillH);
    static ClipsSpot Clips(ClipsRect? bar) => ClipsCore.PanelSpot(CWork, bar, bar is { } b ? new ClipsPill(b with { Height = (int)PillH }) : null, 340, 260);
    static BannerCorner Banners(SpotRect? bar, params CornerOccupant[] others) =>
        BannerGlide.Corner(new SpotRect(0, 0, 1536, 864), 392, 8, bar, PillH, ToastsCore.Others(others), ToastsCore.Others(others, up: false));

    [Fact]
    public void Placed_as_if_there_were_no_bar_and_lifted_until_it_stands_on_the_bar_BAR_125_127()
    {
        var with = Osd(Bar); var without = Osd(null);
        Assert.Equal((without.X, without.Y), (with.X, with.Y));                              // the place is the bare one
        Assert.Equal((56, 0), (with.Reach, without.Reach));
        Assert.Equal(808, with.Y + with.Height - with.Reach);                                // its lower edge on the bar's top

        var panel = Clips(new ClipsRect(208, 808, 1120, 56));
        Assert.Equal(Clips(null).Low, panel.Low);
        Assert.Equal(808, panel.Low.Bottom - panel.Reach);

        var column = Banners(new SpotRect(208, 808, 1120, 56));
        Assert.Equal(56, column.Reach);
        Assert.Equal(808, column.Bottom(1));
    }

    [Fact]
    public void A_bar_that_is_not_under_it_lifts_nothing_BAR_127()
    {
        Assert.Equal((0, 0), (Osd(new OsdRect(0, 808, 300, 56)).Reach, Osd(new OsdRect(0, 808, 300, 56)).Rest));             // not across it
        Assert.Equal((0, 0), (Osd(new OsdRect(208, 0, 1120, 56)).Reach, Osd(new OsdRect(208, 0, 1120, 56)).Rest));           // along the top
        var clear = new OsdRect(0, 0, 1536, 800);                                                                            // clear of it already
        Assert.Equal((0, 0), (Osd(Bar, clear).Reach, Osd(Bar, clear).Rest));
        Assert.Equal(0, Clips(new ClipsRect(208, 0, 1120, 56)).Reach);
        Assert.Equal(0, Banners(new SpotRect(0, 808, 300, 56)).Reach);
        // no more than the room above it
        Assert.Equal(864 - 850, OsdModel.PlaceLow(Bar, Work, 324, 850, Work, OsdModel.ReachOver, PillH).Reach);
    }

    [Fact]
    public void An_open_pop_up_of_the_bar_raises_what_stands_over_it_and_nothing_else_BAR_127()
    {
        // centred 340 wide, 300 tall, 12 above the pill
        var pop = new OsdRect(598, 496, 340, 300);
        var over = OsdModel.PlaceLow(Bar, Work, 324, 82, Work, OsdModel.ReachOver, PillH, pop);
        Assert.Equal(496, over.Y + over.Height - over.Reach);
        Assert.Equal(21, over.Rest);                                                         // the pop-up goes with the bar
        Assert.Equal(56, OsdModel.PlaceLow(Bar, Work, 324, 82, Work, OsdModel.ReachOver, PillH, pop with { X = 940 }).Reach);   // beside it
        Assert.Equal(864 - 82, OsdModel.PlaceLow(Bar, Work, 324, 82, Work, OsdModel.ReachOver, PillH, pop with { Y = 20, Height = 776 }).Reach);   // no more than its room

        BannerCorner Column(SpotRect p) => BannerGlide.Corner(new SpotRect(0, 0, 1536, 864), 392, 8, new SpotRect(208, 808, 1120, 56), PillH,
            ToastsCore.Others(Array.Empty<CornerOccupant>(), popup: p), ToastsCore.Others(Array.Empty<CornerOccupant>(), up: false, popup: p));
        var right = Column(new SpotRect(980, 446, 340, 350));
        Assert.Equal((446, 864 - 21), (right.Bottom(1), right.Bottom(0)));
        Assert.Contains("the bar's open pop-up", right.High.Under);
        Assert.Equal(808, Column(new SpotRect(598, 496, 340, 300)).Bottom(1));               // not under the banners
        var tall = Column(new SpotRect(980, 100, 340, 696));
        Assert.True(tall.Bottom(1) <= 808);
    }

    [Fact]
    public void A_move_that_is_not_the_bars_slides_there_in_240_ms_and_a_turn_goes_on_from_where_it_is_BAR_126()
    {
        var s = new Slip();
        Assert.Equal((false, 0d), (s.Moving(0), s.At(0)));
        s.Start(-300, 1000);                                                                 // its new place is 300 higher
        Assert.Equal(-300, s.At(1000), 6);
        double last = -300;
        for (int t = 1020; t < 1240; t += 20) { Assert.InRange(s.At(t), last, 0); last = s.At(t); }
        Assert.Equal((false, 0d), (s.Moving(1240), s.At(1240)));
        s.Start(-300, 2000);
        double at = 100 + s.At(2150);
        s.Start(at - 400, 2150);                                                             // back to 400
        Assert.Equal(at, 400 + s.At(2150), 6);
    }

    [Fact]
    public void With_the_bar_hidden_all_of_them_stand_on_the_hidden_pill_and_never_above_their_reach_BAR_128()
    {
        // the pill's top is parked at 808 + .81 x 44 = 843.64: 20.36 above the edge
        Assert.Equal(21, Osd(Bar).Rest);
        Assert.Equal(21, Banners(new SpotRect(208, 808, 1120, 56)).Rest);
        Assert.Equal(15, Clips(new ClipsRect(208, 808, 1120, 56)).Rest);                     // its own window ends 6 higher
        Assert.Equal(21, BannerGlide.Rest(864 - 12, 808 - 12, PillH, 56));                   // the card: the same with its 12 of gap
        Assert.Equal(10, BannerGlide.Rest(864, 808, PillH, 10));
        Assert.Equal(0, BannerGlide.Rest(864, 808, PillH, 0));
        Assert.Equal(0, BannerGlide.Rest(864, 808, 0, 56));                                  // no pill known
        Assert.Equal(0, BannerGlide.Rest(820, 808, PillH, 12));                              // above the hidden pill already
        // a bar across the whole edge drops out fully
        var edge = new ClipsRect(0, 820, 1536, 44);
        Assert.Equal(0, ClipsCore.PanelSpot(CWork, edge, new ClipsPill(edge) { Shape = "edge" }, 340, 260).Rest);
    }

    [Theory]
    [InlineData(560, 336, 300)]
    [InlineData(400, 240, 300)]
    public void Up_it_leads_the_bar_and_down_it_trails_it_BAR_126(int reveal, int up, int down)
    {
        var g = new BannerGlide(p => p, false);
        g.Go(true, reveal, 0, false);
        Assert.Equal(up, g.Ms);
        g.Go(false, 240, 5000, false);
        Assert.Equal(down, g.Ms);
        g.Go(true, 0, 9000, false);
        g.Go(false, 20, 10000, false);
        Assert.InRange(g.Ms, 140 + 60, 240 + 60);                                            // the bar's exit is never taken shorter than 140
    }

    [Fact]
    public void One_number_moves_them_all_and_the_springs_overshoot_never_passes_the_reach_BAR_126()
    {
        Assert.Equal(21, BannerGlide.Lift(56, 21, 0));
        Assert.Equal(56, BannerGlide.Lift(56, 21, 1));
        Assert.Equal(38.5, BannerGlide.Lift(56, 21, .5), 6);
        Assert.Equal(56, BannerGlide.Lift(56, 21, 1.04));
        Assert.Equal(21, BannerGlide.Lift(56, 21, -.02));
    }

    [Fact]
    public void One_that_arrives_while_the_bar_is_leaving_starts_over_the_bar_and_lands_with_the_rest_BAR_130()
    {
        var g = new BannerGlide(p => p, true);
        g.Go(false, 240, 0, false);                                                          // nothing was on screen
        double late = BannerGlide.Lift(56, 21, g.At(120));
        Assert.InRange(late, 40, 56);
        Assert.True(g.Moving(120));
        Assert.Equal(21, BannerGlide.Lift(56, 21, g.At(300)));
        Assert.False(g.Moving(300));                                                         // and later ones just stand there
    }

    /// The timer of that one step may fire a hair before the clock says the hold is over, so it ends the hold itself.
    [Fact]
    public void With_animations_off_the_hold_ends_when_it_is_told_to_and_not_by_the_clock_BAR_126()
    {
        var g = new BannerGlide(p => p, true);
        g.Go(false, 240, 1000, true);
        double early = 1000 + g.Ms - 1;
        Assert.True(g.Moving(early));
        Assert.Equal(1, g.At(early));                                                        // still held over the bar
        Assert.True(g.Steps);
        Assert.Equal(200, g.Left(1000 + g.Ms - 200));                                        // one that comes meanwhile waits only for the rest
        Assert.Equal(1, g.Left(5000));
        g.Go(g.Up, 0, early, false);
        Assert.False(g.Steps);
        Assert.False(g.Moving(early));
        Assert.Equal(0, g.At(early));
        Assert.False(g.Up);
    }

    [Fact]
    public void Banners_above_another_pop_up_go_up_and_down_with_it_BAR_125()
    {
        // the screenshot card in the corner, 12 from the edges, with both its heights
        var card = new CornerOccupant("the screenshot card", 1536 - 312, 864 - 12 - 110, 300, 110, 56, 21);
        var c = Banners(new SpotRect(208, 808, 1120, 56), card);
        Assert.Equal(864 - 12 - 110 - 56, c.Bottom(1));
        Assert.Equal(864 - 12 - 110 - 21, c.Bottom(0));
        foreach (double at in new[] { 0, .25, .5, .75, 1 })
            Assert.InRange(c.Bottom(at), 0, 742 - BannerGlide.Lift(56, 21, at) + .5);        // never into the card on the way
        Assert.Equal(new[] { 686.0, 721.0 }, new[] { true, false }.Select(up => (double)ToastsCore.Others(new[] { card }, up)[0].Y));
    }
}
