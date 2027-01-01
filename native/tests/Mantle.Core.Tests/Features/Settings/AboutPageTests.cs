using System;
using System.Linq;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Mantle.Core.Features.Updates;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

// SETM, About Mantle (settings.js V.about, :762-789).
public class AboutPageTests
{
    static readonly long Started = new DateTimeOffset(new DateTime(2026, 10, 12, 15, 4, 0, DateTimeKind.Local)).ToUnixTimeMilliseconds();
    static string Says(string more = "") => $$"""
        {"ok":true,"version":"0.2.0","commit":"21c3e905aabbccdd","startedAt":{{Started}},"uptimeMs":3720000,"mode":"live","logDir":"X:\\made\\up","logFile":"X:\\made\\up\\mantle.log",
         "dotnet":"9.0.1","winui":"3.1.0.0","windows":"10.0.26300","welcome":false{{more}}}
        """;
    static PageTest Open(FakeRoad road) => PageTest.Open("about", AboutPage.Page, road);
    static FakeRoad Pc(string? about = null) => new FakeRoad().Answer("settings.about", about ?? Says());

    [Fact]
    public void The_build_the_uptime_and_what_it_runs_on()
    {
        using var t = Open(Pc());
        Assert.Equal(("Mantle 0.2.0", "Build 21c3e90"), (t["about.version"].Label, t["about.version"].Help));
        Assert.Equal(("Running since Mon, Oct 12, 3:04 PM", "Up for 1 hr 2 min"), (t["about.uptime"].Label, t["about.uptime"].Help));
        Assert.Equal("Running as your shell", t["about.mode"].Label);
        Assert.Equal(["9.0.1", "3.1.0.0", "10.0.26300"], new[] { "dotnet", "winui", "windows" }.Select(k => t["about.runtime." + k].Value.ToString()));
        Assert.Equal(@"X:\made\up", t["about.logs"].Help);
        Assert.Equal("ms-settings:", ((ButtonRow)t["about.windows"].Def).Windows);
    }

    [Fact]
    public void The_uptime_counts_while_the_page_is_open()
    {
        var road = Pc();
        using var t = Open(road);
        road.Answer("settings.about", Says().Replace("3720000", "3780000"));
        t.AdvanceMs(1100);
        Assert.Equal("Up for 1 hr 3 min", t["about.uptime"].Help);
        t.Page.Hide(); var n = road.Count("settings.about"); t.AdvanceMs(5000);
        Assert.Equal(n, road.Count("settings.about"));
    }

    [Fact]
    public void What_is_not_known_is_said()
    {
        using var t = Open(Pc("""{"ok":true,"mode":"test","commit":null,"commitReason":"this build carries no commit","logReason":"no log file","welcome":false}"""));
        Assert.Equal(("Mantle (version unknown)", (string?)null), (t["about.version"].Label, t["about.version"].Help));
        Assert.Equal("The exact build is unknown: this build carries no commit", t["about.version"].Info);
        Assert.Equal("Running since an unknown time", t["about.uptime"].Label);
        Assert.Equal("Test copy", t["about.mode"].Label);
        Assert.Equal("Not reported", t["about.runtime.winui"].Value.ToString());
        Assert.Equal(("Not reported", true), (t["about.logs"].Help, t["about.logs"].Disabled));
        Assert.Contains("no log file", t["about.logs"].Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_log_folder_opens_or_says_why_not()
    {
        var road = Pc().Answer("settings.openLogs", """{"ok":true}""");
        using var t = Open(road);
        t.Page.Press("about.logs");
        Assert.Equal((1, (string?)null, (string?)null), (road.Count("settings.openLogs"), t["about.logs"].Reason, t["about.logs"].Info));
        road.Answer("settings.openLogs", """{"ok":false,"reason":"Windows would not open the log folder (it is not there)"}""");
        t.Page.Press("about.logs");
        Assert.Contains("it is not there", t["about.logs"].Reason);
        road.Answer("settings.openLogs", """{"ok":true,"dryRun":true}""");
        t.Page.Press("about.logs");
        Assert.Null(t["about.logs"].Reason);
        Assert.Contains("the log folder was not opened", t["about.logs"].Info);
    }

    [Fact]
    public void The_welcome_tour_is_drawn_off_with_its_reason_until_Mantle_has_one()
    {
        var road = Pc();
        using (var t = Open(road))
        {
            Assert.Equal((true, "This version of Mantle has no welcome tour yet"), (t["about.welcome"].Disabled, t["about.welcome"].Reason));
            t.Page.Press("about.welcome");
            Assert.Equal(0, road.Count("welcome.show"));
        }
        road = Pc(Says().Replace("\"welcome\":false", "\"welcome\":true")).Answer("welcome.show", """{"ok":true,"already":true}""");
        using var has = Open(road);
        Assert.False(has["about.welcome"].Disabled);
        has.Page.Press("about.welcome");
        Assert.Equal("""welcome.show {"via":"Settings"}""", road.Last("welcome.show"));
        Assert.Equal("The welcome is already open", has["about.welcome"].Info);
        road.Answer("welcome.show", """{"ok":false,"reason":"no screen for it"}""");
        has.Page.Press("about.welcome");
        Assert.Contains("no screen for it", has["about.welcome"].Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(""","glass":"frost" """, "Wallpaper glass window", null)]
    [InlineData(""","glass":"solid","glassReason":"the copy of your wallpaper is missing" """, "Solid window (no wallpaper picture)", "The copy of your wallpaper is missing")]
    [InlineData(""","glass":"solid" """, "Solid window (no wallpaper picture)", "Mantle gave no reason")]
    [InlineData(""","glass":"waiting" """, "Wallpaper glass: waiting for the picture…", null)]
    [InlineData("", "Window glass: not reported", null)]
    public void What_the_window_is_made_of(string more, string label, string? why)
    {
        using var t = Open(Pc(Says(more)));
        Assert.Equal((label, why, (string?)null), (t["about.glass"].Label, t["about.glass"].Info, t["about.glass"].Reason));
    }

    [Fact]
    public void An_unreadable_answer_says_so_on_the_page()
    {
        using var t = Open(Pc("""{"ok":false,"reason":"it is off"}"""));
        Assert.Contains("it is off", t["about.version"].Reason, StringComparison.OrdinalIgnoreCase);
        Assert.False(t["about.windows"].Disabled);   // needs nothing from Mantle
    }

    // ---- SETM-112, Mantle's own updates

    static string Update(string view, bool enabled = true, bool checking = false, string off = "null") => $$"""
        {"ok":true,"enabled":{{(enabled ? "true" : "false")}},"off":{{off}},"version":"0.2.0","checking":{{(checking ? "true" : "false")}},"nextAt":{{Started + 21600000}},"posted":0,"log":"update.log","view":{{view}}}
        """;
    static string Current => $$"""{"status":"current","reason":"Mantle v0.2.0 is the newest version","checkedAt":{{Started}}}""";
    static string Failed => $$"""{"status":"error","reason":"Couldn't check for updates: GitHub could not be reached","checkedAt":{{Started}}}""";
    static string Newer => $$"""{"status":"available","reason":"v0.3.0 is out","tag":"v0.3.0","checkedAt":{{Started}}}""";
    static string Idle => """{"status":"idle","reason":"not looked yet"}""";

    [Fact]
    public void When_Mantle_last_looked_and_what_it_found()
    {
        var road = Pc().Answer("updates.state", Update(Current));
        using var t = Open(road);
        var last = t["about.updates.last"];
        Assert.Equal(("Last looked Mon, Oct 12, 3:04 PM", "Mantle v0.2.0 is the newest version", Tone.Ok), (last.Label, last.Help, last.Tone));
        Assert.False(t.Has("about.updates.offer"));

        // each push is read again, and a tick asks nothing
        road.Answer("updates.state", Update(Failed)); road.Push("updates.state");
        last = t["about.updates.last"];
        Assert.Equal(("Couldn't check for updates: GitHub could not be reached", Tone.Warn), (last.Help, last.Tone));
        int asked = road.Count("updates.state");
        t.AdvanceMs(5000);
        Assert.Equal(asked, road.Count("updates.state"));

        road.Answer("updates.state", Update(Idle)); road.Push("updates.state");
        last = t["about.updates.last"];
        Assert.Equal(("Not looked yet", "Mantle looks by itself on Mon, Oct 12, 9:04 PM"), (last.Label, last.Help));
    }

    [Fact]
    public void Look_now_says_it_looks_and_a_failed_look_is_said_once()
    {
        var road = Pc().Answer("updates.state", Update(Current)).Answer("updates.check", Update(Current));
        using var t = Open(road);
        var look = t["about.updates.look"];
        Assert.Equal(("Look now", false), (look.Text, look.Disabled));
        t.Page.Press("about.updates.look");
        Assert.Equal((1, (string?)null), (road.Count("updates.check"), t["about.updates.look"].Reason));

        road.Answer("updates.state", Update(Current, checking: true)); road.Push("updates.state");
        look = t["about.updates.look"];
        Assert.Equal(("Looking…", true), (look.Text, look.Disabled));

        // the row above says why it failed; what is not a failed look is this row's own to say
        road.Answer("updates.state", Update(Failed)).Answer("updates.check", """{"ok":false,"reason":"Couldn't check for updates: GitHub could not be reached"}"""); road.Push("updates.state");
        t.Page.Press("about.updates.look");
        Assert.Null(t["about.updates.look"].Reason);
        Assert.Contains("could not be reached", t["about.updates.last"].Help);
        road.Answer("updates.check", """{"ok":false,"reason":"the updates feature is not running"}""");
        t.Page.Press("about.updates.look");
        Assert.Contains("did not start", t["about.updates.look"].Reason);
    }

    [Fact]
    public void A_newer_Mantle_has_a_row_that_shows_its_banner_again()
    {
        var road = Pc().Answer("updates.state", Update(Newer)).Answer("updates.show", """{"ok":true}""");
        using var t = Open(road);
        Assert.Equal(("Mantle v0.3.0 is out", "Show"), (t["about.updates.offer"].Label, t["about.updates.offer"].Text));
        t.Page.Press("about.updates.offer");
        Assert.Equal((1, (string?)null), (road.Count("updates.show"), t["about.updates.offer"].Reason));
        road.Answer("updates.show", """{"ok":false,"reason":"This Mantle cannot show banners"}""");
        t.Page.Press("about.updates.offer");
        Assert.Contains("cannot show banners", t["about.updates.offer"].Reason);
    }

    [Fact]
    public void The_switch_turns_looking_off_and_what_is_off_says_why()
    {
        var road = Pc().Answer("updates.state", Update(Current)).Answer("settings.enable", """{"ok":true}""");
        using var t = Open(road);
        Assert.Equal("On", t["about.updates.on"].Value.ToString());
        road.Answer("updates.state", Update("""{"status":"off","reason":"turned off"}""", enabled: false));
        t.Page.Change("about.updates.on", false);
        Assert.Contains("\"updates\"", road.Last("settings.enable"));
        Assert.Contains("false", road.Last("settings.enable"));
        Assert.Equal("Off", t["about.updates.on"].Value.ToString());
        Assert.Equal((true, UpdatesFeature.OffSwitch), (t["about.updates.look"].Disabled, t["about.updates.look"].Reason));
        Assert.Equal(UpdatesFeature.OffSwitch, t["about.updates.last"].Help);
        t.Page.Press("about.updates.look");
        Assert.Equal(0, road.Count("updates.check"));

        // a copy that never looks says its own reason, whatever the switch says
        road.Answer("updates.state", Update(Idle, off: "\"a test copy never looks\"")); road.Push("updates.state");
        Assert.Equal("a test copy never looks", t["about.updates.last"].Help);
        Assert.True(t["about.updates.look"].Disabled);
    }

    // ---- an installed Mantle, which updates itself

    static string Installs(string view, string install = "", bool enabled = true, bool auto = true, string off = "null") => Update(view, enabled, off: off).TrimEnd()[..^1]
        + ",\"install\":{\"can\":true,\"auto\":" + (auto ? "true" : "false") + (install.Length > 0 ? "," + install : "") + "}}";

    const string ByHand = ". You can install it by hand from the release page";

    [Theory]
    [InlineData(true, """ "step":"none" """, "Mantle installs it when nobody is using the PC")]
    [InlineData(false, """ "step":"none" """, "Press Update now to install it")]
    [InlineData(true, """ "step":"none","reason":"the download failed: GitHub could not be reached" """, "The download failed: GitHub could not be reached")]
    [InlineData(true, """ "step":"fetching" """, "Downloading…")]
    [InlineData(true, """ "step":"ready" """, "Downloaded. Mantle installs it when nobody is using the PC")]
    [InlineData(true, """ "step":"ready","reason":"sound is playing" """, "Downloaded. It waits: sound is playing")]
    [InlineData(false, """ "step":"ready" """, "Downloaded. Press Update now to install it")]
    [InlineData(true, " \"step\":\"none\",\"reason\":\"" + UpdateMoment.SmartControlOn + "\"", "It waits: " + UpdateMoment.SmartControlOn + ByHand)]
    [InlineData(true, " \"step\":\"ready\",\"reason\":\"" + UpdateMoment.SmartControlOn + "\"", "Downloaded. It waits: " + UpdateMoment.SmartControlOn + ByHand)]
    [InlineData(false, " \"step\":\"none\",\"reason\":\"" + UpdateMoment.SmartControlOn + "\"", UpdateMoment.SmartControlOn + ByHand)]
    public void The_offer_says_where_the_update_stands(bool auto, string install, string help)
    {
        var road = Pc().Answer("updates.state", Installs(Newer, install, auto: auto)).Answer("updates.update", """{"ok":true,"tag":"v0.3.0"}""");
        using var t = Open(road);
        var offer = t["about.updates.offer"];
        Assert.Equal(("Mantle v0.3.0 is out", help, "Update now", false), (offer.Label, offer.Help, offer.Text, offer.Disabled));
        t.Page.Press("about.updates.offer");
        Assert.Equal((1, 0, (string?)null), (road.Count("updates.update"), road.Count("updates.show"), t["about.updates.offer"].Reason));
    }

    [Fact]
    public void An_update_that_is_refused_says_why_and_one_that_starts_cannot_be_pressed_again()
    {
        var road = Pc().Answer("updates.state", Installs(Newer, "\"step\":\"ready\"")).Answer("updates.update", """{"ok":false,"reason":"Mantle was not updated: a game is running"}""");
        using var t = Open(road);
        t.Page.Press("about.updates.offer");
        Assert.Equal(("Update now", false), (t["about.updates.offer"].Text, t["about.updates.offer"].Disabled));
        Assert.Contains("a game is running", t["about.updates.offer"].Reason);

        road.Answer("updates.state", Installs(Newer, "\"step\":\"starting\"")); road.Push("updates.state");
        var offer = t["about.updates.offer"];
        Assert.Equal(("Updating…", true, "The installer is starting. Mantle closes and starts again"), (offer.Text, offer.Disabled, offer.Help));

        road.Answer("updates.state", Installs(Newer, "\"step\":\"none\",\"finishing\":true")); road.Push("updates.state");
        Assert.True(t["about.updates.offer"].Disabled);
        Assert.Contains("The last update is still being finished", t["about.updates.offer"].Reason);

        // a later look that failed takes nothing away from an installer that is here
        road.Answer("updates.state", Installs(Failed, "\"step\":\"ready\",\"tag\":\"v0.3.0\"")); road.Push("updates.state");
        Assert.Equal(("Mantle v0.3.0 is out", "Update now"), (t["about.updates.offer"].Label, t["about.updates.offer"].Text));
    }

    [Fact]
    public void A_version_Mantle_does_not_install_by_itself_has_its_banner_and_the_reason()
    {
        var road = Pc().Answer("updates.state", Installs(Newer, "\"step\":\"none\",\"byHand\":\"it did not start, so 0.2.0 was put back\"")).Answer("updates.show", """{"ok":true}""");
        using var t = Open(road);
        var offer = t["about.updates.offer"];
        Assert.Equal(("Show", "Mantle does not install it by itself: it did not start, so 0.2.0 was put back"), (offer.Text, offer.Help));
        t.Page.Press("about.updates.offer");
        Assert.Equal((1, 0), (road.Count("updates.show"), road.Count("updates.update")));
    }

    [Fact]
    public void Installing_has_a_switch_of_its_own_only_in_a_copy_that_installs()
    {
        var road = Pc().Answer("updates.state", Update(Current)).Answer("updates.auto", Installs(Current, auto: false));
        using var t = Open(road);
        Assert.False(t.Has("about.updates.auto"));
        Assert.EndsWith("It asks GitHub for the latest release and downloads nothing", t["about.updates.on"].Help);

        road.Answer("updates.state", Installs(Current)); road.Push("updates.state");
        Assert.Equal(("On", false), (t["about.updates.auto"].Value.ToString(), t["about.updates.auto"].Disabled));
        Assert.EndsWith("Switched off, Mantle does not update itself either", t["about.updates.on"].Help);
        road.Answer("updates.state", Installs(Current, auto: false));
        t.Page.Change("about.updates.auto", false);
        Assert.Contains("\"on\":false", road.Last("updates.auto").Replace(" ", ""));
        Assert.Equal("Off", t["about.updates.auto"].Value.ToString());

        // with the looking off there is nothing to install
        road.Answer("updates.state", Installs("""{"status":"off","reason":"turned off"}""", enabled: false)); road.Push("updates.state");
        var auto = t["about.updates.auto"];
        Assert.Equal(("Off", true, "Looking for new versions is switched off"), (auto.Value.ToString(), auto.Disabled, auto.Reason));
        road.Answer("updates.state", Installs(Idle, off: "\"a test copy never looks\"")); road.Push("updates.state");
        Assert.Equal((true, "a test copy never looks"), (t["about.updates.auto"].Disabled, t["about.updates.auto"].Reason));
    }

    [Theory]
    [InlineData("updated", null, "Updated from 0.2.0 to 0.3.0", null, Tone.Ok)]
    [InlineData("rolled-back", null, "0.3.0 did not start, so 0.2.0 was put back", null, Tone.Warn)]
    [InlineData("refused", "a file is in use", "The installer for 0.3.0 stopped before it changed anything", "A file is in use", Tone.Warn)]
    [InlineData("broken", "a file is in use", "0.3.0 did not start, and 0.2.0 could not be put back", "A file is in use", Tone.Warn)]
    [InlineData("cut-off", null, "The update to 0.3.0 was cut off before it was done", null, Tone.Warn)]
    public void What_became_of_the_last_update_has_a_row(string kind, string? reason, string label, string? help, Tone tone)
    {
        var road = Pc().Answer("updates.state", Installs(Current, "\"after\":null"));
        using var t = Open(road);
        Assert.False(t.Has("about.updates.after"));
        string why = reason is null ? "null" : $"\"{reason}\"";
        road.Answer("updates.state", Installs(Current, $$""" "after":{"kind":"{{kind}}","from":"0.2.0","to":"0.3.0","tag":"v0.3.0","reason":{{why}}} """)); road.Push("updates.state");
        var row = t["about.updates.after"];
        Assert.Equal((label, help, tone), (row.Label, row.Help, row.Tone));
    }
}
