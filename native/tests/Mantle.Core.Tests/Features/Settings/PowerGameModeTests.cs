using System;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

// SETM-159: Power & battery's line about Mantle's game mode (settings.js:1047), and the way to its options.
public class PowerGameModeTests
{
    static FakeRoad Pc(string game) => new FakeRoad().Answer("gamemode.state", game);
    static PageTest Open(FakeRoad road) => PageTest.Open("system", PowerPage.Page, road);

    [Theory]
    [InlineData("""{"ok":true,"enabled":true,"watching":true,"on":false,"auto":true}""", "Off · turns on by itself when a game starts")]
    [InlineData("""{"ok":true,"enabled":true,"watching":true,"on":false,"auto":false}""", "Off · turns on only by hand")]
    [InlineData("""{"ok":true,"enabled":true,"watching":true,"on":true,"how":"manual","auto":true}""", "On · turned on by hand")]
    [InlineData("""{"ok":true,"enabled":true,"watching":true,"on":true,"how":"auto","auto":true,"game":{"file":"racer.exe"}}""", "On · racer.exe")]
    [InlineData("""{"ok":true,"enabled":false,"on":false}""", "Switched off in Mantle")]
    public void What_game_mode_is_doing(string game, string said)
    {
        using var t = Open(Pc(game));
        Assert.Equal((said, (string?)null), (t["power.gamemode"].Help, t["power.gamemode"].Reason));
    }

    [Fact]
    public void Not_watched_says_why()
    {
        using var t = Open(Pc("""{"ok":true,"enabled":true,"watching":false,"on":false,"auto":true,"reason":"the helper stopped"}"""));
        Assert.Equal("Off · games are not being watched", t["power.gamemode"].Help);
        Assert.Equal("The helper stopped", t["power.gamemode"].Reason);
    }

    [Fact]
    public void Unreadable_says_why_and_the_button_still_works()
    {
        using var t = Open(Pc("""{"ok":false,"reason":"it is off"}"""));
        Assert.Equal("Game mode could not be read: it is off", t["power.gamemode"].Reason);
        Assert.False(t["power.gamemode"].Disabled);
        t.Page.Press("power.gamemode");
        Assert.Equal(new Place("mantle", null, "mantle.feature.gamemode"), Assert.Single(t.Went));
    }

    [Fact]
    public void It_waits_and_then_follows_the_push()
    {
        var road = new FakeRoad(); var late = road.Hold("gamemode.state");
        using var t = Open(road);
        Assert.Equal("Reading…", t["power.gamemode"].Help);
        late.Reply("""{"ok":true,"enabled":true,"on":false,"auto":true}""");
        Assert.StartsWith("Off", t["power.gamemode"].Help);
        road.Answer("gamemode.state", """{"ok":true,"enabled":true,"on":true,"game":{"file":"racer.exe"}}""");
        road.Push("gamemode.state"); t.AdvanceMs(1000);
        Assert.Equal("On · racer.exe", t["power.gamemode"].Help);
    }

    [Fact]
    public void The_button_lands_on_a_row_the_Mantle_page_has()
    {
        using var t = PageTest.Open("mantle", MantlePage.Page, new MantleFakes("gamemode").Road);
        Assert.True(t.Has("mantle.feature.gamemode"));
    }
}
