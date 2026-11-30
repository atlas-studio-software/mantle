using System.Text.Json.Nodes;
using Mantle.Core.Features.TopBar;
using Xunit;

namespace Mantle.Core.Tests.Features.TopBar;

/// <summary>
/// The Top bar row in quick settings (round 2 C): TopBarQsRow.Of is Electron master 6f5735bb ui/bar/topbarhide.js view,
/// and these are lib/features/topbar-peek.test.js:179-200's row checks, plus the states that file does not check
/// (no answer, resting for a game, switched off, aside for a video / game / lock) and what a press asks for.
/// </summary>
public class TopBarQsRowTests
{
    static JsonObject Base(string extra = "") => JsonNode.Parse("{\"hidden\":true,\"chord\":\"Win+Alt+T\",\"enabled\":true,\"visible\":false,\"stepAside\":true,\"kind\":\"hidden\",\"test\":false" + extra + "}")!.AsObject();
    static JsonObject Shown(string extra = "") => JsonNode.Parse("{\"hidden\":false,\"chord\":\"Win+Alt+T\",\"enabled\":true,\"visible\":true,\"stepAside\":false,\"kind\":null,\"peek\":{\"ok\":null,\"watching\":false,\"shown\":false}" + extra + "}")!.AsObject();

    [Fact]
    public void Hidden_says_the_top_edge_peeks_and_names_the_chord_as_the_way_back_not_as_a_warning()
    {
        var v = TopBarQsRow.Of(Base(",\"peek\":{\"ok\":true,\"reason\":null,\"watching\":true,\"shown\":false}"));
        Assert.Equal(("Hidden · point at the top to peek", TopBarQsRow.Show, false, true, false), (v.Sub, v.Label, v.Warn, v.Hidden, v.Dead));
        Assert.Contains("Win+Alt+T or Show top bar brings it back for good", v.Why);
        Assert.True(v.Sub.Length <= 36);   // one ellipsised line
        Assert.Equal("Show the top bar again and give it back its strip at the top of the screen (Win+Alt+T)", v.Title);
    }

    [Fact]
    public void A_peek_watch_that_cannot_work_gets_a_warning_line_with_its_reason_and_the_sub_names_the_chord()
    {
        var v = TopBarQsRow.Of(Base(",\"peek\":{\"ok\":false,\"reason\":\"the cursor position could not be read (denied)\",\"watching\":true,\"shown\":false}"));
        Assert.True(v.Warn);
        Assert.Equal("Pointing at the top edge cannot peek at it: the cursor position could not be read (denied)", v.Why);
        Assert.Equal("Hidden · Win+Alt+T to show", v.Sub);
        var old = TopBarQsRow.Of(Base());   // no peek state: still hidden with a way back
        Assert.Equal((true, TopBarQsRow.Show, false), (old.Hidden, old.Label, old.Warn));
    }

    [Fact]
    public void Shown_and_every_step_aside_say_what_has_the_screen()
    {
        var shown = TopBarQsRow.Of(Shown());
        Assert.Equal(("Shown · Win+Alt+T hides it", TopBarQsRow.Hide, "", false), (shown.Sub, shown.Label, shown.Why, shown.Dead));
        Assert.Equal("Hide the top bar; maximised windows get the whole screen (Win+Alt+T shows it again)", shown.Title);
        string Aside(string kind, string more = "") { var st = Shown(more); st["stepAside"] = true; st["kind"] = kind; return TopBarQsRow.Of(st).Sub; }
        var full = Shown(",\"full\":{\"app\":\"Quartz\"},\"signal\":\"Quartz is full screen; the top bar stepped aside until it leaves full screen\"");
        full["stepAside"] = true; full["kind"] = "full";
        var fv = TopBarQsRow.Of(full);
        Assert.Equal(("Aside · Quartz full screen", TopBarQsRow.Hide), (fv.Sub, fv.Label));
        Assert.Contains("stepped aside until it leaves full screen", fv.Why);
        Assert.Equal("Aside · a window full screen", Aside("full"));
        Assert.Equal("Aside · a video full screen", Aside("video"));
        Assert.Equal("Aside · Chrome full screen", Aside("video", ",\"video\":{\"app\":\"Chrome\"}"));
        Assert.Equal("Aside · a game", Aside("game"));
        Assert.Equal("Aside · a game", Aside("run"));
        Assert.Equal("Aside · locked", Aside("lock"));
        var other = Shown(); other["chord"] = "Ctrl+Q";
        Assert.Equal("Shown · Ctrl+Q hides it", TopBarQsRow.Of(other).Sub);   // the chord the feature names
    }

    [Fact]
    public void No_answer_resting_and_switched_off_say_why_and_the_button_is_dead_when_it_can_do_nothing()
    {
        var none = TopBarQsRow.Of(null);
        Assert.Equal((true, "Unavailable", "The top bar did not answer", true), (none.Dead, none.Sub, none.Why, none.Warn));
        var err = TopBarQsRow.Of(new JsonObject { ["error"] = "no such command" });
        Assert.Equal(("The top bar did not answer: no such command", true), (err.Why, err.Dead));
        var rest = TopBarQsRow.Of(new JsonObject { ["error"] = "Top bar is resting while a game runs; it is back when the game exits" });
        Assert.Equal((true, "Resting · a game runs", false), (rest.Dead, rest.Sub, rest.Warn));   // the design, not a fault
        var off = Shown(); off["enabled"] = false;
        var ov = TopBarQsRow.Of(off);
        Assert.Equal((true, "Switched off in the tray", TopBarQsRow.Hide, true), (ov.Dead, ov.Sub, ov.Label, ov.Warn));
        var offHidden = Base(); offHidden["enabled"] = false;
        var oh = TopBarQsRow.Of(offHidden);
        Assert.Equal((false, "Hidden · switched off in the tray", TopBarQsRow.Show), (oh.Dead, oh.Sub, oh.Label));   // showing is remembered
        Assert.Equal("The top bar is switched off in Mantle's tray menu", oh.Why);
    }

    [Fact]
    public void A_press_asks_for_the_other_state_and_nothing_while_dead_or_busy()
    {
        Assert.True(TopBarQsRow.PressWants(TopBarQsRow.Of(Shown()), false));    // shown: hide it
        Assert.False(TopBarQsRow.PressWants(TopBarQsRow.Of(Base()), false));    // hidden: show it
        Assert.Null(TopBarQsRow.PressWants(TopBarQsRow.Of(Shown()), true));     // one at a time
        Assert.Null(TopBarQsRow.PressWants(TopBarQsRow.Of(null), false));       // dead
        Assert.Equal("The top bar could not be hidden: it is resting", TopBarQsRow.Failed(true, "it is resting"));
        Assert.Equal("The top bar could not be shown: no reason came back", TopBarQsRow.Failed(false, null));
    }
}
