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
