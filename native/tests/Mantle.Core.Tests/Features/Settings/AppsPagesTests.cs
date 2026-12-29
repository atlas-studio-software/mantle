using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Player;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// Apps: every read, every change, and the questions before an uninstall. Made-up apps only; nothing is ever uninstalled.
public class AppsPagesTests
{
    const string In = "apps.installed", De = "apps.defaults", Fe = "apps.features", St = "apps.startup";
    static PageTest Open(PageDef page, FakeRoad road) => PageTest.Open("applist", page, road);

    static string Installed(string extra = "") => """
        {"ok":true,"win32":2,"store":1,"sizing":false,"problems":[],"drives":["C:","D:"],"items":[
          {"key":"m:alpha","name":"Alpha","publisher":"Beta Works","version":"1.2","installed":1700000000000,"kind":"desktop","scope":"machine","drive":"C:","size":1048576,"canModify":true,"canUninstall":true},
          {"key":"u:zed","name":"Zed","publisher":"Alder","installed":1600000000000,"kind":"desktop","scope":"user","drive":"D:","size":9437184,"canUninstall":false,"uninstallWhy":"it has no uninstaller"},
          {"key":"s:notes","name":"notes","kind":"store","scope":"user","drive":"C:","canUninstall":true}]EXTRA}
        """.Replace("EXTRA", extra);
    static FakeRoad Apps(string extra = "") => new FakeRoad().Answer("apps.installed", Installed(extra));
    static string Names(PageTest t) => string.Join(",", t[In].Items.Select(i => i.Item.Label));

    [Fact]
    public void Installed_apps_are_counted_listed_and_described()
    {
        using var t = Open(InstalledPage.Page, Apps());
        Assert.Equal("""apps.installed {"sizes":true}""", t.Road.Last("apps.installed"));
        Assert.Equal("3 apps", t[In + ".count"].Value.Text);
        Assert.StartsWith("2 desktop and 1 Store apps · ", t[In + ".count"].Help);
        Assert.EndsWith(" shown", t[In + ".count"].Help);
        Assert.Equal("Alpha,notes,Zed", Names(t));
        var alpha = t.ItemOf(In, "m:alpha");
        Assert.StartsWith("Beta Works · Version 1.2 · Installed ", alpha.Item.Help);
        Assert.EndsWith(" · C: drive", alpha.Item.Help);
        Assert.Equal(["modify", "uninstall"], alpha.Actions.Select(a => a.Id));
        Assert.Contains("For you only", t.ItemOf(In, "u:zed").Item.Help);
        Assert.StartsWith("Store app", t.ItemOf(In, "s:notes").Item.Help);
        Assert.Equal("—", t.ItemOf(In, "s:notes").Item.Value);
        Assert.StartsWith("it has no uninstaller", t.ItemOf(In, "u:zed").Reason);
        Assert.True(t.ItemOf(In, "u:zed").Actions.Single().Disabled);
    }

    [Fact]
    public void Installed_apps_are_searched_sorted_and_filtered_by_drive_without_asking_again()
    {
        using var t = Open(InstalledPage.Page, Apps());
        t.Page.Change(In + ".sort", "size"); Assert.Equal("Zed,Alpha,notes", Names(t));
        t.Page.Change(In + ".sort", "date"); Assert.Equal("Alpha,Zed,notes", Names(t));
        t.Page.Change(In + ".sort", "publisher"); Assert.Equal("Zed,Alpha,notes", Names(t));
        Assert.Equal(["All drives", "C: drive", "D: drive"], t[In + ".drive"].Options.Select(o => o.Label));
        t.Page.Change(In + ".drive", "D:"); Assert.Equal("Zed", Names(t));
        Assert.Equal("1 of 3 apps", t[In + ".count"].Value.Text);
        t.Page.Change(In + ".drive", "all"); t.Page.Change(In + ".search", "WORKS"); Assert.Equal("Alpha", Names(t));
        t.Page.Change(In + ".search", "nothing like it");
        Assert.Empty(t[In].Items); Assert.Equal("No app matches \"nothing like it\"", t[In].Empty);
        Assert.Equal(1, t.Road.Count("apps.installed"));
    }

    [Fact]
    public void The_list_is_read_again_every_three_seconds_only_while_something_is_going_on()
    {
        string now = Installed(); now = now.Replace("\"sizing\":false", "\"sizing\":true");
        var road = new FakeRoad().Answer("apps.installed", _ => now);
        using var t = Open(InstalledPage.Page, road);
        Assert.StartsWith("Adding up the Store apps' folders", t[In + ".count"].Info);
        t.AdvanceMs(3000); Assert.Equal(2, road.Count("apps.installed"));
        now = Installed();
        t.AdvanceMs(3000); int n = road.Count("apps.installed");
        t.AdvanceMs(30000); Assert.Equal(n, road.Count("apps.installed"));
        Assert.Null(t[In + ".count"].Info);
    }

    [Fact]
    public void Uninstall_first_asks_what_would_run_and_only_then_sends_the_apps_key()
    {
        var road = Apps().Answer("apps.uninstall", a => a!["dryRun"] != null ? """{"ok":true,"would":"run its own uninstaller"}""" : """{"ok":true}""");
        using var t = Open(InstalledPage.Page, road);
        t.Page.Press(In, "uninstall", "m:alpha");
        Assert.Equal("""apps.uninstall {"key":"m:alpha","dryRun":true}""", road.Last("apps.uninstall"));
        var asked = t.ItemOf(In, "m:alpha");
        Assert.StartsWith("Uninstall Alpha? Mantle will run its own uninstaller", asked.Reason);
        Assert.Equal(["Uninstall", "Keep"], asked.Actions.Select(a => a.Text));
        int reads = road.Count("apps.installed");
        t.Page.Press(In, "yes", "m:alpha");
        Assert.Equal("""apps.uninstall {"key":"m:alpha"}""", road.Last("apps.uninstall"));
        Assert.Equal(["Modify", "Uninstall"], t.ItemOf(In, "m:alpha").Actions.Select(a => a.Text));
        t.AdvanceMs(1500); Assert.True(road.Count("apps.installed") > reads);
        // two minutes of looking again, then it rests
        t.AdvanceMs(130000); int later = road.Count("apps.installed");
        Assert.InRange(later - reads, 38, 44);
        t.AdvanceMs(60000); Assert.Equal(later, road.Count("apps.installed"));
    }

    [Fact]
    public void Keep_takes_the_question_away_and_sends_nothing()
    {
        var road = Apps().Answer("apps.uninstall", """{"ok":true,"would":"ask Windows to remove it"}""");
        using var t = Open(InstalledPage.Page, road);
        t.Page.Press(In, "uninstall", "s:notes");
        Assert.StartsWith("Remove notes and its data from your account? Mantle will ask Windows to remove it", t.ItemOf(In, "s:notes").Reason);
        t.Page.Press(In, "no", "s:notes");
        Assert.Null(t.ItemOf(In, "s:notes").Reason);
        Assert.Equal(1, road.Count("apps.uninstall"));
    }

    [Fact]
    public void Modify_asks_the_same_way_and_a_plan_that_cannot_run_says_why()
    {
        string plan = """{"ok":true,"would":"open its setup"}""";
        var road = Apps().Answer("apps.modify", _ => plan).Answer("apps.uninstall", """{"ok":true,"would":"x","wouldRefuse":"its uninstaller is missing"}""");
        using var t = Open(InstalledPage.Page, road);
        t.Page.Press(In, "modify", "m:alpha");
        Assert.StartsWith("Modify Alpha? Mantle will open its setup", t.ItemOf(In, "m:alpha").Reason);
        Assert.Equal(["Modify", "Keep"], t.ItemOf(In, "m:alpha").Actions.Select(a => a.Text));
        t.Page.Press(In, "yes", "m:alpha");
        Assert.Equal("""apps.modify {"key":"m:alpha"}""", road.Last("apps.modify"));
        t.Page.Press(In, "uninstall", "m:alpha");
        Assert.StartsWith("Uninstall cannot run: its uninstaller is missing", t.ItemOf(In, "m:alpha").Reason);
        Assert.Equal(["OK"], t.ItemOf(In, "m:alpha").Actions.Select(a => a.Text));
        t.Page.Press(In, "no", "m:alpha");
        Assert.Equal(1, road.Count("apps.uninstall"));
    }

    [Fact]
    public void A_removal_shows_while_it_runs_and_says_why_it_failed()
    {
        string now = Installed(""","removal":{"key":"m:alpha","running":true}""");
        var road = new FakeRoad().Answer("apps.installed", _ => now);
        using var t = Open(InstalledPage.Page, road);
        Assert.Equal("Removing it…", t.ItemOf(In, "m:alpha").Item.Help);
        Assert.All(t.ItemOf(In, "m:alpha").Actions, a => Assert.True(a.Disabled));
        now = Installed(""","removal":{"key":"m:alpha","running":false,"error":"the uninstaller stopped"}""");
        t.AdvanceMs(3000);
        Assert.StartsWith("It was not removed: the uninstaller stopped", t.ItemOf(In, "m:alpha").Reason);
    }

    [Fact]
    public void Advanced_settings_show_and_share_across_devices_is_sent()
    {
        string share = """{"value":1,"set":false}""";
        var road = new FakeRoad()
            .Answer("apps.advanced", _ => """{"ok":true,"source":{"words":"Anywhere","readOnly":"Windows keeps it"},"archive":{"on":true,"readOnly":"Windows keeps it"},"aliases":["wt.exe"],"aliasReadOnly":"Only shown","share":""" + share + "}")
            .Answer("apps.advancedSet", _ => { share = """{"value":2,"set":true}"""; return """{"ok":true,"now":2}"""; });
        using var t = Open(AdvancedAppsPage.Page, road);
        Assert.Equal("Anywhere", t["apps.advanced.source"].Value.Text);
        Assert.Equal("On", t["apps.advanced.archive"].Value.Text);
        Assert.Equal("wt.exe", t["apps.advanced.aliases"].Items.Single().Item.Label);
        Assert.StartsWith("Not set yet", t["apps.advanced.share"].Info);
        t.Page.Change("apps.advanced.share", "2");
        Assert.Equal("""apps.advancedSet {"name":"share","value":2}""", road.Last("apps.advancedSet"));
        Assert.Equal("2", t["apps.advanced.share"].Value.Text); Assert.Null(t["apps.advanced.share"].Info);
        share = """{"value":0,"set":true,"locked":"A policy sets it"}""";
        using var locked = Open(AdvancedAppsPage.Page, road);
        Assert.True(locked["apps.advanced.share"].Disabled); Assert.StartsWith("A policy sets it", locked["apps.advanced.share"].Reason);
    }

    [Fact]
    public void Default_apps_are_shown_with_why_and_searched()
    {
        var road = new FakeRoad().Answer("apps.defaults", """
            {"ok":true,"ucpd":{"readOnly":"Windows guards these choices"},"browser":"Quartz","mail":null,"pdf":"Reader",
             "files":[{"name":".jpg","type":"JPEG image","app":"Photos","chosen":true},{"name":".xyz","type":"XYZ file"}],"links":[{"name":"mailto","app":"Mailer"}]}
            """);
        using var t = Open(DefaultAppsPage.Page, road);
        Assert.Equal("Read only", t[De].Value.Text); Assert.StartsWith("Windows guards these choices", t[De].Info);
        Assert.Equal("Quartz", t[De + ".browser"].Value.Text); Assert.Equal("Not set", t[De + ".mail"].Value.Text);
        Assert.Equal("JPEG image · Chosen by you", t[De + ".files"].Items[0].Item.Help);
        Assert.Equal("No default app", t[De + ".files"].Items[1].Item.Value);
        t.Page.Change(De + ".search", "photos");
        Assert.Equal(".jpg", t[De + ".files"].Items.Single().Item.Label);
        Assert.Equal("No link type matches", t[De + ".links"].Empty);
    }

    [Fact]
    public void Default_apps_says_what_setting_up_the_player_adds_and_changes_only_on_a_press()
    {
        static string State(bool there, bool current, bool undo, string? note = null) => new JsonObject { ["ok"] = true, ["registered"] = there, ["current"] = current, ["undo"] = undo, ["note"] = note, ["lines"] = new JsonArray("HKCU one", "HKCU two") }.ToJsonString();
        string now = State(false, false, false);
        var road = new FakeRoad().Answer("apps.defaults", """{"ok":true}""").Answer("player.defaults", a =>
        {
            switch ((string?)a?["op"])
            {
                case "use": now = State(true, true, true); return """{"ok":true,"note":"Pick it there"}""";
                case "undo": now = State(false, false, false); return """{"ok":true}""";
                default: return now;
            }
        });
        using var t = Open(DefaultAppsPage.Page, road);
        Assert.Equal("Not set up", t[De + ".player"].Value.Text);
        var adds = t[De + ".player.adds"].Items.Select(i => i.Item).ToArray(); string count = new PlayerDefaults("made-up.exe").Plan().Count + " entries";
        Assert.Equal(string.Join(" ", PlayerDefaults.Video), adds[0].Help); Assert.Equal(string.Join(" ", PlayerDefaults.Audio), adds[1].Help); Assert.StartsWith(count, adds[2].Label);
        t.Page.Change(De + ".player.all", true); Assert.Equal(["HKCU one", "HKCU two"], t[De + ".player.lines"].Items.Select(i => i.Item.Label));
        Assert.Equal("Set up", t[De + ".player.use"].Text); Assert.Contains(count, t[De + ".player.use"].Info);
        Assert.True(t[De + ".player.undo"].Disabled); t.Page.Press(De + ".player.undo");
        Assert.DoesNotContain(road.Calls, c => c.Contains("undo") || c.Contains("\"use\""));

        t.Page.Press(De + ".player.use"); Assert.Equal(1, road.Calls.Count(c => c.Contains("\"use\"")));
        Assert.Equal("In Windows' list", t[De + ".player"].Value.Text); Assert.Equal("Open Default apps", t[De + ".player.use"].Text); Assert.Contains("Pick it there", t[De + ".player.use"].Info);
        Assert.False(t[De + ".player.undo"].Disabled); t.Page.Press(De + ".player.undo"); Assert.Equal("Not set up", t[De + ".player"].Value.Text);

        // entries another copy of Mantle made: said, and Set up is offered again
        now = State(true, false, true, PlayerDefaults.OtherCopy);
        using var old = Open(DefaultAppsPage.Page, road); Assert.Equal(PlayerDefaults.OtherCopy, old[De + ".player"].Info); Assert.Equal("Set up", old[De + ".player.use"].Text);
        now = """{"ok":true,"dryRun":true,"registered":false}""";
        using var test = Open(DefaultAppsPage.Page, road); Assert.Equal("Test run: Set up and Undo change nothing", test[De + ".player"].Info);

        using var bad = Open(DefaultAppsPage.Page, new FakeRoad().Answer("apps.defaults", """{"ok":true}""").Answer("player.defaults", """{"ok":false,"reason":"the default-apps step is not set up in this copy of Mantle"}"""));
        Assert.Equal("Mantle Player's setup could not be read: the default-apps step is not set up in this copy of Mantle", bad[De + ".player"].Reason);
    }

    [Fact]
    public void Optional_features_are_counted_and_listed()
    {
        using var t = Open(OptionalFeaturesPage.Page, new FakeRoad().Answer("apps.features", """
            {"ok":true,"readOnly":"Adding one needs an administrator","capabilities":[{"name":"A~~1","label":"Paint","installed":true},{"name":"B~~1","label":"Fax","installed":false,"pending":true},{"name":"C~~1","label":"Gone","installed":false}],
             "features":[{"name":"Sandbox","label":"Windows Sandbox","state":"enabled"},{"name":"Telnet","label":"Telnet","state":"disabled"}]}
            """));
        Assert.Equal("1 installed", t[Fe].Value.Text); Assert.Equal("2", t[Fe + ".available"].Value.ToString());
        Assert.Equal("1 waiting to finish installing", t[Fe + ".available"].Help);
        Assert.Equal(["Fax", "Paint"], t[Fe + ".installed"].Items.Select(i => i.Item.Label));
        Assert.Equal("Installing…", t[Fe + ".installed"].Items[0].Item.Value);
        Assert.Equal("1 of 2 on", t[Fe + ".windows-count"].Value.Text);
        Assert.Equal("Windows Sandbox", t[Fe + ".windows"].Items.Single().Item.Label);
        Assert.StartsWith("Adding one needs an administrator", t[Fe + ".installed-note"].Text);
    }

    [Fact]
    public void Apps_for_websites_show_their_sites()
    {
        using var t = Open(AppWebsitesPage.Page, new FakeRoad().Answer("apps.websites", """
            {"ok":true,"readOnly":"Only shown","items":[{"key":"k1","name":"Maps","hosts":[{"host":"maps.example"},{"host":"m.example"}],"validated":1},{"key":"k2","name":"Chat","hosts":[{"host":"chat.example"}],"validated":0}]}
            """));
        Assert.Equal("2 apps", t["apps.websites"].Value.Text);
        Assert.Equal("maps.example, m.example", t["apps.websites.list"].Items[0].Item.Help);
        Assert.Equal(["1 of 2 verified", "Not verified"], t["apps.websites.list"].Items.Select(i => i.Item.Value));
    }

    [Fact]
    public void Video_playback_shows_and_sends_each_switch()
    {
        var v = JsonNode.Parse("""{"hdr":{"on":false},"enhance":{"on":false,"set":true},"quality":{"on":false,"set":true},"lowres":{"on":true,"set":true}}""")!;
        var road = new FakeRoad().Answer("apps.video", _ => """{"ok":true,"note":"No HDR screen","values":""" + v.ToJsonString() + "}")
            .Answer("apps.videoSet", a => { v[(string)a!["name"]!] = new JsonObject { ["on"] = a["on"]!.DeepClone(), ["set"] = true }; return new JsonObject { ["ok"] = true, ["now"] = a["on"]!.DeepClone() }.ToJsonString(); });
        using var t = Open(VideoPlaybackPage.Page, road);
        Assert.StartsWith("Not set yet", t["apps.video.hdr"].Info); Assert.StartsWith("No HDR screen", t["apps.video.note"].Text);
        foreach (var n in new[] { "hdr", "enhance" }) { t.Page.Change("apps.video." + n, true); Assert.True(t["apps.video." + n].Value.On); }
        t.Page.Change("apps.video.lowres", false); Assert.False(t["apps.video.lowres"].Value.On);
        t.Page.Change("apps.video.battery", "quality");
        Assert.Equal("""apps.videoSet {"name":"quality","on":true}""", road.Last("apps.videoSet"));
        Assert.Equal("quality", t["apps.video.battery"].Value.Text); Assert.Equal(4, road.Count("apps.videoSet"));
    }

    [Fact]
    public void Startup_apps_are_listed_and_switched_the_way_Windows_does_it()
    {
        bool on = true;
        var road = new FakeRoad().Answer("startup.list", _ => """
            {"ok":true,"problems":[],"items":[{"item":"run|Alpha","name":"Alpha","command":"alpha.exe","sourceLabel":"Registry","enabled":ON,"canToggle":true},
             {"item":"lm|Beta","name":"Beta","enabled":true,"canToggle":false,"reason":"It needs an administrator"}]}
            """.Replace("ON", on ? "true" : "false"))
            .Answer("startup.set", a => { on = (bool)a!["on"]!; return """{"ok":true,"item":{"enabled":""" + (on ? "true" : "false") + "}}"; });
        using var t = Open(StartupPage.Page, road);
        Assert.Equal("2 of 2 on", t[St + ".count"].Value.Text);
        string alpha = St + "." + Row(t, "Alpha"), beta = St + "." + Row(t, "Beta");
        Assert.True(t[beta].Disabled); Assert.StartsWith("It needs an administrator", t[beta].Reason);
        t.Page.Change(alpha, false);
        Assert.Equal("""startup.set {"item":"run|Alpha","on":false}""", road.Last("startup.set"));
        Assert.False(t[alpha].Value.On); Assert.Equal("1 of 2 on", t[St + ".count"].Value.Text);
        static string Row(PageTest t, string label) => t.Page.View.Rows.Single(r => r.Label == label).Id[(St.Length + 1)..];
    }

    [Fact]
    public void Startup_says_why_the_list_or_a_change_failed()
    {
        using var none = Open(StartupPage.Page, new FakeRoad().Answer("startup.list", """{"ok":false,"reason":"the registry did not answer"}"""));
        Assert.Equal("—", none[St + ".count"].Value.Text);
        Assert.Contains(none.Page.View.Rows, r => r.Label.StartsWith("Startup apps could not be read: the registry did not answer"));
        var road = new FakeRoad().Answer("startup.list", """{"ok":true,"items":[{"item":"run|A","name":"A","enabled":true,"canToggle":true}]}""").Answer("startup.set", """{"ok":false,"reason":"access was denied"}""");
        using var t = Open(StartupPage.Page, road);
        string a = t.Page.View.Rows.Single(r => r.Label == "A").Id;
        t.Page.Change(a, false);
        Assert.True(t[a].Value.On); Assert.Contains("access was denied", t[a].Reason);
    }

    [Fact]
    public void Task_manager_opens_on_startup_apps_and_a_test_run_opens_nothing()
    {
        var road = new FakeRoad().Answer("startup.list", """{"ok":true,"items":[]}""").Answer("taskmgr.open", """{"ok":true}""")
            .Answer("features.list", """[{"name":"taskmgr","enabled":true,"ok":true,"running":true,"commands":["taskmgr.open"]}]""");
        using var t = Open(StartupPage.Page, road);
        Assert.StartsWith("Nothing is set to start", t[St + ".none"].Label);
        t.Page.Press("apps.taskmgr");
        Assert.Equal("""taskmgr.open {"view":"apps"}""", road.Last("taskmgr.open"));
        road.Test = true; t.Page.Press("apps.taskmgr");
        Assert.Equal(1, road.Count("taskmgr.open"));
    }

    // ---- the task manager ----

    [Theory]
    [InlineData("""{"name":"taskmgr","enabled":true,"ok":true,"running":true,"commands":["taskmgr.open"]}""", null)]
    [InlineData("""{"name":"notes","enabled":true,"ok":true,"running":true,"commands":[]}""", "Mantle's task manager is not installed")]
    [InlineData("""{"name":"taskmgr","enabled":false,"ok":true,"commands":["taskmgr.open"]}""", "Mantle's task manager is switched off (turn it on under Mantle)")]
    [InlineData("""{"name":"taskmgr","enabled":true,"ok":true,"resting":"a game runs","commands":["taskmgr.open"]}""", "Mantle's task manager is resting while a game runs")]
    [InlineData("""{"name":"taskmgr","enabled":true,"ok":false,"reason":"it could not start","commands":["taskmgr.open"]}""", "Mantle's task manager is not healthy: it could not start")]
    [InlineData("""{"name":"taskmgr","enabled":true,"ok":true,"running":false,"commands":["taskmgr.open"]}""", "Mantle's task manager is not running")]
    public void The_task_manager_opens_or_says_why_not(string feature, string? why)
    {
        var road = new FakeRoad().Answer("startup.list", """{"ok":true,"items":[]}""").Answer("features.list", $"[{feature}]").Answer("taskmgr.open", """{"ok":true}""");
        using var t = Open(StartupPage.Page, road);
        Assert.Equal((why, why != null), (t["apps.taskmgr"].Reason, t["apps.taskmgr"].Disabled));
        t.Page.Press("apps.taskmgr");
        Assert.Equal(why == null ? """taskmgr.open {"view":"apps"}""" : null, road.Last("taskmgr.open"));
    }

    [Fact]
    public void A_task_manager_that_did_not_open_says_why()
    {
        var road = new FakeRoad().Answer("startup.list", """{"ok":true,"items":[]}""").Answer("features.list", """[{"name":"taskmgr","enabled":true,"ok":true,"running":true,"commands":["taskmgr.open"]}]""")
            .Answer("taskmgr.open", """{"ok":false,"reason":"its window did not open"}""");
        using var t = Open(StartupPage.Page, road);
        t.Page.Press("apps.taskmgr");
        Assert.Contains("window did not open", t["apps.taskmgr"].Reason);
    }
}
