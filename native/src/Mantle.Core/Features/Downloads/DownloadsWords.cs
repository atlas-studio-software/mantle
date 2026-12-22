using System;
using System.Text.Json;

namespace Mantle.Core.Features.Downloads;

/// <summary>
/// What the Downloads button and shelf say, from the pushed state (ui/bar/downloads.js renderBtn, health and the
/// headings of paint). Pure, so every wording is unit tested; BarWindow.Downloads and DownloadsShelf draw it.
/// </summary>
public static class DownloadsWords
{
    public const string Reading = "Reading your Downloads folder…";
    public const string CutOff = "This panel may be cut off at the screen edge: Mantle could not make it taller";
    /// <summary>The list's tallest (DIP): 366, and 300 when a note or a detail stands under it (BAR-905).</summary>
    public const double ListTall = 366, ListShort = 300;

    /// <summary>The button: shown at all, muted (bad or resting), how many are new, its tooltip and its status word.</summary>
    public readonly record struct Button(bool Shown, bool Bad, bool Resting, int Fresh, string Tip, string Status);

    /// <summary>The state is one the folder could not be read in.</summary>
    public static bool Bad(JsonElement s) => s.ValueKind == JsonValueKind.Object
        && (s.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.False || Str(s, "state") is "missing" or "unreadable" or "unresolved" or "error");

    /// <summary>renderBtn(): hidden while the feature is off, muted while bad or resting, "N new" while something is.</summary>
    public static Button ButtonOf(JsonElement s)
    {
        bool has = s.ValueKind == JsonValueKind.Object;
        bool shown = !(has && s.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.False);
        bool bad = Bad(s), resting = Str(s, "state") is "resting" or "stopped";
        int fresh = !bad && !resting && has && s.TryGetProperty("newCount", out var nc) && nc.ValueKind == JsonValueKind.Number && nc.TryGetInt32(out var n) ? n : 0;
        string tip = !has ? "Downloads — reading…"
            : bad ? "Downloads unavailable — " + (Str(s, "reason") ?? "no reason was given")
            : resting ? "Downloads — " + (Str(s, "reason") ?? Str(s, "state"))
            : fresh > 0 ? $"Downloads — {fresh} new" : "Downloads";
        return new(shown, bad, resting, fresh, tip, !has ? "reading" : bad ? "off" : resting ? "resting" : fresh > 0 ? "new" : "ok");
    }

    /// <summary>The big line of a shelf that has no list to show.</summary>
    public static string Heading(string state) => state switch
    {
        "missing" => "Your Downloads folder is missing",
        "resting" => "Paused while you play",
        "reading" => "Not read yet",
        "unresolved" => "Downloads folder not found",
        "unreadable" => "Mantle cannot read your Downloads folder",
        _ => "Downloads unavailable",
    };

    public static double ListMax(string? note, string? detail) => !string.IsNullOrEmpty(note) || !string.IsNullOrEmpty(detail) ? ListShort : ListTall;

    static string? Str(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
