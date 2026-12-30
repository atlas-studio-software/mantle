using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// Settings, Gaming, Game Mode: the switch, what is happening now, the games with their choices, and adding one. Made-up answers.
public class GameModePageTests
{
    const string P = "gaming.game-mode.", Racer = "racer_exe";

    /// A made-up game mode that remembers what was chosen.
    sealed class Fake
    {
        public readonly JsonObject State = JsonNode.Parse("""
            {"ok":true,"enabled":true,"on":true,"dry":false,"watching":true,"watchWhy":null,"open":[],"front":null,"line":"No game open.","warn":null,"changes":[],
             "last":null,"hold":false,"hiddenGames":0,"games":[{"exe":"racer.exe","name":"Racer","builtin":true,"open":false,"power":""},{"exe":"mine.exe","name":"My game","builtin":false,"open":true,"power":"balanced"}]}
            """)!.AsObject();
        public readonly FakeRoad Road = new();
        public Fake()
        {
            string Now() => State.ToJsonString();
            JsonObject Game(JsonObject? a) => State["games"]!.AsArray().OfType<JsonObject>().First(g => (string)g["exe"]! == (string)a!["exe"]!);
            Road.Answer("gaming.get", """{"ok":true,"values":{"gameMode":{"on":true}}}""").Answer("gaming.set", """{"ok":true}""")
                .Answer("gamemode.state", _ => Now())
                .Answer("gamemode.programs", """{"ok":true,"programs":[{"exe":"sample.exe","name":"sample","title":"Sample window"}]}""")
                .Answer("gamemode.set", a => { State["on"] = a!["on"]!.DeepClone(); return Now(); })
                .Answer("gamemode.hold", a => { State["hold"] = a!["on"]!.DeepClone(); return Now(); })
                .Answer("gamemode.profile", a => { Game(a)["power"] = a!["value"]!.DeepClone(); return Now(); })
                .Answer("gamemode.remove", a => { State["games"]!.AsArray().Remove(Game(a)); State["hiddenGames"] = 1; return Now(); })
                .Answer("gamemode.restore", _ => { State["hiddenGames"] = 0; return Now(); })
                .Answer("gamemode.add", a => { State["games"]!.AsArray().Add((JsonNode?)new JsonObject { ["exe"] = (string)a!["exe"]!, ["name"] = (string?)a["name"] ?? "x", ["builtin"] = false, ["open"] = false, ["power"] = "" }); return Now(); })
                .Answer("settings.enable", _ => { State["enabled"] = true; return """{"ok":true}"""; });
        }
        public PageTest Open() => PageTest.Open("gaming", GameModePage.Page, Road);
        public void Say(string json) { foreach (var (k, v) in JsonNode.Parse(json)!.AsObject()) State[k] = v?.DeepClone(); Road.Push("gamemode.state"); }
    }

    [Fact]
    public void The_switch_shows_and_sends_and_the_line_under_it_follows()
    {
        var f = new Fake(); using var t = f.Open();
        Assert.True(t[P + "mantle"].Value.On);
        Assert.Equal(("No game open.", (string?)null), (t[P + "mantle"].Help, t[P + "mantle"].Reason));
        f.Say("""{"front":"Racer","line":"Racer is open. Power mode: Best performance (was Balanced).","changes":[{"key":"power","label":"Power mode","status":"set","text":"x"}]}""");
        Assert.Equal("Racer is open. Power mode: Best performance (was Balanced).", t[P + "mantle"].Help);
        t.Page.Change(P + "mantle", false);
        Assert.Equal("""gamemode.set {"on":false}""", f.Road.Last("gamemode.set"));
        Assert.False(t[P + "mantle"].Value.On);
        Assert.Equal(0, f.Road.Count("settings.enable"));
    }

    [Fact]
    public void What_went_wrong_is_the_reason_not_a_quiet_line()
    {
        var f = new Fake(); using var t = f.Open();
        f.Say("""{"front":"Racer","line":"Racer is open. Power mode was not changed: no.","changes":[{"key":"power","label":"Power mode","status":"failed","text":"x"}]}""");
        Assert.Contains("was not changed: no", t[P + "mantle"].Reason);
        f.Say("""{"front":null,"line":"No game open.","changes":[],"warn":"Power mode is not back to Balanced yet: no."}""");
        Assert.Contains("not back to Balanced", t[P + "mantle"].Reason);
        f.Say("""{"warn":null,"watching":false,"watchWhy":"the helper stopped","line":"Games are not being watched: the helper stopped."}""");
        Assert.Contains("the helper stopped", t[P + "mantle"].Reason);
        f.Say("""{"watchWhy":"starting","line":"Looking for games."}""");
        Assert.Null(t[P + "mantle"].Reason);
    }

    [Fact]
    public void Switched_off_in_the_list_of_features_the_switch_turns_both_on()
    {
        var f = new Fake(); f.State["enabled"] = false; using var t = f.Open();
        Assert.False(t[P + "mantle"].Value.On);
        Assert.Contains("list of features", t[P + "mantle"].Help);
        t.Page.Change(P + "mantle", true);
        Assert.Equal("""settings.enable {"feature":"gamemode","on":true}""", f.Road.Last("settings.enable"));
        Assert.Equal("""gamemode.set {"on":true}""", f.Road.Last("gamemode.set"));
        Assert.True(t[P + "mantle"].Value.On);
    }

    [Fact]
    public void A_refusal_is_shown_in_its_own_words()
    {
        var f = new Fake(); using var t = f.Open();
        f.Road.Answer("gamemode.set", """{"ok":false,"error":"It was not saved: the disk is full","watchWhy":"starting","on":true}""");
        t.Page.Change(P + "mantle", false);
        Assert.Contains("the disk is full", t[P + "mantle"].Reason);
        Assert.True(t[P + "mantle"].Value.On);
        f.Road.Answer("gamemode.state", """{"ok":false,"reason":"it is still starting"}"""); f.Road.Push("gamemode.state");
        Assert.Contains("it is still starting", t[P + "games"].Reason);
    }

    [Fact]
    public void Mantles_pop_ups_wait_only_when_asked()
    {
        var f = new Fake(); using var t = f.Open();
        Assert.False(t[P + "hold"].Value.On);
        t.Page.Change(P + "hold", true);
        Assert.Equal("""gamemode.hold {"on":true}""", f.Road.Last("gamemode.hold"));
        Assert.True(t[P + "hold"].Value.On);
    }

    [Fact]
    public void Each_game_shows_its_choice_and_a_new_one_is_sent()
    {
        var f = new Fake(); using var t = f.Open();
        Assert.Equal(["Racer", "My game"], t[P + "games"].Items.Select(i => i.Item.Label));
        var racer = t.ItemOf(P + "games", Racer).Item;
        Assert.Equal(("Change nothing", "racer.exe"), (racer.Value, racer.Help));
        var mine = t[P + "games"].Items[1].Item;
        Assert.Equal(("Power mode: Balanced", "mine.exe · open now"), (mine.Value, mine.Help));
        Assert.DoesNotContain("mine", mine.Key);   // the key reaches the log; a game the user added is not named there
        t.Page.Press(P + "games", "choose", Racer);
        var choice = P + "game." + Racer + ".power";
        Assert.Equal("none", t[choice].Value.Text);
        Assert.Equal(["Change nothing", "Best performance", "Balanced"], t[choice].Options.Select(o => o.Label));
        t.Page.Change(choice, "performance");
        Assert.Equal("""gamemode.profile {"exe":"racer.exe","kind":"power","value":"performance"}""", f.Road.Last("gamemode.profile"));
        Assert.Equal("Power mode: Best performance", t.ItemOf(P + "games", Racer).Item.Value);
        t.Page.Change(choice, "none");
        Assert.Equal("""gamemode.profile {"exe":"racer.exe","kind":"power","value":""}""", f.Road.Last("gamemode.profile"));
        Assert.Equal("Change nothing", t.ItemOf(P + "games", Racer).Item.Value);
    }

    [Fact]
    public void A_removed_built_in_game_can_be_put_back()
    {
        var f = new Fake(); using var t = f.Open();
        Assert.False(t.Has(P + "restore"));
        t.Page.Press(P + "games", "remove", Racer);
        Assert.Equal("""gamemode.remove {"exe":"racer.exe"}""", f.Road.Last("gamemode.remove"));
        f.Road.Push("gamemode.state");
        Assert.Single(t[P + "games"].Items);
        Assert.StartsWith("1 game from Mantle's own list", t[P + "restore"].Help);
        t.Page.Press(P + "restore");
        f.Road.Push("gamemode.state");
        Assert.Equal(1, f.Road.Count("gamemode.restore"));
        Assert.False(t.Has(P + "restore"));
    }

    [Fact]
    public void A_game_is_added_from_what_is_open_or_by_its_program_name()
    {
        var f = new Fake(); using var t = f.Open();
        Assert.True(t[P + "add"].Disabled);
        Assert.Equal(["Choose a program", "Sample window (sample.exe)"], t[P + "open"].Options.Select(o => o.Label));
        t.Page.Change(P + "open", "sample.exe");
        Assert.False(t[P + "add"].Disabled);
        t.Page.Press(P + "add");
        Assert.Equal("""gamemode.add {"exe":"sample.exe","name":"sample"}""", f.Road.Last("gamemode.add"));
        Assert.Equal("none", t[P + "open"].Value.Text);
        Assert.True(t[P + "add"].Disabled);
        t.Page.Change(P + "exe", " typed.exe ");
        t.Page.Press(P + "add");
        Assert.Equal("""gamemode.add {"exe":"typed.exe"}""", f.Road.Last("gamemode.add"));
        Assert.Equal(4, t[P + "games"].Items.Count);
        f.Road.Answer("gamemode.add", """{"ok":false,"error":"steam.exe is a launcher, not a game"}""");
        t.Page.Change(P + "exe", "steam.exe");
        t.Page.Press(P + "add");
        Assert.Contains("is a launcher", t[P + "add"].Reason);
        Assert.Equal("steam.exe", t[P + "exe"].Value.Text);   // a refusal keeps what was typed
    }

    [Fact]
    public void Open_programs_that_cannot_be_read_say_so_and_typing_still_works()
    {
        var f = new Fake(); f.Road.Answer("gamemode.programs", """{"ok":false,"reason":"the helper stopped"}"""); using var t = f.Open();
        Assert.Contains("the helper stopped", t[P + "open"].Reason);
        t.Page.Change(P + "exe", "typed.exe");
        Assert.False(t[P + "add"].Disabled);
    }

    [Fact]
    public void What_the_last_game_changed_is_kept_on_the_page()
    {
        var f = new Fake(); using var t = f.Open();
        Assert.False(t.Has(P + "last"));
        f.Say("""{"last":{"at":1,"text":"Power mode: Balanced again.","ok":true}}""");
        Assert.Equal("Power mode: Balanced again.", t[P + "last"].Help);
    }
}
