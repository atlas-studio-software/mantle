using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Corners;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

public class MantlePageTests
{
    static PageTest Open(FakeRoad road) => PageTest.Open("mantle", MantlePage.Page, road);
    static PageTest Open(MantleFakes pc) => Open(pc.Road);

    // ---- the header line ----

    [Fact]
    public void The_line_at_the_top_counts_what_is_on_what_needs_attention_and_what_rests()
    {
        var pc = new MantleFakes("clipboard", "notes", "run", "search");
        using var t = Open(pc);
        Assert.Equal(("4 features · 4 on", Tone.Info), (t["mantle.summary"].Label, t["mantle.summary"].Tone));
        pc["notes"] = pc["notes"] with { Ok = false, Reason = "the file is locked" };
        pc["run"] = pc["run"] with { Resting = "a game runs" };
        pc["search"] = pc["search"] with { Enabled = false, Keys = false };
        pc.Road.Push("settings.changed"); t.AdvanceMs(1000);
        Assert.Equal(("4 features · 3 on · 1 needs attention · 1 resting", Tone.Warn), (t["mantle.summary"].Label, t["mantle.summary"].Tone));
        pc["clipboard"] = pc["clipboard"] with { Ok = false, Reason = "the file is locked" };
        pc.Road.Push("settings.changed"); t.AdvanceMs(1000);
        Assert.Contains("2 need attention", t["mantle.summary"].Label);
    }

    [Fact]
    public void A_read_that_fails_says_why_and_draws_no_count()
    {
        using var t = Open(new FakeRoad().Answer("settings.mantle", """{"ok":false,"reason":"the settings file is locked"}""").Answer("features.list", "[]"));
        Assert.False(t.Has("mantle.summary"));
        Assert.Contains(t.Page.View.Rows, r => r.Reason?.Contains("the settings file is locked") == true);
        Assert.True(t["mantle.switcher"].Disabled);
        t.Road.Answer("settings.mantle", new MantleFakes("notes").Answer().ToJsonString()); t.Road.Push("settings.changed"); t.AdvanceMs(1000);
        Assert.Equal("1 feature · 1 on", t["mantle.summary"].Label);
    }

    // ---- the switcher ----

    [Theory]
    [InlineData("mantle.switcher", "altTab", "Alt+Tab", "Mantle's window switcher instead of Windows'")]
    [InlineData("mantle.switcher.winKeys", "winKeys", "Win+N and Win+A", "Mantle's notification center and quick settings panels")]
    public void A_switcher_switch_turns_its_own_keys(string id, string key, string label, string help)
    {
        var pc = new MantleFakes("notes");
        using var t = Open(pc);
        Assert.Equal((label, help, true, null), (t[id].Label, t[id].Help, t[id].Value.On, t[id].Reason));
        t.Page.Change(id, false);
        Assert.Equal($$"""settings.switcher {"{{key}}":false}""", pc.Road.Last("settings.switcher"));
        Assert.Equal((false, null), (t[id].Value.On, t[id].Reason));   // off holds nothing, so there is nothing to explain
    }

    [Theory]
    [InlineData("the keyboard hook did not confirm", "the keyboard hook did not confirm")]
    [InlineData("", "Not live, and no reason came back")]
    public void Switched_on_but_not_live_says_why(string why, string said)
    {
        using var t = Open(new MantleFakes("notes").Switcher(s => { s["altTabLive"] = false; s["altTabReason"] = why; }));
        Assert.Equal((true, said), (t["mantle.switcher"].Value.On, t["mantle.switcher"].Reason), new Loose());
        Assert.Null(t["mantle.switcher.winKeys"].Reason);
    }

    [Fact]
    public void A_switch_that_did_not_move_springs_back_and_an_unhealthy_switcher_says_why()
    {
        var pc = new MantleFakes("notes").Switcher(s => { s["ok"] = false; s["reason"] = "the switcher did not start"; });
        pc.Road.Answer("settings.switcher", """{"ok":false,"reason":"the switch did not move"}""");
        using var t = Open(pc);
        Assert.Equal("the switcher did not start", t["mantle.switcher.health"].Label, ignoreCase: true);
        t.Page.Change("mantle.switcher", false);
        Assert.True(t["mantle.switcher"].Value.On);
        Assert.Contains("the switch did not move", t["mantle.switcher"].Reason, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Alt_Tab_has_one_place_the_switchers_own_group()
    {
        var pc = new MantleFakes("switcher", "notes");
        using var t = Open(pc);
        var card = Assert.Single(t.Page.View.Cards, c => c.Rows.Any(r => r.Id.Contains("switcher")));
        Assert.Equal("Window switcher", card.Title);
        Assert.Equal(["mantle.feature.switcher", "mantle.switcher", "mantle.switcher.winKeys"], card.Rows.Select(r => r.Id));
        Assert.Equal(("Mantle's window switcher", true, Tone.Ok), (t["mantle.feature.switcher"].Label, t["mantle.feature.switcher"].Value.On, t["mantle.feature.switcher"].Tone));
        Assert.True(t.Has("mantle.feature.notes"));
        Assert.Equal("2 features · 2 on", t["mantle.summary"].Label);   // still one of them
    }

    [Fact]
    public void A_switcher_that_is_off_says_so_there_and_is_turned_on_there()
    {
        var pc = new MantleFakes("switcher");
        pc["switcher"] = pc["switcher"] with { Enabled = false, Running = false };
        var keys = new[] { "altTab", "winKeys", "altTabLive", "winKeysLive" };
        pc.Switcher(s => { foreach (var k in keys) s.Remove(k); s["ok"] = false; s["reason"] = "Mantle's switcher settings could not be read (it is not running)"; });
        using var t = Open(pc);
        var row = t["mantle.feature.switcher"];
        Assert.Equal((false, false, null, "Off, so Alt+Tab, Win+N and Win+A are Windows' own. Turn it on to choose below"), (row.Value.On, row.Disabled, row.Reason, row.Info));
        Assert.Equal((true, true), (t["mantle.switcher"].Disabled, t["mantle.switcher.winKeys"].Disabled));
        Assert.False(t.Has("mantle.switcher.health"));   // off is not a fault
        pc.Switcher(s => { foreach (var k in keys) s[k] = true; s["ok"] = true; s["reason"] = null; });
        t.Page.Change("mantle.feature.switcher", true);
        Assert.Equal("""settings.enable {"feature":"switcher","on":true}""", pc.Road.Last("settings.enable"));
        Assert.Equal((true, true, false), (t["mantle.feature.switcher"].Value.On, t["mantle.switcher"].Value.On, t["mantle.switcher"].Disabled));
    }

    [Fact]
    public void A_switcher_that_rests_or_failed_says_why_once()
    {
        var pc = new MantleFakes("switcher").Switcher(s => { s["ok"] = false; s["reason"] = "Mantle's switcher settings could not be read"; });
        pc["switcher"] = pc["switcher"] with { Resting = "a game runs" };
        using var t = Open(pc);
        Assert.Equal(("Resting while a game runs", null, false), (t["mantle.feature.switcher"].Info, t["mantle.feature.switcher"].Reason, t.Has("mantle.switcher.health")));
        pc["switcher"] = pc["switcher"] with { Resting = null, Ok = false, Reason = "the switcher window has not drawn anything yet" };
        pc.Road.Push("settings.changed"); t.AdvanceMs(1000);
        Assert.Contains("has not drawn anything yet", t["mantle.feature.switcher"].Reason);
    }

    [Fact]
    public void Search_finds_the_switcher_and_lands_in_its_group()
    {
        var pc = new MantleFakes("switcher");
        using var t = Open(pc);
        var index = new SettingsSearch(new SettingsMap([SettingsMapTests.Sec("mantle", "Mantle", 1000, MantlePage.Page)]), FakeRoad.Read(pc.Answer().ToJsonString()), []);
        foreach (var words in new[] { "alt tab", "window switcher" })
        {
            var hits = index.For(words).Mantle.Where(h => h.To?.Section == "mantle").ToArray();
            Assert.NotEmpty(hits);
            Assert.All(hits.Where(h => h.To!.Row != null), h => Assert.True(t.Has(h.To!.Row!), h.To!.Row));
        }
    }

    // ---- keep ready ----

    static JsonObject Ready => JsonNode.Parse("""
        {"ok":true,"reason":null,"rows":[
          {"surface":"settings","label":"Mantle Settings","help":"Win+I opens at once. Uses about 45 MB","on":false},
          {"surface":"taskmgr","label":"Task Manager","help":"Ctrl+Shift+Esc opens at once. Uses about 35 MB","on":false},
          {"surface":"files","label":"Files","help":"Win+E opens at once. Uses about 35 MB","on":false}]}
        """)!.AsObject();

    [Fact]
    public void What_stays_ready_is_a_switch_for_each_window_all_off()
    {
        var pc = new MantleFakes("notes") { KeepReady = Ready };
        using var t = Open(pc);
        Assert.Equal("Off: each opens fresh and uses no memory while closed", t["mantle.keepready"].Label);
        Assert.Equal(["Mantle Settings", "Task Manager", "Files"], new[] { "settings", "taskmgr", "files" }.Select(s => t["mantle.keepready." + s].Label));
        Assert.All(new[] { "settings", "taskmgr", "files" }, s => Assert.False(t["mantle.keepready." + s].Value.On));
        Assert.Contains("45 MB", t["mantle.keepready.settings"].Help);
        t.Page.Change("mantle.keepready.files", true);
        Assert.Equal("""settings.keepReady {"surface":"files","on":true}""", pc.Road.Last("settings.keepReady"));
        Assert.True(t["mantle.keepready.files"].Value.On);
        Assert.False(t["mantle.keepready.settings"].Value.On);
    }

    [Fact]
    public void Keep_ready_that_cannot_be_reached_or_was_unreadable_says_so_and_a_refusal_springs_back()
    {
        var pc = new MantleFakes("notes") { KeepReady = JsonNode.Parse("""{"ok":false,"reason":"the keep-ready switches are not reachable from here","rows":[]}""")!.AsObject() };
        using (var t = Open(pc))
        {
            Assert.Equal("the keep-ready switches are not reachable from here", t["mantle.keepready.health"].Label, ignoreCase: true);
            Assert.False(t.Has("mantle.keepready"));
        }
        var set = Ready; set["reason"] = "the saved choices could not be read, so they were moved aside";
        pc.KeepReady = set; pc.Road.Answer("settings.keepReady", """{"ok":false,"reason":"the choice could not be saved"}""");
        using var u = Open(pc);
        Assert.Contains("moved aside", u["mantle.keepready.health"].Label);
        u.Page.Change("mantle.keepready.files", true);
        Assert.False(u["mantle.keepready.files"].Value.On);
        Assert.Contains("could not be saved", u["mantle.keepready.files"].Reason);
    }

    // ---- each feature's own line ----

    [Fact]
    public void Off_unhealthy_and_resting_are_three_different_sentences()
    {
        var pc = new MantleFakes("clipboard", "notes", "run", "search", "snap", "topbar", "files");
        pc["notes"] = pc["notes"] with { Enabled = false, Keys = false };
        pc["run"] = pc["run"] with { Ok = false, Reason = "it could not start" };
        pc["search"] = pc["search"] with { Resting = "a game runs", Keys = false };
        pc["snap"] = pc["snap"] with { Stopped = true, Running = false, Reason = "it failed three times" };
        pc["topbar"] = pc["topbar"] with { Keys = false, KeysReason = "another app holds them" };
        pc["files"] = pc["files"] with { Running = false };
        using var t = Open(pc);
        string Said(string n) { var r = t["mantle.feature." + n]; return $"{r.Tone}: {r.Reason ?? r.Info}{(r.Reason != null ? " (!)" : "")}"; }
        Assert.Equal(
        [
            "Ok: On · Win+V", "None: Off", "Warn: It could not start (!)", "Info: Resting while a game runs",
            "Warn: Stopped: it failed three times (!)", "Warn: On, but its keys are Windows' right now: another app holds them (!)", "Ok: On, starting · Win+E",
        ], new[] { "clipboard", "notes", "run", "search", "snap", "topbar", "files" }.Select(Said), System.StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_refused_switch_springs_back_and_says_why()
    {
        var pc = new MantleFakes("notes");
        pc.Road.Answer("settings.enable", """{"ok":false,"reason":"its switch could not be saved","feature":{"name":"notes","enabled":true}}""");
        using var t = Open(pc);
        t.Page.Change("mantle.feature.notes", false);
        Assert.True(t["mantle.feature.notes"].Value.On);
        Assert.Contains("its switch could not be saved", t["mantle.feature.notes"].Reason, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void No_features_is_said() 
    {
        using var t = Open(new FakeRoad().Answer("settings.mantle", """{"ok":true,"features":[]}""").Answer("features.list", "[]"));
        Assert.Equal("Mantle listed no features", t["mantle.features"].Label);
    }

    // ---- options ----

    const string Odd = """
        {"ok":true,"features":[{"name":"odd","label":"Odd","enabled":ON,"ok":true,"running":true,"options":[
          {"key":"three","label":"Three","type":"choice","value":"a","default":"a","isDefault":true,"choices":[{"value":"a","label":"Ten chars."},{"value":"b","label":"Ten chars."},{"value":"c","label":"Ten chars."}]},
          {"key":"long","label":"Long","type":"choice","value":"a","default":"a","isDefault":true,"choices":[{"value":"a","label":"Ten chars."},{"value":"b","label":"Ten chars."},{"value":"c","label":"Eleven char"}]},
          {"key":"four","label":"Four","type":"choice","value":"a","default":"a","isDefault":true,"choices":[{"value":"a"},{"value":"b"},{"value":"c"},{"value":"d"}]},
          {"key":"name","label":"Name","type":"text","value":"mine","default":"yours","isDefault":false,"placeholder":"Any name"},
          {"key":"size","label":"Size","type":"number","value":7,"default":5,"isDefault":false,"min":1,"max":9,"unit":"MB","help":"How big"},
          {"key":"colour","label":"Colour","type":"color","value":"red","default":"red","isDefault":true}]}]}
        """;

    [Fact]
    public void An_option_is_drawn_by_its_type()
    {
        using var t = Open(new FakeRoad().Answer("settings.mantle", Odd.Replace("ON", "true")).Answer("features.list", "[]"));
        RowView O(string k) => t["mantle.option.odd." + k];
        Assert.Equal((true, false, false), (O("three").Segmented, O("long").Segmented, O("four").Segmented));   // up to 3 choices and 30 characters side by side
        Assert.Equal(("mine", "Any name", "Back to yours"), (O("name").Value.ToString(), ((TextRow)O("name").Def).Placeholder, O("name.reset").Label));
        var n = (NumberRow)O("size").Def;
        Assert.Equal((7, 1, 9, 1, "MB", "How big"), (O("size").Value.Number, n.Min, n.Max, n.Step, n.Unit, O("size").Help));
        Assert.Equal(("Back to 5 MB", "Reset"), (O("size.reset").Label, O("size.reset").Text));
        Assert.Equal("This page cannot edit a \"color\" option yet", O("colour").Reason);
    }

    [Fact]
    public void Options_wait_for_their_feature_to_be_on()
    {
        using var t = Open(new FakeRoad().Answer("settings.mantle", Odd.Replace("ON", "false")).Answer("features.list", "[]"));
        Assert.All(new[] { "three", "long", "four", "name", "name.reset", "size", "size.reset" }, k => Assert.True(t["mantle.option.odd." + k].Disabled, k));
        t.Page.Change("mantle.option.odd.three", "b");
        Assert.Equal(0, t.Road.Count("settings.option"));
    }

    [Fact]
    public void A_refused_option_springs_back_in_the_features_own_words()
    {
        var pc = new MantleFakes("spotify");
        pc.Road.Answer("settings.option", """{"ok":false,"reason":"Trim the hidden Spotify above: must be at least 50 MB"}""");
        using var t = Open(pc);
        var was = t["mantle.option.spotify.trimAboveMB"].Value;
        t.Page.Change("mantle.option.spotify.trimAboveMB", 100);
        Assert.Equal(was, t["mantle.option.spotify.trimAboveMB"].Value);
        Assert.Contains("must be at least 50 MB", t["mantle.option.spotify.trimAboveMB"].Reason);
    }

    // ---- hot corners ----

    static string Corners(CornerTable a, string more = "") => $$"""
        {"enabled":true,"actions":{"tl":"{{a.Of("tl")}}","tr":"{{a.Of("tr")}}","bl":"{{a.Of("bl")}}","br":"{{a.Of("br")}}"},
         "choices":[{{string.Join(",", CornerRules.Actions.Select(x => $$"""{"id":"{{x}}","label":"{{CornerRules.ActionName(x)}}"}"""))}}],"watching":true,"watch":{"ok":true,"reason":""},"fails":{}{{more}}}
        """;

    [Theory]
    [InlineData("tl", "Top-left", "taskview", "lock")]
    [InlineData("tr", "Top-right", "off", "launcher")]
    [InlineData("bl", "Bottom-left", "off", "qs")]
    [InlineData("br", "Bottom-right", "desktop", "off")]
    public void Each_corner_has_its_action(string corner, string label, string usual, string pick)
    {
        var pc = new MantleFakes("corners"); var now = CornerRules.Defaults;
        pc.Road.Answer("corners.state", _ => Corners(now)).Answer("corners.set", a =>
        {
            Assert.Equal(corner, a!["corner"]!.GetValue<string>());
            now = now.With(corner, a["action"]!.GetValue<string>());
            return $$"""{"ok":true,"reason":null,"state":{{Corners(now)}}}""";
        });
        using var t = Open(pc);
        var id = "mantle.corners." + corner;
        Assert.Equal((label, usual, false), (t[id].Label, t[id].Value.Text, t[id].Segmented));
        Assert.Equal("Off|Task view|Show desktop|Launcher|Quick settings|Lock screen", string.Join("|", t[id].Options.Select(o => o.Label)));
        t.Page.Change(id, pick);
        Assert.Equal($$"""corners.set {"corner":"{{corner}}","action":"{{pick}}","via":"Mantle Settings"}""", pc.Road.Last("corners.set"));
        Assert.Equal((pick, null), (t[id].Value.Text, t[id].Reason));
    }

    [Fact]
    public void A_corner_takes_no_second_choice_while_one_is_saved_and_none_while_the_feature_is_off_CORN_100()
    {
        var pc = new MantleFakes("corners"); pc.Road.Answer("corners.state", Corners(CornerRules.Defaults));
        using var t = Open(pc);
        var save = pc.Road.Hold("corners.set");
        t.Page.Change("mantle.corners.tr", "lock");
        Assert.True(t["mantle.corners.tr"].Busy);
        t.Page.Change("mantle.corners.tr", "launcher");
        Assert.Equal((1, true), (pc.Road.Count("corners.set"), pc.Road.Last("corners.set").Contains("\"lock\"", System.StringComparison.Ordinal)));
        var now = CornerRules.Defaults.With("tr", "lock");
        pc.Road.Answer("corners.state", Corners(now));
        save.Reply($$"""{"ok":true,"reason":null,"state":{{Corners(now)}}}""");
        Assert.Equal((false, "lock"), (t["mantle.corners.tr"].Busy, t["mantle.corners.tr"].Value.Text));

        t.Page.Change("mantle.feature.corners", false); t.AdvanceMs(1000);
        Assert.All(new[] { "tl", "tr", "bl", "br" }, c => Assert.True(t["mantle.corners." + c].Disabled, c));
        t.Page.Change("mantle.corners.tl", "off");
        Assert.Equal(1, pc.Road.Count("corners.set"));
    }

    [Theory]
    [InlineData("hot corners")]
    [InlineData("screen corners")]
    [InlineData("mouse corner actions")]
    [InlineData("show desktop")]
    public void Search_finds_the_hot_corners_row_CORN_103(string words)
    {
        var pc = new MantleFakes("corners"); pc.Road.Answer("corners.state", Corners(CornerRules.Defaults));
        using var t = Open(pc);
        var hits = new SettingsSearch(new SettingsMap(Mantle.Generated.SettingsCatalog.All), FakeRoad.Read(pc.Answer().ToJsonString()), []).For(words).Mantle;
        Assert.Contains(hits, h => h.Id == "mantle.corners" && h.To is { Section: "mantle", Row: "mantle.corners" });
        Assert.True(t.Has("mantle.corners"));
        if (words == "hot corners") Assert.Contains(hits, h => h.To is { Section: "personalization", Page: "taskbar" });
    }

    [Fact]
    public void The_corners_line_says_how_and_what_is_wrong()
    {
        var pc = new MantleFakes("corners"); var said = Corners(CornerRules.Defaults);
        pc.Road.Answer("corners.state", _ => said);
        using var t = Open(pc);
        Assert.Equal(("Push the pointer into a screen corner to run its action", null), (t["mantle.corners"].Help, t["mantle.corners"].Reason));
        Assert.False(t.Has("mantle.corners.again"));

        said = Corners(CornerRules.Defaults).Replace("\"watch\":{\"ok\":true,\"reason\":\"\"},\"fails\":{}",
            "\"watch\":{\"ok\":false,\"reason\":\"the pointer could not be read\"},\"fails\":{\"tl\":{\"action\":\"taskview\",\"said\":\"Task View is off\"},\"br\":{\"action\":\"desktop\",\"said\":\"no window moved\"}}");
        pc.Road.Push("corners.state"); t.AdvanceMs(1000);
        Assert.Equal("The corners cannot fire: the pointer could not be read\nThe last try did not run: top-left (Task View is off); bottom-right (no window moved)", t["mantle.corners"].Reason);

        t.Page.Change("mantle.feature.corners", false); t.AdvanceMs(1000);
        Assert.Equal(("Turn Hot corners on to use them", null), (t["mantle.corners"].Help, t["mantle.corners"].Reason));
        Assert.All(new[] { "tl", "tr", "bl", "br" }, c => Assert.True(t["mantle.corners." + c].Disabled));
    }

    [Fact]
    public void Corners_that_cannot_be_read_say_why_and_can_be_read_again()
    {
        var pc = new MantleFakes("corners"); var hold = pc.Road.Hold("corners.state");
        using var t = Open(pc);
        Assert.Equal("Reading hot corners…", t["mantle.corners"].Info);
        hold.Reply("""{"ok":false,"reason":"the file is locked"}""");
        Assert.Equal("Hot corners could not be read: the file is locked", t["mantle.corners"].Reason, ignoreCase: true);
        Assert.False(t.Has("mantle.corners.tl"));
        pc.Road.Answer("corners.state", Corners(CornerRules.Defaults));
        t.Page.Press("mantle.corners.again");
        Assert.True(t.Has("mantle.corners.tl"));

        // resting: its commands are gone, and that is not a missing version of Mantle
        pc["corners"] = pc["corners"] with { Resting = "a game runs" };
        pc.Road.Answer("corners.state", """{"ok":false,"reason":"Mantle has no command called \"corners.state\""}"""); pc.Road.Push("settings.changed"); t.AdvanceMs(1000);
        Assert.Equal("Hot corners could not be read: Resting while a game runs", t["mantle.corners"].Reason);
    }

    [Fact]
    public void The_corners_card_leads_to_the_corners()
    {
        using var t = Open(new MantleFakes("corners"));
        t.Page.Press("mantle.corners.go");
        Assert.Equal([new Place("mantle", null, "mantle.corners")], t.Went);
    }

    /// The kit starts a reason with a capital.
    sealed class Loose : System.Collections.Generic.IEqualityComparer<(bool, string?)>
    {
        public bool Equals((bool, string?) a, (bool, string?) b) => a.Item1 == b.Item1 && string.Equals(a.Item2, b.Item2, System.StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((bool, string?) v) => 0;
    }
}
