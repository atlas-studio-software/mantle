using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.QuickSettings;

/// <summary>What the battery button shows. <c>Show</c> false: this machine has no battery, so there is no button.
/// <c>Level</c> 0-1 or null; <c>Warn</c> null, "low" or "critical".</summary>
public sealed record BatteryShow(bool Show, string State, string Short, string Words, string Tip, string Footer,
    double? Level, bool Bolt, bool Plug, bool Saver, string? Warn, string? Reason)
{
    public bool Dead => State is "error" or "unknown" or "loading";
}

/// <summary>The battery readout's words and drawing, from the sidecar's <c>battery</c> reading (ui/bar/battery.js
/// describe / svg); the footer is <see cref="QsBattery.Describe"/>'s, so the bar and the panel say the same. Pure.</summary>
public static class BatteryView
{
    public const string RefusedLead = "battery.get was refused: ";

    public static BatteryShow Describe(JsonObject? r)
    {
        var (footer, head) = QsBattery.Describe(r);
        const string lead = "Battery status: ";
        string firstLine = head.Split('\n')[0];
        string words = firstLine.StartsWith(lead, StringComparison.Ordinal) ? firstLine[lead.Length..] : firstLine;
        if (r == null) return new(true, "loading", "—", words, head + VolumeView.ClickLine, footer, null, false, false, false, null, null);
        if (QsParts.IsFalse(r["ok"])) {
            string why = head.Contains('\n') ? head[(head.IndexOf('\n') + 1)..] : "";
            bool none = QsParts.IsFalse(r["present"]);   // a desktop whose sidecar died still has no battery
            return new(!none, none ? "none" : "error", "—", words, head + VolumeView.ClickLine, footer, null, false, false, false, null, why);
        }
        var f = QsBattery.Facts(r);
        if (f.Present == false) return new(false, "none", "—", words, head, footer, null, false, false, false, null, null);

        bool saver = QsParts.IsTrue(r["saver"]);
        string shortText = f.Percent is int p ? p + "%" : "—";
        double? level = f.Percent / 100.0;
        string reason = QsBattery.Plain(QsParts.Str(r["reason"]));
        if (f.Percent == null || f.Ac == null || f.Present == null) {
            string why = head.Contains('\n') ? head[(head.IndexOf('\n') + 1)..] : reason;
            return new(true, "unknown", shortText, words, firstLine + (saver ? "\nEnergy saver on" : "") + (why.Length > 0 ? "\n" + why : "") + VolumeView.ClickLine,
                footer, level, f.Ac == true && f.Charging == true, f.Ac == true && f.Charging != true, saver, null, why);
        }
        string tip = head + (saver ? "\nEnergy saver on" : "") + (reason.Length > 0 ? "\n" + reason : "") + VolumeView.ClickLine;
        string? warn = f.Ac == true ? null : f.Percent <= f.Critical ? "critical" : f.Percent <= f.Low ? "low" : null;
        string state = f.Ac != true ? "battery" : f.Charging == true ? "charging" : f.Percent == 100 && f.Charging == false ? "full" : "plugged";
        return new(true, state, shortText, words, tip, footer, level, state == "charging", state is "full" or "plugged", saver, warn, reason.Length > 0 ? reason : null);
    }

    public const string BoltPath = "M8.6 5.4L6.2 8.6h1.9l-.5 2.2 2.4-3H8.2z";
    public const string PlugPath = "M6.4 5.2H7.1V6.8H8.1V5.2H8.8V6.8H9.4V7.8A1 1 0 0 1 8.4 8.8H7.95V10.8H7.25V8.8H6.8A1 1 0 0 1 5.8 7.8V6.8H6.4Z";
    // the marks' outlines grown by 0.8 (battery.js strokes the mark 1.6 wide in its mask)
    static readonly (double X, double Y)[] BoltRoom = { (9.93, 2.3), (4.6, 9.4), (7.1, 9.4), (6.05, 14.02), (11.66, 7), (9.14, 7) };
    static readonly (double X, double Y)[] PlugRoom = { (5.6, 4.4), (9.6, 4.4), (10.2, 6), (10.2, 8), (9.6, 9.3), (8.75, 9.6), (8.75, 11.6), (6.45, 11.6), (6.45, 9.6), (5.6, 9.3), (5, 8), (5, 6) };

    /// The body, its tip, the level's fill with the mark cut out of it, and the mark. <paramref name="islands"/>: the
    /// approved look's body (a rounder, wider case with a drawn tip); else Electron's.
    public static IReadOnlyList<GlyphPart> Glyph(BatteryShow b, bool islands, string warnInk)
    {
        string? caseInk = b.Warn == "critical" ? warnInk : null, fillInk = b.Warn != null ? warnInk : null;
        var o = new List<GlyphPart>();
        double x, y, w, h;   // the room the fill runs in
        if (islands) {
            o.Add(new(BarGlyph.Rect(2, 5, 10.67, 6, 1.47), false, 1.2, 1, caseInk));
            o.Add(new("M14 7v2", false, 1.2, 1, caseInk));
            (x, y, w, h) = (3.6, 6.4, 7.47, 3.2);
        } else {
            o.Add(new(BarGlyph.Rect(1.2, 4.7, 11.6, 6.6, 2), false, 1.2, 1, caseInk));
            o.Add(new(BarGlyph.Rect(13.5, 6.7, 1.5, 2.6, .7), true, 0, 1, caseInk));
            (x, y, w, h) = (2.8, 6.3, 8.4, 3.4);
        }
        if (b.Level is double l && l > 0) {
            double fw = Math.Max(1.2, w * Math.Min(1, l));
            string d = BarGlyph.Rect(x, y, fw, h, 1);
            if (b.Bolt || b.Plug) {
                string hole = BarGlyph.Polygon(BarGlyph.Clip(b.Bolt ? BoltRoom : PlugRoom, x, y, x + fw, y + h));
                if (hole.Length > 0) d += " " + hole;
            }
            o.Add(new(d, true, 0, 1, fillInk));
        }
        if (b.Bolt) o.Add(new(BoltPath, true));
        else if (b.Plug) o.Add(new(PlugPath, true));
        return o;
    }
}
