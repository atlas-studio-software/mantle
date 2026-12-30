using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// Display (ui/settings/sections/system-display.test.js, and what it leaves out). Two made-up screens on a made-up PC.
public class DisplayPageTests
{
    const string D1 = "00000000000a1b2c-1001", D2 = "00000000000a1b2c-1002";
    const string Racer = @"C:\Games\Made Up Racer\racer.exe", Photo = @"C:\Tools\PhotoLab\photolab.exe", Video = "Contoso.VideoEditor_8wekyb3d8bbwe!App";
    const string Declined = """{"ok":false,"cancelled":true,"reason":"You said no to the administrator prompt; nothing changed."}""";

    static JsonArray Modes(params (int W, int H, int[] Hz, bool Native)[] sizes) =>
        new(sizes.SelectMany(s => s.Hz.Select(hz => (JsonNode)new JsonObject { ["width"] = s.W, ["height"] = s.H, ["hz"] = hz, ["native"] = s.Native })).ToArray());
    static JsonArray Ints(params int[] all) => new(all.Select(x => (JsonNode)x).ToArray());

    static JsonObject Built() => new()
    {
        ["display"] = D1, ["name"] = "Built-in display", ["kind"] = "internal", ["connector"] = "internal", ["active"] = true, ["available"] = true, ["primary"] = true,
        ["bounds"] = new JsonObject { ["x"] = 0, ["y"] = 0, ["width"] = 2560, ["height"] = 1600 },
        ["resolution"] = new JsonObject { ["width"] = 2560, ["height"] = 1600 }, ["refreshHz"] = 120, ["orientation"] = "landscape",
        ["native"] = new JsonObject { ["width"] = 2560, ["height"] = 1600, ["hz"] = 120 },
        ["modes"] = Modes((1280, 800, [60], false), (2560, 1600, [60, 120], true), (1920, 1200, [120, 60], false)),
        ["scale"] = new JsonObject { ["percent"] = 150, ["recommended"] = 150, ["allowed"] = Ints(100, 125, 150, 175, 200) },
        ["hdr"] = new JsonObject { ["supported"] = false, ["enabled"] = false, ["writable"] = false, ["reason"] = "this display does not report HDR support to Windows" },
    };

    static JsonObject Outside() => new()
    {
        ["display"] = D2, ["name"] = "Studio Monitor 27 (made up)", ["kind"] = "external", ["connector"] = "HDMI", ["active"] = true, ["available"] = true, ["primary"] = false,
        ["bounds"] = new JsonObject { ["x"] = 2560, ["y"] = 0, ["width"] = 3840, ["height"] = 2160 },
        ["resolution"] = new JsonObject { ["width"] = 3840, ["height"] = 2160 }, ["refreshHz"] = 60, ["orientation"] = "landscape",
        ["native"] = new JsonObject { ["width"] = 3840, ["height"] = 2160, ["hz"] = 60 },
        ["modes"] = Modes((3840, 2160, [60, 30], true), (2560, 1440, [144, 120, 60], false)),
        ["scale"] = new JsonObject { ["percent"] = 150, ["recommended"] = 150, ["allowed"] = Ints(100, 125, 150, 200, 300) },
        ["hdr"] = new JsonObject { ["supported"] = true, ["enabled"] = false, ["writable"] = true, ["sdrWhiteNits"] = 240 },
    };

    /// sysdisplay.get. The built-in screen is told second, so the order on the page is the page's own.
    static string Displays(int screens = 2, System.Action<JsonNode>? edit = null, string? pending = null)
    {
        var o = new JsonObject
        {
            ["ok"] = true,
            ["displays"] = screens switch { 0 => new JsonArray(), 1 => new JsonArray(Built()), _ => new JsonArray(Outside(), Built()) },
            ["topology"] = screens == 2
                ? new JsonObject { ["current"] = "extend", ["available"] = new JsonArray("internal", "clone", "extend", "external"), ["unavailable"] = new JsonObject() }
                : new JsonObject { ["current"] = "internal", ["available"] = new JsonArray("internal"), ["unavailable"] = new JsonObject { ["clone"] = "one screen", ["extend"] = "one screen" } },
            ["customScale"] = new JsonObject { ["on"] = false, ["percent"] = null, ["writable"] = false, ["why"] = "it takes effect after signing out" },
            ["pending"] = pending == null ? null : JsonNode.Parse(pending),
        };
        edit?.Invoke(o);
        return o.ToJsonString();
    }
    static JsonNode Built(JsonNode o) => o["displays"]!.AsArray().Single(d => (string?)d!["display"] == D1)!;
    static JsonNode Outside(JsonNode o) => o["displays"]!.AsArray().Single(d => (string?)d!["display"] == D2)!;
    static string Waiting(string token = "t1", int ms = 15000, string kind = "mode") => $$"""{"token":"{{token}}","kind":"{{kind}}","revertsInMs":{{ms}}}""";
    static string Began(string token = "t1", string kind = "mode") => $$"""{"what":"pending","token":"{{token}}","kind":"{{kind}}","keepWithinMs":15000}""";

    static string NightLight(System.Action<JsonNode>? edit = null)
    {
        var n = JsonNode.Parse("""
            {"ok":true,"present":true,"on":false,"schedule":{"value":"hours"},"from":{"text":"21:00"},"to":{"text":"07:00"},"sunset":{"text":null},"sunrise":{"text":null},
             "strength":{"percent":null,"reason":"not stored"},"writable":{"hours":true,"strength":false,"schedule":false,"why":"unknown layout"}}
            """)!;
        edit?.Invoke(n);
        return n.ToJsonString();
    }

    static string Gpu(System.Action<JsonNode>? edit = null)
    {
        var g = new JsonObject
        {
            ["ok"] = true,
            ["apps"] = new JsonArray(new JsonObject { ["app"] = Racer, ["pref"] = 2 }, new JsonObject { ["app"] = Photo, ["pref"] = 1 }, new JsonObject { ["app"] = Video, ["pref"] = 0 }),
            ["global"] = JsonNode.Parse("""{"SwapEffectUpgradeEnable":{"on":true},"VRROptimizeEnable":{"on":null,"reason":"not set: Windows' default applies"},"AutoHDREnable":{"on":false}}"""),
            ["gpuScheduling"] = JsonNode.Parse("""{"on":true,"supported":true,"writable":true,"restartPending":false}"""),
            ["gpus"] = JsonNode.Parse("""
                [{"name":"Made-up Integrated Graphics","hybrid":"integrated","gpuScheduling":{"supported":false}},
                 {"name":"Made-up Discrete GPU 4000","hybrid":"discrete","displaySupported":false,"gpuScheduling":{"supported":true,"enabled":true}}]
                """),
        };
        edit?.Invoke(g);
        return g.ToJsonString();
    }

    static string Qs(int level = 66, bool night = false, bool ok = true) =>
        $$"""{"ok":{{(ok ? "true" : "false")}},"reason":"the volume could not be read","brightness":{"ok":true,"present":true,"level":{{level}}},"nightlight":{"ok":true,"present":true,"on":{{(night ? "true" : "false")}}""" + "}}";

    static FakeRoad Pc(int screens = 2, System.Action<JsonNode>? edit = null) => new FakeRoad()
        .Answer("sysdisplay.get", Displays(screens, edit)).Answer("sysdisplay.nightlight", NightLight()).Answer("sysdisplay.gpuPrefs", Gpu()).Answer("qs.get", Qs())
        .Answer("settings.mantle", Win(true));
    static string Win(bool on, string more = "") => $$"""{"ok":true,"features":[{"name":"project","label":"Win+P","enabled":{{(on ? "true" : "false")}},"ok":true,"running":true{{more}}}]}""";
    static PageTest Open(FakeRoad road) => PageTest.Open("system", DisplayPage.Page, road);
    static string Shown(RowView r) => r.Options.Single(o => o.Value.ToString() == r.Value.ToString()).Label;
    static string[] Labels(RowView r) => r.Options.Select(o => o.Label).ToArray();

    /// A page on which a change of mode is waiting to be kept.
    static (PageTest T, FakeRoad Road) Changed()
    {
        var road = Pc();
        var t = Open(road);
        road.Answer("sysdisplay.mode", _ => { road.Answer("sysdisplay.get", Displays(pending: Waiting())); return """{"ok":true,"pending":true,"token":"t1","revertsInMs":15000}"""; });
        t.Page.Change("system.display.resolution", "1920x1200");
        road.Push("sysdisplay", Began());
        return (t, road);
    }

    // ---- what is drawn ----

    [Fact]
    public void The_cards_are_in_order_and_each_screen_has_its_own()
    {
        using var t = Open(Pc());
        Assert.Equal(["Brightness & colour", "Night light schedule", "Displays", null, null, "Arrangement", "Mantle", "Graphics", "Custom options for apps", "Graphics adapters"], t.Page.View.Cards.Select(c => c.Title));
        Assert.Equal("2 displays", t["display.monitors"].Value.ToString());
        Assert.Equal(("Built-in display", "2560 × 1600 · 120 Hz", "Main display · Built-in"), (t["display.monitor.0"].Label, t["display.monitor.0"].Value.ToString(), t["display.monitor.0"].Help));
        Assert.Equal(("Studio Monitor 27 (made up)", "3840 × 2160 · 60 Hz", "External · HDMI"), (t["display.monitor.1"].Label, t["display.monitor.1"].Value.ToString(), t["display.monitor.1"].Help));
        foreach (var id in new[] { "resolution", "refresh", "orientation", "scale", "hdr", "primary" }) Assert.True(t.Has("system.display." + id) && t.Has($"system.display.{id}.2"), id);
        Assert.False(t.Has("system.display.position"));   // the main screen is where it is
        Assert.Equal("Right of the main display", Shown(t["system.display.position.2"]));
        Assert.False(t.Has("system.display.keep"));
    }

    [Fact]
    public void A_screen_offers_what_windows_lists_with_the_best_one_named()
    {
        using var t = Open(Pc());
        Assert.Equal(["2560 × 1600 (Recommended)", "1920 × 1200", "1280 × 800"], Labels(t["system.display.resolution"]));
        Assert.Equal(["120 Hz", "60 Hz"], Labels(t["system.display.refresh"]));
        Assert.Equal(["100%", "125%", "150% (Recommended)", "175%", "200%"], Labels(t["system.display.scale"]));
        Assert.Equal(["Landscape", "Portrait", "Landscape (flipped)", "Portrait (flipped)"], Labels(t["system.display.orientation"]));
        Assert.Equal(("2560 × 1600 (Recommended)", "120 Hz", "150% (Recommended)", "Landscape"),
            (Shown(t["system.display.resolution"]), Shown(t["system.display.refresh"]), Shown(t["system.display.scale"]), Shown(t["system.display.orientation"])));
    }

    [Fact]
    public void What_windows_does_not_list_is_shown_as_it_is()
    {
        using var t = Open(Pc(1, o => { var d = Built(o); d["resolution"]!["width"] = 2000; d["resolution"]!["height"] = 1000; d["refreshHz"] = 75; d["scale"]!["percent"] = 110; }));
        Assert.Equal("2000 × 1000 (not in Windows' list)", Shown(t["system.display.resolution"]));
        Assert.Equal("75 Hz (not in Windows' list)", Shown(t["system.display.refresh"]));
        Assert.True(t["system.display.refresh"].Disabled);
        Assert.Equal("110%", Shown(t["system.display.scale"]));
    }

    [Fact]
    public void A_rate_of_59_94_is_the_listed_60_and_a_single_rate_says_so()
    {
        using var t = Open(Pc(1, o => { var d = Built(o); d["refreshHz"] = 59.94; d["modes"] = Modes((2560, 1600, [60], true)); }));
        Assert.Equal("60 Hz", Shown(t["system.display.refresh"]));
        Assert.Equal("2560 × 1600 · 59.94 Hz", t["display.monitor.0"].Value.ToString());
        Assert.Equal("This is the only rate Windows offers at this resolution", t["system.display.refresh"].Info);
    }

    [Fact]
    public void A_screen_without_a_list_of_modes_is_locked_and_says_why()
    {
        using var t = Open(Pc(1, o => { var d = Built(o); d["modes"] = new JsonArray(); d["modesReason"] = "the driver listed nothing"; }));
        foreach (var id in new[] { "system.display.resolution", "system.display.refresh" })
        {
            Assert.True(t[id].Disabled);
            Assert.Contains("the driver listed nothing", t[id].Reason, System.StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Hdr_is_read_only_on_a_screen_without_it_and_shows_the_sdr_level_when_on()
    {
        using var t = Open(Pc(edit: o => Outside(o)["hdr"]!["enabled"] = true));
        Assert.True(t["system.display.hdr"].Disabled);
        Assert.Equal("Read only here: this display does not report HDR support to Windows", t["system.display.hdr"].Reason);
        Assert.Equal((false, true, "SDR content brightness: 240 nits"), (t["system.display.hdr.2"].Disabled, t["system.display.hdr.2"].Value.On, t["system.display.hdr.2"].Info));
    }

    [Fact]
    public void A_connected_screen_that_is_not_used_is_locked_with_the_reason()
    {
        using var t = Open(Pc(edit: o => { var d = Outside(o); d["active"] = false; d.AsObject().Remove("resolution"); d["reason"] = "Windows is showing the picture on the other screen"; }));
        Assert.Equal(("Not in use", Tone.Info), (t["display.monitor.1"].Value.ToString(), t["display.monitor.1"].Tone));
        foreach (var id in new[] { "resolution.2", "refresh.2", "orientation.2", "scale.2", "hdr.2", "primary.2" })
        {
            Assert.True(t["system.display." + id].Disabled, id);
            Assert.Equal("Windows is showing the picture on the other screen", t["system.display." + id].Reason);
        }
        Assert.False(t.Has("system.display.position.2"));
        Assert.Equal("The only display in use is always the main one", t["system.display.primary"].Info);
    }

    [Fact]
    public void The_main_screen_says_so_and_the_other_can_become_it()
    {
        using var t = Open(Pc());
        Assert.Equal((true, "Main display", "This is your main display: the taskbar and new windows open here"), (t["system.display.primary"].Disabled, t["system.display.primary"].Text, t["system.display.primary"].Info));
        Assert.Equal((false, "Make main"), (t["system.display.primary.2"].Disabled, t["system.display.primary.2"].Text));
    }

    [Fact]
    public void One_screen_has_one_layout_and_says_why_there_is_no_other()
    {
        using var t = Open(Pc(1));
        Assert.True(t["system.display.topology"].Disabled);
        Assert.Equal("Read only here: only one display is connected, so there is no other layout (Duplicate these displays: one screen; Extend these displays: one screen)", t["system.display.topology"].Reason);
        Assert.Equal("Show only on the built-in display", Shown(t["system.display.topology"]));
        Assert.False(t.Has("display.monitor.1"));
    }

    [Fact]
    public void Custom_scaling_is_shown_and_never_offered()
    {
        using (var t = Open(Pc())) Assert.Equal(("Off", Tone.Info, "Read only here: it takes effect after signing out"), (t["system.display.customScale"].Value.ToString(), t["system.display.customScale"].Tone, t["system.display.customScale"].Info));
        using (var t = Open(Pc(edit: o => { o["customScale"]!["on"] = true; o["customScale"]!["percent"] = 133; }))) Assert.Equal(("On: 133%", Tone.Warn), (t["system.display.customScale"].Value.ToString(), t["system.display.customScale"].Tone));
        using (var t = Open(Pc(edit: o => o["customScale"] = JsonNode.Parse("""{"on":null,"reason":"it could not be opened"}""")))) Assert.Equal("Not read", t["system.display.customScale"].Value.ToString());
    }

    // ---- the map ----

    [Fact]
    public void Two_screens_are_drawn_where_windows_has_them()
    {
        using var t = Open(Pc());
        var map = t["system.display.arrange"];
        Assert.Equal((D1, "The main display sits at the top left"), (map.Value.ToString(), map.Help));
        var screens = Assert.IsType<DisplayMapData>(map.Data).Screens;
        Assert.Equal([new MapScreen(D1, "Built-in display", 0, 0, 2560, 1600, true), new MapScreen(D2, "Studio Monitor 27 (made up)", 2560, 0, 3840, 2160, false)], screens);
    }

    /// A screen that stands at none of the four places says where it is; "right" puts it back against the main one's edge.
    [Fact]
    public void A_screen_that_stands_elsewhere_says_where_and_can_be_put_beside_the_main_one()
    {
        var road = Pc(edit: o => { Outside(o)["bounds"]!["x"] = 2560; Outside(o)["bounds"]!["y"] = 300; }).Answer("sysdisplay.arrange", """{"ok":true}""");
        using var t = Open(road);
        var place = t["system.display.position.2"];
        Assert.Equal("Where it is now (2560, 300)", Shown(place));
        Assert.Equal(["Where it is now (2560, 300)", "Right of the main display", "Left of the main display", "Above the main display", "Below the main display"], Labels(place));
        Assert.False(t.Has("system.display.position"));    // the main one stands where it is
        t.Page.Change("system.display.position.2", "right");
        Assert.Equal($$"""sysdisplay.arrange {"positions":[{"display":"{{D2}}","x":2560,"y":0}]}""", road.Last("sysdisplay.arrange"));
        // beside it already: only the four; and with nowhere to measure from there is no row
        using (var beside = Open(Pc())) Assert.Equal(("Right of the main display", 4), (Shown(beside["system.display.position.2"]), Labels(beside["system.display.position.2"]).Length));
        using (var lost = Open(Pc(edit: o => Built(o)["bounds"] = null))) Assert.False(lost.Has("system.display.position.2"));
    }

    [Fact]
    public void Displays_that_could_not_be_read_say_why_wherever_they_are_missed()
    {
        using var t = Open(Pc().Answer("sysdisplay.get", """{"ok":false,"reason":"the helper is starting"}"""));
        foreach (string row in new[] { "display.monitor.0", "system.display.topology", "system.display.customScale", "system.display.arrange" })
            Assert.Equal((row, "The displays could not be read: the helper is starting"), (row, t[row].Reason));
        Assert.False(t["display.brightness"].Disabled);
        Assert.False(t.Has("system.display.keep"));
    }

    [Fact]
    public void One_screen_has_nothing_to_arrange_and_none_says_so()
    {
        using (var t = Open(Pc(1))) Assert.Equal((null, "Only one display is in use, so there is nothing to arrange"), (t["system.display.arrange"].Data, t["system.display.arrange"].Info));
        using var none = Open(Pc(0));
        Assert.Equal((null, "Windows did not report where the displays are"), (none["system.display.arrange"].Data, none["system.display.arrange"].Reason));
        Assert.Equal(("None", "Windows reported no displays"), (none["display.monitor.0"].Value.ToString(), none["display.monitor.0"].Reason));
        Assert.False(none.Has("system.display.resolution"));
    }

    // ---- what is asked for ----

    [Theory]
    [InlineData("resolution", "1920x1200", """sysdisplay.mode {"display":"00000000000a1b2c-1001","width":1920,"height":1200}""")]
    [InlineData("resolution.2", "2560x1440", """sysdisplay.mode {"display":"00000000000a1b2c-1002","width":2560,"height":1440}""")]
    [InlineData("orientation", "portrait", """sysdisplay.mode {"display":"00000000000a1b2c-1001","width":2560,"height":1600,"orientation":"portrait","hz":120}""")]
    [InlineData("topology", "clone", """sysdisplay.topology {"mode":"clone"}""")]
    [InlineData("position.2", "left", """sysdisplay.arrange {"positions":[{"display":"00000000000a1b2c-1002","x":-3840,"y":0}]}""")]
    [InlineData("position.2", "above", """sysdisplay.arrange {"positions":[{"display":"00000000000a1b2c-1002","x":0,"y":-2160}]}""")]
    [InlineData("position.2", "below", """sysdisplay.arrange {"positions":[{"display":"00000000000a1b2c-1002","x":0,"y":1600}]}""")]
    public void A_pick_asks_for_exactly_that(string row, string value, string call) => Asks(row, value, call);

    [Theory]
    [InlineData("refresh", 60, """sysdisplay.mode {"display":"00000000000a1b2c-1001","width":2560,"height":1600,"hz":60}""")]
    [InlineData("refresh.2", 30, """sysdisplay.mode {"display":"00000000000a1b2c-1002","width":3840,"height":2160,"hz":30}""")]
    [InlineData("scale", 125, """sysdisplay.scale {"display":"00000000000a1b2c-1001","percent":125}""")]
    [InlineData("scale.2", 200, """sysdisplay.scale {"display":"00000000000a1b2c-1002","percent":200}""")]
    public void A_picked_number_asks_for_exactly_that(string row, int value, string call) => Asks(row, value, call);

    [Fact]
    public void Hdr_and_the_main_screen_ask_for_their_own_screen()
    {
        Asks("hdr.2", true, $$"""sysdisplay.hdr {"display":"{{D2}}","on":true}""");
        var road = Pc().Answer("sysdisplay.primary", """{"ok":true}""");
        using var t = Open(road);
        t.Page.Press("system.display.primary");   // already main: the button is off
        Assert.Equal(0, road.Count("sysdisplay.primary"));
        t.Page.Press("system.display.primary.2");
        Assert.Equal($$"""sysdisplay.primary {"display":"{{D2}}"}""", road.Last("sysdisplay.primary"));
    }

    static void Asks(string row, Val value, string call)
    {
        string verb = call.Split(' ')[0];
        var road = Pc().Answer(verb, """{"ok":true}""");
        using var t = Open(road);
        t.Page.Change("system.display." + row, value);
        Assert.Equal(call, road.Last(verb));
        Assert.Equal(1, road.Count(verb));
    }

    [Theory]
    [InlineData("resolution", "1920x1200", "sysdisplay.mode")]
    [InlineData("topology", "clone", "sysdisplay.topology")]
    [InlineData("position.2", "left", "sysdisplay.arrange")]
    public void A_refused_change_springs_back_with_the_reason(string row, string value, string verb)
    {
        var road = Pc().Answer(verb, """{"ok":false,"reason":"the driver refused it"}""");
        using var t = Open(road);
        var before = t["system.display." + row];
        t.Page.Change("system.display." + row, value);
        var after = t["system.display." + row];
        Assert.Equal(before.Value, after.Value);
        Assert.True(after.Rev > before.Rev);
        Assert.Contains("the driver refused it", after.Reason, System.StringComparison.OrdinalIgnoreCase);
    }

    // ---- keep or revert ----

    [Fact]
    public void A_change_waits_to_be_kept_and_counts_down()
    {
        var (t, _) = Changed();
        using (t)
        {
            var keep = t["system.display.keep"];
            Assert.Equal(("Keep these display settings?", true, "Going back in 15 s", Tone.Warn), (keep.Label, keep.KeepOrBack, keep.Value.ToString(), keep.Tone));
            Assert.Equal("Display change", t.Page.View.Cards[0].Title);
            t.AdvanceMs(3000);
            Assert.Equal("Going back in 12 s", t["system.display.keep"].Value.ToString());
        }
    }

    [Fact]
    public void While_it_waits_no_second_change_can_start_but_scale_and_hdr_can()
    {
        var (t, road) = Changed();
        using (t)
        {
            foreach (var id in new[] { "resolution", "refresh", "orientation", "primary", "topology", "resolution.2", "refresh.2", "orientation.2", "primary.2", "position.2" })
            {
                Assert.True(t["system.display." + id].Disabled, id);
                Assert.Contains("Keep or revert the display change above first", t["system.display." + id].Info);
            }
            Assert.False(t["system.display.scale"].Disabled || t["system.display.scale.2"].Disabled || t["system.display.hdr.2"].Disabled);
            int asked = road.Count("sysdisplay.mode");
            t.Page.Change("system.display.refresh.2", 30);
            Assert.Equal(asked, road.Count("sysdisplay.mode"));
        }
    }

    [Theory]
    [InlineData("keep", "sysdisplay.keep", "kept", "Kept")]
    [InlineData("back", "sysdisplay.revert", "reverted", "Put back")]
    public void The_two_buttons_end_it_and_the_note_goes_away(string press, string verb, string what, string said)
    {
        var (t, road) = Changed();
        using (t)
        {
            road.Answer(verb, _ => { road.Answer("sysdisplay.get", Displays()); return """{"ok":true}"""; });
            t.Page.Press("system.display.keep", press);
            Assert.Equal(verb + """ {"token":"t1"}""", road.Last(verb));
            road.Push("sysdisplay", $$"""{"what":"{{what}}","token":"t1","kind":"mode","ok":true,"why":"asked"}""");
            Assert.Equal((false, said), (t["system.display.keep"].KeepOrBack, t["system.display.keep"].Value.ToString()));
            Assert.False(t["system.display.resolution"].Disabled);
            t.AdvanceMs(7000);
            Assert.False(t.Has("system.display.keep"));
        }
    }

    [Fact]
    public void Time_running_out_puts_it_back_and_the_note_stays()
    {
        var (t, road) = Changed();
        using (t)
        {
            t.AdvanceMs(14900);
            road.Answer("sysdisplay.get", Displays());
            road.Push("sysdisplay", """{"what":"reverted","token":"t1","kind":"mode","ok":true,"why":"timeout"}""");
            Assert.Equal(("Put back", "It was not kept in time, so the previous settings are back"), (t["system.display.keep"].Value.ToString(), t["system.display.keep"].Info));
            t.AdvanceMs(20000);
            Assert.Equal("Put back", t["system.display.keep"].Value.ToString());
        }
    }

    [Theory]
    [InlineData("kept", "Not saved", "the driver said no")]
    [InlineData("reverted", "Not put back", "the driver said no")]
    public void An_end_that_failed_says_so_and_stays(string what, string said, string why)
    {
        var (t, road) = Changed();
        using (t)
        {
            road.Answer("sysdisplay.get", Displays());
            road.Push("sysdisplay", $$"""{"what":"{{what}}","token":"t1","kind":"mode","ok":false,"why":"asked","reason":"{{why}}"}""");
            t.AdvanceMs(10000);
            Assert.Equal(said, t["system.display.keep"].Value.ToString());
            Assert.Contains(why, t["system.display.keep"].Reason, System.StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void The_end_of_another_change_does_not_end_this_one()
    {
        var (t, road) = Changed();
        using (t)
        {
            road.Push("sysdisplay", """{"what":"reverted","token":"t0","kind":"mode","ok":true,"why":"timeout"}""");
            Assert.True(t["system.display.keep"].KeepOrBack);
            Assert.True(t["system.display.resolution"].Disabled);
        }
    }

    [Fact]
    public void A_failed_read_while_it_waits_leaves_the_two_buttons()
    {
        var (t, road) = Changed();
        using (t)
        {
            road.Answer("sysdisplay.get", """{"ok":false,"reason":"the screens are changing"}""");
            t.AdvanceMs(8000);
            road.Push("sysdisplay", Began());
            Assert.True(t["system.display.keep"].KeepOrBack);
            Assert.True(t["system.display.resolution"].Disabled);
            road.Answer("sysdisplay.revert", """{"ok":true}""");
            t.Page.Press("system.display.keep", "back");
            Assert.Equal("""sysdisplay.revert {"token":"t1"}""", road.Last("sysdisplay.revert"));
        }
    }

    [Fact]
    public void A_change_that_was_already_waiting_is_found_when_the_page_opens()
    {
        var road = Pc().Answer("sysdisplay.get", Displays(pending: Waiting("t9", 9000)));
        using var t = Open(road);
        Assert.Equal((true, "Going back in 9 s"), (t["system.display.keep"].KeepOrBack, t["system.display.keep"].Value.ToString()));
        road.Answer("sysdisplay.keep", """{"ok":false,"reason":"no display change is waiting with that token (it was already kept or reverted)"}""");
        t.Page.Press("system.display.keep", "keep");
        Assert.Equal("""sysdisplay.keep {"token":"t9"}""", road.Last("sysdisplay.keep"));
        Assert.Contains("already kept or reverted", t["system.display.keep"].Reason);
    }

    // ---- brightness and night light ----

    [Fact]
    public void A_good_brightness_is_shown_even_when_the_rest_of_the_answer_failed()
    {
        using var t = Open(Pc().Answer("qs.get", Qs(41, ok: false)));
        Assert.Equal((false, "41", null), (t["display.brightness"].Disabled, t["display.brightness"].Value.ToString(), t["display.brightness"].Reason));
        Assert.False(t["display.nightlight"].Disabled);
    }

    [Fact]
    public void An_answer_without_the_two_parts_is_a_failed_read()
    {
        using var t = Open(Pc().Answer("qs.get", """{"ok":false,"reason":"the helper is not running"}"""));
        Assert.True(t["display.brightness"].Disabled && t["display.nightlight"].Disabled);
        Assert.StartsWith("The brightness could not be read: ", t["display.brightness"].Reason);
        Assert.StartsWith("Night light could not be read: ", t["display.nightlight"].Reason);
    }

    [Fact]
    public void A_pc_without_a_backlight_or_night_light_says_so()
    {
        using var t = Open(Pc().Answer("qs.get", """{"ok":true,"brightness":{"ok":true,"present":false},"nightlight":{"ok":true,"present":false}}"""));
        Assert.Equal((true, "This display does not expose its brightness to Windows"), (t["display.brightness"].Disabled, t["display.brightness"].Reason));
        Assert.Equal((true, "Night light is not set up on this PC"), (t["display.nightlight"].Disabled, t["display.nightlight"].Reason));
    }

    [Fact]
    public void Brightness_and_night_light_use_the_bars_own_command()
    {
        var road = Pc();
        road.Answer("qs.set", a =>
        {
            if ((string?)a!["part"] == "nightlight") { road.Answer("qs.get", Qs(30, true)); return """{"ok":true,"state":{"on":true}}"""; }
            road.Answer("qs.get", Qs(30)); return """{"ok":true,"state":{"level":30}}""";
        });
        using var t = Open(road);
        t.Page.Change("display.brightness", 30);
        t.AdvanceMs(1000);
        Assert.Equal("""qs.set {"part":"brightness","value":30}""", road.Last("qs.set"));
        t.Page.Change("display.nightlight", true);
        Assert.Equal("""qs.set {"part":"nightlight","value":true}""", road.Last("qs.set"));
        Assert.Equal(("30", true), (t["display.brightness"].Value.ToString(), t["display.nightlight"].Value.On));
    }

    [Fact]
    public void A_test_run_changes_neither_and_says_what_it_would_have_done()
    {
        var road = Pc();
        road.Test = true;
        using var t = Open(road);
        t.Page.Change("display.brightness", 30);
        t.AdvanceMs(1000);
        t.Page.Change("display.nightlight", true);
        Assert.Equal(0, road.Count("qs.set"));
        Assert.Contains("test run: the brightness was not changed (would set 30%)", t["display.brightness"].Info + t["display.brightness"].Reason);
        Assert.Contains("test run: night light was not turned on", t["display.nightlight"].Info + t["display.nightlight"].Reason);
        Assert.Equal(("66", false), (t["display.brightness"].Value.ToString(), t["display.nightlight"].Value.On));
    }

    // ---- the schedule ----

    [Fact]
    public void The_schedule_shows_its_hours_and_locks_what_cannot_be_written()
    {
        using var t = Open(Pc());
        Assert.Equal(("Set hours", "21:00", "07:00"), (Shown(t["system.display.nightlight.schedule"]), Shown(t["system.display.nightlight.from"]), Shown(t["system.display.nightlight.to"])));
        Assert.Equal((23, "01:00", "23:00"), (t["system.display.nightlight.from"].Options.Count, t["system.display.nightlight.from"].Options[0].Label, t["system.display.nightlight.from"].Options[^1].Label));
        Assert.True(t["system.display.nightlight.schedule"].Disabled && t["system.display.nightlight.strength"].Disabled);
        Assert.StartsWith("Read only here: switching the schedule adds or removes a field", t["system.display.nightlight.schedule"].Reason);
        Assert.StartsWith("Read only here: Windows has not stored a strength on this PC yet", t["system.display.nightlight.strength"].Reason);
        Assert.False(t["system.display.nightlight.from"].Disabled);
    }

    [Fact]
    public void An_odd_hour_is_shown_and_an_unused_one_says_when_it_counts()
    {
        using var t = Open(Pc().Answer("sysdisplay.nightlight", NightLight(n => { n["schedule"]!["value"] = "sunset"; n["from"]!["text"] = "21:30"; n["to"]!["text"] = null; })));
        Assert.Equal("21:30 (set outside Mantle)", Shown(t["system.display.nightlight.from"]));
        Assert.Equal("Used when the schedule is \"Set hours\"", t["system.display.nightlight.from"].Info);
        Assert.Equal("Not set in Windows' night light settings", t["system.display.nightlight.to"].Info);
        Assert.Equal("Windows works the times out from your location", t["system.display.nightlight.schedule"].Info);
    }

    [Fact]
    public void An_hour_and_a_schedule_and_a_strength_are_each_sent_alone()
    {
        var road = Pc().Answer("sysdisplay.nightlight", NightLight(n => { n["writable"]!["schedule"] = true; n["writable"]!["strength"] = true; n["strength"]!["percent"] = 48; }))
            .Answer("sysdisplay.nightlightSet", """{"ok":true}""");
        using var t = Open(road);
        t.Page.Change("system.display.nightlight.from", "22:00");
        Assert.Equal("""sysdisplay.nightlightSet {"from":"22:00"}""", road.Last("sysdisplay.nightlightSet"));
        t.Page.Change("system.display.nightlight.to", "06:00");
        Assert.Equal("""sysdisplay.nightlightSet {"to":"06:00"}""", road.Last("sysdisplay.nightlightSet"));
        t.Page.Change("system.display.nightlight.schedule", "off");
        Assert.Equal("""sysdisplay.nightlightSet {"schedule":"off"}""", road.Last("sysdisplay.nightlightSet"));
        t.Page.Change("system.display.nightlight.strength", 70);
        t.AdvanceMs(1000);
        Assert.Equal("""sysdisplay.nightlightSet {"strength":70}""", road.Last("sysdisplay.nightlightSet"));
    }

    // ---- graphics ----

    [Fact]
    public void Graphics_shows_the_cards_the_switches_and_the_apps()
    {
        using var t = Open(Pc());
        Assert.Equal("Made-up Integrated Graphics, Made-up Discrete GPU 4000", t["system.display.gpu"].Value.ToString());
        Assert.Equal((true, true, false, false), (t["system.display.gpu.scheduling"].Value.On, t["system.display.gpu.windowed"].Value.On, t["system.display.gpu.vrr"].Value.On, t["system.display.gpu.autoHdr"].Value.On));
        Assert.Equal(("Not set: Windows' default applies", null), (t["system.display.gpu.vrr"].Info, t["system.display.gpu.vrr"].Reason));
        Assert.Equal([("racer.exe", "High performance"), ("photolab.exe", "Power saving"), ("VideoEditor", "Let Windows decide")], t["system.display.gpu.apps"].Items.Select(i => (i.Item.Label, i.Item.Value ?? "")));
        Assert.Equal([("No GPU scheduling", "Integrated: power saving"), ("GPU scheduling on", "Discrete: high performance · Renders only")], t["system.display.gpu.adapters"].Items.Select(i => (i.Item.Value ?? "", i.Item.Help ?? "")));
    }

    [Theory]
    [InlineData("windowed", false, "SwapEffectUpgradeEnable")]
    [InlineData("vrr", true, "VRROptimizeEnable")]
    [InlineData("autoHdr", true, "AutoHDREnable")]
    public void Each_graphics_switch_sets_its_own_value(string row, bool on, string key)
    {
        var road = Pc().Answer("sysdisplay.gpuGlobalSet", """{"ok":true}""");
        using var t = Open(road);
        t.Page.Change("system.display.gpu." + row, on);
        Assert.Equal($$"""sysdisplay.gpuGlobalSet {"key":"{{key}}","on":{{(on ? "true" : "false")}}}""", road.Last("sysdisplay.gpuGlobalSet"));
    }

    [Fact]
    public void Gpu_scheduling_asks_for_the_admin_step_only_when_windows_wants_it()
    {
        var road = Pc().Answer("sysdisplay.gpuSchedulingSet", """{"ok":false,"needsAdmin":true,"elevate":"sysdisplay.gpuScheduling","reason":"it needs administrator permission"}""")
            .Answer("sysdisplay.gpuScheduling", Declined);
        using var t = Open(road);
        t.Page.Change("system.display.gpu.scheduling", false);
        Assert.Equal("""sysdisplay.gpuSchedulingSet {"on":false}""", road.Last("sysdisplay.gpuSchedulingSet"));
        Assert.Equal("""sysdisplay.gpuScheduling {"on":false}""", road.Last("sysdisplay.gpuScheduling"));
        Assert.True(t["system.display.gpu.scheduling"].Value.On);   // declined: still on
        Assert.Contains("You said no to the administrator prompt", t["system.display.gpu.scheduling"].Reason + t["system.display.gpu.scheduling"].Info);

        road.Answer("sysdisplay.gpuScheduling", _ => { road.Answer("sysdisplay.gpuPrefs", Gpu(g => { g["gpuScheduling"]!["on"] = false; g["gpuScheduling"]!["restartPending"] = true; })); return """{"ok":true,"on":false}"""; });
        t.Page.Change("system.display.gpu.scheduling", false);
        Assert.False(t["system.display.gpu.scheduling"].Value.On);
        Assert.EndsWith("\nChanged, but it takes effect after a restart", t["system.display.gpu.scheduling"].Info);   // under the line about the admin prompt

        var plain = Pc().Answer("sysdisplay.gpuSchedulingSet", """{"ok":true,"on":false}""");
        using var u = Open(plain);
        u.Page.Change("system.display.gpu.scheduling", false);
        Assert.Equal(0, plain.Count("sysdisplay.gpuScheduling"));
    }

    [Theory]
    [InlineData(false, true, "Read only here: the driver does not support it")]
    [InlineData(true, false, "It is on in the registry, but the driver does not support it")]
    public void Gpu_scheduling_the_driver_lacks_can_only_be_turned_off(bool on, bool locked, string why)
    {
        using var t = Open(Pc().Answer("sysdisplay.gpuPrefs", Gpu(g => g["gpuScheduling"] = new JsonObject { ["on"] = on, ["writable"] = false, ["reason"] = "the driver does not support it" })));
        Assert.Equal((locked, why), (t["system.display.gpu.scheduling"].Disabled, t["system.display.gpu.scheduling"].Reason));
    }

    [Fact]
    public void An_app_takes_another_choice_and_a_new_one_starts_on_windows_choice()
    {
        var road = Pc().Answer("sysdisplay.gpuPrefSet", """{"ok":true}""");
        using var t = Open(road);
        Assert.Equal(["Let Windows decide", "Power saving"], t.ItemOf("system.display.gpu.apps", Racer).Actions.Select(a => a.Text));
        t.Page.Press("system.display.gpu.apps", "1", Racer);
        Assert.Equal((Racer, 1), Sent(road));
        t.Page.Change("system.display.gpu.add", "  " + @"C:\Games\new.exe" + " ");
        Assert.Equal((@"C:\Games\new.exe", 0), Sent(road));
        Assert.Equal("", t["system.display.gpu.add"].Value.ToString());

        road.Answer("sysdisplay.gpuPrefSet", """{"ok":false,"reason":"that is not the full path of a program"}""");
        t.Page.Change("system.display.gpu.add", "game");
        Assert.Contains("not the full path", t["system.display.gpu.add"].Reason);
    }
    static (string?, int) Sent(FakeRoad road)
    {
        var a = JsonNode.Parse(road.Last("sysdisplay.gpuPrefSet")!["sysdisplay.gpuPrefSet ".Length..])!;
        return ((string?)a["app"], (int)a["pref"]!);
    }

    // ---- reading ----

    [Theory]
    [InlineData("sysdisplay.get", "display.monitors", "The displays could not be read: ")]
    [InlineData("sysdisplay.nightlight", "system.display.nightlight.from", "The night light schedule could not be read: ")]
    [InlineData("sysdisplay.gpuPrefs", "system.display.gpu.scheduling", "The graphics settings could not be read: ")]
    public void Each_part_waits_and_fails_in_its_own_words(string verb, string row, string words)
    {
        var road = Pc();
        var late = road.Hold(verb);
        using var t = Open(road);
        Assert.True(t[row].Waiting);
        Assert.False(t["display.brightness"].Waiting);
        late.Reply("""{"ok":false,"reason":"Windows did not answer"}""");
        Assert.True(t[row].Disabled);
        Assert.StartsWith(words, t[row].Reason);
        Assert.False(t["display.brightness"].Disabled);
    }

    [Fact]
    public void It_reads_again_every_15_seconds_and_not_while_hidden()
    {
        var road = Pc();
        using var t = Open(road);
        int first = road.Count("sysdisplay.get");
        t.AdvanceMs(15100);
        Assert.Equal(first + 1, road.Count("sysdisplay.get"));
        t.Page.Hide();
        t.AdvanceMs(60000);
        Assert.Equal(first + 1, road.Count("sysdisplay.get"));
        t.Page.Show();
        Assert.Equal(first + 2, road.Count("sysdisplay.get"));
    }

    [Fact]
    public void Search_has_every_control_once()
    {
        const string S = "system.display.";
        Assert.Equal(("Display", "Monitors, brightness, night light, scale, graphics"), (DisplayPage.Page.Title, DisplayPage.Page.Help));
        var rows = DisplayPage.Page.Rows.Where(r => r.Keywords != null).ToArray();
        var ids = new[]
        {
            "display.brightness", "display.monitors", "display.nightlight", S + "arrange", S + "customScale", S + "gpu", S + "gpu.apps", S + "gpu.autoHdr", S + "gpu.scheduling", S + "gpu.vrr", S + "gpu.windowed",
            S + "hdr", S + "mantle", S + "nightlight.schedule", S + "nightlight.strength", S + "orientation", S + "primary", S + "refresh", S + "resolution", S + "scale", S + "topology",
        };
        Assert.Equal(ids, rows.Select(r => r.Id).Order(System.StringComparer.Ordinal));
        Assert.Equal(new[] { ("display.monitors", "ms-settings:display"), ("display.nightlight", "ms-settings:nightlight"), (S + "gpu", "ms-settings:display-advancedgraphics"), (S + "hdr", "ms-settings:display-hdr") },
            DisplayPage.Page.Rows.SelectMany(r => r.Uris.Select(u => (r.Id, u))).Order());
        using var t = Open(Pc());
        Assert.All(ids, id => Assert.True(t.Has(id), id));
    }

    [Fact]
    public void Mantles_own_display_pop_up_is_switched_here()
    {
        var road = Pc();
        using var t = Open(road);
        const string row = "system.display.mantle";
        Assert.True(t[row].Value.On);
        bool on = true;
        road.Answer("settings.mantle", _ => Win(on)).Answer("settings.enable", a => { on = (bool)a!["on"]!; return """{"ok":true,"feature":{"name":"project","enabled":""" + (on ? "true" : "false") + "}}"; });
        t.Page.Change(row, false);
        Assert.Equal("""settings.enable {"feature":"project","on":false}""", road.Last("settings.enable"));
        Assert.Equal((false, false), (t[row].Value.On, t[row].Disabled));
        road.Answer("settings.enable", """{"ok":false,"reason":"the file is locked"}""");
        t.Page.Change(row, true);
        Assert.Equal((false, "the file is locked"), (t[row].Value.On, t[row].Reason));

        using var none = Open(Pc().Answer("settings.mantle", """{"ok":true,"features":[]}"""));
        Assert.True(none[row].Disabled); Assert.Contains("not installed", none[row].Reason);
    }

    [Fact]
    public void A_push_from_the_bar_shows_at_once_and_reads_nothing_else()
    {
        var road = Pc();
        using var t = Open(road);
        int was = road.Count("sysdisplay.get"), night = road.Count("sysdisplay.nightlight"), gpu = road.Count("sysdisplay.gpuPrefs");
        road.Answer("qs.get", Qs(41, true)).Push("qs");
        Assert.Equal((41.0, true), (t["display.brightness"].Value.Number, t["display.nightlight"].Value.On));
        Assert.Equal((was, night, gpu), (road.Count("sysdisplay.get"), road.Count("sysdisplay.nightlight"), road.Count("sysdisplay.gpuPrefs")));
    }

    [Fact]
    public void Sunset_to_sunrise_says_its_times_or_that_windows_works_them_out()
    {
        const string Row = "system.display.nightlight.schedule";
        using var known = Open(Pc().Answer("sysdisplay.nightlight", NightLight(n => { n["schedule"]!["value"] = "sunset"; n["sunset"]!["text"] = "20:14"; n["sunrise"]!["text"] = "06:31"; })));
        Assert.Equal(("Sunset to sunrise", "Sunset 20:14, sunrise 06:31"), (Shown(known[Row]), known[Row].Info));
        using var unknown = Open(Pc().Answer("sysdisplay.nightlight", NightLight(n => n["schedule"]!["value"] = "sunset")));
        Assert.Equal("Windows works the times out from your location", unknown[Row].Info);
    }

    [Theory]
    [InlineData("""{"ok":false,"reason":"Windows did not answer"}""", "The night light schedule could not be read: Windows did not answer")]
    [InlineData("""{"ok":true,"present":false}""", "Windows has no night light settings yet")]
    [InlineData("""{"ok":true,"present":true,"schedule":{"value":"off"},"writable":{"hours":false,"strength":false,"schedule":false,"why":"the layout is not known"}}""", "Read only here: the layout is not known")]
    [InlineData("""{"ok":true,"present":true,"schedule":{"value":"off"},"writable":{"hours":false,"strength":false,"schedule":false}}""", "Read only here: Mantle cannot write this safely")]
    public void The_four_schedule_rows_are_locked_together_with_the_reason(string answer, string why)
    {
        using var t = Open(Pc().Answer("sysdisplay.nightlight", answer));
        foreach (var part in new[] { "schedule", "from", "to", "strength" })
            Assert.Equal((true, why), (t["system.display.nightlight." + part].Disabled, t["system.display.nightlight." + part].Reason));
    }

    [Fact]
    public void Graphics_that_cannot_be_read_lock_every_control_with_the_reason()
    {
        const string G = "system.display.gpu", Why = "The graphics settings could not be read: Windows did not answer";
        using var t = Open(Pc().Answer("sysdisplay.gpuPrefs", """{"ok":false,"reason":"Windows did not answer"}"""));
        foreach (var part in new[] { ".scheduling", ".windowed", ".vrr", ".autoHdr", ".add" }) Assert.Equal((true, Why), (t[G + part].Disabled, t[G + part].Reason));
        foreach (var part in new[] { ".apps", ".adapters" }) Assert.Equal(Why, t[G + part].Reason);
    }

    [Theory]
    [InlineData("keep")]
    [InlineData("back")]
    public void A_change_that_ended_unheard_says_it_is_no_longer_waiting(string press)
    {
        void Gone(PageTest t)
        {
            var row = t["system.display.keep"];
            Assert.Equal((false, "Display change", "No longer waiting"), (row.KeepOrBack, row.Label, row.Value.ToString()));
            Assert.Equal("It was kept or put back while this page was not listening. The values below are what Windows has now", row.Info);
            Assert.False(t["system.display.resolution"].Disabled);
        }
        var (read, one) = Changed();
        using (read) { one.Answer("sysdisplay.get", Displays()); read.AdvanceMs(15100); Gone(read); }

        var road = Pc().Answer("sysdisplay.get", Displays(pending: Waiting()));
        using var t = Open(road);
        road.Answer("sysdisplay.get", Displays());
        foreach (var verb in new[] { "keep", "revert" }) road.Answer("sysdisplay." + verb, """{"ok":false,"reason":"no display change is waiting with that token"}""");
        t.Page.Press("system.display.keep", press);
        Gone(t);
    }

    [Fact]
    public void A_test_run_changes_no_display_and_starts_no_countdown()
    {
        var road = Pc();
        road.Test = true;
        foreach (var verb in new[] { "mode", "topology", "nightlightSet", "gpuGlobalSet" }) road.Answer("sysdisplay." + verb, """{"ok":true,"dryRun":true,"reason":"test run: nothing was changed (would write: one value)"}""");
        using (var t = Open(road))
            foreach (var (row, to) in new (string, Val)[] { ("system.display.resolution", "1920x1200"), ("system.display.topology", "clone"), ("system.display.nightlight.from", "22:00"), ("system.display.gpu.autoHdr", true) })
            {
                var was = t[row].Value;
                t.Page.Change(row, to);
                Assert.Equal(was, t[row].Value);
                Assert.Contains("test run: nothing was changed", t[row].Info, System.StringComparison.OrdinalIgnoreCase);
                Assert.False(t.Has("system.display.keep"));
            }
        road.Answer("sysdisplay.get", Displays(pending: Waiting()));
        using var u = Open(road);
        foreach (var (press, verb, did) in new[] { ("keep", "keep", "kept"), ("back", "revert", "put back") })
        {
            u.Page.Press("system.display.keep", press);
            Assert.Equal(0, road.Count("sysdisplay." + verb));
            Assert.Contains($"test run: nothing was {did} (a test run never changes a display, so no change is waiting)", u["system.display.keep"].Info, System.StringComparison.OrdinalIgnoreCase);
        }
    }
}
