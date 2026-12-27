using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// <summary>System > Sound on a made-up PC: three outputs, two microphones and three apps (as system-sound.test.js has it).
/// The PC remembers what it was told, because the page reads everything again after a change.</summary>
public class SoundPageTests
{
    static string Key(int n, bool input = false) => $"{{0.0.{(input ? 1 : 0)}.00000000}}.{{{new string((char)('0' + n), 8)}-aaaa-bbbb-cccc-1234567890ab}}";
    static readonly string Speakers = Key(1), Phones = Key(2), Tv = Key(3), Mic = Key(4, true), Headset = Key(5, true);
    const string P = "system.sound.props";
    const string Declined = """{"ok":false,"cancelled":true,"reason":"You said no to the administrator prompt; nothing changed."}""";

    static JsonObject Device(string id, string name, string adapter, string state, int level = 38, bool def = false) => new()
    {
        ["device"] = id, ["flow"] = id.StartsWith("{0.0.1") ? "input" : "output", ["name"] = $"{name} ({adapter})", ["label"] = name, ["adapter"] = adapter, ["state"] = state,
        ["isDefault"] = def, ["isDefaultComms"] = def,
        ["volume"] = state == "active"
            ? new JsonObject
            {
                ["level"] = level, ["muted"] = false, ["reason"] = null,
                ["channels"] = new JsonArray(new JsonObject { ["index"] = 0, ["name"] = "Left", ["level"] = 100 }, new JsonObject { ["index"] = 1, ["name"] = "Right", ["level"] = 92 }),
            }
            : new JsonObject { ["reason"] = $"the device is {state}, so it has no volume right now" },
        ["format"] = new JsonObject { ["value"] = "48000/24/32", ["text"] = "2 channel, 24 bit, 48000 Hz (Studio Quality)", ["float"] = false },
        ["formats"] = state == "active" ? new JsonArray(F("44100/16/16", "2 channel, 16 bit, 44100 Hz (CD Quality)"), F("48000/24/32", "2 channel, 24 bit, 48000 Hz (Studio Quality)")) : new JsonArray(),
        ["formatsReason"] = state == "active" ? null : $"the device is {state}, so Windows cannot ask it which formats it takes",
        ["enhancements"] = new JsonObject { ["on"] = true, ["set"] = false, ["note"] = "Not set: the driver's default effects apply" },
        ["spatial"] = null, ["exclusive"] = new JsonObject { ["allow"] = true, ["priority"] = true },
    };
    static JsonObject F(string value, string text) => new() { ["value"] = value, ["text"] = text };
    static JsonObject App(string app, string name, bool active, int level, bool muted, string output = "") => new()
        { ["app"] = app, ["name"] = name, ["active"] = active, ["level"] = level, ["muted"] = muted, ["output"] = output, ["input"] = "", ["deviceWritable"] = true, ["deviceWhy"] = null, ["system"] = false };

    sealed class Pc
    {
        public readonly FakeRoad Road = new();
        public readonly JsonObject Sound, Apps;

        public Pc()
        {
            var a = Device(Speakers, "Speakers", "Made-up Audio", "active", def: true);
            a["spatial"] = new JsonObject
            {
                ["supported"] = true, ["writable"] = true, ["why"] = null, ["current"] = "",
                ["formats"] = new JsonArray(new JsonObject { ["subtype"] = "sonic", ["name"] = "Windows Sonic for Headphones" }, new JsonObject { ["subtype"] = "atmos", ["name"] = "Dolby Atmos for Headphones" }),
            };
            var b = Device(Phones, "Headphones", "Made-up USB", "active", 55);
            b["spatial"] = new JsonObject { ["supported"] = false, ["writable"] = false, ["why"] = "this device does not support spatial sound", ["formats"] = new JsonArray() };
            Sound = new()
            {
                ["ok"] = true,
                ["output"] = new JsonObject { ["devices"] = new JsonArray(a, b, Device(Tv, "TV", "Made-up HDMI", "unplugged")), ["defaultDevice"] = Speakers, ["defaultComms"] = Speakers, ["reason"] = null },
                ["input"] = new JsonObject
                {
                    ["devices"] = new JsonArray(Device(Mic, "Microphone Array", "Made-up Audio", "active", 70, true), Device(Headset, "Headset Mic", "Made-up USB", "disabled")),
                    ["defaultDevice"] = Mic, ["defaultComms"] = Mic, ["reason"] = null,
                },
                ["mono"] = new JsonObject { ["on"] = false, ["note"] = "Sound that starts from now on is mixed to mono" },
                ["ducking"] = JsonNode.Parse("""{"value":3,"set":false,"options":[{"value":0,"label":"Mute all other sounds"},{"value":1,"label":"Reduce the volume of other sounds by 80%"},{"value":2,"label":"Reduce the volume of other sounds by 50%"},{"value":3,"label":"Do nothing"}]}"""),
                ["propsWritable"] = false, ["propsWhy"] = "it needs administrator permission", ["listen"] = new JsonObject { ["writable"] = false, ["why"] = "Windows keeps it in the driver's effects" },
            };
            var sys = App("system", "System sounds", false, 100, false);
            sys["system"] = true; sys["deviceWritable"] = false; sys["deviceWhy"] = "System sounds always play on the default device";
            Apps = new() { ["ok"] = true, ["perAppDevices"] = true, ["apps"] = new JsonArray(sys, App("pid:4242", "Made-up Racer", true, 80, false, Phones), App("pid:5151", "Made-up Browser", true, 100, true)) };

            Road.Answer("syssound.devices", _ => Sound.ToJsonString()).Answer("syssound.apps", _ => Apps.ToJsonString())
                .Answer("syssound.default", q =>
                {
                    string to = (string)q!["device"]!, key = (string?)q["role"] == "default" ? "defaultDevice" : "defaultComms", flag = key == "defaultDevice" ? "isDefault" : "isDefaultComms";
                    var side = Sound[(string)this[to]["flow"]!]!;
                    side[key] = to;
                    foreach (var d in side["devices"]!.AsArray()) d![flag] = (string?)d["device"] == to;
                    return Ok(("device", to));
                })
                .Answer("syssound.level", q =>
                {
                    var v = this[(string)q!["device"]!]["volume"]!;
                    if (q["channel"] is { } c) v["channels"]![(int)c]!["level"] = q["level"]!.DeepClone();
                    else foreach (var k in new[] { "level", "muted" }) if (q[k] is { } x) v[k] = x.DeepClone();
                    return Ok(("level", v["level"]!.DeepClone()), ("muted", v["muted"]!.DeepClone()), ("channels", new JsonArray(v["channels"]!.AsArray().Select(x => x!["level"]!.DeepClone()).ToArray())));
                })
                .Answer("syssound.enable", q => { this[(string)q!["device"]!]["state"] = (bool)q["on"]! ? "active" : "disabled"; return Ok(); })
                .Answer("syssound.setting", q => { Sound[(string)q!["key"]!]![(string)q["key"]! == "mono" ? "on" : "value"] = q["value"]!.DeepClone(); if ((string)q["key"]! == "ducking") Sound["ducking"]!["set"] = true; return Ok(("value", q["value"]!.DeepClone())); })
                .Answer("syssound.props", q =>
                {
                    var d = this[(string)q!["device"]!];
                    if ((string)q["prop"]! == "format") { d["format"] = F((string)q["value"]!, "changed"); return Ok(("format", d["format"]!.DeepClone())); }
                    if ((string)q["prop"]! == "spatial") { d["spatial"]!["current"] = q["value"]!.DeepClone(); return Ok(("current", q["value"]!.DeepClone())); }
                    return """{"ok":false,"needsAdmin":true,"elevate":"syssound.deviceProp","reason":"it needs administrator permission"}""";
                })
                .Answer("syssound.deviceProp", q =>
                {
                    var d = this[(string)q!["device"]!];
                    var v = q["value"]!.DeepClone();
                    switch ((string)q["prop"]!)
                    {
                        case "name": d["label"] = v; break;
                        case "enhancements": d["enhancements"] = new JsonObject { ["on"] = v, ["set"] = true, ["note"] = null }; break;
                        case "exclusive": d["exclusive"]!["allow"] = v; break;
                        case "exclusivePriority": d["exclusive"]!["priority"] = v; break;
                    }
                    return Ok();
                })
                .Answer("syssound.appSet", q => { var x = Playing((string)q!["app"]!); foreach (var k in new[] { "level", "muted" }) if (q[k] is { } v) x[k] = v.DeepClone(); return Ok(("level", x["level"]!.DeepClone()), ("muted", x["muted"]!.DeepClone())); })
                .Answer("syssound.appDevice", q => { Playing((string)q!["app"]!)[(string)q["flow"]!] = q["device"]!.DeepClone(); return Ok(); })
                .Answer("syssound.resetApps", _ => { foreach (var x in Apps["apps"]!.AsArray()) { x!["level"] = 100; x["muted"] = false; x["output"] = ""; x["input"] = ""; } return Ok(); })
                .Answer("syssound.tone", """{"ok":true,"started":true}""")
                .Answer("syssound.micTest", """{"ok":true,"started":true,"ms":6000,"note":"Nothing is recorded or kept: Mantle only reads the level"}""")
                .Answer("syssound.micStop", """{"ok":true,"stopped":true}""");
        }

        public JsonNode this[string id] => Sound["output"]!["devices"]!.AsArray().Concat(Sound["input"]!["devices"]!.AsArray()).Single(d => (string?)d!["device"] == id)!;
        public JsonNode Playing(string app) => Apps["apps"]!.AsArray().Single(a => (string?)a!["app"] == app)!;
        public PageTest Open() => PageTest.Open("system", SoundPage.Page, Road);
        public void Say(string what, string rest) => Road.Push("syssound", $$"""{"what":"{{what}}",{{rest}}}""");
        static string Ok(params (string Key, JsonNode Value)[] more) { var o = new JsonObject { ["ok"] = true }; foreach (var (k, v) in more) o[k] = v; return o.ToJsonString(); }
    }

    static string[] Labels(RowView r) => r.Options.Select(o => o.Label).ToArray();
    static string Shown(RowView r) => r.Options.Single(o => o.Value.ToString() == r.Value.ToString()).Label;
    static JsonNode Asked(FakeRoad road, string verb) => JsonNode.Parse(road.Last(verb)![(verb.Length + 1)..])!;
    static void Sent(FakeRoad road, string verb, JsonObject args) => Assert.True(JsonNode.DeepEquals(JsonNode.Parse(args.ToJsonString()), Asked(road, verb)), $"{args.ToJsonString()} was wanted, sent: {road.Last(verb)}");

    // ---- what is drawn ----

    [Fact]
    public void The_cards_are_in_order_and_both_sides_show_their_device()
    {
        var pc = new Pc();
        using var t = pc.Open();
        Assert.Equal(["Output", "Input", "Volume mixer", "System sounds", "Made-up Racer", "Made-up Browser", null, "Sound devices", "Properties", "Balance", null, "More sound settings"], t.Page.View.Cards.Select(c => c.Title));
        Assert.Equal(["Speakers (Made-up Audio)", "Headphones (Made-up USB)"], Labels(t["sound.output"]));   // not the unplugged one
        Assert.Equal("Speakers (Made-up Audio)", Shown(t["sound.output"]));
        Assert.Equal(["Microphone Array (Made-up Audio)"], Labels(t["sound.input"]));
        Assert.Equal("Microphone Array (Made-up Audio)", Shown(t["sound.input"]));
        Assert.Equal((38.0, 70.0), (t["sound.volume"].Value.Number, t["system.sound.input.volume"].Value.Number));
        Assert.Null(t["system.sound.input.volume"].Info);
        Assert.False(t["system.sound.mute"].Value.On);
        Assert.Equal("Not listening", t["system.sound.input.level"].Value.ToString());
        Assert.Empty(t.Page.View.Rows.GroupBy(r => r.Id).Where(g => g.Count() > 1));
    }

    [Theory]
    [InlineData("sound.output", "default", "defaultDevice")]
    [InlineData("system.sound.output.comms", "communications", "defaultComms")]
    public void Another_output_becomes_the_default_for_its_role_only(string row, string role, string key)
    {
        var pc = new Pc();
        using var t = pc.Open();
        t.Page.Change(row, Phones);
        Sent(pc.Road, "syssound.default", new() { ["device"] = Phones, ["role"] = role });
        Assert.Equal("Headphones (Made-up USB)", Shown(t[row]));
        Assert.Equal(Phones, (string?)pc.Sound["output"]![key]);
        Assert.Equal("Speakers (Made-up Audio)", Shown(t[role == "default" ? "system.sound.output.comms" : "sound.output"]));
        if (role == "default") Assert.Equal(55, t["sound.volume"].Value.Number);   // the slider is about the new one
    }

    [Theory]
    [InlineData("sound.input", "default")]
    [InlineData("system.sound.input.comms", "communications")]
    public void Another_microphone_becomes_the_default_for_its_role(string row, string role)
    {
        var pc = new Pc();
        pc.Sound["input"]!["devices"]![1] = Device(Headset, "Headset Mic", "Made-up USB", "active", 20);
        using var t = pc.Open();
        t.Page.Change(row, Headset);
        Sent(pc.Road, "syssound.default", new() { ["device"] = Headset, ["role"] = role });
        Assert.Equal("Headset Mic (Made-up USB)", Shown(t[row]));
    }

    [Fact]
    public void Volume_and_mute_go_to_the_default_device()
    {
        var pc = new Pc();
        using var t = pc.Open();
        t.Page.Change("sound.volume", 51); t.AdvanceMs(1000);
        Sent(pc.Road, "syssound.level", new() { ["level"] = 51, ["device"] = Speakers });
        Assert.Equal(51, t["sound.volume"].Value.Number);
        t.Page.Change("system.sound.mute", true);
        Sent(pc.Road, "syssound.level", new() { ["muted"] = true, ["device"] = Speakers });
        Assert.True(t["system.sound.mute"].Value.On);
        t.Page.Change("system.sound.input.volume", 33); t.AdvanceMs(1000);
        Sent(pc.Road, "syssound.level", new() { ["level"] = 33, ["device"] = Mic });
        Assert.Equal(33, t["system.sound.input.volume"].Value.Number);
    }

    [Fact]
    public void A_muted_microphone_is_said_under_its_volume()
    {
        var pc = new Pc();
        pc[Mic]["volume"]!["muted"] = true;
        using var t = pc.Open();
        Assert.Equal("Muted", t["system.sound.input.volume"].Info);
    }

    [Fact]
    public void Without_a_working_device_every_row_says_so_and_sends_nothing()
    {
        var pc = new Pc();
        foreach (var id in new[] { Speakers, Phones, Mic }) pc[id]["state"] = "unplugged";
        using var t = pc.Open();
        foreach (var id in new[] { "sound.output", "system.sound.output.comms", "sound.volume", "system.sound.mute" })
            Assert.Equal((true, "No output device is working: connect one, or enable one under Sound devices"), (t[id].Disabled, t[id].Reason));
        foreach (var id in new[] { "sound.input", "system.sound.input.comms", "system.sound.input.volume" })
            Assert.Equal((true, "No input device is working: connect one, or enable one under Sound devices"), (t[id].Disabled, t[id].Reason));
        Assert.Equal((true, "No microphone is working, so there is nothing to test"), (t["system.sound.input.test"].Disabled, t["system.sound.input.test"].Reason));
        t.Page.Change("system.sound.mute", true); t.Page.Press("system.sound.input.test");
        Assert.Equal((0, 0), (pc.Road.Count("syssound.level"), pc.Road.Count("syssound.micTest")));
    }

    [Theory]
    [InlineData("the device did not report its volume", "the device did not report its volume")]
    [InlineData(null, "The output device has no volume Windows can change")]
    public void A_device_without_a_volume_says_why(string? why, string shown)
    {
        var pc = new Pc();
        pc[Speakers]["volume"] = new JsonObject { ["reason"] = why };
        using var t = pc.Open();
        Assert.Equal((true, shown), (t["sound.volume"].Disabled, t["sound.volume"].Reason), IgnoreFirstCase);
        Assert.True(t["system.sound.mute"].Disabled);
        Assert.False(t["sound.output"].Disabled);
    }
    static bool IgnoreFirstCase((bool, string?) a, (bool, string?) b) => a.Item1 == b.Item1 && string.Equals(a.Item2, b.Item2, System.StringComparison.OrdinalIgnoreCase);

    // ---- the microphone test ----

    [Fact]
    public void The_microphone_test_shows_the_level_while_it_listens_and_the_loudest_at_the_end()
    {
        var pc = new Pc();
        using var t = pc.Open();
        RowView test() => t["system.sound.input.test"];
        RowView level() => t["system.sound.input.level"];
        Assert.Equal("Start test", test().Text);
        for (int round = 0; round < 2; round++)   // the second is told from the first
        {
            t.Page.Press("system.sound.input.test");
            Assert.Equal(round + 1, pc.Road.Count("syssound.micTest"));
            Sent(pc.Road, "syssound.micTest", new() { ["device"] = Mic, ["ms"] = 6000 });
            Assert.Equal(("Stop", "Listening…"), (test().Text, level().Value.ToString()));
            Assert.Equal("Nothing is recorded or kept: Mantle only reads the level", level().Info);
            pc.Say("mic", "\"peak\":3");
            Assert.Equal(("3%", Tone.Info), (level().Value.ToString(), level().Tone));
            pc.Say("mic", "\"peak\":41");
            Assert.Equal(("41%", Tone.Ok), (level().Value.ToString(), level().Tone));
            t.AdvanceMs(5000);   // the page's own re-read does not end it
            Assert.Equal("Stop", test().Text);
            pc.Say("micDone", "\"peakMax\":44,\"ok\":true,\"reason\":null");
            Assert.Equal(("Start test", "Loudest 44%", Tone.Ok, "The microphone is picking up sound"), (test().Text, level().Value.ToString(), level().Tone, level().Info));
        }
    }

    [Theory]
    [InlineData("\"peakMax\":4,\"ok\":true", "Loudest 4%", "Nothing was heard: check the microphone is the right one and not muted")]
    [InlineData("\"peakMax\":0,\"ok\":false,\"reason\":\"the microphone privacy setting blocks it\"", "Test failed", "the microphone privacy setting blocks it")]
    [InlineData("\"peakMax\":0,\"ok\":false,\"reason\":null", "Test failed", "the test ended without a reason")]
    public void A_test_that_heard_nothing_or_failed_says_so(string end, string value, string why)
    {
        var pc = new Pc();
        using var t = pc.Open();
        t.Page.Press("system.sound.input.test");
        pc.Say("micDone", end);
        var level = t["system.sound.input.level"];
        Assert.Equal((value, Tone.Warn, why.ToLowerInvariant()), (level.Value.ToString(), level.Tone, level.Reason!.ToLowerInvariant()));
        Assert.Equal("Start test", t["system.sound.input.test"].Text);
    }

    [Fact]
    public void Stop_ends_the_test_early_and_a_test_that_was_over_already_does_not_hang()
    {
        var pc = new Pc();
        using var t = pc.Open();
        t.Page.Press("system.sound.input.test");
        t.Page.Press("system.sound.input.test");
        Assert.Equal((1, 1), (pc.Road.Count("syssound.micTest"), pc.Road.Count("syssound.micStop")));
        Assert.Equal("Stop", t["system.sound.input.test"].Text);   // until its end is told
        pc.Say("micDone", "\"peakMax\":20,\"ok\":true");
        Assert.Equal("Start test", t["system.sound.input.test"].Text);

        t.Page.Press("system.sound.input.test");
        pc.Road.Answer("syssound.micStop", """{"ok":true,"stopped":false}""");
        t.Page.Press("system.sound.input.test");
        Assert.Equal("Start test", t["system.sound.input.test"].Text);
    }

    [Fact]
    public void Leaving_the_page_lets_go_of_the_microphone_only_while_a_test_runs()
    {
        var pc = new Pc();
        using var t = pc.Open();
        t.Page.Hide(); Assert.Equal(0, pc.Road.Count("syssound.micStop"));
        t.Page.Show(); t.Page.Press("system.sound.input.test");
        t.Page.Hide(); Assert.Equal(1, pc.Road.Count("syssound.micStop"));
        pc.Say("micDone", "\"peakMax\":20,\"ok\":true");
        t.Page.Show(); t.Page.Hide(); Assert.Equal(1, pc.Road.Count("syssound.micStop"));
    }

    [Fact]
    public void The_microphone_is_told_to_stop_exactly_once_however_the_page_is_left()
    {
        const string test = "system.sound.input.test";
        // left, opened and left again before the end is told: one stop
        var pc = new Pc();
        var t = pc.Open();
        t.Page.Press(test);
        t.Page.Hide(); t.Page.Show(); t.Page.Hide(); t.Dispose();
        Assert.Equal(1, pc.Road.Count("syssound.micStop"));

        // Stop was pressed: leaving does not say it again
        pc = new Pc();
        t = pc.Open();
        t.Page.Press(test); t.Page.Press(test);
        t.Page.Hide(); t.Dispose();
        Assert.Equal(1, pc.Road.Count("syssound.micStop"));

        // left while the test is still being started
        pc = new Pc();
        t = pc.Open();
        var late = pc.Road.Hold("syssound.micTest");
        t.Page.Press(test);
        t.Page.Hide();
        Assert.Equal(1, pc.Road.Count("syssound.micStop"));
        late.Reply("""{"ok":true}""");
        t.Page.Hide(); t.Dispose();
        Assert.Equal(1, pc.Road.Count("syssound.micStop"));

        // a test that was refused has nothing to stop
        pc = new Pc();
        t = pc.Open();
        pc.Road.Answer("syssound.micTest", """{"ok":false,"reason":"a microphone test is already running"}""");
        t.Page.Press(test);
        t.Page.Hide(); t.Dispose();
        Assert.Equal(0, pc.Road.Count("syssound.micStop"));
    }

    [Fact]
    public void A_test_that_cannot_start_says_why_and_is_not_listening()
    {
        var pc = new Pc();
        pc.Road.Answer("syssound.micTest", """{"ok":false,"reason":"a microphone test is already running"}""");
        using var t = pc.Open();
        t.Page.Press("system.sound.input.test");
        Assert.Contains("microphone test is already running", t["system.sound.input.test"].Reason);
        Assert.Equal(("Start test", "Not listening"), (t["system.sound.input.test"].Text, t["system.sound.input.level"].Value.ToString()));
    }

    // ---- the mixer ----

    [Fact]
    public void Every_app_has_a_card_with_its_level_mute_and_devices()
    {
        var pc = new Pc();
        using var t = pc.Open();
        string racer = "sound.mixer." + GroupDef.Key("pid:4242"), web = "sound.mixer." + GroupDef.Key("pid:5151");
        Assert.Equal("3 apps", t["sound.mixer"].Value.ToString());
        Assert.Equal(("Made-up Racer", 80.0, "Playing"), (t[racer].Label, t[racer].Value.Number, t[racer].Help));
        Assert.Equal("Playing · Muted", t[web].Help);
        Assert.Equal("Not playing right now", t["sound.mixer.system"].Help);
        Assert.Equal(["Default (Speakers (Made-up Audio))", "Speakers (Made-up Audio)", "Headphones (Made-up USB)"], Labels(t[racer + ".out"]));
        Assert.Equal(("Headphones (Made-up USB)", "Default (Speakers (Made-up Audio))", "Default (Microphone Array (Made-up Audio))"), (Shown(t[racer + ".out"]), Shown(t[web + ".out"]), Shown(t[web + ".in"])));

        t.Page.Change(racer, 25); t.AdvanceMs(1000);
        Sent(pc.Road, "syssound.appSet", new() { ["app"] = "pid:4242", ["level"] = 25 });
        t.Page.Change(racer + ".mute", true);
        Sent(pc.Road, "syssound.appSet", new() { ["app"] = "pid:4242", ["muted"] = true });
        Assert.Equal((25.0, true, "Playing · Muted"), (t[racer].Value.Number, t[racer + ".mute"].Value.On, t[racer].Help));
        t.Page.Change(web + ".out", Phones);
        Sent(pc.Road, "syssound.appDevice", new() { ["app"] = "pid:5151", ["flow"] = "output", ["device"] = Phones });
        t.Page.Change(racer + ".out", "");
        Sent(pc.Road, "syssound.appDevice", new() { ["app"] = "pid:4242", ["flow"] = "output", ["device"] = "" });
        Assert.Equal(("Default (Speakers (Made-up Audio))", "Headphones (Made-up USB)"), (Shown(t[racer + ".out"]), Shown(t[web + ".out"])));
        t.Page.Change(web + ".in", Mic);
        Sent(pc.Road, "syssound.appDevice", new() { ["app"] = "pid:5151", ["flow"] = "input", ["device"] = Mic });
        Assert.Equal("Microphone Array (Made-up Audio)", Shown(t[web + ".in"]));
    }

    [Fact]
    public void System_sounds_come_first_and_cannot_take_a_device()
    {
        using var t = new Pc().Open();
        Assert.StartsWith("sound.mixer.", t.Page.View.Rows.SkipWhile(r => r.Id != "sound.mixer").Skip(1).First().Id);
        Assert.Equal((true, "Read only here: System sounds always play on the default device"), (t["sound.mixer.system.out"].Disabled, t["sound.mixer.system.out"].Reason));
        Assert.False(t.Has("sound.mixer.system.in"));
        Assert.False(t["sound.mixer.system"].Disabled);
    }

    [Fact]
    public void An_app_on_a_device_that_is_gone_still_shows_where_it_is_set()
    {
        var pc = new Pc();
        pc.Playing("pid:4242")["output"] = Tv; pc.Playing("pid:5151")["output"] = Key(9);
        using var t = pc.Open();
        Assert.Equal("TV (Made-up HDMI) (not plugged in)", Shown(t["sound.mixer." + GroupDef.Key("pid:4242") + ".out"]));
        Assert.Equal("A device that is not in the list", Shown(t["sound.mixer." + GroupDef.Key("pid:5151") + ".out"]));
    }

    [Fact]
    public void An_app_that_stops_goes_and_no_app_at_all_is_said()
    {
        var pc = new Pc();
        using var t = pc.Open();
        pc.Apps["apps"]!.AsArray().RemoveAt(2); t.AdvanceMs(5000);
        Assert.False(t.Has("sound.mixer." + GroupDef.Key("pid:5151")));
        Assert.True(t.Has("sound.mixer." + GroupDef.Key("pid:4242")));
        pc.Apps["apps"]!.AsArray().Clear(); t.AdvanceMs(5000);
        Assert.Equal("0 apps", t["sound.mixer"].Value.ToString());
        Assert.Equal("No app is playing sound right now: apps show up here while they have sound open", t["system.sound.mixer.none"].Label);
    }

    [Fact]
    public void Reset_puts_every_app_back_without_asking()
    {
        var pc = new Pc();
        using var t = pc.Open();
        t.Page.Press("system.sound.mixer.reset");
        Assert.Equal("syssound.resetApps {}", pc.Road.Last("syssound.resetApps"));
        string racer = "sound.mixer." + GroupDef.Key("pid:4242");
        Assert.Equal((100.0, "Default (Speakers (Made-up Audio))"), (t[racer].Value.Number, Shown(t[racer + ".out"])));
    }

    [Fact]
    public void The_mixer_and_the_devices_fail_apart()
    {
        var pc = new Pc();
        pc.Road.Answer("syssound.apps", """{"ok":false,"reason":"it did not answer in time"}""");
        using var t = pc.Open();
        Assert.Contains(t.Page.View.Rows, r => (r.Label + r.Reason).Contains("The volume mixer could not be read: it did not answer in time"));
        Assert.Equal("Not known", t["sound.mixer"].Value.ToString());
        Assert.False(t["sound.output"].Disabled);

        var other = new Pc();
        other.Road.Answer("syssound.devices", """{"ok":false,"reason":"it did not answer in time"}""");
        using var u = other.Open();
        foreach (var id in new[] { "sound.output", "sound.volume", "system.sound.mute", "sound.input", "system.sound.input.test", "system.sound.devices", P, P + ".name", P + ".format", "system.sound.mono", "system.sound.ducking" })
            Assert.Equal("The sound devices could not be read: it did not answer in time", u[id].Reason);
        Assert.True(u["sound.output"].Disabled);
        Assert.Equal(80, u["sound.mixer." + GroupDef.Key("pid:4242")].Value.Number);
    }

    // ---- the list of devices ----

    [Fact]
    public void The_list_has_every_device_with_what_can_be_done_to_it()
    {
        var pc = new Pc();
        pc.Sound["input"]!["devices"]!.AsArray().Add(Device(Key(6, true), "Old Mic", "Made-up BT", "notpresent"));
        using var t = pc.Open();
        string[] Can(string id) => t.ItemOf("system.sound.devices", id).Actions.Select(a => a.Text).ToArray();
        (string?, string?, string?) Is(string id) { var i = t.ItemOf("system.sound.devices", id).Item; return (i.Icon, i.Value, i.Help); }
        Assert.Equal(("sound", "Ready", "Output · Default · Default for calls"), Is(Speakers));
        Assert.Equal(("sound", "Not plugged in", "Output"), Is(Tv));
        Assert.Equal(("mic", "Disabled", "Input"), Is(Headset));
        Assert.Equal(("mic", "Not connected", "Input"), Is(Key(6, true)));
        Assert.Equal(["Disable", "Properties"], Can(Speakers));
        Assert.Equal(["Make default", "Use for calls", "Disable", "Properties"], Can(Phones));
        Assert.Equal(["Enable", "Properties"], Can(Headset));
        var gone = t.ItemOf("system.sound.devices", Key(6, true)).Actions[0];
        Assert.Equal((true, "The device is not connected"), (gone.Disabled, gone.Reason));
    }

    [Fact]
    public void Each_button_of_a_device_does_its_own_thing()
    {
        var pc = new Pc();
        using var t = pc.Open();
        t.Page.Press("system.sound.devices", "default", Phones);
        Sent(pc.Road, "syssound.default", new() { ["device"] = Phones, ["role"] = "default" });
        t.Page.Press("system.sound.devices", "comms", Phones);
        Sent(pc.Road, "syssound.default", new() { ["device"] = Phones, ["role"] = "communications" });
        Assert.Equal("Output · Default · Default for calls", t.ItemOf("system.sound.devices", Phones).Item.Help);
        t.Page.Press("system.sound.devices", "enable", Headset);
        Sent(pc.Road, "syssound.enable", new() { ["device"] = Headset, ["on"] = true });
        Assert.Equal("Ready", t.ItemOf("system.sound.devices", Headset).Item.Value);
        t.Page.Press("system.sound.devices", "disable", Headset);
        Sent(pc.Road, "syssound.enable", new() { ["device"] = Headset, ["on"] = false });
        t.Page.Press("system.sound.devices", "props", Mic);
        Assert.Equal("Input: Microphone Array (Made-up Audio)", Shown(t[P]));
        Assert.Equal("Microphone Array", t[P + ".name"].Value.ToString());
        Assert.Equal(new Place("system", "sound", P), t.Went.Single());   // the window goes to the rows it filled in
    }

    [Fact]
    public void Properties_of_a_device_that_was_just_pulled_out_says_so_and_goes_nowhere()
    {
        var pc = new Pc();
        using var t = pc.Open();
        string before = Shown(t[P]);
        var inputs = (JsonArray)pc.Sound["input"]!["devices"]!;
        inputs.Remove(inputs.First(d => (string)d!["device"]! == Mic));
        t.Page.Press("system.sound.devices", "props", Mic);
        Assert.Empty(t.Went);
        Assert.Equal(before, Shown(t[P]));
        // the page has read the devices again, so the item is gone: the list itself says why nothing opened
        Assert.DoesNotContain(t["system.sound.devices"].Items, i => i.Item.Key == Mic);
        Assert.Contains("not in the list any more", t["system.sound.devices"].Reason);
        // the next press on the list takes the sentence away
        t.Page.Press("system.sound.devices", "props", t["system.sound.devices"].Items[0].Item.Key);
        Assert.Null(t["system.sound.devices"].Reason);
    }

    [Fact]
    public void No_devices_at_all_is_said_everywhere()
    {
        var pc = new Pc();
        foreach (var side in new[] { "output", "input" }) { pc.Sound[side]!["devices"] = new JsonArray(); pc.Sound[side]!["defaultDevice"] = null; pc.Sound[side]!["defaultComms"] = null; }
        using var t = pc.Open();
        Assert.Empty(t["system.sound.devices"].Items);
        Assert.Equal((true, "Windows reported no sound devices"), (t[P].Disabled, t[P].Reason));
        foreach (var part in new[] { "name", "enable", "format", "enhancements", "exclusive", "exclusivePriority" })
            Assert.Equal((true, "Pick a device above"), (t[P + "." + part].Disabled, t[P + "." + part].Reason));
        Assert.False(t.Has(P + ".balance.0"));
    }

    // ---- the properties of one device ----

    [Fact]
    public void Properties_start_on_the_default_output_and_follow_the_pick_without_a_write()
    {
        var pc = new Pc();
        using var t = pc.Open();
        Assert.Equal(["Output: Speakers (Made-up Audio)", "Output: Headphones (Made-up USB)", "Output: TV (Made-up HDMI)", "Input: Microphone Array (Made-up Audio)", "Input: Headset Mic (Made-up USB)"], Labels(t[P]));
        Assert.Equal("Output: Speakers (Made-up Audio)", Shown(t[P]));
        t.Page.Change(P, Phones);
        Assert.Equal(("Headphones", "On Made-up USB"), (t[P + ".name"].Value.ToString(), t[P + ".name"].Help));
        t.AdvanceMs(5000);   // kept over a re-read
        Assert.Equal("Output: Headphones (Made-up USB)", Shown(t[P]));
        Assert.All(pc.Road.Calls, c => Assert.Contains(c.Split(' ')[0], new[] { "syssound.devices", "syssound.apps" }));
        pc.Sound["output"]!["devices"]!.AsArray().RemoveAt(1); t.AdvanceMs(5000);   // gone: back to the default
        Assert.Equal("Output: Speakers (Made-up Audio)", Shown(t[P]));
        Assert.Equal("Speakers", t[P + ".name"].Value.ToString());
    }

    [Fact]
    public void Without_a_default_the_first_device_is_the_one()
    {
        var pc = new Pc();
        pc.Sound["output"]!["defaultDevice"] = null;
        using var t = pc.Open();
        Assert.Equal("Output: Speakers (Made-up Audio)", Shown(t[P]));
        Assert.Equal((true, "Windows has no default output device: choose one above"), (t["sound.volume"].Disabled, t["sound.volume"].Reason));
    }

    [Fact]
    public void An_output_and_an_input_have_their_own_rows()
    {
        using var t = new Pc().Open();
        Assert.Equal((true, true, false), (t.Has(P + ".spatial"), t.Has(P + ".test"), t.Has(P + ".listen")));
        t.Page.Change(P, Mic);
        Assert.Equal((false, false, true), (t.Has(P + ".spatial"), t.Has(P + ".test"), t.Has(P + ".listen")));
        Assert.Equal(("Read only", "Read only here: Windows keeps it in the driver's effects"), (t[P + ".listen"].Value.ToString(), t[P + ".listen"].Reason));
    }

    [Fact]
    public void Properties_windows_guards_ask_for_the_administrator_step()
    {
        var pc = new Pc();
        using var t = pc.Open();
        foreach (var part in new[] { "name", "enhancements", "exclusive", "exclusivePriority" })
        {
            Assert.True(t[P + "." + part].Shield);
            Assert.StartsWith("Windows will ask for administrator permission to change a sound device's properties", t[P + "." + part].Info);
        }
        t.Page.Change(P + ".name", "  Desk speakers ");
        Sent(pc.Road, "syssound.props", new() { ["device"] = Speakers, ["prop"] = "name", ["value"] = "Desk speakers" });
        Sent(pc.Road, "syssound.deviceProp", new() { ["device"] = Speakers, ["prop"] = "name", ["value"] = "Desk speakers" });
        Assert.Equal("Desk speakers", t[P + ".name"].Value.ToString());
        t.Page.Change(P + ".enhancements", false);
        Sent(pc.Road, "syssound.deviceProp", new() { ["device"] = Speakers, ["prop"] = "enhancements", ["value"] = false });
        Assert.False(t[P + ".enhancements"].Value.On);
        t.Page.Change(P + ".exclusivePriority", false);
        Sent(pc.Road, "syssound.deviceProp", new() { ["device"] = Speakers, ["prop"] = "exclusivePriority", ["value"] = false });
        t.Page.Change(P + ".exclusive", false);
        Sent(pc.Road, "syssound.deviceProp", new() { ["device"] = Speakers, ["prop"] = "exclusive", ["value"] = false });
        Assert.Equal((false, true, "Only matters while apps may take exclusive control"), (t[P + ".exclusive"].Value.On, t[P + ".exclusivePriority"].Disabled, t[P + ".exclusivePriority"].Reason));
    }

    [Fact]
    public void A_declined_prompt_changes_nothing_and_its_words_leave_with_the_device()
    {
        var pc = new Pc();
        pc.Road.Answer("syssound.deviceProp", Declined);
        using var t = pc.Open();
        t.Page.Change(P + ".exclusive", false);
        Assert.True(t[P + ".exclusive"].Value.On);
        Assert.Contains("You said no to the administrator prompt", t[P + ".exclusive"].Reason + t[P + ".exclusive"].Info);
        t.Page.Change(P, Phones);
        Assert.DoesNotContain("You said no", t[P + ".exclusive"].Reason + t[P + ".exclusive"].Info);
    }

    [Fact]
    public void Status_turns_the_picked_device_off_and_on()
    {
        var pc = new Pc();
        using var t = pc.Open();
        Assert.Equal(("Disable", "Ready", "This is the default device: disabling it makes Windows pick another"), (t[P + ".enable"].Text, t[P + ".enable"].Help, t[P + ".enable"].Info));
        t.Page.Change(P, Phones);
        Assert.Null(t[P + ".enable"].Info);
        t.Page.Press(P + ".enable");
        Sent(pc.Road, "syssound.enable", new() { ["on"] = false, ["device"] = Phones });
        Assert.Equal(("Enable", "Disabled"), (t[P + ".enable"].Text, t[P + ".enable"].Help));
        t.Page.Press(P + ".enable");
        Sent(pc.Road, "syssound.enable", new() { ["on"] = true, ["device"] = Phones });
        pc[Phones]["state"] = "notpresent"; t.AdvanceMs(5000);
        Assert.Equal((true, "The device is not connected"), (t[P + ".enable"].Disabled, t[P + ".enable"].Reason));
    }

    [Fact]
    public void The_format_is_picked_from_what_the_device_takes()
    {
        var pc = new Pc();
        pc[Speakers]["format"] = new JsonObject { ["value"] = "96000/32/32", ["text"] = "2 channel, 32 bit, 96000 Hz", ["float"] = true };
        using var t = pc.Open();
        Assert.Equal(["2 channel, 32 bit, 96000 Hz", "2 channel, 16 bit, 44100 Hz (CD Quality)", "2 channel, 24 bit, 48000 Hz (Studio Quality)"], Labels(t[P + ".format"]));   // the one in use is there though it is not in the list
        Assert.Equal("Floating point", t[P + ".format"].Info);
        t.Page.Change(P + ".format", "44100/16/16");
        Sent(pc.Road, "syssound.props", new() { ["prop"] = "format", ["value"] = "44100/16/16", ["device"] = Speakers });
        Assert.Equal("2 channel, 16 bit, 44100 Hz (CD Quality)", Shown(t[P + ".format"]));
        Assert.Equal(0, pc.Road.Count("syssound.deviceProp"));
        t.Page.Change(P, Tv);
        Assert.Equal((true, "Read only here: the device is unplugged, so Windows cannot ask it which formats it takes"), (t[P + ".format"].Disabled, t[P + ".format"].Reason));
        pc[Tv]["formatsReason"] = null; t.AdvanceMs(5000);
        Assert.Equal("Read only here: Windows did not list this device's formats", t[P + ".format"].Reason);
    }

    [Fact]
    public void Spatial_sound_is_off_or_one_of_the_devices_own()
    {
        var pc = new Pc();
        using var t = pc.Open();
        Assert.Equal(["Off", "Windows Sonic for Headphones", "Dolby Atmos for Headphones"], Labels(t[P + ".spatial"]));
        Assert.Equal("Off", Shown(t[P + ".spatial"]));
        t.Page.Change(P + ".spatial", "sonic");
        Sent(pc.Road, "syssound.props", new() { ["prop"] = "spatial", ["value"] = "sonic", ["device"] = Speakers });
        Assert.Equal("Windows Sonic for Headphones", Shown(t[P + ".spatial"]));
        t.Page.Change(P + ".spatial", "");
        Sent(pc.Road, "syssound.props", new() { ["prop"] = "spatial", ["value"] = "", ["device"] = Speakers });
        Assert.Equal("Off", Shown(t[P + ".spatial"]));
        t.Page.Change(P, Phones);
        Assert.Equal((true, "Read only here: this device does not support spatial sound"), (t[P + ".spatial"].Disabled, t[P + ".spatial"].Reason));
        t.Page.Change(P, Tv);
        Assert.Equal("Read only here: the device is not working right now", t[P + ".spatial"].Reason);
    }

    [Fact]
    public void The_test_sound_says_when_it_played_and_only_for_its_device()
    {
        var pc = new Pc();
        using var t = pc.Open();
        t.Page.Press(P + ".test");
        Sent(pc.Road, "syssound.tone", new() { ["device"] = Speakers });
        Assert.Equal("Playing a short tone…", t[P + ".test"].Info);
        pc.Say("tone", $"\"device\":\"{Speakers}\",\"ok\":true,\"reason\":null");
        Assert.Equal("Played", t[P + ".test"].Info);
        t.Page.Press(P + ".test");
        Assert.Equal("Playing a short tone…", t[P + ".test"].Info);
        pc.Say("tone", $"\"device\":\"{Speakers}\",\"ok\":false,\"reason\":null");
        Assert.Equal("the tone did not play, and no reason came back", t[P + ".test"].Reason, ignoreCase: true);
        t.Page.Change(P, Phones);
        Assert.Null(t[P + ".test"].Info ?? t[P + ".test"].Reason);
        t.Page.Change(P, Tv);
        Assert.Equal((true, "The device is not plugged in, so it cannot play"), (t[P + ".test"].Disabled, t[P + ".test"].Reason));
    }

    [Fact]
    public void Balance_is_a_slider_per_channel()
    {
        var pc = new Pc();
        using var t = pc.Open();
        Assert.Equal("2 channels", t[P + ".balance"].Value.ToString());
        Assert.Equal(("Left", 100.0, "Right", 92.0), (t[P + ".balance.0"].Label, t[P + ".balance.0"].Value.Number, t[P + ".balance.1"].Label, t[P + ".balance.1"].Value.Number));
        t.Page.Change(P + ".balance.1", 60); t.AdvanceMs(1000);
        Sent(pc.Road, "syssound.level", new() { ["channel"] = 1, ["level"] = 60, ["device"] = Speakers });
        Assert.Equal((100.0, 60.0), (t[P + ".balance.0"].Value.Number, t[P + ".balance.1"].Value.Number));
        t.Page.Change(P, Phones);   // the same rows, about the other device
        Assert.Equal(92, t[P + ".balance.1"].Value.Number);
        t.Page.Change(P, Tv);
        Assert.False(t.Has(P + ".balance.0"));
        Assert.Equal("The device is not plugged in, so it has no levels right now", t[P + ".balance"].Reason);
        t.Page.Change(P, Mic);
        pc[Mic]["volume"]!["channels"] = new JsonArray(); t.AdvanceMs(5000);
        Assert.Equal("Windows reported no channels for this device", t[P + ".balance"].Reason);
    }

    // ---- the rest ----

    [Fact]
    public void Mono_and_the_calls_choice_write_their_own_setting()
    {
        var pc = new Pc();
        using var t = pc.Open();
        Assert.Equal((false, "Sound that starts from now on is mixed to mono"), (t["system.sound.mono"].Value.On, t["system.sound.mono"].Info));
        t.Page.Change("system.sound.mono", true);
        Sent(pc.Road, "syssound.setting", new() { ["key"] = "mono", ["value"] = true });
        Assert.True(t["system.sound.mono"].Value.On);
        Assert.Equal(("Do nothing", "Not set: Windows' default applies"), (Shown(t["system.sound.ducking"]), t["system.sound.ducking"].Info));
        t.Page.Change("system.sound.ducking", 1);
        Sent(pc.Road, "syssound.setting", new() { ["key"] = "ducking", ["value"] = 1 });
        Assert.Equal(("Reduce the volume of other sounds by 80%", null), (Shown(t["system.sound.ducking"]), t["system.sound.ducking"].Info));
        pc.Sound["ducking"] = null; t.AdvanceMs(5000);
        Assert.Equal((true, "Windows did not report this setting"), (t["system.sound.ducking"].Disabled, t["system.sound.ducking"].Reason));
    }

    [Fact]
    public void A_refusal_springs_the_row_back_with_its_reason()
    {
        var pc = new Pc();
        foreach (var v in new[] { "syssound.default", "syssound.level", "syssound.setting", "syssound.props" }) pc.Road.Answer(v, """{"ok":false,"reason":"the driver said no"}""");
        using var t = pc.Open();
        foreach (var (row, to) in new (string, Val)[] { ("sound.output", Phones), ("system.sound.mute", true), ("system.sound.mono", true), (P + ".spatial", "sonic"), (P + ".exclusive", false) })
        {
            var was = t[row].Value;
            t.Page.Change(row, to);
            Assert.Equal(was, t[row].Value);
            Assert.Equal("the driver said no", t[row].Reason, ignoreCase: true);
        }
        Assert.Equal(0, pc.Road.Count("syssound.deviceProp"));   // only a want of rights asks for the prompt
    }

    [Fact]
    public void Both_reads_come_back_every_five_seconds_while_the_page_is_shown()
    {
        var pc = new Pc();
        using var t = pc.Open();
        int was = pc.Road.Count("syssound.devices");
        pc[Speakers]["volume"]!["level"] = 12; t.AdvanceMs(5000);
        Assert.Equal((was + 1, 12.0), (pc.Road.Count("syssound.devices"), t["sound.volume"].Value.Number));
        t.Page.Hide(); t.AdvanceMs(20000);
        Assert.Equal((was + 1, was + 1), (pc.Road.Count("syssound.devices"), pc.Road.Count("syssound.apps")));
    }

    [Fact]
    public void A_test_run_changes_nothing_and_says_what_it_would_have_done()
    {
        var pc = new Pc();
        pc.Road.Test = true;
        const string dry = """{"ok":true,"dryRun":true,"reason":"test run: nothing was changed (would write: one value)"}""";
        foreach (var v in new[] { "default", "level", "props", "enable", "setting", "tone", "micTest", "appSet", "appDevice", "resetApps" }) pc.Road.Answer("syssound." + v, dry);
        using var t = pc.Open();
        string racer = "sound.mixer." + GroupDef.Key("pid:4242");
        foreach (var (row, to) in new (string, Val)[] { ("sound.output", Phones), ("system.sound.mute", true), ("system.sound.mono", true), ("system.sound.ducking", 0), (P + ".exclusive", false), (P + ".format", "44100/16/16"), (racer + ".mute", true), (racer + ".out", "") })
        {
            var was = t[row].Value;
            t.Page.Change(row, to);
            Assert.Equal(was, t[row].Value);
            Assert.Contains("test run: nothing was changed", t[row].Info, System.StringComparison.OrdinalIgnoreCase);
        }
        t.Page.Press("system.sound.input.test"); t.Page.Press(P + ".test"); t.Page.Press("system.sound.mixer.reset");
        Assert.Equal(("Start test", "Not listening"), (t["system.sound.input.test"].Text, t["system.sound.input.level"].Value.ToString()));
        Assert.Contains("test run", t[P + ".test"].Info, System.StringComparison.OrdinalIgnoreCase);
        Assert.Contains("test run", t["system.sound.mixer.reset"].Info, System.StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, pc.Road.Count("syssound.deviceProp"));
    }

    [Fact]
    public void Search_finds_every_control_and_every_one_is_drawn()
    {
        const string S = "system.sound.";
        var p = SoundPage.Page;
        var ids = new[]
        {
            "sound.input", "sound.mixer", "sound.output", "sound.volume", S + "devices", S + "ducking", S + "input.comms", S + "input.test", S + "input.volume", S + "mixer.reset", S + "mono", S + "mute", S + "output.comms",
            P, P + ".balance", P + ".enable", P + ".enhancements", P + ".exclusive", P + ".exclusivePriority", P + ".format", P + ".listen", P + ".name", P + ".spatial", P + ".test",
        };
        Assert.Equal(ids, p.Rows.Where(r => r.Keywords != null).Select(r => r.Id).Order(System.StringComparer.Ordinal));
        Assert.Equal(new[] { ("sound.input", "ms-settings:sound-defaultinputproperties"), ("sound.mixer", "ms-settings:apps-volume"), ("sound.output", "ms-settings:sound"), (S + "devices", "ms-settings:sound-devices"), (P, "ms-settings:sound-defaultoutputproperties") },
            p.Rows.SelectMany(r => r.Uris.Select(u => (r.Id, u))).Order());
        using var t = new Pc().Open();
        Assert.All(ids.Where(i => i != P + ".listen"), id => Assert.True(t.Has(id), id));
        t.Page.Change(P, Mic);   // an input's own row
        Assert.True(t.Has(P + ".listen"));
    }
}
