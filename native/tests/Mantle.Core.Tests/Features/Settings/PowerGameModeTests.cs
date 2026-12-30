using System;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

// SETM-159: Power & battery's line about Mantle's game mode (settings.js:1047), and the way to its page.
public class PowerGameModeTests
{
    static FakeRoad Pc(string game) => new FakeRoad().Answer("gamemode.state", game);
    static PageTest Open(FakeRoad road) => PageTest.Open("system", PowerPage.Page, road);

    [Theory]
    [InlineData("""{"ok":true,"enabled":true,"on":true,"watching":true,"line":"No game open."}""", "No game open.")]
    [InlineData("""{"ok":true,"enabled":true,"on":false,"watching":false,"line":"Off. Games change nothing."}""", "Off. Games change nothing.")]
    [InlineData("""{"ok":true,"enabled":true,"on":true,"watching":true,"line":"Racer is open. Power mode: Best performance (was Balanced)."}""", "Racer is open. Power mode: Best performance (was Balanced).")]
    [InlineData("""{"ok":true,"enabled":false,"on":true,"watching":false,"line":"Turned off in Mantle's list of features."}""", "Turned off in Mantle's list of features.")]
    public void What_game_mode_is_doing(string game, string said)
    {
        using var t = Open(Pc(game));
        Assert.Equal((said, (string?)null), (t["power.gamemode"].Help, t["power.gamemode"].Reason));
    }

    [Fact]
    public void Trouble_and_not_being_watched_are_the_reason()
    {
        using var t = Open(Pc("""{"ok":true,"enabled":true,"on":true,"watching":false,"watchWhy":"the helper stopped","line":"Games are not being watched: the helper stopped."}"""));
        Assert.Contains("the helper stopped", t["power.gamemode"].Reason);
        using var w = Open(Pc("""{"ok":true,"enabled":true,"on":true,"watching":true,"line":"No game open.","warn":"Power mode is not back to Balanced yet: no."}"""));
        Assert.Contains("not back to Balanced", w["power.gamemode"].Reason);
    }

    [Fact]
    public void Unreadable_says_why_and_the_button_still_works()
    {
        using var t = Open(Pc("""{"ok":false,"reason":"it is off"}"""));
        Assert.Equal("Game mode could not be read: it is off", t["power.gamemode"].Reason);
        Assert.False(t["power.gamemode"].Disabled);
        t.Page.Press("power.gamemode");
        Assert.Equal(new Place("gaming", "game-mode"), Assert.Single(t.Went));
    }

    [Fact]
    public void It_waits_and_then_follows_the_push()
    {
        var road = new FakeRoad(); var late = road.Hold("gamemode.state");
        using var t = Open(road);
        Assert.Equal("Reading…", t["power.gamemode"].Help);
        late.Reply("""{"ok":true,"enabled":true,"on":false,"line":"Off. Games change nothing."}""");
        Assert.StartsWith("Off", t["power.gamemode"].Help);
        road.Answer("gamemode.state", """{"ok":true,"enabled":true,"on":true,"watching":true,"line":"Racer is open. Nothing changed."}""");
        road.Push("gamemode.state"); t.AdvanceMs(1000);
        Assert.Equal("Racer is open. Nothing changed.", t["power.gamemode"].Help);
    }
}
