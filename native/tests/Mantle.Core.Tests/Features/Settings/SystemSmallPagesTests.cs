using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// <summary>Clipboard, Nearby sharing, Projecting, Remote Desktop, About, Activation, Troubleshoot and Recovery.</summary>
public class SystemSmallPagesTests
{
    static PageTest Open(PageDef page, FakeRoad road) => PageTest.Open("system", page, road);

    // ---- Clipboard ----
    [Theory]
    [InlineData("history", "clipboardHistory"), InlineData("sync", "clipboardSync"), InlineData("autoSync", "clipboardAutoSync")]
    public void Clipboard_a_Windows_switch_shows_writes_and_shows_again(string row, string key)
    {
        var w = new SystemWorld();
        using var t = Open(ClipboardPage.Page, w.Road);
        var id = "system.clipboard." + row;
        Assert.True(t[id].Value.On);
        t.Page.Change(id, false);
        Assert.Equal($$"""sysmulti.set {"key":"{{key}}","value":false}""", w.Road.Last("sysmulti.set"));
        Assert.False(t[id].Value.On);
    }

    [Fact]
    public void Clipboard_Mantles_history_is_the_clipboard_feature()
    {
        var w = new SystemWorld();
        using var t = Open(ClipboardPage.Page, w.Road);
        t.Page.Change("system.clipboard.mantle", false);
        Assert.Equal("""settings.enable {"feature":"clipboard","on":false}""", w.Road.Last("settings.enable"));
        Assert.False(t["system.clipboard.mantle"].Value.On);
    }

    [Fact]
    public void Clipboard_clear_asks_Windows_once_and_a_refusal_is_said()
    {
        var w = new SystemWorld();
        using var t = Open(ClipboardPage.Page, w.Road);
        t.Page.Press("system.clipboard.clear");
        Assert.Equal(1, w.Road.Count("sysmulti.clearClipboard"));
        Assert.Null(t["system.clipboard.clear"].Reason);
        w.Road.Answer("sysmulti.clearClipboard", """{"ok":false,"reason":"the history is locked"}""");
        t.Page.Press("system.clipboard.clear");
        Assert.Contains("the history is locked", t["system.clipboard.clear"].Reason);
    }

    // ---- Nearby sharing, Projecting, Remote Desktop ----
    [Fact]
    public void Nearby_sharing_is_three_choices_side_by_side()
    {
        var w = new SystemWorld();
        using var t = Open(NearbyPage.Page, w.Road);
        var row = t["system.nearby.sharing"];
        Assert.True(row.Segmented);
        Assert.Equal([(0d, "Off"), (1d, "My devices only"), (2d, "Everyone nearby")], row.Options.Select(o => (o.Value.Number!.Value, o.Label)));
        t.Page.Change("system.nearby.sharing", 2);
        Assert.Equal("""sysmulti.set {"key":"nearbySharing","value":2}""", w.Road.Last("sysmulti.set"));
        Assert.Equal(2, t["system.nearby.sharing"].Value.Number);
    }

    [Fact]
    public void Projecting_says_what_is_there_and_why_not()
    {
        var w = new SystemWorld();
        using (var t = Open(ProjectingPage.Page, w.Road))
        {
            Assert.Equal(("Not available", Tone.Warn), (t["system.projecting.available"].Value.Text, t["system.projecting.available"].Tone));
            Assert.Equal("Wireless Display is not installed", t["system.projecting.available"].Reason);
        }
        w.Multi["projecting"] = SystemWorld.Parse("""{"available":true}""");
        using (var t = Open(ProjectingPage.Page, w.Road))
            Assert.Equal(("Available", Tone.Ok), (t["system.projecting.available"].Value.Text, t["system.projecting.available"].Tone));
        w.Road.Answer("sysmulti.get", """{"ok":false,"reason":"access denied"}""");
        using (var t = Open(ProjectingPage.Page, w.Road))
            Assert.Contains("Projecting could not be read", t["system.projecting.available"].Reason);
    }

    [Fact]
    public void Remote_Desktop_goes_through_one_administrator_prompt()
    {
        var w = new SystemWorld();
        using var t = Open(RemotePage.Page, w.Road);
        Assert.True(t["system.remote.desktop"].Shield);
        t.Page.Change("system.remote.desktop", true);
        Assert.Equal("""system.remoteDesktop {"on":true}""", w.Road.Last("system.remoteDesktop"));
        Assert.True(t["system.remote.desktop"].Value.On);
        w.Road.Answer("system.remoteDesktop", """{"ok":false,"cancelled":true}""");
        t.Page.Change("system.remote.desktop", false);
        Assert.True(t["system.remote.desktop"].Value.On);   // no to the prompt: nothing changed
    }

    [Fact]
    public void Remote_Desktop_on_a_Windows_without_it_is_greyed_with_why()
    {
        var w = new SystemWorld();
        w.Multi["remoteDesktop"] = SystemWorld.Parse("""{"on":false,"writable":false,"why":"Windows Home cannot be connected to"}""");
        using var t = Open(RemotePage.Page, w.Road);
        Assert.True(t["system.remote.desktop"].Disabled);
        Assert.Equal("Windows Home cannot be connected to", t["system.remote.desktop"].Reason);
        Assert.Null(t["system.remote.desktop"].Info);   // no prompt can help
        Assert.False(t["system.remote.desktop"].Shield);
    }

    [Fact]
    public void Remote_Desktop_that_cannot_be_read_names_itself()
    {
        var w = new SystemWorld();
        w.Road.Answer("sysmulti.get", """{"ok":false,"reason":"access denied"}""");
        using (var t = Open(RemotePage.Page, w.Road)) Assert.Equal((true, false, "Remote Desktop could not be read: access denied"), (t["system.remote.desktop"].Disabled, t["system.remote.desktop"].Shield, t["system.remote.desktop"].Reason));
        w.Road.Answer("sysmulti.get", """{"ok":true,"rows":{}}""");
        using (var t = Open(RemotePage.Page, w.Road)) Assert.StartsWith("Remote Desktop could not be read: ", t["system.remote.desktop"].Reason);
    }

    // ---- About ----
    static FakeRoad Pc(JsonObject device)
    {
        var road = new FakeRoad();
        road.Answer("sysabout.get", _ => new JsonObject
        {
            ["ok"] = true, ["device"] = device.DeepClone(),
            ["windows"] = SystemWorld.Parse("""{"edition":"Windows 11 Pro","version":"25H2","installed":"1 March 2026","build":"26200.1","experience":"Pack 1"}"""),
        }.ToJsonString());
        road.Answer("system.renamePc", a => { device["pendingName"] = (string)a!["name"]!; return new JsonObject { ["ok"] = true, ["name"] = (string)a["name"]! }.ToJsonString(); });
        return road;
    }
    static JsonObject Device() => SystemWorld.Parse("""
        {"name":"TEST-PC","pendingName":null,"processor":"Example CPU","cores":8,"ramInstalledBytes":17179869184,"ramUsableBytes":16106127360,"storageBytes":549755813888,
         "manufacturer":"Example","model":"Book 1","deviceId":"0000-1111","productId":"2222-3333","systemType":"64-bit","penTouch":"No pen or touch input"}
        """);

    [Fact]
    public void About_tells_the_device_and_the_Windows_on_it()
    {
        using var t = Open(AboutPcPage.Page, Pc(Device()));
        string? V(string k) => t["system.about." + k].Value.Text;
        Assert.Equal("TEST-PC", V("name"));
        Assert.Equal("Example CPU (8 logical processors)", V("processor"));
        Assert.Equal("16.0 GB (15.0 GB usable)", V("ram"));
        Assert.Equal("512 GB", V("storage"));
        Assert.Equal("Example Book 1", V("model"));
        Assert.Equal(("0000-1111", "2222-3333", "64-bit", "No pen or touch input"), (V("deviceId"), V("productId"), V("systemType"), V("penTouch")));
        Assert.Equal(("Windows 11 Pro", "25H2", "1 March 2026", "26200.1", "Pack 1"), (V("win.edition"), V("win.version"), V("win.installed"), V("win.build"), V("win.experience")));
        Assert.Equal(Tone.Info, t["system.about.ram"].Tone);
    }

    [Fact]
    public void About_a_part_Windows_does_not_tell_is_a_dash()
    {
        using var t = Open(AboutPcPage.Page, Pc(SystemWorld.Parse("""{"name":"TEST-PC"}""")));
        foreach (var k in new[] { "processor", "ram", "storage", "model", "deviceId", "penTouch" }) Assert.Equal("—", t["system.about." + k].Value.Text);
    }

    [Fact]
    public void About_a_new_name_waits_for_the_restart_and_the_page_says_so()
    {
        var road = Pc(Device());
        using var t = Open(AboutPcPage.Page, road);
        Assert.True(t["system.about.name"].Shield);
        Assert.Equal("Windows will ask for administrator permission to rename this PC.", t["system.about.name"].Info);   // said before the click
        t.Page.Change("system.about.name", "  NEW-NAME ");
        Assert.Equal("""system.renamePc {"name":"NEW-NAME"}""", road.Last("system.renamePc"));
        t.AdvanceMs(300);
        Assert.Equal("NEW-NAME", t["system.about.name"].Value.Text);
        Assert.Contains("Until then this PC is still called TEST-PC", t["system.about.name"].Info);
    }

    [Fact]
    public void About_no_name_or_the_same_name_never_asks_for_an_administrator()
    {
        var road = Pc(Device());
        using var t = Open(AboutPcPage.Page, road);
        t.Page.Change("system.about.name", "   ");
        Assert.Contains("Type a name for this PC", t["system.about.name"].Reason);
        Assert.Equal("TEST-PC", t["system.about.name"].Value.Text);
        t.Page.Change("system.about.name", "test-pc");
        Assert.Null(t["system.about.name"].Reason);
        Assert.Equal("TEST-PC", t["system.about.name"].Value.Text);
        Assert.Equal(0, road.Count("system.renamePc"));
    }

    // ---- Activation ----
    const string Active = """{"ok":true,"state":"Active","activated":true,"channel":"Retail","description":"Example licence","digitalLicenceWhy":"Microsoft keeps the link"}""";

    [Fact]
    public void Activation_tells_the_state_and_the_licence()
    {
        var road = new FakeRoad();
        var late = road.Hold("sysabout.activation");
        using var t = Open(ActivationPage.Page, road);
        Assert.StartsWith("Reading", t["system.activation.state"].Value.Text);
        late.Reply(Active);
        Assert.Equal(("Active", Tone.Ok), (t["system.activation.state"].Value.Text, t["system.activation.state"].Tone));
        Assert.Equal("Retail · Example licence", t["system.activation.channel"].Value.Text);
        Assert.Equal(("Windows only", "Microsoft keeps the link"), (t["system.activation.account"].Value.Text, t["system.activation.account"].Info));
    }

    [Fact]
    public void Activation_a_product_key_is_sent_once_emptied_and_the_state_read_again()
    {
        var road = new FakeRoad().Answer("sysabout.activation", """{"ok":true,"state":"Not active","activated":false}""");
        road.Answer("system.productKey", _ => { road.Answer("sysabout.activation", Active); return """{"ok":true}"""; });
        using var t = Open(ActivationPage.Page, road);
        Assert.Equal(Tone.Warn, t["system.activation.state"].Tone);
        Assert.True(((TextRow)t["system.activation.key"].Def).Secret);
        t.Page.Change("system.activation.key", " AAAAA-BBBBB-CCCCC-DDDDD-EEEEE ");
        Assert.Equal("""system.productKey {"key":"AAAAA-BBBBB-CCCCC-DDDDD-EEEEE"}""", road.Last("system.productKey"));
        Assert.True(string.IsNullOrEmpty(t["system.activation.key"].Value.Text));
        Assert.Equal("Active", t["system.activation.state"].Value.Text);
        Assert.DoesNotContain(t.Logged, l => l.Contains("AAAAA"));
    }

    [Fact]
    public void Activation_a_key_can_be_given_while_the_state_cannot_be_read()
    {
        var road = new FakeRoad().Answer("sysabout.activation", """{"ok":false,"reason":"the licensing service is busy"}""");
        using var t = Open(ActivationPage.Page, road);
        Assert.Contains("Activation could not be read", t["system.activation.state"].Reason);
        Assert.False(t["system.activation.key"].Disabled);
    }

    // ---- Troubleshoot and Recovery ----
    static FakeRoad Rec(string re = "on", bool old = true) => new FakeRoad().Answer("sysabout.recovery", new JsonObject
    {
        ["ok"] = true, ["windowsRE"] = re == "?" ? null : re, ["windowsREWhy"] = re == "?" ? "Windows did not say" : null,
        ["advancedStartup"] = new JsonObject { ["writable"] = re == "on", ["why"] = re == "on" ? null : "There is no boot menu" },
        ["reset"] = new JsonObject { ["why"] = "Only Windows can start it" }, ["goBack"] = new JsonObject { ["available"] = old, ["why"] = "Kept for ten days" },
        ["fixWithUpdate"] = new JsonObject { ["why"] = "Windows Update does it" }, ["troubleshooters"] = new JsonObject { ["why"] = "They live in Get Help" },
    }.ToJsonString()).Answer("system.networkReset", """{"ok":true}""").Answer("sysabout.advancedStartup", """{"ok":true}""");

    [Fact]
    public void Troubleshoot_network_reset_asks_first_then_does_it_once()
    {
        var road = Rec();
        using var t = Open(TroubleshootPage.Page, road);
        Assert.Equal(("Windows only", "They live in Get Help"), (t["system.troubleshoot.others"].Value.Text, t["system.troubleshoot.others"].Info));
        const string id = "system.troubleshoot.networkReset";
        Assert.True(t[id].Shield);
        t.Page.Press(id);
        Assert.Equal(0, road.Count("system.networkReset"));
        Assert.True(t[id].Asking);
        Assert.Contains("the PC must restart after", t[id].Reason + t[id].Info);
        t.Page.Press(id);
        Assert.Equal(1, road.Count("system.networkReset"));
    }

    [Fact]
    public void Recovery_the_boot_menu_asks_first_and_leaving_takes_the_question_back()
    {
        var road = Rec();
        using var t = Open(RecoveryPage.Page, road);
        const string id = "system.recovery.advanced";
        t.Page.Press(id);
        Assert.Contains("Save your work first", t[id].Reason + t[id].Info);
        t.Page.Hide(); t.Page.Show();
        Assert.False(t[id].Asking);
        t.Page.Press(id);
        Assert.Equal(0, road.Count("sysabout.advancedStartup"));
        t.Page.Press(id);
        Assert.Equal(1, road.Count("sysabout.advancedStartup"));
    }

    [Theory]
    [InlineData("on", "On", Tone.Ok, false), InlineData("off", "Off", Tone.Warn, true), InlineData("?", "Unknown", Tone.Warn, true)]
    public void Recovery_the_environment_and_what_hangs_on_it(string re, string words, Tone tone, bool off)
    {
        using var t = Open(RecoveryPage.Page, Rec(re));
        Assert.Equal((words, tone), (t["system.recovery.re"].Value.Text, t["system.recovery.re"].Tone));
        Assert.Equal(off, t["system.recovery.advanced"].Disabled);
        Assert.Equal(off ? "There is no boot menu" : null, t["system.recovery.advanced"].Reason);
        if (re == "?") Assert.Equal("Windows did not say", t["system.recovery.re"].Reason);
    }

    [Fact]
    public void Recovery_a_boot_menu_with_a_remark_shows_it_and_still_works()
    {
        var road = Rec().Answer("sysabout.recovery", """{"ok":true,"windowsRE":"on","advancedStartup":{"writable":true,"why":"BitLocker will ask for its key"}}""");
        using var t = Open(RecoveryPage.Page, road);
        Assert.Equal((false, "BitLocker will ask for its key"), (t["system.recovery.advanced"].Disabled, t["system.recovery.advanced"].Info));
    }

    [Fact]
    public void Recovery_what_only_Windows_can_do_says_so()
    {
        using (var t = Open(RecoveryPage.Page, Rec()))
        {
            Assert.Equal(("Windows only", "Only Windows can start it"), (t["system.recovery.reset"].Value.Text, t["system.recovery.reset"].Info));
            Assert.Equal(("Available (Windows only)", "Kept for ten days"), (t["system.recovery.goBack"].Value.Text, t["system.recovery.goBack"].Info));
            Assert.Equal(("Windows only", "Windows Update does it"), (t["system.recovery.fix"].Value.Text, t["system.recovery.fix"].Info));
        }
        using (var t = Open(RecoveryPage.Page, Rec(old: false))) Assert.Equal("Not available", t["system.recovery.goBack"].Value.Text);
    }

    // ---- what the PC answered, in its own words ----
    static string Said(PageTest t, string id) => t[id].Reason + "|" + t[id].Info;

    /// A change that went well says what it did, one Windows refuses says why; neither is lost or reworded.
    [Theory]
    [InlineData("system.clipboard.clear", "sysmulti.clearClipboard", "Windows' clipboard history is cleared (pinned items stay). Mantle's own Win+V history is separate.", "Windows did not clear its clipboard history (it answered false)")]
    [InlineData("system.remote.desktop", "system.remoteDesktop", "Remote Desktop is on, but its firewall rules could not be changed (access is denied)", "Windows' policy decides this")]
    [InlineData("system.about.name", "system.renamePc", "The new name takes effect after a restart.", "Windows did not rename this PC (access is denied)")]
    [InlineData("system.activation.key", "system.productKey", "The key is installed. Windows activates it online on its own; Activation shows the state.", "Windows did not accept that product key (it belongs to another edition)")]
    [InlineData("system.troubleshoot.networkReset", "system.networkReset", "Network adapters were reset. Restart the PC to finish.", "Windows' network reset did not finish in 60 s; it may still be running")]
    [InlineData("system.recovery.advanced", "sysabout.advancedStartup", "Restarting into the boot options menu now.", "Windows did not restart: another restart is under way")]
    public void What_came_of_a_change_is_said_in_the_answers_own_words(string id, string verb, string note, string no)
    {
        PageTest At()
        {
            var w = new SystemWorld();
            foreach (var (k, v) in new[] { ("sysabout.recovery", RecWords), ("sysabout.activation", Active), ("sysabout.get", new JsonObject { ["ok"] = true, ["device"] = Device() }.ToJsonString()) }) w.Road.Answer(k, v);
            return Open(All.Single(p => p.Rows.Any(r => r.Id == id)), w.Road);
        }
        void Go(PageTest t)
        {
            if (t[id].Def is ToggleRow) t.Page.Change(id, true);
            else if (t[id].Def is TextRow) t.Page.Change(id, "ABC");
            else { t.Page.Press(id); if (t[id].Asking) t.Page.Press(id); }
        }
        using (var t = At())
        {
            t.Road.Answer(verb, new JsonObject { ["ok"] = true, ["note"] = note }.ToJsonString());
            Go(t);
            Assert.Equal(1, t.Road.Count(verb));
            Assert.Null(t[id].Reason);
            Assert.Contains(note, t[id].Info);
        }
        using (var t = At())
        {
            var before = t[id].Value;
            t.Road.Answer(verb, new JsonObject { ["ok"] = false, ["reason"] = no }.ToJsonString());
            Go(t);
            Assert.Equal(1, t.Road.Count(verb));
            Assert.Contains(no, t[id].Reason);
            Assert.Equal(before, t[id].Value);
        }
        if (verb.StartsWith("sysmulti.") || verb.StartsWith("sysabout.")) return;                   // no administrator prompt to say no to
        using (var t = At())
        {
            var before = t[id].Value;
            t.Road.Answer(verb, """{"ok":false,"cancelled":true}""");
            Go(t);
            Assert.Contains("You said no to the administrator prompt; nothing changed.", Said(t, id));
            Assert.Equal((before, null), (t[id].Value, t[id].Reason));
        }
    }
    const string RecWords = """
        {"ok":true,"windowsRE":"on","advancedStartup":{"writable":true},"reset":{"why":"Windows' own recovery engine runs this; no API lets another program drive it"},
         "goBack":{"available":false,"why":"there is no previous version of Windows on this PC to go back to"},
         "fixWithUpdate":{"why":"reinstalling the current version comes from Windows Update; no API lets another program start it"},
         "troubleshooters":{"why":"Windows 11's troubleshooters now run inside Microsoft's Get Help app; there is no API for them"}}
        """;

    [Theory]
    [InlineData("a PC name can be at most 15 characters (this one has 16)"), InlineData("a PC name cannot contain spaces"), InlineData("a PC name cannot be only numbers")]
    [InlineData("a PC name can only use letters (A-Z), numbers and hyphens, not \"_\"")]
    public void About_a_name_Windows_does_not_take_springs_back_with_the_rule_it_broke(string rule)
    {
        var road = Pc(Device()).Answer("system.renamePc", new JsonObject { ["ok"] = false, ["reason"] = rule }.ToJsonString());
        using var t = Open(AboutPcPage.Page, road);
        int rev = t["system.about.name"].Rev;
        t.Page.Change("system.about.name", "A NAME IT REFUSES");
        Assert.Contains(rule, t["system.about.name"].Reason);
        Assert.Equal("TEST-PC", t["system.about.name"].Value.Text);
        Assert.NotEqual(rev, t["system.about.name"].Rev);   // the box is written again, though the value never changed
    }

    [Fact]
    public void About_the_running_name_typed_while_a_new_one_waits_is_a_rename_back()
    {
        var device = Device();
        device["pendingName"] = "NEW-NAME";
        var road = Pc(device);
        using var t = Open(AboutPcPage.Page, road);
        Assert.Equal("NEW-NAME", t["system.about.name"].Value.Text);
        Assert.Contains("Renamed: the new name takes effect after a restart. Until then this PC is still called TEST-PC", t["system.about.name"].Info);
        t.Page.Change("system.about.name", "new-name");
        Assert.Equal(0, road.Count("system.renamePc"));     // that is the name shown
        t.Page.Change("system.about.name", "TEST-PC");
        Assert.Equal("""system.renamePc {"name":"TEST-PC"}""", road.Last("system.renamePc"));
    }

    [Fact]
    public void About_reads_first_then_dashes_what_is_missing_and_a_failed_read_greys_the_name()
    {
        var road = new FakeRoad();
        var late = road.Hold("sysabout.get");
        string[] parts = [.. AboutPcPage.Page.Rows.Where(r => r is StatusRow).Select(r => r.Id)];
        Assert.Equal(13, parts.Length);
        using (var t = Open(AboutPcPage.Page, road))
        {
            Assert.All(parts, id => Assert.True(t[id].Waiting, id));
            late.Reply("""{"ok":true,"device":{"name":"TEST-PC"},"windows":{}}""");
            Assert.All(parts, id => Assert.Equal("—", t[id].Value.Text));
        }
        using (var t = Open(AboutPcPage.Page, new FakeRoad().Answer("sysabout.get", """{"ok":false,"reason":"access denied"}""")))
            Assert.Equal((true, false, "The device could not be read: access denied"), (t["system.about.name"].Disabled, t["system.about.name"].Shield, t["system.about.name"].Reason));
    }

    [Theory]
    [InlineData("Activated", true), InlineData("Not activated", false), InlineData("Grace period (hardware changed)", false), InlineData("Not activated (notification mode)", false)]
    [InlineData("Unknown (9)", false), InlineData("No Windows product key is installed", false)]
    public void Activation_shows_Windows_words_and_warns_unless_activated(string state, bool active)
    {
        using var t = Open(ActivationPage.Page, new FakeRoad().Answer("sysabout.activation", new JsonObject { ["ok"] = true, ["state"] = state, ["activated"] = active }.ToJsonString()));
        Assert.Equal((state, active ? Tone.Ok : Tone.Warn), (t["system.activation.state"].Value.Text, t["system.activation.state"].Tone));
        Assert.Equal("—", t["system.activation.channel"].Value.Text);
    }

    [Fact]
    public void Activation_says_it_takes_a_moment_and_hints_at_the_shape_of_a_key()
    {
        var road = new FakeRoad();
        road.Hold("sysabout.activation");
        using var t = Open(ActivationPage.Page, road);
        Assert.Equal("Reading… (Windows' licensing service takes a moment)", t["system.activation.state"].Value.Text);
        var key = (TextRow)t["system.activation.key"].Def;
        Assert.Equal(("XXXXX-XXXXX-XXXXX-XXXXX-XXXXX", true), (key.Placeholder, t["system.activation.key"].Shield));
        Assert.Contains("change the Windows product key", t["system.activation.key"].Info);
    }

    [Theory]
    [InlineData("system.troubleshoot.networkReset", "system.networkReset", "Reset every network adapter? VPN and virtual adapters are removed, and the PC must restart after.")]
    [InlineData("system.recovery.advanced", "sysabout.advancedStartup", "Restart the PC now into the boot options menu? Save your work first: open apps are closed.")]
    public void The_two_that_restart_or_remove_ask_in_full_and_a_question_left_alone_does_nothing(string id, string verb, string question)
    {
        var road = new FakeRoad().Answer("sysabout.recovery", RecWords);
        using var t = Open(All.Single(p => p.Rows.Any(r => r.Id == id)), road);
        t.Page.Press(id);
        Assert.True(t[id].Asking);
        Assert.Contains(question, Said(t, id));
        t.AdvanceMs(60_000);
        Assert.Equal(0, road.Count(verb));
    }

    [Fact]
    public void Recovery_and_Troubleshoot_repeat_Windows_reasons_and_say_when_they_were_not_read()
    {
        (PageDef Page, string Id, string Shows, string Why)[] only =
        [
            (RecoveryPage.Page, "system.recovery.reset", "Windows only", "Windows' own recovery engine runs this; no API lets another program drive it"),
            (RecoveryPage.Page, "system.recovery.goBack", "Not available", "there is no previous version of Windows on this PC to go back to"),
            (RecoveryPage.Page, "system.recovery.fix", "Windows only", "reinstalling the current version comes from Windows Update; no API lets another program start it"),
            (TroubleshootPage.Page, "system.troubleshoot.others", "Windows only", "Windows 11's troubleshooters now run inside Microsoft's Get Help app; there is no API for them"),
        ];
        foreach (var (page, id, shows, why) in only)
            using (var t = Open(page, new FakeRoad().Answer("sysabout.recovery", RecWords)))
                Assert.Equal((shows, why, Tone.Info), (t[id].Value.Text, t[id].Info, t[id].Tone));
        var no = new FakeRoad().Answer("sysabout.recovery", """{"ok":false,"reason":"access denied"}""");
        using (var t = Open(RecoveryPage.Page, no))
        {
            Assert.Equal("Recovery could not be read: access denied", t["system.recovery.re"].Reason);
            Assert.Equal((true, "Recovery could not be read: access denied"), (t["system.recovery.advanced"].Disabled, t["system.recovery.advanced"].Reason));
        }
        using (var t = Open(TroubleshootPage.Page, no))
        {
            Assert.Equal("Troubleshooters could not be read: access denied", t["system.troubleshoot.others"].Reason);
            Assert.False(t["system.troubleshoot.networkReset"].Disabled);   // the way out must not need the read
        }
    }

    /// These pages read once when they are opened and never again by themselves; and their cards stand in this order.
    [Theory]
    [InlineData("multitasking", "Mantle|Snap windows|Title bar window shake|Desktops|Alt+Tab"), InlineData("nearby", "Nearby sharing"), InlineData("projecting", "Projecting to this PC"), InlineData("remote", "Remote Desktop")]
    [InlineData("clipboard", "Mantle|Windows"), InlineData("aboutpc", "Device specifications|Windows specifications"), InlineData("activation", "Activation"), InlineData("troubleshoot", "Troubleshoot"), InlineData("recovery", "Recovery options")]
    public void A_quiet_page_reads_once_and_its_cards_stand_in_order(string page, string cards)
    {
        var w = new SystemWorld();
        w.Road.Answer("sysabout.recovery", RecWords).Answer("sysabout.activation", Active).Answer("sysabout.get", new JsonObject { ["ok"] = true, ["device"] = Device() }.ToJsonString());
        var def = All.Single(p => p.Id == page);
        using var t = Open(def, w.Road);
        Assert.Equal(cards, string.Join("|", t.Page.View.Cards.Select(c => c.Title)));
        int asked = w.Road.Calls.Count;
        Assert.Equal(def.Reads.Count, asked);
        t.AdvanceMs(120_000);
        Assert.Equal(asked, w.Road.Calls.Count);
    }

    /// What search knows of these pages, row by row (the words themselves are held to Electron's by SettingsWordsTests).
    [Theory]
    [InlineData("multitasking", "shake snap altTabTabs desktopsTaskbar mantleSnap"), InlineData("clipboard", "clear history mantle"), InlineData("aboutpc", "name processor win.version")]
    [InlineData("activation", "key state"), InlineData("troubleshoot", "networkReset others"), InlineData("recovery", "advanced goBack reset"), InlineData("nearby", "sharing"), InlineData("projecting", "available"), InlineData("remote", "desktop")]
    public void Search_finds_these_rows_of_the_page(string page, string rows)
    {
        var found = All.Single(p => p.Id == page).Rows.Where(r => r.Keywords != null).Select(r => r.Id).ToArray();
        Assert.All(rows.Split(' '), r => Assert.Contains(found, id => id.EndsWith("." + r)));
        if (page != "multitasking") Assert.Equal(rows.Split(' ').Length, found.Length);              // that one also finds Mantle's own two switchers
    }

    // ---- all ten: where they are and what search finds ----
    static readonly PageDef[] All = [NotificationsPage.Page, MultitaskingPage.Page, NearbyPage.Page, ProjectingPage.Page, RemotePage.Page, ClipboardPage.Page, AboutPcPage.Page, ActivationPage.Page, TroubleshootPage.Page, RecoveryPage.Page];

    [Fact]
    public void All_the_pages_keep_their_places_and_old_links()
    {
        Assert.Equal(["notifications", "multitasking", "nearby", "projecting", "remote", "clipboard", "aboutpc", "activation", "troubleshoot", "recovery"], All.OrderBy(p => p.Order).Select(p => p.Id));
        Assert.All(All, p => Assert.Equal(p.Id == "notifications" ? new[] { "notifications" } : new string[0], p.Replaces));   // the only one that was a section of its own
        var ids = All.SelectMany(p => p.Rows).Select(r => r.Id).ToArray();
        Assert.Equal(ids.Length, ids.Distinct().Count());
    }

    [Theory]
    [InlineData("ms-settings:quiethours", "notifications.dnd"), InlineData("ms-settings:notifications", "system.notifications.toasts"), InlineData("ms-settings:focus", "system.notifications.focus")]
    [InlineData("ms-settings:multitasking", "system.multitasking.snap"), InlineData("ms-settings:crossdevice", "system.nearby.sharing"), InlineData("ms-settings:project", "system.projecting.available")]
    [InlineData("ms-settings:remotedesktop", "system.remote.desktop"), InlineData("ms-settings:clipboard", "system.clipboard.history"), InlineData("ms-settings:about", "system.about.name")]
    [InlineData("ms-settings:activation", "system.activation.state"), InlineData("ms-settings:troubleshoot", "system.troubleshoot.others"), InlineData("ms-settings:recovery", "system.recovery.advanced")]
    public void A_Windows_link_has_exactly_one_row(string uri, string row)
        => Assert.Equal([row], All.SelectMany(p => p.Rows).Where(r => r.Uris.Contains(uri)).Select(r => r.Id));

    /// Two of Windows' answers are slow: the names of every app that sent something, and the licensing service.
    [Fact]
    public async Task Every_read_waits_as_long_as_it_needs()
    {
        var road = DispatchProxy.Create<ISettingsRoad, Limits>();
        foreach (var p in All.Append(PowerPage.Page))
            foreach (var r in p.Reads) await r.Get(new PageRun(road, "system", p.Id, new Readings()));
        Assert.Equal(["sysabout.activation 20000", "sysabout.get 8000", "sysabout.recovery 8000", "sysmulti.get 8000", "sysnotify.get 20000", "syspower.get 8000"],
            ((Limits)road).Seen.Distinct().Order(System.StringComparer.Ordinal));
    }

    /// A road that notes each sidecar read with its limit.
    public class Limits : DispatchProxy
    {
        public List<string> Seen { get; } = [];
        protected override object? Invoke(MethodInfo? m, object?[]? a)
        {
            if (m!.Name == nameof(ISettingsRoad.VerbAsync)) Seen.Add($"{a![0]} {a[2]}");
            return Task.FromResult(Reading.Fail("not asked"));
        }
    }
}
