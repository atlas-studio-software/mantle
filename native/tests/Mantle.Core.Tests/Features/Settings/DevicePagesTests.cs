using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// Bluetooth &amp; devices > Mouse, Touchpad, Keyboard, Pen, Cameras, AutoPlay, USB. Every device is made up.
public class DevicePagesTests
{
    /// The input half of the sidecar: it remembers what it is told and answers with what it then reads.
    static FakeRoad Inputs(Action<JsonObject>? change = null)
    {
        var at = JsonNode.Parse("""
            {"ok":true,"values":{"mouse.primary":"left","mouse.speed":10,"mouse.enhancePrecision":true,"mouse.scrollLines":3,"mouse.scrollInactive":true,"mouse.scrollChars":3,
              "mouse.doubleClickMs":500,"mouse.clickLock":false,"mouse.trails":0,"mouse.vanish":true,"mouse.sonar":false,"mouse.snapToDefault":false,
              "keyboard.repeatDelay":1,"keyboard.repeatRate":31,"keyboard.caretBlinkMs":530},"problems":[],
             "mouse":{"present":true,"buttons":5,"wheel":true},
             "touchpad":{"present":true,"active":true,"maxContacts":5,"values":{"touchpad.enabled":true,"touchpad.whenMouse":true,"touchpad.speed":10,"touchpad.sensitivity":2,"touchpad.tap":true,
              "touchpad.twoFingerTap":true,"touchpad.tapDrag":true,"touchpad.rightClickZone":true,"touchpad.pan":true,"touchpad.scrollReversed":false,"touchpad.zoom":true} },
             "pen":{"present":false,"reason":"No pen has been used on this PC","touch":true,"maxTouches":10}}
            """)!.AsObject();
        change?.Invoke(at);
        return new FakeRoad().Answer("devinput.get", _ => at.ToJsonString()).Answer("devinput.set", a =>
        {
            var key = a!["key"]!.ToString();
            var values = (key.StartsWith("touchpad.") ? at["touchpad"]!["values"] : at["values"])!.AsObject();
            values[key] = a["value"]!.DeepClone();
            return new JsonObject { ["ok"] = true, ["now"] = a["value"]!.DeepClone() }.ToJsonString();
        });
    }
    static PageDef PageOf(string name) => name switch { "mouse" => MousePage.Page, "touchpad" => TouchpadPage.Page, "keyboard" => KeyboardPage.Page, _ => PenPage.Page };
    static PageTest Open(string page, FakeRoad road) => PageTest.Open("devices", PageOf(page), road);
    static string Words(RowView r) => ((r.Def as SliderRow)?.Format is { } f && r.Value.Number is { } n ? f(n) : r.Options.FirstOrDefault(o => o.Value == r.Value)?.Label) ?? r.Value.ToString();
    const string Broken = """{"ok":false,"error":"no answer from the input settings"}""";

    [Fact]
    public void Mouse_shows_every_value()
    {
        using var t = Open("mouse", Inputs());
        Assert.Equal(("5 buttons, wheel", Tone.Ok), (t["devices.mouse.present"].Value.ToString(), t["devices.mouse.present"].Tone));
        Assert.Equal(("Left", "Multiple lines at a time"), (Words(t["devices.mouse.primary"]), Words(t["devices.mouse.scrollMode"])));
        double N(string id) => t["devices.mouse." + id].Value.Number!.Value;
        Assert.Equal((10, 3, 3, 500, 0), (N("speed"), N("scrollLines"), N("scrollChars"), N("doubleClick"), N("trails")));
        Assert.Equal("Off", Words(t["devices.mouse.trails"]));
        bool On(string id) => t["devices.mouse." + id].Value.On;
        Assert.Equal((true, true, false, true, false, false), (On("precision"), On("scrollInactive"), On("clickLock"), On("vanish"), On("sonar"), On("snap")));
        Assert.All(t.Page.View.Rows, r => Assert.False(r.Disabled, r.Id));
        Assert.Equal([null, "Mouse", "Scrolling", "More mouse settings"], t.Page.View.Cards.Select(c => string.IsNullOrEmpty(c.Title) ? null : c.Title));
    }

    [Theory]
    [InlineData("mouse", "devices.mouse.primary", "right", "mouse.primary", "\"right\"")]
    [InlineData("mouse", "devices.mouse.speed", 14, "mouse.speed", "14")]
    [InlineData("mouse", "devices.mouse.precision", false, "mouse.enhancePrecision", "false")]
    [InlineData("mouse", "devices.mouse.scrollLines", 5, "mouse.scrollLines", "5")]
    [InlineData("mouse", "devices.mouse.scrollInactive", false, "mouse.scrollInactive", "false")]
    [InlineData("mouse", "devices.mouse.scrollChars", 6, "mouse.scrollChars", "6")]
    [InlineData("mouse", "devices.mouse.doubleClick", 400, "mouse.doubleClickMs", "400")]
    [InlineData("mouse", "devices.mouse.clickLock", true, "mouse.clickLock", "true")]
    [InlineData("mouse", "devices.mouse.trails", 4, "mouse.trails", "4")]
    [InlineData("mouse", "devices.mouse.vanish", false, "mouse.vanish", "false")]
    [InlineData("mouse", "devices.mouse.sonar", true, "mouse.sonar", "true")]
    [InlineData("mouse", "devices.mouse.snap", true, "mouse.snapToDefault", "true")]
    [InlineData("touchpad", "devices.touchpad.enabled", false, "touchpad.enabled", "false")]
    [InlineData("touchpad", "devices.touchpad.whenMouse", false, "touchpad.whenMouse", "false")]
    [InlineData("touchpad", "devices.touchpad.speed", 7, "touchpad.speed", "7")]
    [InlineData("touchpad", "devices.touchpad.sensitivity", 4, "touchpad.sensitivity", "4")]
    [InlineData("touchpad", "devices.touchpad.tap", false, "touchpad.tap", "false")]
    [InlineData("touchpad", "devices.touchpad.twoFingerTap", false, "touchpad.twoFingerTap", "false")]
    [InlineData("touchpad", "devices.touchpad.tapDrag", false, "touchpad.tapDrag", "false")]
    [InlineData("touchpad", "devices.touchpad.rightClickZone", false, "touchpad.rightClickZone", "false")]
    [InlineData("touchpad", "devices.touchpad.pan", false, "touchpad.pan", "false")]
    [InlineData("touchpad", "devices.touchpad.scrollDirection", true, "touchpad.scrollReversed", "true")]
    [InlineData("touchpad", "devices.touchpad.zoom", false, "touchpad.zoom", "false")]
    [InlineData("keyboard", "devices.keyboard.repeatDelay", 2, "keyboard.repeatDelay", "2")]
    [InlineData("keyboard", "devices.keyboard.repeatRate", 12, "keyboard.repeatRate", "12")]
    [InlineData("keyboard", "devices.keyboard.caretBlinkMs", 700, "keyboard.caretBlinkMs", "700")]
    public void An_input_row_sends_its_key_shows_the_answer_and_springs_back_when_refused(string page, string row, object to, string key, string sent)
    {
        Val v = to switch { bool b => b, int i => i, _ => (string)to };
        var road = Inputs();
        using var t = Open(page, road);
        var before = t[row].Value;
        Assert.NotEqual(v, before);
        t.Page.Change(row, v);
        Assert.Equal($$"""devinput.set {"key":"{{key}}","value":{{sent}}}""", road.Last("devinput.set"));
        Assert.Equal((v, null), (t[row].Value, t[row].Reason));
        Assert.Equal(1, road.Count("devinput.set"));

        using var no = Open(page, Inputs().Answer("devinput.set", """{"ok":false,"error":"Windows refused it"}"""));
        no.Page.Change(row, v);
        Assert.Equal(before, no[row].Value);
        Assert.Contains("Windows refused it", no[row].Reason);
    }

    [Fact]
    public void The_wheel_scrolls_lines_or_one_screen()
    {
        var road = Inputs();
        using var t = Open("mouse", road);
        t.Page.Change("devices.mouse.scrollMode", "page");
        Assert.Equal("""devinput.set {"key":"mouse.scrollLines","value":"page"}""", road.Last("devinput.set"));
        Assert.Equal(("One screen at a time", true, "The wheel scrolls one screen at a time"), (Words(t["devices.mouse.scrollMode"]), t["devices.mouse.scrollLines"].Disabled, t["devices.mouse.scrollLines"].Info));
        t.Page.Change("devices.mouse.scrollMode", "lines");
        Assert.Equal("""devinput.set {"key":"mouse.scrollLines","value":3}""", road.Last("devinput.set"));
        Assert.False(t["devices.mouse.scrollLines"].Disabled);
    }

    [Fact]
    public void A_pointer_trail_of_one_is_off()
    {
        var road = Inputs(o => o["values"]!["mouse.trails"] = 1);
        using var t = Open("mouse", road);
        Assert.Equal((0d, "Off"), (t["devices.mouse.trails"].Value.Number, Words(t["devices.mouse.trails"])));
        t.Page.Change("devices.mouse.trails", 5);
        t.Page.Change("devices.mouse.trails", 1);
        Assert.Equal("""devinput.set {"key":"mouse.trails","value":0}""", road.Last("devinput.set"));
    }

    [Fact]
    public void A_value_windows_did_not_report_locks_only_its_own_row()
    {
        using var t = Open("mouse", Inputs(o =>
        {
            o["values"]!.AsObject().Remove("mouse.sonar"); o["values"]!.AsObject().Remove("mouse.vanish");
            o["problems"] = new JsonArray("mouse.sonar: the call failed (Windows error 5)"); o["mouse"] = new JsonObject { ["present"] = false };
        }));
        Assert.Equal((true, "the call failed (Windows error 5)"), (t["devices.mouse.sonar"].Disabled, t["devices.mouse.sonar"].Reason));
        Assert.Equal((true, "Windows did not report this value"), (t["devices.mouse.vanish"].Disabled, t["devices.mouse.vanish"].Reason));
        Assert.False(t["devices.mouse.snap"].Disabled);
        Assert.Equal(("No mouse found", Tone.Warn), (t["devices.mouse.present"].Value.ToString(), t["devices.mouse.present"].Tone));
    }

    [Theory]
    [InlineData("mouse", "devices.mouse.present", "The mouse settings could not be read: ")]
    [InlineData("touchpad", "devices.touchpad.present", "The touchpad could not be read: ")]
    [InlineData("keyboard", "devices.keyboard.repeatDelay", "The keyboard settings could not be read: ")]
    [InlineData("pen", "devices.pen.present", "The pen could not be read: ")]
    public void A_failed_read_is_said_once_with_its_reason(string page, string row, string says)
    {
        using var t = Open(page, new FakeRoad().Answer("devinput.get", Broken));
        Assert.StartsWith(says + "no answer", t[row].Reason);
        Assert.All(t.Page.View.Rows, r => Assert.StartsWith("The ", r.Reason));
        Assert.InRange(t.Page.View.Rows.Count(), 1, 2);
    }

    [Fact]
    public void Touchpad_shows_every_value_or_only_that_there_is_none()
    {
        using var t = Open("touchpad", Inputs());
        Assert.Equal("In use · 5 fingers", t["devices.touchpad.present"].Value.ToString());
        Assert.Equal(("Medium sensitivity", "Down motion scrolls up", 10d), (Words(t["devices.touchpad.sensitivity"]), Words(t["devices.touchpad.scrollDirection"]), t["devices.touchpad.speed"].Value.Number));
        Assert.All(new[] { "enabled", "whenMouse", "tap", "twoFingerTap", "tapDrag", "rightClickZone", "pan", "zoom" }, k => Assert.True(t["devices.touchpad." + k].Value.On, k));
        using var none = Open("touchpad", Inputs(o => o["touchpad"] = new JsonObject { ["present"] = false }));
        Assert.Equal(("None", "Windows reports no precision touchpad"), (none["devices.touchpad.present"].Value.ToString(), none["devices.touchpad.present"].Reason));
        Assert.Single(none.Page.View.Rows);
    }

    [Fact]
    public void Keyboard_shows_every_value_and_the_cursor_can_stop_blinking()
    {
        var road = Inputs();
        using var t = Open("keyboard", road);
        Assert.Equal(("Fast", 530d, true), (Words(t["devices.keyboard.repeatRate"]), t["devices.keyboard.caretBlinkMs"].Value.Number, t["devices.keyboard.caretBlink"].Value.On));
        var delay = ((SliderRow)t["devices.keyboard.repeatDelay"].Def).Format!;
        Assert.Equal(["Short (0.25 s)", "0.5 s", "0.75 s", "Long (1 s)"], new double[] { 0, 1, 2, 3 }.Select(delay));
        t.Page.Change("devices.keyboard.caretBlink", false);
        Assert.Equal("""devinput.set {"key":"keyboard.caretBlinkMs","value":"off"}""", road.Last("devinput.set"));
        Assert.Equal((false, true), (t["devices.keyboard.caretBlink"].Value.On, t["devices.keyboard.caretBlinkMs"].Disabled));
        t.Page.Change("devices.keyboard.caretBlink", true);
        Assert.Equal("""devinput.set {"key":"keyboard.caretBlinkMs","value":530}""", road.Last("devinput.set"));
        Assert.Equal((true, false), (t["devices.keyboard.caretBlink"].Value.On, t["devices.keyboard.caretBlinkMs"].Disabled));
    }

    [Fact]
    public void Pen_and_touch_are_shown()
    {
        using var t = Open("pen", Inputs());
        Assert.Equal(("None", "No pen has been used on this PC", null), (t["devices.pen.present"].Value.ToString(), t["devices.pen.present"].Info, t["devices.pen.present"].Reason));
        Assert.Equal("10-point touch", t["devices.pen.touch"].Value.ToString());
        using var pen = Open("pen", Inputs(o => o["pen"] = new JsonObject { ["present"] = true }));
        Assert.Equal(("Present", "None"), (pen["devices.pen.present"].Value.ToString(), pen["devices.pen.touch"].Value.ToString()));
        Assert.Equal("Pen buttons and handwriting settings are not in Mantle yet", pen["devices.pen.present"].Reason);
    }

    // ---- cameras
    static FakeRoad Cameras(string? admin = null)
    {
        var on = true;
        return new FakeRoad().Answer("devcam.list", _ => $$"""
            {"ok":true,"cameras":[{"device":"USB\\EXAMPLE\\1","name":"Example camera","enabled":{{(on ? "true" : "false")}},"where":"front"},{"device":"","name":"Virtual camera","enabled":true,"reason":"Windows gives it no id"}],
             "defaultReason":"Each app chooses its own camera"}
            """).Answer("camera.setEnabled", a => { if (admin == null) on = a!["on"]!.GetValue<bool>(); return admin ?? """{"ok":true}"""; });
    }

    [Fact]
    public void Cameras_are_listed_and_switched_by_an_administrator()
    {
        var road = Cameras();
        using var t = PageTest.Open("devices", CamerasPage.Page, road);
        const string list = "devices.cameras.list";
        var key = NetworkParts.Key(@"USB\EXAMPLE\1");
        Assert.Equal(["Example camera", "Virtual camera"], t[list].Items.Select(i => i.Item.Label));
        Assert.Equal(("Enabled · Front", 0), (t[list].Items[0].Item.Help, t[list].Items[1].Actions.Count));
        Assert.Equal("Windows gives it no id", t[list].Items[1].Reason);
        Assert.DoesNotContain("EXAMPLE", key);
        Assert.Equal(("None in Windows", "Each app chooses its own camera"), (t["devices.cameras.default"].Value.ToString(), t["devices.cameras.default"].Info));
        Assert.NotNull(t[list].Items[0].Actions.Single().Admin);
        t.Page.Press(list, "disable", key);
        Assert.Equal("""{"device":"USB\\EXAMPLE\\1","on":false}""", road.Last("camera.setEnabled")!.Split(' ', 2)[1]);
        Assert.Equal(("Disabled · Front", "Enable"), (t.ItemOf(list, key).Item.Help, t.ItemOf(list, key).Actions.Single().Text));
        t.Page.Press(list, "enable", key);
        Assert.StartsWith("Enabled", t.ItemOf(list, key).Item.Help);
    }

    [Theory]
    [InlineData("""{"ok":false,"cancelled":true}""", "You said no to the administrator prompt")]
    [InlineData("""{"ok":false,"error":"the camera is in use"}""", "the camera is in use")]
    public void A_camera_that_was_not_switched_says_why(string answer, string says)
    {
        using var t = PageTest.Open("devices", CamerasPage.Page, Cameras(answer));
        var key = NetworkParts.Key(@"USB\EXAMPLE\1");
        t.Page.Press("devices.cameras.list", "disable", key);
        var item = t.ItemOf("devices.cameras.list", key);
        Assert.Contains(says, item.Reason + "|" + item.Info, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("Enabled", item.Item.Help);
    }

    [Fact]
    public void No_cameras_and_an_unreadable_list_each_say_so()
    {
        using var none = PageTest.Open("devices", CamerasPage.Page, new FakeRoad().Answer("devcam.list", """{"ok":true,"cameras":[],"reason":"No camera is plugged in"}"""));
        Assert.Equal(("No cameras", "No camera is plugged in"), (none["devices.cameras.list"].Empty, none["devices.cameras.list"].Info));
        using var bad = PageTest.Open("devices", CamerasPage.Page, new FakeRoad().Answer("devcam.list", Broken));
        Assert.StartsWith("The cameras could not be read", bad["devices.cameras.list"].Reason);
        Assert.False(bad.Has("devices.cameras.default"));
    }

    // ---- AutoPlay
    static FakeRoad AutoPlay()
    {
        var (on, chosen) = (true, "");
        return new FakeRoad().Answer("autoplay.get", _ => $$"""
            {"ok":true,"enabled":{{(on ? "true" : "false")}},"media":[
             {"media":"StorageOnArrival","label":"Removable drive","page":"settings","chosen":"{{chosen}}","choices":[{"handler":"OpenFolder","label":"Open folder to view files"},{"handler":"TakeNoAction","label":"Take no action"}]},
             {"media":"PlayDVD","label":"DVD movie","page":"classic","chosen":"TakeNoAction","choices":[{"handler":"TakeNoAction","label":"Take no action"}]}]}
            """)
            .Answer("autoplay.enable", a => { on = a!["on"]!.GetValue<bool>(); return $$"""{"ok":true,"now":{{(on ? "true" : "false")}} }"""; })
            .Answer("autoplay.choose", a => { chosen = a!["handler"]!.ToString(); return $$"""{"ok":true,"now":"{{chosen}}"}"""; });
    }

    [Fact]
    public void AutoPlay_is_switched_and_chosen_for_each_kind_of_media()
    {
        var road = AutoPlay();
        using var t = PageTest.Open("devices", AutoPlayPage.Page, road);
        var drive = "devices.autoplay." + NetworkParts.Key("StorageOnArrival");
        Assert.True(t["devices.autoplay.enabled"].Value.On);
        Assert.Equal(["Choose AutoPlay defaults", "More kinds of media"], t.Page.View.Cards.Skip(1).Select(c => c.Title));
        Assert.Equal(("Removable drive", "", "Not chosen (ask with a notification)"), (t[drive].Label, t[drive].Value.ToString(), Words(t[drive])));
        t.Page.Change(drive, "OpenFolder");
        Assert.Equal("""autoplay.choose {"media":"StorageOnArrival","handler":"OpenFolder"}""", road.Last("autoplay.choose"));
        Assert.Equal("Open folder to view files", Words(t[drive]));
        t.Page.Change(drive, "");
        Assert.Equal((1, "OpenFolder"), (road.Count("autoplay.choose"), t[drive].Value.Text));
        Assert.Contains("Pick one of the actions", t[drive].Reason);
        t.Page.Change("devices.autoplay.enabled", false);
        Assert.Equal("""autoplay.enable {"on":false}""", road.Last("autoplay.enable"));
        Assert.Equal((false, true, "AutoPlay is off for everything"), (t["devices.autoplay.enabled"].Value.On, t[drive].Disabled, t[drive].Info));
    }

    [Fact]
    public void AutoPlay_refused_or_unreadable_says_why()
    {
        using var no = PageTest.Open("devices", AutoPlayPage.Page, AutoPlay().Answer("autoplay.enable", """{"ok":false,"error":"set by your organisation"}""").Answer("autoplay.choose", """{"ok":false,"error":"not possible"}"""));
        no.Page.Change("devices.autoplay.enabled", false);
        Assert.True(no["devices.autoplay.enabled"].Value.On);
        Assert.Contains("set by your organisation", no["devices.autoplay.enabled"].Reason);
        var drive = "devices.autoplay." + NetworkParts.Key("StorageOnArrival");
        no.Page.Change(drive, "OpenFolder");
        Assert.Equal("", no[drive].Value.ToString());
        Assert.Contains("not possible", no[drive].Reason);
        using var bad = PageTest.Open("devices", AutoPlayPage.Page, new FakeRoad().Answer("autoplay.get", Broken));
        Assert.StartsWith("AutoPlay could not be read", bad["devices.autoplay.enabled"].Reason);
        Assert.Single(bad.Page.View.Rows);
    }

    // ---- USB
    static FakeRoad Usb()
    {
        var at = new Dictionary<string, bool> { ["notifyErrors"] = true, ["notifyWeakCharger"] = true, ["batterySaver"] = false };
        string Now(string k, bool v) { at[k] = v; return $$"""{"ok":true,"now":{{(v ? "true" : "false")}} }"""; }
        return new FakeRoad().Answer("usb.get", _ => """{"ok":true,"settings":[""" + string.Join(",", at.Select(p => $$"""{"key":"{{p.Key}}","label":"{{p.Key}} in words","on":{{(p.Value ? "true" : "false")}} }""")) + "]}")
            .Answer("usb.set", a => Now(a!["key"]!.ToString(), a["value"]!.GetValue<bool>())).Answer("usb.setBatterySaver", a => Now("batterySaver", a!["on"]!.GetValue<bool>()));
    }

    [Fact]
    public void Usb_switches_are_read_and_written()
    {
        var road = Usb();
        using var t = PageTest.Open("devices", UsbPage.Page, road);
        Assert.Equal((true, true, false), (t["devices.usb.notifyErrors"].Value.On, t["devices.usb.notifyWeakCharger"].Value.On, t["devices.usb.batterySaver"].Value.On));
        Assert.Equal("notifyErrors in words", t["devices.usb.notifyErrors"].Label);
        foreach (var key in new[] { "notifyErrors", "notifyWeakCharger" })
        {
            t.Page.Change("devices.usb." + key, false);
            Assert.Equal($$"""usb.set {"key":"{{key}}","value":false}""", road.Last("usb.set"));
            Assert.False(t["devices.usb." + key].Value.On);
        }
        Assert.True(t["devices.usb.batterySaver"].Shield);
        t.Page.Change("devices.usb.batterySaver", true);
        Assert.Equal("""usb.setBatterySaver {"on":true}""", road.Last("usb.setBatterySaver"));
        Assert.True(t["devices.usb.batterySaver"].Value.On);
    }

    [Fact]
    public void Usb_refused_cancelled_or_unreadable_says_why()
    {
        using var t = PageTest.Open("devices", UsbPage.Page, Usb().Answer("usb.set", """{"ok":false,"error":"it did not stick"}""").Answer("usb.setBatterySaver", """{"ok":false,"cancelled":true}"""));
        t.Page.Change("devices.usb.notifyErrors", false);
        Assert.True(t["devices.usb.notifyErrors"].Value.On);
        Assert.Contains("it did not stick", t["devices.usb.notifyErrors"].Reason);
        t.Page.Change("devices.usb.batterySaver", true);
        Assert.False(t["devices.usb.batterySaver"].Value.On);
        using var bad = PageTest.Open("devices", UsbPage.Page, new FakeRoad().Answer("usb.get", Broken));
        Assert.StartsWith("The USB settings could not be read", bad["devices.usb.notifyErrors"].Reason);
        Assert.Single(bad.Page.View.Rows);
    }

    // ---- the section
    [Fact]
    public void The_section_has_the_nine_pages_in_windows_order()
    {
        var pages = SettingsMapFor("devices");
        Assert.Equal(["bluetooth", "printers", "mouse", "touchpad", "keyboard", "pen", "cameras", "autoplay", "usb"], pages);
    }
    static string[] SettingsMapFor(string section)
        => typeof(DevicesSection).Assembly.GetTypes().Where(x => x.GetCustomAttributes(typeof(PageOfAttribute), false).Cast<PageOfAttribute>().Any(a => a.Section == section))
            .Select(x => (PageDef)x.GetProperty("Page")!.GetValue(null)!).OrderBy(p => p.Order).Select(p => p.Id).ToArray();

    // ---- waiting, missing and refused
    [Theory]
    [InlineData("mouse", "devices.mouse.present")]
    [InlineData("touchpad", "devices.touchpad.present")]
    [InlineData("pen", "devices.pen.present")]
    public void A_device_that_is_still_being_read_shows_dots_then_not_read(string page, string row)
    {
        var road = Inputs();
        var late = road.Hold("devinput.get");
        using var t = Open(page, road);
        Assert.Equal("…", t[row].Value.ToString());
        Assert.Null(t[row].Reason);
        late.Reply(Broken);
        Assert.Equal(("Not read", Tone.Warn), (t[row].Value.ToString(), t[row].Tone));
        Assert.Contains("no answer from the input settings", t[row].Reason);
    }

    [Theory]
    [InlineData("the touchpad is switched off in the firmware")]
    [InlineData("Windows could not be asked about the touchpad")]
    public void A_missing_touchpad_gives_windows_reason(string why)
    {
        using var t = Open("touchpad", Inputs(o => o["touchpad"] = new JsonObject { ["present"] = false, ["reason"] = why }));
        Assert.Equal(("None", Tone.Warn), (t["devices.touchpad.present"].Value.ToString(), t["devices.touchpad.present"].Tone));
        Assert.Equal(why, t["devices.touchpad.present"].Reason, ignoreCase: true);
    }

    [Fact]
    public void A_touchpad_that_is_there_but_not_in_use_and_touch_without_a_count_say_only_that()
    {
        using var t = Open("touchpad", Inputs(o => { o["touchpad"]!["active"] = false; o["touchpad"]!["maxContacts"] = 0; }));
        Assert.Equal("Present", t["devices.touchpad.present"].Value.ToString());
        using var p = Open("pen", Inputs(o => o["pen"] = new JsonObject { ["present"] = false, ["touch"] = true }));
        Assert.Equal("Present", p["devices.pen.touch"].Value.ToString());
    }

    [Theory]
    [InlineData("mouse", "devices.mouse.snap", true)]
    [InlineData("mouse", "devices.mouse.speed", 14)]
    [InlineData("touchpad", "devices.touchpad.tap", false)]
    [InlineData("keyboard", "devices.keyboard.repeatRate", 12)]
    public void A_test_run_of_an_input_setting_springs_back_and_says_so(string page, string row, object to)
    {
        using var t = Open(page, Inputs().Answer("devinput.set", """{"ok":true,"dryRun":true,"reason":"Test run, nothing changed"}"""));
        var before = t[row].Value;
        t.Page.Change(row, to is bool b ? (Val)b : (int)to);
        Assert.Equal(before, t[row].Value);
        Assert.Contains("nothing changed", t[row].Reason + "|" + t[row].Info);
    }

    [Fact]
    public void The_repeat_rate_is_slow_at_one_end_and_the_cursor_waits_until_it_blinks()
    {
        using var t = Open("keyboard", Inputs(o => o["values"]!["keyboard.repeatRate"] = 0));
        Assert.Equal("Slow", Words(t["devices.keyboard.repeatRate"]));
        using var no = Open("keyboard", Inputs().Answer("devinput.set", """{"ok":false,"error":"it works now, but it could not be saved for the next sign-in"}"""));
        no.Page.Change("devices.keyboard.caretBlink", false);
        Assert.True(no["devices.keyboard.caretBlink"].Value.On);
        Assert.Contains("could not be saved for the next sign-in", no["devices.keyboard.caretBlink"].Reason);
        Assert.False(no["devices.keyboard.caretBlinkMs"].Disabled);
    }

    [Fact]
    public void The_cameras_wait_ask_as_an_administrator_and_one_that_was_unplugged_says_so()
    {
        const string list = "devices.cameras.list";
        var road = Cameras();
        var late = road.Hold("devcam.list");
        using var t = PageTest.Open("devices", CamerasPage.Page, road);
        Assert.Contains("Reading the cameras…", string.Join("|", t[list].Help, t[list].Info, t[list].Empty));
        late.Reply("""{"ok":true,"cameras":[{"device":"a","name":"Example camera","enabled":true}]}""");
        Assert.Equal("switch this camera on or off", t[list].Items[0].Actions.Single().Admin);
        using var none = PageTest.Open("devices", CamerasPage.Page, new FakeRoad().Answer("devcam.list", """{"ok":true,"cameras":[],"reason":"Windows lists no camera on this PC"}"""));
        Assert.Equal((0, "Windows lists no camera on this PC"), (none[list].Items.Count, none[list].Info));
    }

    [Fact]
    public void AutoPlay_keeps_windows_order_and_words_and_says_what_it_could_not_read()
    {
        using var t = PageTest.Open("devices", AutoPlayPage.Page, new FakeRoad().Answer("autoplay.get", """
            {"ok":true,"enabled":null,"enabledReason":"the switch could not be opened","media":[
             {"media":"CameraMemoryOnArrival","label":"Memory card","page":"settings","chosen":"TakeNoAction","choices":[{"handler":"TakeNoAction","label":"Take no action"}]},
             {"media":"StorageOnArrival","label":"Removable drive","page":"settings","chosen":"ExampleHandler","choices":[{"handler":"ExampleHandler"}]},
             {"media":"HandleBDMovie","label":"Blu-ray movie","page":"classic","chosen":"","choices":[{"handler":"TakeNoAction","label":"Take no action"}]}]}
            """));
        Assert.Equal([["Memory card", "Removable drive"], ["Blu-ray movie"]], t.Page.View.Cards.Skip(1).Select(c => c.Rows.Select(r => r.Label).ToArray()));
        Assert.Equal("ExampleHandler", Words(t["devices.autoplay." + NetworkParts.Key("StorageOnArrival")]));   // a program that gave no name is named by its key
    }

    [Theory]
    [InlineData("StorageOnArrival", "OpenFolder")]
    [InlineData("PlayDVD", "Another")]
    public void An_action_windows_does_not_offer_for_that_media_springs_back(string media, string pick)
    {
        const string why = "that handler is not one Windows offers for this media";
        using var t = PageTest.Open("devices", AutoPlayPage.Page, new FakeRoad().Answer("autoplay.get", """
            {"ok":true,"enabled":true,"media":[
             {"media":"StorageOnArrival","label":"Removable drive","page":"settings","chosen":"TakeNoAction","choices":[{"handler":"OpenFolder","label":"Open folder to view files"},{"handler":"TakeNoAction","label":"Take no action"}]},
             {"media":"PlayDVD","label":"DVD movie","page":"classic","chosen":"TakeNoAction","choices":[{"handler":"TakeNoAction","label":"Take no action"},{"handler":"Another","label":"Another action"}]}]}
            """).Answer("autoplay.choose", new JsonObject { ["ok"] = false, ["error"] = why }.ToJsonString()));
        var row = "devices.autoplay." + NetworkParts.Key(media);
        t.Page.Change(row, pick);
        Assert.Equal($$"""autoplay.choose {"media":"{{media}}","handler":"{{pick}}"}""", t.Road.Last("autoplay.choose"));
        Assert.Equal("TakeNoAction", t[row].Value.Text);
        Assert.Contains(why, t[row].Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_usb_switch_that_was_not_read_shows_off_with_its_own_reason_and_the_others_work()
    {
        using var t = PageTest.Open("devices", UsbPage.Page, Usb().Answer("usb.get", """
            {"ok":true,"settings":[{"key":"notifyErrors","label":"Example errors","on":null,"reason":"the value could not be opened"},{"key":"notifyWeakCharger","label":"Example charger","on":true},{"key":"batterySaver","label":"Example saver","on":false}]}
            """));
        Assert.False(t["devices.usb.notifyErrors"].Value.On);
        Assert.Contains("the value could not be opened", t["devices.usb.notifyErrors"].Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal((false, null, "Example charger"), (t["devices.usb.notifyWeakCharger"].Disabled, t["devices.usb.notifyWeakCharger"].Reason, t["devices.usb.notifyWeakCharger"].Label));
        Assert.Equal("change USB battery saver for every user of this PC", t["devices.usb.batterySaver"].Def.Write!.Admin);
    }
}
