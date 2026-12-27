using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Xunit;
using static Mantle.Core.Tests.Features.Settings.SettingsMapTests;

namespace Mantle.Core.Tests.Features.Settings;

public class SettingsNavTests
{
    static SettingsNav Nav() => new(new SettingsMap(
    [
        Sec(new SectionDef("home", "Home") { Group = SectionGroup.Home }, Page("home", "Home")),
        Sec("aa", "Aa", 1, Page("p", "P", new StatusRow("aa.p.x", "X"), new StatusRow("aa.p.y", "Y")), Page("q", "Q")),
        Sec("bb", "Bb", 2, Page("bb", "Bb")),
    ]));

    [Fact]
    public void Back_and_forward_walk_the_pages_and_put_the_scroll_back()
    {
        var n = Nav();
        Assert.False(n.CanBack); Assert.False(n.Back());
        n.Go(new("aa", "p", "aa.p.x")); n.Scroll = 240;
        n.Go(new("bb"));
        Assert.Equal(0, n.Scroll);
        Assert.True(n.Back());
        Assert.Equal(new Spot("aa", "p"), n.At);   // no row: it is not marked a second time
        Assert.Equal(240, n.Scroll);
        Assert.True(n.CanForward); Assert.True(n.Forward());
        Assert.Equal("bb", n.At.Section);
        Assert.False(n.Forward());
        n.Back(); n.Go(new("aa", "q"));             // a new way: what was ahead is gone
        Assert.False(n.CanForward);
    }

    [Fact]
    public void Another_row_of_the_same_page_is_not_a_step()
    {
        var n = Nav();
        n.Go(new("aa", "p", "aa.p.x")); n.Go(new("aa", "p", "aa.p.y"));
        Assert.Equal("aa.p.y", n.At.Row);
        n.Back();
        Assert.Equal(Spot.Home, n.At);
    }

    [Fact]
    public void It_remembers_fifty_places()
    {
        var n = Nav();
        for (var i = 0; i < 80; i++) n.Go(new(i % 2 == 0 ? "aa" : "bb"));
        var back = 0; while (n.Back()) back++;
        Assert.Equal(49, back);
    }

    [Fact]
    public void Back_from_the_results_closes_the_search_over_the_same_page()
    {
        var n = Nav(); var drawn = 0; n.Changed += () => drawn++;
        n.Go(new("aa", "p")); n.Search("night");
        Assert.True(n.Searching);
        n.Search("night");
        Assert.Equal(2, drawn);                     // the same text draws nothing
        Assert.True(n.Back());
        Assert.False(n.Searching); Assert.Equal("p", n.At.Page);
        n.Search("   "); Assert.False(n.Searching);
        n.Search("x"); n.Go(new("bb"));
        Assert.Equal("", n.Query);
    }

    [Fact]
    public void Settings_open_brings_a_place_a_search_or_both()
    {
        var n = Nav();
        n.Open(new JsonObject { ["row"] = "aa.p.x" });
        Assert.Equal(new Spot("aa", "p", "aa.p.x"), n.At);
        n.Open(new JsonObject { ["query"] = "night" });
        Assert.Equal(("night", "p"), (n.Query, n.At.Page));
        n.Open(new JsonObject { ["section"] = "bb", ["query"] = "x" });
        Assert.Equal(("x", "bb"), (n.Query, n.At.Section));
        var drawn = 0; n.Changed += () => drawn++;
        n.Open(new JsonObject());                   // only brought to the front
        Assert.Equal((0, "bb", "x"), (drawn, n.At.Section, n.Query));
    }
}
