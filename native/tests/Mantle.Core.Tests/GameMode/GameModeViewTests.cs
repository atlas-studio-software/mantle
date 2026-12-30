using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.GameMode;
using Xunit;

namespace Mantle.Core.Tests.GameMode;

/// The words of quick settings' game mode row, from the state the feature sends.
public class GameModeViewTests
{
    static GameModeTileView Of(string json) => GameModeView.Of(JsonNode.Parse(json) as JsonObject);
    const string Head = "\"ok\":true,\"enabled\":true,\"on\":true,\"watching\":true";

    [Theory]
    [InlineData("""{"ok":true,"enabled":true,"on":false,"watching":false,"line":"Off. Games change nothing."}""", "Off", false)]
    [InlineData("""{"ok":true,"enabled":true,"on":true,"watching":false,"watchWhy":"starting","line":"Looking for games."}""", "Looking for games", true)]
    [InlineData("""{"ok":true,"enabled":true,"on":true,"watching":true,"open":[],"line":"No game open."}""", "No game open", true)]
    [InlineData("""{"ok":true,"enabled":true,"on":true,"watching":true,"open":["Sample"],"line":"x"}""", "Sample", true)]
    [InlineData("""{"ok":true,"enabled":true,"on":true,"watching":true,"open":["Sample","Other"],"line":"x"}""", "2 games open", true)]
    [InlineData("""{"ok":true,"enabled":true,"on":true,"watching":true,"open":["Sample","Other"],"front":"Other","line":"x"}""", "Other", true)]
    public void The_line_under_the_name_says_what_is_open(string state, string sub, bool on)
    {
        var v = Of(state);
        Assert.Equal((sub, on, false, false), (v.Sub, v.On, v.Dead, v.Warn));
    }

    [Fact]
    public void Not_read_yet_no_answer_and_switched_off_make_the_switch_dead()
    {
        Assert.Equal(("Reading…", true, false), (GameModeView.Of(null).Sub, GameModeView.Of(null).Dead, GameModeView.Of(null).Warn));
        var none = Of("""{"ok":false,"error":"no such command"}""");
        Assert.Equal(("Unavailable", true, true), (none.Sub, none.Dead, none.Warn));
        Assert.NotEmpty(none.Why);
        var off = Of("""{"ok":true,"enabled":false,"on":true}""");
        Assert.Equal(("Switched off", true, false), (off.Sub, off.Dead, off.On));
    }

    [Fact]
    public void What_changed_is_listed_with_how_it_went()
    {
        var v = Of("{" + Head + ""","open":["Sample"],"front":"Sample","line":"Sample is open. Power mode was not changed: no.","changes":[{"key":"power","label":"Power mode","status":"failed","text":"Power mode was not changed: no."},{"key":"hold","label":"Pop-ups","status":"set","text":"They wait."}],"last":{"at":1,"text":"Power mode: Balanced again.","ok":true}}""");
        Assert.Equal([("power", "Failed"), ("hold", "Done")], v.Rows.Select(r => (r.Key, r.Badge)));
        Assert.True(v.Warn);
        Assert.Contains("was not changed", v.Why);
        Assert.Equal("Last: Power mode: Balanced again.", v.Last);
        foreach (var (status, badge) in new[] { ("already", "No change"), ("left", "Left as it is"), ("dry", "Test run") }) Assert.Equal(badge, GameModeView.Badge[status]);
    }

    [Fact]
    public void With_nothing_changed_it_says_where_to_choose()
    {
        var row = Assert.Single(Of("{" + Head + ""","open":[],"line":"No game open.","changes":[]}""").Rows);
        Assert.Equal(("none", "Nothing is changed"), (row.Key, row.Label));
        Assert.Contains("Settings, Gaming, Game Mode", row.Text);
    }

    [Fact]
    public void Trouble_and_not_being_watched_are_shown_as_warnings()
    {
        var back = Of("{" + Head + ""","open":[],"line":"No game open.","warn":"Power mode is not back to Balanced yet: no."}""");
        Assert.Equal((true, "Power mode is not back to Balanced yet: no."), (back.Warn, back.Why));
        var blind = Of("""{"ok":true,"enabled":true,"on":true,"watching":false,"watchWhy":"the helper stopped","line":"Games are not being watched: the helper stopped."}""");
        Assert.Equal((true, "Not watching"), (blind.Warn, blind.Sub));
        Assert.Contains("the helper stopped", blind.Why);
    }

    [Fact]
    public void A_second_click_right_after_the_first_does_nothing()
    {
        Assert.True(GameModeView.SwitchTakes(false, false, -100000, 1000));
        Assert.False(GameModeView.SwitchTakes(false, true, -100000, 1000));
        Assert.False(GameModeView.SwitchTakes(true, false, -100000, 1000));
        Assert.False(GameModeView.SwitchTakes(false, false, 1000, 1000 + GameModeView.SwitchGapMs - 1));
        Assert.True(GameModeView.SwitchTakes(false, false, 1000, 1000 + GameModeView.SwitchGapMs));
    }
}
