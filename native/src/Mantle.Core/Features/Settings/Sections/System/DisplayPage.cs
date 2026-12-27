using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>System > Display (ui/settings/sections/system.js renderDisplay). Brightness and night light on or off are the
/// bar's own (qs.get, qs.set); everything else is sidecar/SysDisplay.cs. Keep-or-revert is <see cref="DisplayChange"/>.</summary>
[PageOf("system")]
public static class DisplayPage
{
    static readonly TimeSpan Pace = TimeSpan.FromSeconds(15);
    const string TheDisplays = "The displays", TheNight = "The night light schedule", TheGraphics = "The graphics settings", ReadOnly = "Read only here: ";

    public static PageDef Page => new("display", "Display")
    {
        Order = 10, Icon = "display", Help = "Monitors, brightness, night light, scale, graphics", Replaces = ["display"],
        Reads =
        [
            Read.Push("change", "sysdisplay", DisplayChange.Fold),
            new Read("display", DisplayChange.ReadDisplays) { Every = Pace, On = ["sysdisplay"] },
            Read.Verb("night", "sysdisplay.nightlight", 6000) with { Every = Pace },
            Read.Verb("gpu", "sysdisplay.gpuPrefs") with { Every = Pace },
            new Read("qs", QsRead) { Every = Pace, On = ["qs"], QsWatch = true },
            DisplayChange.Faded,
            SystemRows.Mantle,
        ],
        Groups =
        [
            new("Display change",
                new KeepRow("system.display.keep", "Keep these display settings?")
                {
                    // no From: a failed read must never take the two buttons away
                    KeepText = "Keep changes", BackText = "Revert", Show = DisplayChange.Show,
                    Keep = t => DisplayChange.Finish("sysdisplay.keep", t, "kept"), Back = t => DisplayChange.Finish("sysdisplay.revert", t, "put back"),
                }),
            new("Brightness & colour",
                new SliderRow("display.brightness", "Brightness")
                {
                    From = "qs", ReadLead = "The brightness", Icon = "brightness", Help = "The built-in screen's backlight", Unit = "%", Live = true,
                    Show = r => Brightness(r["qs"].At("brightness")),
                    Write = QsSet("brightness", "level", v => $"the brightness was not changed (would set {v}%)"),
                    Keywords = "screen brightness dim bright backlight",
                },
                new ToggleRow("display.nightlight", "Night light")
                {
                    From = "qs", ReadLead = "Night light", Icon = "moon", Help = "Warmer colours to help you sleep",
                    Show = r => NightOn(r["qs"].At("nightlight")),
                    Write = QsSet("nightlight", "on", v => $"night light was not turned {(v.On ? "on" : "off")}"),
                    Keywords = "blue light warm evening night mode colour color temperature", Uris = ["ms-settings:nightlight"],
                }),
            new("Night light schedule",
                new ChoiceRow("system.display.nightlight.schedule", "Schedule night light")
                {
                    From = "night", ReadLead = TheNight, Style = ChoiceStyle.Segmented,
                    Options = [new("off", "Off"), new("sunset", "Sunset to sunrise"), new("hours", "Set hours")],
                    Show = r => Night(r["night"], Schedule), Write = NightSet("schedule", "after.schedule.value"),
                    Keywords = "night light schedule sunset sunrise set hours turn on off",
                },
                Hour("from", "Turn on"), Hour("to", "Turn off"),
                new SliderRow("system.display.nightlight.strength", "Strength")
                {
                    From = "night", ReadLead = TheNight, Unit = "%",
                    Show = r => Night(r["night"], Strength), Write = NightSet("strength", "after.strength.percent"),
                    Keywords = "warmth warm colour temperature kelvin", SearchLabel = "Night light strength",
                }),
            new("Displays",
                new StatusRow("display.monitors", "Displays")
                {
                    From = "display", ReadLead = TheDisplays,
                    Show = r => new Look { Value = Say.Plural(r["display"].List("displays").Count, "display"), Tone = Tone.Info },
                    Keywords = "monitor screen second display external", Uris = ["ms-settings:display"],
                },
                new ChoiceRow("system.display.topology", "Multiple displays")
                {
                    From = "display", ReadLead = TheDisplays, Help = "What Win+P switches between", Style = ChoiceStyle.Dropdown,
                    Show = r => Lock(r, Topology(r["display"])),
                    Write = Write.Verb("sysdisplay.topology", v => new JsonObject { ["mode"] = v.Node }),
                    Keywords = "extend duplicate mirror clone second screen projector win+p",
                },
                new StatusRow("system.display.customScale", "Custom scaling")
                {
                    From = "display", ReadLead = TheDisplays, Show = r => CustomScale(r["display"].At("customScale")),
                    Keywords = "custom scale dpi logpixels",
                }),
            new((string?)null, Card(0)),
            // the first card is always there, so search finds its rows; the others come with their screens
            GroupDef.Live("system.display.more", "display", r => Enumerable.Range(1, Math.Max(0, r["display"].List("displays").Count - 1)).Select(i => new GroupDef(null, Card(i))), TheDisplays),
            new("Arrangement",
                new DisplayMapRow("system.display.arrange", "Arrangement")
                {
                    From = "display", ReadLead = TheDisplays, Show = r => Map(Sorted(r["display"])),
                    Keywords = "arrange position left right above below layout", SearchLabel = "Arrange displays",
                }),
            new("Mantle",
                SystemRows.Feature("system.display.mantle", "project", "Mantle's display pop-up (Win+P)", "Win+P shows Mantle's choices: this screen, the same on both, one wide desktop or the second screen. Off, it shows Windows' own") with
                    { SearchLabel = "Mantle's display pop-up", Keywords = "win+p project duplicate extend second screen only" }),
            new("Graphics",
                new StatusRow("system.display.gpu", "Graphics")
                {
                    From = "gpu", ReadLead = TheGraphics, Keywords = "gpu graphics card video card", Uris = ["ms-settings:display-advancedgraphics"],
                    Show = r => new Look { Value = r["gpu"].List("gpus") is { Count: > 0 } g ? string.Join(", ", g.Where(x => !x.Yes("software")).DefaultIfEmpty(g[0]).Select(x => x.Text("name") ?? "Graphics adapter")) : "No graphics adapters", Tone = Tone.Info },
                },
                new ToggleRow("system.display.gpu.scheduling", "Hardware-accelerated GPU scheduling")
                {
                    From = "gpu", ReadLead = TheGraphics, Help = "The graphics card schedules its own work; takes effect after a restart",
                    Show = r => Scheduling(r["gpu"].At("gpuScheduling")),
                    Write = AskedStep.Of("sysdisplay.gpuSchedulingSet", "sysdisplay.gpuScheduling", "turn hardware-accelerated GPU scheduling on or off",
                        (_, v) => new JsonObject { ["on"] = v.On }, a => a.Value("on")),
                    Keywords = "hags gpu scheduling latency",
                },
                Global("SwapEffectUpgradeEnable", "windowed", "Optimizations for windowed games", "Lower latency, and VRR and Auto HDR in windowed DirectX 10 and 11 games", "windowed games flip model latency"),
                Global("VRROptimizeEnable", "vrr", "Variable refresh rate", "Games that do not support VRR use it anyway, on displays that have it", "vrr freesync g-sync adaptive sync"),
                Global("AutoHDREnable", "autoHdr", "Auto HDR", "DirectX 11 and 12 games are shown in HDR on an HDR display", "auto hdr games")),
            new("Custom options for apps",
                new ListRow("system.display.gpu.apps", "Custom options for apps")
                {
                    From = "gpu", ReadLead = TheGraphics, Show = r => Apps(r["gpu"]),
                    Act = (item, to) => PrefSet(item.Key, int.Parse(to, CultureInfo.InvariantCulture)),
                    Keywords = "gpu per app high performance power saving discrete integrated", SearchLabel = "Graphics performance preference",
                },
                new TextRow("system.display.gpu.add", "Add an app")
                {
                    From = "gpu", ReadLead = TheGraphics, Help = "The full path of its .exe; it starts on \"Let Windows decide\"", Placeholder = @"C:\Games\game.exe",
                    Show = _ => new Look(),
                    Write = AddApp,
                }),
            new("Graphics adapters",
                new ListRow("system.display.gpu.adapters", "Graphics adapters") { From = "gpu", ReadLead = TheGraphics, Show = r => Adapters(r["gpu"]) }),
        ],
    };

    // ---- brightness and night light: the bar's own parts ----

    /// <summary>qs.get says "not ok" when the volume or the battery cannot be read; the two parts used here carry their
    /// own word, so only an answer without them is a failed read.</summary>
    static async System.Threading.Tasks.Task<Reading> QsRead(PageRun p)
    {
        var r = await p.Road.CommandAsync("qs.get", null).ConfigureAwait(true);
        return !r.Ok && r.At("brightness").Body.ValueKind == JsonValueKind.Object ? Reading.Good(r.Body) : r;
    }

    static Look Brightness(Reading b) => b.Body.ValueKind != JsonValueKind.Object || b.No("ok") ? Look.Off(b.Text("reason") ?? "The brightness could not be read")
        : b.No("present") ? Look.Off(b.Text("reason") ?? "This display does not expose its brightness to Windows") with { Value = default(Val) }
        : Look.Of(b.Value("level"));
    static Look NightOn(Reading n) => n.Body.ValueKind != JsonValueKind.Object || n.No("ok") ? Look.Off(n.Text("reason") ?? "Night light could not be read")
        : n.No("present") ? Look.Off(n.Text("reason") ?? "Night light is not set up on this PC") with { Value = false }
        : Look.Of(n.Yes("on"));

    static Write QsSet(string part, string key, Func<Val, string> test) => new(async (p, v) =>
    {
        if (p.Road.Test) return new Answer(true, "test run: " + test(v)) { DryRun = true };
        var r = await p.Road.CommandAsync("qs.set", new JsonObject { ["part"] = part, ["value"] = v.Node }).ConfigureAwait(true);
        return AskedStep.Took(r, a => a.Value("state." + key));
    });

    // ---- the night light schedule: whole hours from 01:00, the only times whose stored form is known ----

    static Write NightSet(string key, string after) => Write.Verb("sysdisplay.nightlightSet", v => new JsonObject { [key] = v.Node }, a => a.Value(after));

    static ChoiceRow Hour(string key, string label) => new("system.display.nightlight." + key, label)
    {
        From = "night", ReadLead = TheNight, Help = "Whole hours, 01:00 to 23:00", Style = ChoiceStyle.Dropdown,
        Write = NightSet(key, $"after.{key}.text"),
        Show = r => Night(r["night"], n =>
        {
            string? at = n.Text(key + ".text");
            var hours = Enumerable.Range(1, 23).Select(h => h.ToString("00", CultureInfo.InvariantCulture) + ":00").Select(h => new Option(h, h)).ToList();
            if (!string.IsNullOrEmpty(at) && hours.All(o => o.Value.Text != at)) hours.Insert(0, new(at, at + " (set outside Mantle)"));
            return May(n, "hours", null) with
            {
                Value = at, Options = hours,
                Info = string.IsNullOrEmpty(at) ? "Not set in Windows' night light settings" : n.Text("schedule.value") == "hours" ? null : "Used when the schedule is \"Set hours\"",
            };
        }),
    };

    static Look Night(Reading n, Func<Reading, Look> of) => n.No("present") ? Look.Off(n.Text("reason") ?? "Windows has no night light settings yet") : of(n);

    static Look May(Reading n, string what, string? own) => n.Yes("writable." + what) ? new Look()
        : Look.Off(ReadOnly + (own ?? n.Text("writable.why") ?? n.Text("reason") ?? "Mantle cannot write this safely"));

    static Look Schedule(Reading n)
    {
        string now = n.Text("schedule.value") ?? "off";
        return May(n, "schedule", n.Yes("writable.hours") ? "switching the schedule adds or removes a field this PC's night light settings have never held, and Mantle only writes the layout it measured" : null) with
        {
            Value = now,
            Info = now != "sunset" ? null : n.Text("sunset.text") is { } down && n.Text("sunrise.text") is { } up ? $"Sunset {down}, sunrise {up}" : "Windows works the times out from your location",
        };
    }

    static Look Strength(Reading n)
    {
        bool unset = n.Yes("writable.hours") && !n.Has("strength.percent");
        return May(n, "strength", unset ? "Windows has not stored a strength on this PC yet (it uses its default), and adding one is a layout Mantle has not measured" : null) with
            { Value = n.Value("strength.percent"), Info = unset ? null : n.Text("strength.reason") };
    }

    // ---- the displays ----

    /// The main one first, then those in use: the order of the cards and of the numbers on the map.
    internal static IReadOnlyList<Reading> Sorted(Reading r) => r.List("displays").OrderByDescending(d => d.Yes("primary")).ThenByDescending(d => d.Yes("active")).ToArray();

    static bool InUse(Reading d) => d.Yes("active") && d.Has("resolution");
    static string Name(Reading d, int i) => d.Text("name") is { Length: > 0 } n ? n : $"Display {i + 1}";
    static string Size(double? w, double? h) => string.Create(CultureInfo.InvariantCulture, $"{w} × {h}");
    static string Key(double? w, double? h) => string.Create(CultureInfo.InvariantCulture, $"{w}x{h}");
    static string Hz(double hz) => Math.Round(hz, 2, MidpointRounding.AwayFromZero).ToString("0.##", CultureInfo.InvariantCulture) + " Hz";
    static JsonNode? N(double? v) => (v is { } d ? (Val)d : default).Node;
    static Look Lock(Readings r, Look look) => DisplayChange.Locked(r) ? look with { Disabled = true, Info = DisplayChange.Wait } : look;

    static Look Topology(Reading d)
    {
        var t = d.At("topology");
        string? now = t.Text("current");
        var options = t.List("available").Select(m => m.Text("")).OfType<string>().Select(m => new Option(m, Layout(m))).ToList();
        if (now != null && options.All(o => o.Value.Text != now)) options.Insert(0, new(now, Layout(now)));
        string? why = t.Text("reason");
        if (why == null && options.Count < 2)
        {
            bool single = d.List("displays").Count(x => x.Yes("active") || !x.No("available")) < 2;
            var no = t.At("unavailable").Body is { ValueKind: JsonValueKind.Object } u ? u.EnumerateObject().Select(x => $"{Layout(x.Name)}: {x.Value}").ToArray() : [];
            why = ReadOnly + (single ? "only one display is connected, so there is no other layout" : "Windows validated no other layout") + (no.Length > 0 ? $" ({string.Join("; ", no)})" : "");
        }
        return new Look { Value = now, Options = options, Disabled = options.Count < 2 || now == null, Reason = why, Info = d.Text("inactiveReason") };
    }

    static string Layout(string mode) => mode switch
    {
        "extend" => "Extend these displays", "clone" => "Duplicate these displays", "internal" => "Show only on the built-in display",
        "external" => "Show only on the external display", "custom" => "A custom layout", _ => mode,
    };

    static Look CustomScale(Reading c) => !c.Has("on") && c.Text("reason") is { } why ? new Look { Value = "Not read", Tone = Tone.Warn, Reason = why }
        : new Look
        {
            Value = c.Yes("on") ? $"On: {c.Value("percent")}%" : "Off", Tone = c.Yes("on") ? Tone.Warn : Tone.Info,
            Info = c.No("writable") ? ReadOnly + (c.Text("why") ?? "Mantle does not set it") : null,
        };

    /// <summary>One screen's rows. The first card keeps the plain ids, the next ones end in <c>.2</c>, <c>.3</c>, as in Electron.
    /// What is drawn and what is sent both come from the screen that stands there now.</summary>
    static RowDef[] Card(int i)
    {
        string end = i == 0 ? "" : $".{i + 1}";
        string? Words(string words) => i == 0 ? words : null;
        Reading? The(Readings r) => Sorted(r["display"]).ElementAtOrDefault(i);
        // a row of this screen: what it shows while the screen is in use; off = connected only
        Func<Readings, Look?> On(Func<Reading, Look> look, bool locks) => r =>
        {
            if (The(r) is not { } d) return Look.Hide;
            var l = look(d);
            if (!InUse(d)) l = l with { Disabled = true, Reason = NotInUse(d), Info = null };
            return locks ? Lock(r, l) : l;
        };
        Write Send(string verb, Func<Reading, Val, JsonObject> more, Func<Reading, Val>? back = null) => Write.Verb(verb, (p, v) =>
        {
            var d = The(p.Readings)!;
            var o = more(d, v);
            o.Insert(0, "display", d.Value("display").Node);
            return o;
        }, back);

        return
        [
            new StatusRow($"display.monitor.{i}", $"Display {i + 1}")
            {
                From = "display", ReadLead = TheDisplays, Icon = "display",
                Show = r => The(r) is { } d ? Head(d, i) : new Look { Value = "None", Tone = Tone.Warn, Reason = "Windows reported no displays" },
            },
            new ChoiceRow("system.display.resolution" + end, "Display resolution")
            {
                From = "display", ReadLead = TheDisplays, Style = ChoiceStyle.Dropdown, Keywords = Words("resolution screen size pixels 1080p 1440p 4k"),
                Show = On(Resolution, true),
                Write = Send("sysdisplay.mode", (_, v) => v.Text!.Split('x') is var s ? new JsonObject { ["width"] = int.Parse(s[0], CultureInfo.InvariantCulture), ["height"] = int.Parse(s[1], CultureInfo.InvariantCulture) } : []),
            },
            new ChoiceRow("system.display.refresh" + end, "Refresh rate")
            {
                From = "display", ReadLead = TheDisplays, Help = "A higher rate is smoother but uses more power", Style = ChoiceStyle.Dropdown, Keywords = Words("hz refresh rate 60 120 144 165 fps smooth"),
                Show = On(Refresh, true),
                Write = Send("sysdisplay.mode", (d, v) => { var o = Now(d); o["hz"] = v.Node; return o; }),
            },
            new ChoiceRow("system.display.orientation" + end, "Display orientation")
            {
                From = "display", ReadLead = TheDisplays, Style = ChoiceStyle.Dropdown, Keywords = Words("rotate rotation portrait landscape flipped"),
                Options = [new("landscape", "Landscape"), new("portrait", "Portrait"), new("landscape-flipped", "Landscape (flipped)"), new("portrait-flipped", "Portrait (flipped)")],
                Show = On(d => Look.Of(d.Text("orientation") ?? "landscape"), true),
                Write = Send("sysdisplay.mode", (d, v) => { var o = Now(d); o["orientation"] = v.Node; if (Rate(d) is { } hz) o["hz"] = N(hz); return o; }),
            },
            new ChoiceRow("system.display.scale" + end, "Scale")
            {
                From = "display", ReadLead = TheDisplays, Help = "The size of text, apps and other items", Style = ChoiceStyle.Dropdown, Keywords = Words("scaling dpi text size zoom 100 125 150"),
                Show = On(d => Scale(d.At("scale")), false),
                Write = Send("sysdisplay.scale", (_, v) => new JsonObject { ["percent"] = v.Node }, a => a.Value("percent")),
            },
            new ToggleRow("system.display.hdr" + end, "Use HDR")
            {
                From = "display", ReadLead = TheDisplays, Help = "Brighter, more vivid picture in HDR games and videos", Keywords = Words("hdr high dynamic range"), Uris = i == 0 ? ["ms-settings:display-hdr"] : [],
                Show = On(d => Hdr(d.At("hdr")), false),
                Write = Send("sysdisplay.hdr", (_, v) => new JsonObject { ["on"] = v.On }, a => a.Value("on")),
            },
            new ButtonRow("system.display.primary" + end, "Make this my main display")
            {
                From = "display", ReadLead = TheDisplays, Text = "Make main", Keywords = Words("primary main display"),
                Show = r =>
                {
                    if (The(r) is not { } d) return Look.Hide;
                    bool main = d.Yes("primary");
                    int active = r["display"].List("displays").Count(x => x.Yes("active"));
                    return Lock(r, new Look
                    {
                        Disabled = !InUse(d) || main, Text = main ? "Main display" : "Make main", Reason = InUse(d) ? null : NotInUse(d),
                        Info = !main ? null : active > 1 ? "This is your main display: the taskbar and new windows open here" : "The only display in use is always the main one",
                    });
                },
                Write = Send("sysdisplay.primary", (_, _) => []),
            },
            new ChoiceRow("system.display.position" + end, "Position")
            {
                From = "display", ReadLead = TheDisplays, Style = ChoiceStyle.Dropdown,
                Show = r => The(r) is { } d && InUse(d) && !d.Yes("primary") && Main(r) is { } main && Box.Of(main) is { } b ? Lock(r, Position(d, b)) : Look.Hide,
                Write = new((p, v) =>
                {
                    if (Main(p.Readings) is not { } main || Box.Of(main) is not { } b || The(p.Readings) is not { } d || Box.Of(d) is not { } a)
                        return System.Threading.Tasks.Task.FromResult(Answer.No("The main display's position is not known yet"));
                    var (x, y) = a.Beside(b, v.Text);
                    return Write.Verb("sysdisplay.arrange", _ => new JsonObject { ["positions"] = new JsonArray(new JsonObject { ["display"] = d.Value("display").Node, ["x"] = N(x), ["y"] = N(y) }) }).Run(p, v);
                }),
            },
        ];
    }

    static string NotInUse(Reading d) => d.Text("reason") is { Length: > 0 } why ? why : "This display is connected but not in use";
    static Reading? Main(Readings r) => r["display"].List("displays").FirstOrDefault(d => d.Yes("primary") && d.Yes("active"));
    static JsonObject Now(Reading d) => new() { ["width"] = d.Value("resolution.width").Node, ["height"] = d.Value("resolution.height").Node };

    static Look Head(Reading d, int i)
    {
        bool on = InUse(d), built = d.Text("kind") == "internal";
        double? hz = d.Num("refreshHz");
        return new Look
        {
            Label = Name(d, i), Help = string.Join(" · ", new[] { d.Yes("primary") ? "Main display" : null, built ? "Built-in" : "External", built ? null : d.Text("connector") }.Where(s => !string.IsNullOrEmpty(s))),
            Value = on ? Size(d.Num("resolution.width"), d.Num("resolution.height")) + (hz > 0 ? " · " + Hz(hz.Value) : "") : "Not in use",
            Tone = on ? Tone.Ok : Tone.Info, Info = d.Text("nameReason"), Reason = on ? null : NotInUse(d),
        };
    }

    static string? NoModes(Reading d) => d.List("modes").Count > 0 ? null : d.Text("modesReason") ?? "Windows listed no modes for this display";

    static Look Resolution(Reading d)
    {
        bool native = d.Has("native");
        bool Best(Reading m) => m.Yes("native") || (native && m.Num("width") == d.Num("native.width") && m.Num("height") == d.Num("native.height"));
        double? w = d.Num("resolution.width"), h = d.Num("resolution.height");
        var options = d.List("modes").DistinctBy(m => (m.Num("width"), m.Num("height"))).OrderByDescending(m => m.Num("width") * m.Num("height")).ThenByDescending(m => m.Num("width"))
            .Select(m => new Option(Key(m.Num("width"), m.Num("height")), Size(m.Num("width"), m.Num("height")) + (Best(m) ? " (Recommended)" : ""))).ToList();
        if (w != null && options.All(o => o.Value.Text != Key(w, h))) options.Insert(0, new(Key(w, h), Size(w, h) + " (not in Windows' list)"));
        string? none = NoModes(d);
        return new Look { Value = w == null ? default(Val) : Key(w, h), Options = options, Disabled = none != null, Reason = none, Info = native ? null : d.Text("nativeReason") };
    }

    /// The rates Windows lists at the size in use, highest first.
    static double[] Rates(Reading d) => d.List("modes").Where(m => m.Num("width") == d.Num("resolution.width") && m.Num("height") == d.Num("resolution.height"))
        .Select(m => m.Num("hz")).OfType<double>().Distinct().OrderDescending().ToArray();
    /// The listed rate this screen runs at (59.94 is listed as 60), or none.
    static double? Rate(Reading d) => d.Num("refreshHz") is { } hz && Rates(d) is { Length: > 0 } all && all.MinBy(x => Math.Abs(x - hz)) is var near && Math.Abs(near - hz) < 1 ? near : null;

    static Look Refresh(Reading d)
    {
        var rates = Rates(d);
        double? now = d.Num("refreshHz"), listed = Rate(d);
        var options = rates.Select(x => new Option(x, Hz(x))).ToList();
        if (now > 0 && listed == null) options.Insert(0, new(now.Value, Hz(now.Value) + " (not in Windows' list)"));
        return new Look
        {
            Value = (listed ?? now) is { } v ? v : default(Val), Options = options, Disabled = rates.Length < 1, Reason = NoModes(d),
            Info = rates.Length == 1 ? "This is the only rate Windows offers at this resolution" : null,
        };
    }

    static Look Scale(Reading s)
    {
        double? now = s.Num("percent"), best = s.Num("recommended");
        var allowed = s.List("allowed").Select(x => x.Num("")).OfType<double>().ToArray();
        var options = allowed.Select(x => new Option(x, Say.Percent(x) + (x == best ? " (Recommended)" : ""))).ToList();
        if (now is { } n && !allowed.Contains(n)) options.Insert(0, new(n, Say.Percent(n)));
        return new Look
        {
            Value = s.Value("percent"), Options = options, Disabled = now == null || allowed.Length == 0,
            Reason = s.Text("reason") ?? (now == null ? "Windows did not report this display's scale" : null),
        };
    }

    static Look Hdr(Reading h)
    {
        string? why = h.Text("reason") ?? (h.No("supported") ? "this display does not report HDR support to Windows" : !h.Has("supported") ? "Windows did not say whether this display supports HDR" : null);
        bool may = h.Yes("writable");
        return new Look
        {
            Value = h.Yes("enabled"), Disabled = !may,
            Reason = !may ? ReadOnly + (why ?? "Windows will not switch HDR on this display") : h.Yes("limitedByPolicy") ? why : null,
            Info = may && h.Yes("enabled") && h.Num("sdrWhiteNits") > 0 ? $"SDR content brightness: {h.Value("sdrWhiteNits")} nits" : null,
        };
    }

    static Look Position(Reading d, Box main)
    {
        var at = Box.Of(d);
        string where = at is { } a ? a.Where(main) : "";
        List<Option> options = [new("right", "Right of the main display"), new("left", "Left of the main display"), new("above", "Above the main display"), new("below", "Below the main display")];
        if (where == "custom") options.Insert(0, new("custom", string.Create(CultureInfo.InvariantCulture, $"Where it is now ({at!.Value.X}, {at.Value.Y})")));
        return new Look { Value = where, Options = options };
    }

    /// <summary>The map's data: the screens in use, in card order (the order is the number drawn on them).
    /// The main one is the picked one. It is a picture: the Position rows move a screen.</summary>
    static Look Map(IReadOnlyList<Reading> all)
    {
        var on = all.Select((d, i) => (d, i, at: Box.Of(d))).Where(x => x.d.Yes("active") && x.at != null).ToArray();
        if (on.Length == 0) return new Look { Help = "", Reason = "Windows did not report where the displays are" };
        if (on.Length == 1) return new Look { Help = "", Info = "Only one display is in use, so there is nothing to arrange" };
        return new Look
        {
            Help = "The main display sits at the top left",
            Value = on.FirstOrDefault(x => x.d.Yes("primary")).d?.Text("display") ?? "",
            Data = new DisplayMapData(on.Select(x => new MapScreen(x.d.Text("display") ?? $"{x.i + 1}", Name(x.d, x.i), x.at!.Value.X, x.at.Value.Y, x.at.Value.W, x.at.Value.H, x.d.Yes("primary"))).ToArray()),
        };
    }

    // ---- graphics ----

    static Look Scheduling(Reading s)
    {
        bool on = s.Yes("on"), may = s.Yes("writable");   // turning it off is always allowed
        return new Look
        {
            Value = on, Disabled = !may && !on,
            Reason = may ? null : (on ? "It is on in the registry, but " : ReadOnly) + (s.Text("reason") ?? "Windows did not say whether the graphics driver supports it"),
            Info = s.Yes("restartPending") ? "Changed, but it takes effect after a restart" : s.Text("registryReason"),
        };
    }

    static ToggleRow Global(string key, string id, string label, string help, string words) => new("system.display.gpu." + id, label)
    {
        From = "gpu", ReadLead = TheGraphics, Help = help, Keywords = words,
        Show = r =>
        {
            var x = r["gpu"].At("global." + key);
            bool unset = !x.Has("on");
            return new Look { Value = x.Yes("on"), Info = unset ? "Not set: Windows' default applies" : null,
                Reason = unset && x.Text("reason") is { } why && !why.StartsWith("not set", StringComparison.Ordinal) ? why : null };
        },
        Write = Write.Verb("sysdisplay.gpuGlobalSet", v => new JsonObject { ["key"] = key, ["on"] = v.On }, a => a.Value("on")),
    };

    static readonly string[] Prefs = ["Let Windows decide", "Power saving", "High performance"];

    static Look Apps(Reading g) => new()
    {
        Text = g.Text("appsReason") ?? "No app has its own graphics setting",
        Items = g.List("apps").Select(a =>
        {
            string app = a.Text("app") ?? "";
            int pref = a.Num("pref") is >= 0 and <= 2 and { } p ? (int)p : -1;
            return new ListItem(app, AppName(app))
            {
                Help = app, Mono = true, Value = pref < 0 ? "Unknown" : Prefs[pref], Reason = a.Text("reason"),
                Actions = Enumerable.Range(0, 3).Where(i => i != pref).Select(i => new ListAction(i.ToString(CultureInfo.InvariantCulture), Prefs[i])).ToArray(),
            };
        }).ToArray(),
    };

    /// The file's name; for a packaged app ("Maker.Thing_id!App") the last part of its own name.
    internal static string AppName(string app)
    {
        int cut = app.LastIndexOfAny(['\\', '/']);
        if (cut < 0 && app.Contains('!') && app.Split('_')[0].Split('.')[^1] is { Length: > 0 } packaged) return packaged;
        return app[(cut + 1)..] is { Length: > 0 } file ? file : app;
    }

    static Write PrefSet(string app, int pref) => Write.Verb("sysdisplay.gpuPrefSet", _ => new JsonObject { ["app"] = app, ["pref"] = pref });

    /// Added = the box is empty again. An empty box asks for nothing.
    static Write AddApp => new(async (p, v) =>
    {
        var app = v.ToString().Trim();
        if (app.Length == 0) return Answer.Now("");
        var a = await PrefSet(app, 0).Run(p, v).ConfigureAwait(true);
        return a is { Ok: true, DryRun: false } ? a with { Value = "" } : a;
    });

    static Look Adapters(Reading g) => new()
    {
        Text = g.Text("gpusReason") ?? "Windows reported no graphics adapters",
        Items = g.List("gpus").Select((x, i) =>
        {
            var s = x.At("gpuScheduling");
            bool? can = s.Yes("supported") ? true : s.No("supported") ? false : null;
            string? kind = x.Yes("software") ? "Software (no hardware)" : x.Text("hybrid") switch { "discrete" => "Discrete: high performance", "integrated" => "Integrated: power saving", _ => null };
            return new ListItem($"g{i}", x.Text("name") is { Length: > 0 } n ? n : "Graphics adapter")
            {
                Icon = "display", Help = (kind, x.No("displaySupported")) switch { (null, true) => "Renders only", ({ } k, true) => k + " · Renders only", var (k, _) => k },
                Value = can == null ? "GPU scheduling: unknown" : can == false ? "No GPU scheduling" : "GPU scheduling " + (s.Yes("enabled") ? "on" : "off"),
                Reason = can == null ? s.Text("reason") : null,
            };
        }).ToArray(),
    };
}

/// <summary>Where a display stands, in Windows' own pixels.</summary>
readonly record struct Box(double X, double Y, double W, double H)
{
    public static Box? Of(Reading display) => display.At("bounds") is var b && b.Num("x") is { } x && b.Num("y") is { } y && b.Num("width") is { } w && b.Num("height") is { } h ? new Box(x, y, w, h) : null;

    /// Which side of the main display it stands on, edge to edge and lined up; anything else is "custom".
    public string Where(Box main) => X == main.X + main.W && Y == main.Y ? "right" : X + W == main.X && Y == main.Y ? "left"
        : Y + H == main.Y && X == main.X ? "above" : Y == main.Y + main.H && X == main.X ? "below" : "custom";

    /// Where its top left corner goes to stand on that side.
    public (double X, double Y) Beside(Box main, string? side) => side switch
    {
        "right" => (main.X + main.W, main.Y), "left" => (main.X - W, main.Y), "above" => (main.X, main.Y - H), "below" => (main.X, main.Y + main.H), _ => (X, Y),
    };
}
