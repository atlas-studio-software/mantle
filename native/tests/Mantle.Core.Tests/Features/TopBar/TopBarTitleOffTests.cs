using System.Linq;
using Mantle.Core.Features.TopBar;
using Xunit;

namespace Mantle.Core.Tests.Features.TopBar;

/// <summary>
/// A disabled top-bar title (TOP-021), native v2's treatment (the Product Designer's spec t_907855, EM round 2 E): the
/// press, tooltip, status and slide decisions, and the npp-off fixture the UI test runs on.
/// </summary>
public class TopBarTitleOffTests
{
    static readonly TopBarTitle On = new("m1", "Edit"), Off = new("m2", "Search", Enabled: false), Glyph = new("mantle", "Mantle", Glyph: true);

    [Fact]
    public void A_press_on_a_disabled_title_opens_nothing_and_logs_one_line()
    {
        Assert.True(TopBarTitleOff.PressOpens(On));
        Assert.True(TopBarTitleOff.PressOpens(Glyph));
        Assert.False(TopBarTitleOff.PressOpens(Off));
        Assert.Equal("title pressed: m2 (disabled; nothing opened)", TopBarTitleOff.PressLine("m2"));
        Assert.Equal(4000, TopBarTitleOff.PressTipMs);
    }

    [Fact]
    public void The_tooltip_says_it_isnt_available_replacing_any_other_and_the_glyph_keeps_Mantle()
    {
        Assert.Equal("Search isn't available right now", TopBarTitleOff.TipFor(Off));
        Assert.Null(TopBarTitleOff.TipFor(On));                       // the bar's titles have no tooltip of their own
        Assert.Equal("Mantle", TopBarTitleOff.TipFor(Glyph));
        Assert.Equal("Mantle", TopBarTitleOff.TipFor(Glyph with { Enabled = false }));
        Assert.Equal(("unavailable", ""), (TopBarTitleOff.StatusFor(Off), TopBarTitleOff.StatusFor(On)));
    }

    [Fact]
    public void No_hover_fill_on_a_disabled_title_and_none_on_the_open_one()
    {
        Assert.True(TopBarTitleOff.HoverFill(enabled: true, open: false));
        Assert.False(TopBarTitleOff.HoverFill(enabled: false, open: false));
        Assert.False(TopBarTitleOff.HoverFill(enabled: true, open: true));
    }

    [Fact]
    public void Sliding_onto_a_disabled_title_closes_the_open_menu_and_onto_an_enabled_one_opens_it()
    {
        Assert.Equal(TitleSlide.Close, TopBarTitleOff.Slide(titleMenuOpen: true, sameTitle: false, targetEnabled: false));
        Assert.Equal(TitleSlide.Open, TopBarTitleOff.Slide(true, false, true));
        Assert.Equal(TitleSlide.Open, TopBarTitleOff.Slide(true, false, null));    // "»"
        Assert.Equal(TitleSlide.None, TopBarTitleOff.Slide(true, true, true));     // the open one
        Assert.Equal(TitleSlide.None, TopBarTitleOff.Slide(false, false, false));  // no menu open: a hover only
    }

    [Fact]
    public void The_npp_off_fixture_has_Search_as_m2_disabled_and_every_other_title_enabled()
    {
        var titles = TopBarModel.Titles(TopBarFixtures.Focus("npp-off"), TopBarFixtures.Focus("npp-off")?["menu"]?.AsObject());
        var m2 = titles.Single(t => t.Key == "m2");
        Assert.Equal(("Search", false), (m2.Label, m2.Enabled));
        Assert.All(titles.Where(t => t.Key != "m2"), t => Assert.True(t.Enabled, t.Key + " is disabled"));
        var npp = TopBarModel.Titles(TopBarFixtures.Focus("npp"), TopBarFixtures.Focus("npp")?["menu"]?.AsObject());
        Assert.All(npp, t => Assert.True(t.Enabled, t.Key + " is disabled in the plain npp fixture"));   // the other tests' fixture is unchanged
    }
}
