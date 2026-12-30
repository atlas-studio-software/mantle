using System;
using System.Linq;
using Mantle.Core.Features.Notifications;
using Mantle.Core.Features.Toasts;
using Xunit;

namespace Mantle.Core.Tests.Features.Toasts;

// The stack's rules, its words and its glide with the bar (ui/toasts/toasts.js, lib/bar-follow.js), without a window.
public class BannerStackTests
{
    static StackCard Card(long n, bool own = false, bool shown = false, bool leaving = false, double at = 0) => new(n, own, shown, leaving, at);

    [Fact]
    public void Three_cards_stand_Mantles_own_first_then_the_newest_and_the_rest_are_counted()
    {
        var p = BannerStack.Pick(new[] { Card(5), Card(4), Card(3), Card(2), Card(1, own: true) }, 0);
        Assert.Equal(new long[] { 1, 5, 4 }, p.On);
        Assert.Equal(2, p.More);
        Assert.Empty(p.Stale);
        var own = BannerStack.Pick(new[] { Card(9), Card(4, own: true), Card(3, own: true) }, 0);
        Assert.Equal(new long[] { 4, 3, 9 }, own.On);                                 // an app's card fills what is left
        Assert.Equal(0, own.More);
    }

    [Fact]
    public void A_leaving_card_takes_no_place_and_is_not_counted()
    {
        var p = BannerStack.Pick(new[] { Card(4, shown: true, leaving: true), Card(3), Card(2), Card(1) }, 0);
        Assert.Equal(new long[] { 3, 2, 1 }, p.On);
        Assert.Equal(0, p.More);
    }

    [Fact]
    public void A_card_that_waited_over_twenty_seconds_is_dropped_but_one_whose_turn_it_is_stands()
    {
        var cards = new[] { Card(5, at: 19000), Card(4, at: 18000), Card(3, at: 17000), Card(2), Card(1, shown: true) };
        Assert.Empty(BannerStack.Pick(cards, 20000).Stale);
        var p = BannerStack.Pick(cards, 20001);
        Assert.Equal(new long[] { 2 }, p.Stale);                                      // one that was on screen is never "stale"
        Assert.Equal(1, p.More);
        Assert.Empty(BannerStack.Pick(new[] { Card(2) }, 90000).Stale);               // there is room: it comes up
        Assert.Empty(BannerStack.Pick(new[] { Card(5), Card(4), Card(3), Card(2), Card(1, own: true) }, 0).Stale);
    }

    [Fact]
    public void The_pointer_holds_the_time_left_and_leaving_gives_at_least_a_second_and_a_half()
    {
        Assert.Equal(2000, BannerStack.Hold(6000, 4000));
        Assert.Equal(0, BannerStack.Hold(6000, 7000));
        Assert.Equal(1500, BannerStack.Resume(200));
        Assert.Equal(4000, BannerStack.Resume(4000));
    }

    [Fact]
    public void A_shorter_stack_waits_for_the_slide_and_a_taller_one_does_not()
    {
        Assert.Equal(260, BannerStack.ShrinkAfter(300, 200, false));
        Assert.Equal(0, BannerStack.ShrinkAfter(200, 300, false));
        Assert.Equal(0, BannerStack.ShrinkAfter(300, 200, true));                     // reduced motion: nothing slides
    }

    static ToastCard App(string opens = "app", string? title = "A title", string? body = "A body", string app = "Example") =>
        new(1, "Some.App", app, null, null, false, title, body, null, null, false, opens, false, null, null, "info", Array.Empty<OwnButton>(), 0);

    [Fact]
    public void The_tooltips_and_the_name_say_what_a_click_does_and_that_nothing_is_lost()
    {
        Assert.Equal("Go to Example (it stays in your notifications)", BannerWords.Card(App()));
        Assert.Equal("Go to Example (it stays in your notifications)", BannerWords.Card(App("none")));
        Assert.Equal("Open it (it stays in your notifications)", BannerWords.Card(App("protocol")));
        Assert.Equal("Go to the app (it stays in your notifications)", BannerWords.Card(App(app: "")));
        Assert.Equal("Close (it stays in your notifications)", BannerWords.Close(App()));
        Assert.Equal("Open your notifications (4 more)", BannerWords.More(4));
        Assert.Equal("Example. A title. A body", BannerWords.Name(App()));
        Assert.Equal("Example. A body", BannerWords.Name(App(title: "")));
        var own = App("none") with { Own = true };
        Assert.Null(BannerWords.Card(own));                                           // it opens nothing
        Assert.Equal("Close", BannerWords.Close(own));
    }

    [Theory]
    [InlineData("harbor notes", "H"), InlineData("  \"7 days\"", "7"), InlineData("\u00c9t\u00e9", "T"), InlineData("\u2026", "?"), InlineData("", "?"), InlineData(null, "?")]
    public void An_app_without_an_icon_gets_its_first_letter_or_digit(string? app, string letter) => Assert.Equal(letter, BannerWords.Letter(app));

    // ---- the glide with the bar

    static readonly SpotRect Work = new(0, 32, 1536, 832);
    static readonly SpotRect Bar = new(208, 802, 1120, 62);
    static BannerCorner At(SpotRect work, SpotRect? bar, params SpotRect[] others) => BannerGlide.Corner(work, 392, 8, bar, 48, others);

    [Fact]
    public void Hidden_the_banners_rest_over_the_parked_pill_and_up_they_clear_the_bar()
    {
        var c = At(Work, Bar);
        Assert.Equal(62, c.Reach);
        Assert.Equal(24, c.Rest);
        Assert.Equal(840, c.Bottom(0));                                               // the card's own 16 DIP inset is above this
        Assert.Equal(802, c.Bottom(1));
        Assert.InRange(840.88 - (c.Bottom(0) - 16), 16, 17);                          // the parked pill's top is 840.88
        var wide = At(new SpotRect(0, 0, 3440, 1440), new SpotRect(1160, 1378, 1120, 62));
        Assert.Equal((0, 0), (wide.Reach, wide.Rest));
        Assert.Equal(1440, wide.Bottom(1));
        Assert.Equal((0, 0), (At(Work, new SpotRect(208, 32, 1120, 62)).Reach, At(Work, null).Reach));   // a bar at the top; no bar
        Assert.Equal((0, 0), (At(Work, Bar, new SpotRect(1236, 754, 300, 110, "card")).Reach, At(Work, Bar, new SpotRect(1236, 754, 300, 110, "card")).Rest));
    }

    [Fact]
    public void A_screen_left_of_and_above_the_main_one_and_fractional_scale_land_on_whole_places()
    {
        var c = At(new SpotRect(-1920, -312, 1920, 1080), new SpotRect(-1120, 706, 1120, 62));
        Assert.Equal((-392, -304), (c.Low.X, c.Low.Y));
        Assert.Equal(706, c.Bottom(1));
        var f = At(Work, new SpotRect(208.4, 801.6, 1120, 62.4));
        Assert.Equal(62, f.Reach);
        Assert.Equal(802, f.Bottom(1));
    }

    [Fact]
    public void A_tall_pop_up_holds_the_banners_back_only_while_the_bar_is_up()
    {
        var c = At(Work, new SpotRect(208, 102, 1120, 762));
        Assert.True(c.At(true).Hide);
        Assert.False(c.At(false).Hide);
    }

    static BannerGlide Glide(bool up = false) => new(p => p, up);

    [Fact]
    public void Up_the_banners_lead_the_bar_and_down_they_trail_it()
    {
        var g = Glide();
        g.Go(true, 560, 1000, false);
        Assert.Equal(336, g.Ms);
        Assert.True(g.Moving(1335));
        Assert.Equal(.5, g.At(1168), 3);
        Assert.Equal(1, g.At(1336));
        Assert.False(g.Moving(1336));
        g.Go(false, 240, 2000, false);
        Assert.Equal(300, g.Ms);
        Assert.Equal(1 - BannerGlide.Accel(.5), g.At(2150), 6);
        Assert.InRange(g.At(2150), .75, 1);                                           // the exit speeds up: most of the way comes last
        Assert.Equal(0, g.At(2300));
    }

    [Fact]
    public void A_turn_half_way_goes_on_from_where_the_banners_are()
    {
        var g = Glide();
        g.Go(true, 560, 0, false);
        double half = g.At(168);
        g.Go(false, 240, 168, false);
        Assert.Equal(half, g.At(168), 6);
        Assert.True(g.At(300) < half);
        Assert.Equal(0, g.At(468));
        g.Go(false, 240, 500, false);
        Assert.False(g.Moving(501));                                                  // already there: nothing runs
    }

    [Fact]
    public void A_banner_that_arrives_while_the_bar_is_leaving_starts_above_it()
    {
        var c = At(Work, Bar);
        var g = Glide(true);
        g.Go(false, 240, 0, false);                                                   // nothing was on screen when it started
        Assert.InRange(c.Bottom(g.At(100)), 802, 815);
        Assert.Equal(840, c.Bottom(g.At(300)));
    }

    [Fact]
    public void A_bar_that_is_simply_there_moves_nothing_over_time()
    {
        var g = Glide();
        g.Go(true, 0, 0, false);
        Assert.False(g.Moving(0));
        Assert.Equal(1, g.At(0));
    }

    [Fact]
    public void With_reduced_motion_the_banners_jump_up_at_once_and_wait_for_the_bar_to_fade_before_they_drop()
    {
        var g = Glide();
        g.Go(true, 560, 0, true);
        Assert.Equal(1, g.At(0));
        g.Go(false, 240, 100, true);
        Assert.Equal(1, g.At(399));
        Assert.Equal(0, g.At(400));
        g.Go(true, 0, 500, true);
        g.Go(false, 240, 600, true);
        g.Go(true, 560, 700, true);                                                   // up again during the hold: it never dropped
        Assert.Equal(1, g.At(700));
        Assert.Equal(1, g.At(2000));
    }

    [Fact]
    public void The_curves_start_at_nothing_end_at_all_and_never_leave_the_range_of_their_samples()
    {
        Assert.Equal(0, BannerGlide.Accel(0));
        Assert.Equal(1, BannerGlide.Accel(1));
        var s = BannerGlide.Sampled(new[] { 0f, .5f, 1.02f, 1f });
        Assert.Equal(0, s(0));
        Assert.Equal(.25, s(1 / 6.0), 3);
        Assert.Equal(1, s(1), 3);
        Assert.All(Enumerable.Range(0, 101), i => Assert.InRange(s(i / 100.0), 0, 1.0201));
    }
}
