using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>Six readings at a glance, and the features that need a look (ui/settings/settings.js, V.home, attnLines).</summary>
[PageOf("home")]
public static partial class HomePage
{
    public static PageDef Page => new("home", "Home")
    {
        Reads =
        [
            Read.Command("qs", "qs.get") with { On = ["qs"], QsWatch = true },
            Read.Command("audio", "qs.audio.devices") with { Every = TimeSpan.FromSeconds(10) },
            Read.Command("net", "net.get") with { On = ["net"] },
            Read.Command("battery", "battery.get") with { On = ["battery"] },
            Read.Command("pm", "powermode.get") with { On = ["powermode.state"] },
            Read.Command("mantle", "settings.mantle") with { On = ["settings.changed"] },
        ],
        Groups =
        [
            new GroupDef(null,
                // no From: the tiles answer one by one, and the title line only names what needs a look
                new NoteRow("home.needs", "") { Tone = Tone.Warn, Show = r => Tiles(r).Where(t => t.Warn).Select(t => t.Title).ToArray() is { Length: > 0 } bad ? new Look { Label = "Needs a look: " + string.Join(", ", bad) } : Look.Hide },
                new HomeTilesRow("home.tiles", "At a glance") { Show = r => new Look { Data = new HomeTilesData(Tiles(r)) } }),
            GroupDef.Live("home.attn", "mantle", Attention, "Mantle's features"),
        ],
    };

    [GeneratedRegex(@"(\d) (?=[A-Za-z%])")] private static partial Regex NumberAndUnit();
    [GeneratedRegex(@"^\d+% · ")] private static partial Regex LeadingPercent();

    static HomeTile Tile(string section, string icon, string title, string value, string? text, bool warn = false, string? tip = null)
    {
        // a number keeps its unit on its line ("3 hr" never breaks between)
        text = string.IsNullOrEmpty(text) ? null : Say.Cap(warn ? PlainWords.Of(text) : NumberAndUnit().Replace(text, "$1\u00a0"));
        return new(icon, title, value, text, warn && text != null, new Place(section), tip);
    }

    /// One of quick settings' parts, with the whole read's failure when that failed.
    static Reading Part(Reading qs, string key)
        => qs.IsWaiting ? qs : !qs.Ok ? Reading.Fail("quick settings could not be read: " + qs.Reason) : qs.Has(key) ? Reading.Of(qs.At(key).Body) : Reading.Waiting;

    static IReadOnlyList<HomeTile> Tiles(Readings r) => [Sound(r), Network(r["net"]), Bluetooth(r), Power(r["battery"], r["pm"]), Display(r), Mantle(r["mantle"])];

    static HomeTile Sound(Readings r)
    {
        var (v, a) = (Part(r["qs"], "volume"), r["audio"]);
        HomeTile T(string value, string? text, bool warn = false) => Tile("sound", "sound", "Sound", value, text, warn);
        if (v.IsWaiting) return T("…", "Reading the volume");
        if (!v.Ok) return T("Unavailable", v.Reason, true);
        var failed = !a.Ok && !a.IsWaiting;
        return T(v.Yes("muted") ? "Muted" : Say.Percent(v.Num("level")),
            failed ? "Output device: " + a.Reason : a.List("devices").FirstOrDefault(d => d.Yes("isDefault"))?.Text("name") ?? "Default output", failed);
    }

    static HomeTile Network(Reading n)
    {
        var said = Say.Network(n);
        return n.IsWaiting ? Tile("network", "network", "Network", "…", "Reading the network")
            : Tile("network", "network", "Network", !n.Ok ? "Unavailable" : n.Text("kind") == "ethernet" ? "Ethernet" : n.Yes("wifi.connected") ? n.Text("wifi.ssid") is { Length: > 0 } s ? s : "Wi-Fi" : "Not connected", said.Text, said.Warn);
    }

    static HomeTile Bluetooth(Readings r)
    {
        var b = Part(r["qs"], "bluetooth");
        HomeTile T(string value, string? text, bool warn = false) => Tile("bluetooth", "bluetooth", "Bluetooth", value, text, warn);
        return b.IsWaiting ? T("…", "Reading the radio") : !b.Ok ? T("Unavailable", b.Reason, true)
            : b.No("present") ? T("No radio", "This PC has no Bluetooth radio")
            : b.Yes("on") ? T("On", "Paired devices can connect") : T("Off", "Paired devices cannot connect");
    }

    static HomeTile Power(Reading b, Reading pm)
    {
        var said = Say.Battery(b);
        HomeTile T(string value, string? text, bool warn = false) => Tile("power", "power", "Power & battery", value, text, warn);
        if (b.IsWaiting) return T("…", "Reading the battery");
        if (!b.Ok) return T("Unavailable", b.Reason, true);
        var none = Say.NoBattery(b);
        var mode = pm.IsWaiting ? null : "Power mode: " + (pm.Ok ? Say.PowerMode(pm.Text("mode")) : pm.Reason);
        var rest = none ? null : LeadingPercent().Replace(said.Text, "");
        return T(none ? "Mains power" : b.Num("percent") is { } p ? Say.Percent(p) : "Unknown", string.Join(" · ", new[] { mode, rest }.OfType<string>()), !pm.Ok && !pm.IsWaiting);
    }

    static HomeTile Display(Readings r)
    {
        var (b, n) = (Part(r["qs"], "brightness"), Part(r["qs"], "nightlight"));
        HomeTile T(string value, string? text, bool warn = false) => Tile("display", "brightness", "Display", value, text, warn);
        if (b.IsWaiting) return T("…", "Reading the brightness");
        if (!b.Ok || b.No("present")) return T("No brightness control", b.Reason ?? (b.Text("reason") is { Length: > 0 } why ? why : "This display does not expose its brightness"), true);
        return T("Brightness " + Say.Percent(b.Num("level")), n.IsWaiting ? null : n.Ok ? "Night light " + (n.Yes("on") ? "on" : "off") : "Night light: " + n.Reason, !n.Ok && !n.IsWaiting);
    }

    static HomeTile Mantle(Reading m)
    {
        HomeTile T(string value, string? text, bool warn = false, string? tip = null) => Tile("mantle", "mantle", "Mantle", value, text, warn, tip);
        if (m.IsWaiting) return T("…", "Reading Mantle's features");
        if (!m.Ok) return T("Unavailable", "Mantle's features could not be read: " + m.Reason, true);
        var h = Health.Of(m);
        var value = $"{h.On} of {h.Total} features on";
        // it only counts: each one with its reason is a line of the card below
        return h.Bad.Count > 0 ? T(value, Say.Plural(h.Bad.Count, "feature needs a look", "features need a look"), true, string.Join("; ", h.Bad.Select(b => b.Label + ": " + PlainWords.Of(b.Reason))))
            : T(value, h.Resting.Count > 0 ? "Resting: " + string.Join(", ", h.Resting.Select(x => x.Label)) : "All healthy");
    }

    /// A line per feature that needs a look, and each reason said once: features with one cause stand under it.
    static IEnumerable<GroupDef> Attention(Readings r)
    {
        var h = Health.Of(r["mantle"]);
        var own = r["mantle"].List("problems").Select(p => p.Text("") ?? "").ToArray();
        var rows = own.Select((p, i) => (RowDef)new StatusRow("home.own-" + i, "Mantle Settings") { Show = _ => new Look { Reason = p } }).ToList();
        foreach (var g in h.Bad.GroupBy(b => b.Cause != null ? "k:" + b.Cause : "r:" + Say.Cap(b.Reason)).Select(g => g.ToArray()))
        {
            var b0 = g[0];
            if (g.Length == 1)
            {
                rows.Add(Line(b0, reason: b0.Cause == null ? b0.Reason : Named(b0) ? "Its keys are " + b0.Cause : $"Its keys ({b0.Keys}) are {b0.Cause}"));
                continue;
            }
            rows.Add(new NoteRow("home.why-" + GroupDef.Key(b0.Name), PlainWords.Of(b0.Cause != null ? "Their keys are " + b0.Cause : Say.Cap(b0.Reason))) { Tone = Tone.Warn });
            rows.AddRange(g.Select(b => Line(b, help: b.Cause != null && !Named(b) ? b.Keys : null)));
        }
        rows.AddRange(h.Resting.Select(b => Line(b, help: Say.Resting(b.Reason))));
        if (rows.Count > 0) yield return new GroupDef(h.Bad.Count + own.Length > 0 ? "Mantle needs a look" : "Mantle is resting", rows.ToArray());
    }

    /// The label already names its keys ("Search (Win+S)").
    static bool Named(Ailing b) => b.Label.Contains("Win+", StringComparison.Ordinal) || (b.Keys ?? "").Split(", ").Any(k => k.Length > 0 && b.Label.Contains(k, StringComparison.Ordinal));

    static ButtonRow Line(Ailing b, string? help = null, string? reason = null) => new("home.attn-" + GroupDef.Key(b.Name), b.Label)
    {
        Help = help, Text = "Show", Go = new Place("mantle", null, SettingsSearch.FeatureRow(b.Name)),
        Show = reason == null ? null : _ => new Look { Reason = Say.Cap(reason) },
    };
}
