using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>System > Sound (ui/settings/sections/system.js renderSound); everything is sidecar/SysSound.cs. Volume, mute and
/// the default device are the same ones the bar shows. Which device "Properties" is about is only a value on this page.</summary>
[PageOf("system")]
public static class SoundPage
{
    static readonly TimeSpan Pace = TimeSpan.FromSeconds(5);
    const string TheDevices = "The sound devices", TheMixer = "The volume mixer", ReadOnly = "Read only here: ", NotSaid = "Windows did not report this setting";
    const string Props = "system.sound.props", MicTest = "system.sound.input.test", ToneTest = "system.sound.props.test";
    const string Does = "change a sound device's properties", Gone = "That device is not in the list any more";

    public static PageDef Page => new("sound", "Sound")
    {
        Order = 20, Icon = "sound", Help = "Volume, output and input devices, mixer, spatial sound", Replaces = ["sound"],
        Left = LetGo,
        Reads =
        [
            Read.Verb("sound", "syssound.devices", 10000) with { Every = Pace },
            Read.Verb("apps", "syssound.apps", 10000) with { Every = Pace },
            Read.Push("mic", "syssound", (old, now) => now.Text("what") switch { "mic" => Count(now, Ends(old)), "micDone" => Count(now, Ends(old) + 1), _ => old }),
            Read.Push("tone", "syssound", (old, now) => now.Text("what") == "tone" ? Count(now, Ends(old) + 1) : old),
        ],
        Groups =
        [
            new("Output",
                Pick("sound.output", "Choose where to play sound", "output", "default") with
                {
                    Icon = "sound", Help = "The default for every app",
                    Keywords = "speakers headphones playback default device audio output choose where to play sound", SearchLabel = "Output device", Uris = ["ms-settings:sound"],
                },
                Level("sound.volume", "Volume", "output") with { Icon = "sound", Keywords = "sound level loudness speaker master volume" },
                new ToggleRow("system.sound.mute", "Mute")
                {
                    From = "sound", ReadLead = TheDevices, Icon = "mute", Help = "Silences the output device",
                    Show = r => Volume(r, "output", d => Look.Of(d.Yes("volume.muted"))),
                    Write = To(r => Default(r, "output"), No("output"), "syssound.level", (_, v) => new JsonObject { ["muted"] = v.On }, a => a.Value("muted")),
                    Keywords = "mute silence sound off",
                },
                Pick("system.sound.output.comms", "Communications device", "output", "communications") with
                    { Help = "Where calls play", Keywords = "calls teams discord headset default communication device" }),
            new("Input",
                Pick("sound.input", "Choose a device for speaking or recording", "input", "default") with
                {
                    Icon = "mic", Keywords = "microphone mic recording input speaking", SearchLabel = "Input device", Uris = ["ms-settings:sound-defaultinputproperties"],
                },
                Level("system.sound.input.volume", "Input volume", "input") with { Icon = "mic", Keywords = "microphone volume mic level gain" },
                Pick("system.sound.input.comms", "Communications microphone", "input", "communications") with
                    { Help = "What calls listen to", Keywords = "calls microphone default communication" },
                new ButtonRow(MicTest, "Test your microphone")
                {
                    From = "sound", ReadLead = TheDevices, Help = "Listens for 6 seconds and shows the level; nothing is recorded or kept", Text = "Start test",
                    Show = r => Listening(r) ? new Look { Text = "Stop" }
                        : Default(r, "input") == null ? Look.Off("No microphone is working, so there is nothing to test") : new Look(),
                    Write = new(TestMic), Keywords = "mic test check microphone level listen",
                },
                new StatusRow("system.sound.input.level", "Input level") { Show = Heard }),
            new("Volume mixer",
                // no From: when the apps cannot be read, the place under it says why
                new StatusRow("sound.mixer", "Volume mixer")
                {
                    Help = "Each app's own level and devices",
                    Show = r => new Look { Value = r["apps"] is { Ok: true } a ? Say.Plural(a.List("apps").Count, "app") : r["apps"].IsWaiting ? "Reading…" : "Not known", Tone = Tone.Info },
                    Keywords = "app volume per app mixer apps sound output device per app", Uris = ["ms-settings:apps-volume"],
                }),
            GroupDef.Live("system.sound.mixer.apps", "apps", Mixer, TheMixer),
            new((string?)null,
                new ButtonRow("system.sound.mixer.reset", "Reset sound devices and volumes for all apps")
                {
                    From = "apps", ReadLead = TheMixer, Help = "Every app back to the default devices, at full volume", Text = "Reset",
                    Write = Write.Verb("syssound.resetApps", _ => new JsonObject()),
                    Keywords = "reset mixer app volume default",
                }),
            new("Sound devices",
                new ListRow("system.sound.devices", "Sound devices")
                {
                    From = "sound", ReadLead = TheDevices, Help = "Every output and input Windows knows", Empty = "Windows reported no sound devices",
                    Show = r => new Look { Items = All(r).Select(Item).ToArray(), Reason = All(r).Count > 0 ? null : r["sound"].Text("output.reason") ?? r["sound"].Text("input.reason") },
                    Act = Act,
                    Keywords = "sound devices enable disable audio devices list", SearchLabel = "All sound devices", Uris = ["ms-settings:sound-devices"],
                }),
            new("Properties",
                new ChoiceRow(Props, "Device properties for")
                {
                    From = "sound", ReadLead = TheDevices, Style = ChoiceStyle.Dropdown, Write = Choose(null),
                    Show = r => All(r) is { Count: 0 } ? Look.Off("Windows reported no sound devices") : new Look
                    {
                        Value = Id(Chosen(r)),
                        Options = All(r).Select(d => new Option(Id(d), $"{(Out(d) ? "Output" : "Input")}: {Name(d)}")).ToArray(),
                    },
                    Keywords = "properties speaker properties device settings", SearchLabel = "Sound device properties", Uris = ["ms-settings:sound-defaultoutputproperties"],
                },
                new TextRow(Props + ".name", "Name")
                {
                    From = "sound", ReadLead = TheDevices, Placeholder = "Speakers",
                    Show = r => About(r, d => Look.Of(d.Text("label") is { Length: > 0 } l ? l : Name(d)) with { Help = d.Text("adapter") is { Length: > 0 } a ? "On " + a : null }),
                    Write = Asked("name", v => (v.Text ?? "").Trim()),
                    Keywords = "rename name device", SearchLabel = "Rename a sound device",
                },
                new ButtonRow(Props + ".enable", "Status")
                {
                    From = "sound", ReadLead = TheDevices, Text = "Disable",
                    Show = r => About(r, d => new Look
                    {
                        Text = d.Text("state") == "disabled" ? "Enable" : "Disable", Help = State(d),
                        Disabled = d.Text("state") == "notpresent", Reason = d.Text("state") == "notpresent" ? "The device is not connected" : null,
                        Info = Ready(d) && d.Yes("isDefault") ? "This is the default device: disabling it makes Windows pick another" : null,
                    }),
                    Write = To(r => Id(Chosen(r)), Pickone, "syssound.enable", (r, _) => new JsonObject { ["on"] = Chosen(r)?.Text("state") == "disabled" }) with { AgainMs = [400], Reads = ["apps"] },
                    Keywords = "disable enable device allow", SearchLabel = "Enable or disable a sound device",
                },
                new ChoiceRow(Props + ".format", "Format")
                {
                    From = "sound", ReadLead = TheDevices, Help = "Sample rate and bit depth Windows mixes to", Style = ChoiceStyle.Dropdown,
                    Show = r => About(r, Format), Write = Prop("format", a => a.Value("format.value")),
                    Keywords = "sample rate bit depth 44100 48000 96000 24 bit hz quality", SearchLabel = "Audio format",
                },
                new ToggleRow(Props + ".enhancements", "Audio enhancements")
                {
                    From = "sound", ReadLead = TheDevices, Help = "The driver's own effects (Device Default Effects)",
                    Show = r => About(r, d => Look.Of(!d.No("enhancements.on")) with { Info = d.Text("enhancements.note") }), Write = Asked("enhancements", v => v),
                    Keywords = "enhancements effects sysfx loudness equalizer apo",
                },
                new ChoiceRow(Props + ".spatial", "Spatial sound")
                {
                    From = "sound", ReadLead = TheDevices, Help = "Sound that seems to come from around you", Style = ChoiceStyle.Dropdown,
                    Show = r => Chosen(r) is { } d && !Out(d) ? Look.Hide : About(r, Spatial), Write = Prop("spatial", a => a.Value("current")),
                    Keywords = "spatial windows sonic dolby atmos dts headphone 3d surround",
                },
                new ToggleRow(Props + ".exclusive", "Let apps take exclusive control of this device")
                {
                    From = "sound", ReadLead = TheDevices, Show = r => About(r, d => Look.Of(!d.No("exclusive.allow"))), Write = Asked("exclusive", v => v),
                    Keywords = "exclusive control mode apps", SearchLabel = "Exclusive mode",
                },
                new ToggleRow(Props + ".exclusivePriority", "Give exclusive mode apps priority")
                {
                    From = "sound", ReadLead = TheDevices, Write = Asked("exclusivePriority", v => v), Keywords = "exclusive priority",
                    Show = r => About(r, d => (d.No("exclusive.allow") ? Look.Off("Only matters while apps may take exclusive control") : new Look()) with { Value = !d.No("exclusive.priority") }),
                },
                new ButtonRow(ToneTest, "Test sound")
                {
                    From = "sound", ReadLead = TheDevices, Help = "Plays a short tone on this device", Text = "Test",
                    Show = r => Chosen(r) is { } d && !Out(d) ? Look.Hide : About(r, x => Tested(r, x)), Write = new(PlayTone), Keywords = "test tone play speaker check",
                },
                new StatusRow(Props + ".listen", "Listen to this device")
                {
                    From = "sound", ReadLead = TheDevices, Keywords = "listen monitor playback microphone through speakers",
                    Show = r => Chosen(r) is { } d && Out(d) ? Look.Hide
                        : About(r, _ => new Look { Value = "Read only", Reason = ReadOnly + (r["sound"].Text("listen.why") ?? "Windows keeps this where Mantle cannot write it") }),
                }),
            new("Balance",
                new StatusRow(Props + ".balance", "Balance")
                {
                    From = "sound", ReadLead = TheDevices, Help = "Each channel's own level", Keywords = "left right channel balance",
                    Show = r => About(r, d => Channels(d).Count is > 0 and var n ? new Look { Value = Say.Plural(n, "channel") }
                        : new Look { Value = "None", Reason = Ready(d) ? "Windows reported no channels for this device" : $"The device is {State(d).ToLowerInvariant()}, so it has no levels right now" }),
                }),
            GroupDef.Live(Props + ".channels", "sound", Balance, TheDevices),
            new("More sound settings",
                new ToggleRow("system.sound.mono", "Mono audio")
                {
                    From = "sound", ReadLead = TheDevices, Help = "Combine the left and right channels into one",
                    Show = r => !r["sound"].Has("mono.on") ? Look.Off(NotSaid) : Look.Of(r["sound"].Yes("mono.on")) with { Info = r["sound"].Text("mono.note") },
                    Write = Setting("mono"), Keywords = "mono combine channels one ear accessibility",
                },
                new ChoiceRow("system.sound.ducking", "When Windows detects communications activity")
                {
                    From = "sound", ReadLead = TheDevices, Style = ChoiceStyle.Dropdown, Write = Setting("ducking"),
                    Show = r => r["sound"].At("ducking") is var d && d.List("options") is { Count: > 0 } o
                        ? new Look { Value = d.Value("value"), Options = o.Select(x => new Option(x.Value("value"), x.Text("label") ?? "")).ToArray(), Info = d.No("set") ? "Not set: Windows' default applies" : null }
                        : Look.Off(NotSaid),
                    Keywords = "ducking reduce volume other sounds calls communications", SearchLabel = "Communications activity",
                }),
        ],
    };

    // ---- devices ----

    const string Pickone = "Pick a device above";

    static IReadOnlyList<Reading> All(Readings r) => [.. r["sound"].List("output.devices"), .. r["sound"].List("input.devices")];
    static bool Out(Reading d) => d.Text("flow") != "input";
    static bool Ready(Reading d) => d.Text("state") == "active";
    static string? Id(Reading? d) => d?.Text("device");
    static string Name(Reading d) => d.Text("name") is { Length: > 0 } n ? n : "Sound device";
    static string State(Reading d) => d.Text("state") switch
    {
        "active" => "Ready", "disabled" => "Disabled", "unplugged" => "Not plugged in", "notpresent" => "Not connected", _ => "Unknown",
    };

    static Reading[] Working(Readings r, string flow) => r["sound"].List(flow + ".devices").Where(Ready).ToArray();
    /// The default device of a side, while it works.
    static string? Default(Readings r, string flow) => r["sound"].Text(flow + ".defaultDevice") is { } id && Working(r, flow).Any(d => Id(d) == id) ? id : null;
    static string No(string flow) => $"No {flow} device is working, so there is nothing to change";
    static string Connect(string flow) => $"No {flow} device is working: connect one, or enable one under Sound devices";

    /// A change to one device, whichever it is when the change is made.
    static Write To(Func<Readings, string?> device, string none, string verb, Func<Readings, Val, JsonObject> args, Func<Reading, Val>? back = null) => new(async (p, v) =>
    {
        if (device(p.Readings) is not { } id) return Answer.No(none);
        var a = args(p.Readings, v);
        a["device"] = id;
        return AskedStep.Took(await p.Road.ChangeAsync(verb, a, 20000).ConfigureAwait(true), back);
    });

    static ChoiceRow Pick(string id, string label, string flow, string role) => new(id, label)
    {
        From = "sound", ReadLead = TheDevices, Style = ChoiceStyle.Dropdown,
        Show = r => Working(r, flow) is { Length: > 0 } on
            ? new Look { Value = r["sound"].Value(flow + (role == "default" ? ".defaultDevice" : ".defaultComms")), Options = on.Select(d => new Option(Id(d), Name(d))).ToArray() }
            : Look.Off(Connect(flow)) with { Options = [] },
        Write = Write.Verb("syssound.default", v => new JsonObject { ["device"] = v.Node, ["role"] = role }, a => a.Value("device")) with { AgainMs = [50] },
    };

    static Look Volume(Readings r, string flow, Func<Reading, Look> of)
    {
        if (Default(r, flow) is not { } id) return Look.Off(Working(r, flow).Length == 0 ? Connect(flow) : $"Windows has no default {flow} device: choose one above");
        var d = Working(r, flow).First(x => Id(x) == id);
        return d.Has("volume.level") ? of(d) : Look.Off(d.Text("volume.reason") ?? $"The {flow} device has no volume Windows can change");
    }

    static SliderRow Level(string id, string label, string flow) => new(id, label)
    {
        From = "sound", ReadLead = TheDevices, Unit = "%", Live = true,
        Show = r => Volume(r, flow, d => Look.Of(d.Value("volume.level")) with { Info = flow == "input" && d.Yes("volume.muted") ? "Muted" : null }),
        Write = To(r => Default(r, flow), No(flow), "syssound.level", (_, v) => new JsonObject { ["level"] = v.Node }, a => a.Value("level")),
    };

    static ListItem Item(Reading d)
    {
        bool on = Ready(d), gone = d.Text("state") == "notpresent";
        var acts = new List<ListAction>();
        if (on && !d.Yes("isDefault")) acts.Add(new("default", "Make default"));
        if (on && !d.Yes("isDefaultComms")) acts.Add(new("comms", "Use for calls"));
        acts.Add((d.Text("state") == "disabled" ? new ListAction("enable", "Enable") : new ListAction("disable", "Disable")) with { Disabled = gone, Reason = gone ? "The device is not connected" : null });
        acts.Add(new("props", "Properties"));
        return new(Id(d) ?? "", Name(d))
        {
            Icon = Out(d) ? "sound" : "mic", Value = State(d), Actions = acts,
            Help = (Out(d) ? "Output" : "Input") + (d.Yes("isDefault") ? " · Default" : "") + (d.Yes("isDefaultComms") ? " · Default for calls" : ""),
        };
    }

    static Write Act(ListItem item, string to) => to switch
    {
        "default" or "comms" => Write.Verb("syssound.default", _ => new JsonObject { ["device"] = item.Key, ["role"] = to == "default" ? "default" : "communications" }) with { AgainMs = [50] },
        "enable" or "disable" => Write.Verb("syssound.enable", _ => new JsonObject { ["device"] = item.Key, ["on"] = to == "enable" }) with { AgainMs = [400], Reads = ["apps"] },
        _ => new(async (p, _) =>
        {
            // looked up again: the list may be some seconds old, and the rows would show another device's properties
            var now = await p.Road.VerbAsync("syssound.devices", null, 10000).ConfigureAwait(true);
            if (now.Ok && now.List("output.devices").Concat(now.List("input.devices")).All(d => Id(d) != item.Key)) return Answer.No(Gone) with { Gone = true };
            var a = await Choose(item.Key).Run(p, item.Key).ConfigureAwait(true);
            return a with { Go = new Place("system", "sound", Props) };
        }) { Reads = ["sound"], Clears = AboutOne },
    };

    // ---- the microphone test: the sidecar listens, tells the level, and ends by itself ----
    // A test is told from the one before it by counting ends: a button's value is the end that will finish its test.

    static double Ends(Reading x) => x.Num("ends") ?? 0;
    static Reading Count(Reading said, double ends)
    {
        var o = JsonNode.Parse(said.Body.GetRawText())!.AsObject();
        o["ends"] = ends;
        using var doc = JsonDocument.Parse(o.ToJsonString());
        return Reading.Good(doc.RootElement);
    }

    static bool Listening(Readings r) => r.ValueOf(MicTest).Number > Ends(r["mic"]);

    /// A test that was asked for and not answered yet, and the end of the test that was told to stop.
    sealed class Mic { public bool Starting; public double Stopped; }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Readings, Mic> Mics = new();

    /// The page was left: the microphone is let go of, once, also when the test was still starting.
    static Task LetGo(PageRun p)
    {
        var (r, m) = (p.Readings, Mics.GetOrCreateValue(p.Readings));
        double end = m.Starting ? Ends(r["mic"]) + 1 : r.ValueOf(MicTest).Number ?? 0;
        if (!(end > Ends(r["mic"])) || end == m.Stopped) return Task.CompletedTask;
        m.Stopped = end;
        return p.Road.VerbAsync("syssound.micStop", null, 3000);
    }

    static async Task<Answer> TestMic(PageRun p, Val _)
    {
        var r = p.Readings;
        var m = Mics.GetOrCreateValue(r);
        if (Listening(r))
        {
            m.Stopped = r.ValueOf(MicTest).Number ?? 0;
            var x = await p.Road.VerbAsync("syssound.micStop", null, 3000).ConfigureAwait(true);
            if (!x.Ok) m.Stopped = 0;
            // its end is still told as an event; when nothing was running there is none to wait for
            return !x.Ok ? Answer.No(x.Reason ?? "it did not answer") : Answer.Now(x.No("stopped") ? 0 : r.ValueOf(MicTest));
        }
        if (Default(r, "input") is not { } mic) return Answer.No("No microphone is working, so there is nothing to test");
        double end = Ends(r["mic"]) + 1;
        (m.Starting, m.Stopped) = (true, 0);
        var said = await p.Road.ChangeAsync("syssound.micTest", new JsonObject { ["device"] = mic, ["ms"] = 6000 }, 20000).ConfigureAwait(true);
        m.Starting = false;
        return AskedStep.Took(said, _ => end) with { Note = null };
    }

    static Look Heard(Readings r)
    {
        var m = r["mic"];
        double loud = m.Num("peak") ?? 0;
        if (Listening(r)) return new Look
        {
            Value = m.Text("what") == "mic" ? Say.Percent(loud) : "Listening…", Tone = m.Text("what") == "mic" && loud > 4 ? Tone.Ok : Tone.Info,
            Info = "Nothing is recorded or kept: Mantle only reads the level",
        };
        if (m.Text("what") != "micDone") return new Look { Value = "Not listening", Tone = Tone.None };
        if (m.No("ok")) return new Look { Value = "Test failed", Tone = Tone.Warn, Reason = m.Text("reason") ?? "the test ended without a reason" };
        double most = m.Num("peakMax") ?? 0;
        return new Look
        {
            Value = "Loudest " + Say.Percent(most), Tone = most > 4 ? Tone.Ok : Tone.Warn,
            Info = most > 4 ? "The microphone is picking up sound" : null, Reason = most > 4 ? null : "Nothing was heard: check the microphone is the right one and not muted",
        };
    }

    // ---- the mixer: a card per app with sound open ----

    static IEnumerable<GroupDef> Mixer(Readings r)
    {
        var apps = r["apps"].List("apps");
        return apps.Count == 0 ? [new(null, new NoteRow("system.sound.mixer.none", "No app is playing sound right now: apps show up here while they have sound open"))]
            : apps.Select(App);
    }

    static GroupDef App(Reading a)
    {
        string app = a.Text("app") ?? "", id = "sound.mixer." + GroupDef.Key(app), name = a.Text("name") ?? app;
        bool muted = a.Yes("muted");
        Reading? Now(Readings r) => r["apps"].List("apps").FirstOrDefault(x => x.Text("app") == app);
        Write Set(string key) => Write.Verb("syssound.appSet", v => new JsonObject { ["app"] = app, [key] = v.Node }, x => x.Value(key));
        ChoiceRow Device(string part, string label, string flow) => new(id + part, label)
        {
            From = "apps", ReadLead = TheMixer, Style = ChoiceStyle.Dropdown, Show = r => Now(r) is { } x ? Playing(r, x, flow) : null,
            Write = Write.Verb("syssound.appDevice", v => new JsonObject { ["app"] = app, ["flow"] = flow, ["device"] = v.Node }),
        };
        var rows = new List<RowDef>
        {
            new SliderRow(id, name)
            {
                From = "apps", ReadLead = TheMixer, Unit = "%", Live = true, Write = Set("level"),
                Help = (a.Yes("active") ? "Playing" : "Not playing right now") + (muted ? " · Muted" : ""), Show = r => Look.Of(Now(r)?.Value("level") ?? default),
            },
            new ToggleRow(id + ".mute", "Mute") { From = "apps", ReadLead = TheMixer, Show = r => Look.Of(Now(r)?.Yes("muted") ?? false), Write = Set("muted") },
            Device(".out", "Output device", "output"),
        };
        if (!a.Yes("system")) rows.Add(Device(".in", "Input device", "input"));
        return new(name, [.. rows]);
    }

    static Look Playing(Readings r, Reading app, string flow)
    {
        var known = r["sound"].List(flow + ".devices");
        string at = app.Text(flow) ?? "";
        string? main = known.FirstOrDefault(d => Id(d) == r["sound"].Text(flow + ".defaultDevice"))?.Text("name");
        var options = new List<Option> { new("", main == null ? "Default" : $"Default ({main})") };
        options.AddRange(known.Where(d => Ready(d) || Id(d) == at).Select(d => new Option(Id(d), Name(d) + (Ready(d) ? "" : $" ({State(d).ToLowerInvariant()})"))));
        if (options.All(o => o.Value.Text != at)) options.Add(new(at, "A device that is not in the list"));
        return (app.Yes("deviceWritable") ? new Look() : Look.Off(ReadOnly + (app.Text("deviceWhy") ?? "Windows did not say which device this app uses"))) with { Value = at, Options = options };
    }

    // ---- the properties of one device ----

    static Reading? Chosen(Readings r)
    {
        var all = All(r);
        return all.FirstOrDefault(d => Id(d) == r.ValueOf(Props).Text) ?? all.FirstOrDefault(d => Id(d) == r["sound"].Text("output.defaultDevice")) ?? (all.Count > 0 ? all[0] : null);
    }

    static Look About(Readings r, Func<Reading, Look> of) => Chosen(r) is { } d ? of(d) : Look.Off(Pickone);

    /// <summary>Which device the rows are about: from the list's Properties button (<paramref name="device"/>) or the row's own
    /// pick. The row shows its own value back, so both ways end in one place; what was said about the last device goes.</summary>
    static Write Choose(string? device) => new((p, v) =>
    {
        Val to = device ?? v.Text;
        p.Readings.SetValue(Props, to);
        return Task.FromResult(Answer.Now(to));
    }) { Reads = ["sound"], Clears = AboutOne };

    /// The rows about one device: what was said or typed there was about the last one.
    static readonly string[] AboutOne = [.. new[] { "name", "enable", "format", "enhancements", "spatial", "exclusive", "exclusivePriority", "test" }.Select(x => $"{Props}.{x}")];

    /// A property any user may change.
    static Write Prop(string prop, Func<Reading, Val> back) => To(r => Id(Chosen(r)), Pickone, "syssound.props", (_, v) => new JsonObject { ["prop"] = prop, ["value"] = v.Node }, back);
    /// One Windows keeps for the whole PC: without the rights for it the sidecar asks for the administrator step.
    static Write Asked(string prop, Func<Val, Val> value) => AskedStep.Of("syssound.props", "syssound.deviceProp", Does,
        (p, v) => new JsonObject { ["device"] = Id(Chosen(p.Readings)), ["prop"] = prop, ["value"] = value(v).Node });

    static Look Format(Reading d)
    {
        var now = d.At("format");
        var options = d.List("formats").Select(f => new Option(f.Value("value"), f.Text("text") ?? f.Text("value") ?? "")).ToList();
        bool none = options.Count == 0;
        if (now.Text("value") is { } v && options.All(o => o.Value.Text != v)) options.Insert(0, new(v, now.Text("text") ?? v));
        return (none ? Look.Off(ReadOnly + (d.Text("formatsReason") ?? d.Text("formatReason") ?? "Windows did not list this device's formats")) : new Look())
            with { Value = now.Text("value"), Options = options, Info = now.Yes("float") ? "Floating point" : null };
    }

    static Look Spatial(Reading d)
    {
        var s = d.At("spatial");
        var options = s.List("formats").Select(f => new Option(f.Value("subtype"), f.Text("name") ?? "")).Prepend(new Option("", "Off")).ToArray();
        return (s.Yes("writable") ? new Look() : Look.Off(ReadOnly + (s.Text("why") ?? (Ready(d) ? "Windows did not report spatial sound for this device" : "the device is not working right now"))))
            with { Value = s.Text("current") ?? "", Options = options };
    }

    static async Task<Answer> PlayTone(PageRun p, Val _)
    {
        if (Id(Chosen(p.Readings)) is not { } id) return Answer.No(Pickone);
        double end = Ends(p.Readings["tone"]) + 1;
        return AskedStep.Took(await p.Road.ChangeAsync("syssound.tone", new JsonObject { ["device"] = id }, 20000).ConfigureAwait(true), _ => string.Create(null, $"{end}|{id}")) with { Note = null };
    }

    static Look Tested(Readings r, Reading d)
    {
        if (!Ready(d)) return Look.Off($"The device is {State(d).ToLowerInvariant()}, so it cannot play");
        var t = r["tone"];
        if (r.ValueOf(ToneTest).Text?.Split('|', 2) is not [var n, var on] || on != Id(d)) return new Look();
        if (double.Parse(n, System.Globalization.CultureInfo.InvariantCulture) > Ends(t)) return new Look { Info = "Playing a short tone…" };
        return t.No("ok") ? new Look { Reason = t.Text("reason") ?? "the tone did not play, and no reason came back" } : new Look { Info = "Played" };
    }

    static IReadOnlyList<Reading> Channels(Reading d) => d.List("volume.channels");

    static IEnumerable<GroupDef> Balance(Readings r)
    {
        if (Chosen(r) is not { } d || Channels(d) is not { Count: > 0 } all) return [];
        return [new(null, [.. all.Select((c, i) => Channel(i, c.Num("index") is { } n ? (int)n : i, c.Text("name") ?? $"Channel {i + 1}"))])];
    }

    static RowDef Channel(int at, int index, string name) => new SliderRow($"{Props}.balance.{index}", name)
    {
        From = "sound", ReadLead = TheDevices, Unit = "%", Live = true,
        Show = r => About(r, d => (Ready(d) ? new Look() : Look.Off($"The device is {State(d).ToLowerInvariant()}, so it has no levels right now"))
            with { Value = Channels(d) is var c && c.Count > at ? c[at].Value("level") : default }),
        Write = To(r => Id(Chosen(r)), Pickone, "syssound.level", (_, v) => new JsonObject { ["channel"] = index, ["level"] = v.Node },
            a => a.List("channels") is var c && c.Count > at ? c[at].Value("") : default),
    };

    static Write Setting(string key) => Write.Verb("syssound.setting", v => new JsonObject { ["key"] = key, ["value"] = v.Node }, a => a.Value("value"));
}
