using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.QuickSettings;

/// <summary>The speaker's drawing and words (ui/bar/bar.js volumeSvg / volumeGlyph), on the bar and as the quick-settings
/// mute button. Pure.</summary>
public static class VolumeView
{
    public const string ClickLine = "\nClick: quick settings";
    public const string NoReason = "no reason given";
    /// main.js volumeStore: a reading that carries no level and does not say why.
    public const string NoLevel = "the volume reading came back without a level, and no reason";

    /// The sound waves for a level in percent: 0 at 0.5 % and below or muted, 1 to 33 %, 2 to 66 %, 3 above.
    public static int Waves(double? level, bool muted)
        => level is not double l || muted || l <= 0.5 ? 0 : l <= 33 ? 1 : l <= 66 ? 2 : 3;

    public static IReadOnlyList<GlyphPart> Glyph(double? level, bool muted) => Parts(Waves(level, muted), muted);

    public static IReadOnlyList<GlyphPart> Parts(int waves, bool muted)
    {
        var o = new List<GlyphPart> { new("M2.2 6.1h2.4L8.1 3.1v9.8L4.6 9.9H2.2z", true) };
        var arcs = new[] { "M10 6.2a2.6 2.6 0 0 1 0 3.6", "M11.8 4.9a5 5 0 0 1 0 6.2", "M13.6 3.6a7.4 7.4 0 0 1 0 8.8" };
        for (int i = 0; i < waves; i++) o.Add(new(arcs[i], false, 1.2));
        if (muted) o.Add(new("M10.2 5.6l4.6 4.8M14.8 5.6l-4.6 4.8", false, 1.3));
        return o;
    }

    /// The first line of the tooltip, which is also the button's name.
    public static string Words(double? level, bool muted, string? reason)
        => level is not double l ? "Volume unavailable — " + (string.IsNullOrWhiteSpace(reason) ? NoReason : reason!.Trim())
            : muted ? "Muted" : $"Volume {Math.Round(l, MidpointRounding.AwayFromZero)}%";

    public static string Tip(double? level, bool muted, string? reason) => Words(level, muted, reason) + ClickLine;

    /// volumeStore's shape for any volume part: {ok, level, muted, reason}; no level is a failure with a reason.
    public static JsonObject Reading(JsonObject part)
    {
        double? level = QsParts.Num(part["level"]);
        bool ok = !QsParts.IsFalse(part["ok"]) && level != null;
        return new JsonObject {
            ["ok"] = ok, ["level"] = level, ["muted"] = QsParts.IsTrue(part["muted"]),
            ["reason"] = ok ? null : QsParts.Str(part["reason"]) is { Length: > 0 } r ? r : NoLevel,
        };
    }

    /// The next target of one wheel step over the speaker: 2 % a notch, up is louder, held to 0-100 (bar.js volumeWheel).
    public const int WheelStep = 2;
    public static int Wheel(double from, bool up)
        => (int)Math.Clamp(Math.Round(from, MidpointRounding.AwayFromZero) + (up ? WheelStep : -WheelStep), 0, 100);
}
