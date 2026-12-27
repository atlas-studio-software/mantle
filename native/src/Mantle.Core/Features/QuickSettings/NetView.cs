using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.QuickSettings;

/// <summary>What the network button shows. <c>State</c> is Electron's data-state; <c>Bars</c> is 1-3 on Wi-Fi, else 0.</summary>
public sealed record NetShow(string Kind, string State, string Title, string Detail, string Tip, string Label, int Signal, int Bars)
{
    /// Dimmed: the reading failed or has not come yet.
    public bool Dead => State is "error" or "unknown";
}

/// <summary>The network readout's words and drawing, from the sidecar's <c>net</c> reading (ui/bar/net.js describe / svg). Pure.</summary>
public static class NetView
{
    public const string NoReason = "the network could not be read, and no reason was given";
    public const string RefusedLead = "net.get was refused: ";
    public const double DimOpacity = .45;

    public static NetShow Describe(JsonObject? r)
    {
        if (r == null) return Show("none", "unknown", "Network", "Not read yet", 0);
        if (QsParts.IsFalse(r["ok"])) return Show("none", "error", "Network state unknown", QsParts.Str(r["reason"]) is { Length: > 0 } why ? why : NoReason, 0);

        var w = r["wifi"] as JsonObject;
        string kind = QsParts.Str(r["kind"]) is "wifi" or "ethernet" or "other" ? QsParts.Str(r["kind"])! : "none";
        string adapter = QsParts.Str(r["adapter"]) ?? "";
        string ssid = QsParts.Str(w?["ssid"]) ?? "";
        string name = kind == "wifi" ? (ssid.Length > 0 ? ssid : "Wi-Fi")
            : kind == "ethernet" ? (adapter.Length > 0 ? adapter : "Ethernet")
            : adapter.Length > 0 ? adapter : "Network";
        string state = QsParts.Str(r["state"]) ?? "";
        double raw = QsParts.Num(w?["signal"]) ?? 0;
        int signal = kind == "wifi" && state != "wifi-off" && raw > 0 && QsParts.IsTrue(w?["connected"]) ? (int)Math.Round(raw, MidpointRounding.AwayFromZero) : 0;
        switch (state) {
            case "connected":
                bool unsure = !QsParts.IsTrue(r["internet"]) && !QsParts.IsFalse(r["internet"]) && QsParts.Str(r["reason"]) is { Length: > 0 };
                return Show(kind, state, name, unsure ? "Internet access unknown: " + QsParts.Str(r["reason"]) : "Internet access", signal);
            case "no-internet":
                return Show(kind, state, name, "No internet access", signal);
            case "wifi-off":
                return Show("wifi", state, "Not connected", "Wi-Fi is turned off", 0);
            case "disconnected":
                return Show("none", state, "Not connected",
                    !QsParts.IsFalse(w?["present"]) && QsParts.IsTrue(w?["on"]) ? "Wi-Fi is on but not connected to a network" : "No connections are available", 0);
            case "unknown" when QsParts.Str(r["reason"]) is { Length: > 0 } said:
                return Show("none", "error", "Network state unknown", said, 0);
            default:
                return Show("none", "error", "Network state unknown", $"the sidecar sent a state this bar does not know (\"{state}\")", 0);
        }
    }

    static NetShow Show(string kind, string state, string title, string detail, int signal)
        => new(kind, state, title, detail, $"{title}\n{detail}{(signal > 0 ? $" · signal {signal}%" : "")}{VolumeView.ClickLine}", $"{title}, {detail}",
            signal, kind == "wifi" ? Bars(signal) : 0);

    /// Three arcs: signal / 34, and at least the dot's first arc.
    public static int Bars(double signal) => signal <= 0 ? 1 : (int)Math.Clamp(Math.Ceiling(signal / 34), 1, 3);

    const string Slash = "M2.2 2.2l11.6 11.6";

    public static IReadOnlyList<GlyphPart> Glyph(NetShow n)
    {
        var o = new List<GlyphPart>();
        switch (n.State) {
            case "connected": Shape(o, n, false); break;
            case "no-internet": Shape(o, n, true); o.Add(Bang()); break;
            case "wifi-off": Wifi(o, 3, true); o.Add(new(Slash, false, 1.3)); break;
            case "disconnected": Globe(o, true); o.Add(new(Slash, false, 1.3)); break;
            default: Globe(o, true); break;
        }
        return o;
    }

    static void Shape(List<GlyphPart> o, NetShow n, bool dim)
    {
        if (n.Kind == "wifi") Wifi(o, n.Bars, dim);
        else if (n.Kind == "ethernet") {
            double op = dim ? DimOpacity : 1;
            o.Add(new(BarGlyph.Rect(2, 2.6, 12, 8.4, 1.3), false, 1.2, op));
            o.Add(new("M6 13.6h4M8 11v2.6", false, 1.2, op));
        } else Globe(o, dim);
    }

    static void Wifi(List<GlyphPart> o, int bars, bool dim)
    {
        var arcs = new[] { "M6.3 10.8a2.6 2.6 0 0 1 3.4 0", "M4 8.2a6 6 0 0 1 8 0", "M1.6 5.6a9.5 9.5 0 0 1 12.8 0" };
        for (int i = 0; i < arcs.Length; i++) o.Add(new(arcs[i], false, 1.3, i < bars ? (dim ? DimOpacity : 1) : dim ? .2 : .28));
        o.Add(new(BarGlyph.Circle(8, 13.2, 1), true, 0, dim ? DimOpacity : 1));
    }

    static void Globe(List<GlyphPart> o, bool dim)
    {
        double op = dim ? DimOpacity : 1;
        o.Add(new(BarGlyph.Circle(8, 8, 5.6), false, 1.2, op));
        o.Add(new("M2.6 8h10.8M8 2.4c-1.8 1.9-1.8 9.3 0 11.2M8 2.4c1.8 1.9 1.8 9.3 0 11.2", false, 1.1, op));
    }

    /// The "!" disc: one even-odd path, so the mark is a hole and not a second colour.
    static GlyphPart Bang() => new(BarGlyph.Circle(12.6, 12.5, 3.2) + " " + BarGlyph.Rect(11.95, 10.05, 1.3, 3.2, .65) + " " + BarGlyph.Circle(12.6, 14.2, .7), true);
}
