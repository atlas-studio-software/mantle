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

    /// <summary>The button: shown at all, bad, resting, how many are new, its tooltip and its status word.</summary>
    public readonly record struct Button(bool Shown, bool Bad, bool Resting, int Fresh, string Tip, string Status);

    /// <summary>The state is one the folder could not be read in.</summary>
    public static bool Bad(JsonElement s) => s.ValueKind == JsonValueKind.Object
        && (s.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.False || Str(s, "state") is "missing" or "unreadable" or "unresolved" or "error");

    /// <summary>The state carries no list to show: the folder could not be read, or the feature rests or is stopped (what it
    /// pushes as it goes says ok, and an open shelf must not read that as an empty folder).</summary>
    public static bool NoList(JsonElement s) => s.ValueKind == JsonValueKind.Object
        && (s.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.False || Str(s, "state") is "resting" or "stopped");

    /// <summary>The button is drawn muted: the folder cannot be read, or the feature was stopped. Changed for native only (the
    /// user, 2026-11-16): not while it rests for a game, since a press opens the panel then too; the open shelf says what it could not read.</summary>
    public static bool Muted(JsonElement s) => Bad(s) || Str(s, "state") == "stopped";

    /// <summary>renderBtn(): hidden while the feature is off, "N new" while something is.</summary>
    public static Button ButtonOf(JsonElement s)
    {
        bool has = s.ValueKind == JsonValueKind.Object;
        bool shown = !(has && s.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.False);
        bool bad = Bad(s), resting = Str(s, "state") is "resting" or "stopped";
        int fresh = !bad && !resting && has && s.TryGetProperty("newCount", out var nc) && nc.ValueKind == JsonValueKind.Number && nc.TryGetInt32(out var n) ? n : 0;
        string tip = !has ? "Downloads — reading…"
            : bad ? "Downloads unavailable — " + (Str(s, "reason") ?? "no reason was given")
            : resting && Str(s, "state") == "stopped" ? "Downloads — " + (Str(s, "reason") ?? Str(s, "state"))
            : fresh > 0 ? $"Downloads — {fresh} new" : "Downloads";
        return new(shown, bad, resting, fresh, tip, !has ? "reading" : bad ? "off" : resting ? "resting" : fresh > 0 ? "new" : "ok");
    }

    /// <summary>An open shelf reads the folder again: the folder changed, or the shelf still says "Paused while you play" (or
    /// "stopped") although the feature is awake again (the game ended, or a press woke it). Never while it rests.</summary>
    public static bool ReadsAgain(JsonElement view, JsonElement state)
    {
        if (Str(state, "state") is "resting" or "stopped") return false;
        if (state.ValueKind == JsonValueKind.Object && Str(view, "state") is "resting" or "stopped") return true;
        return Rev(state) is { } now && now != (Rev(view) ?? -1);
    }

    /// <summary>What an open shelf shows when its last read ends: the read's answer, or the rest that started while the folder
    /// was being read and still stands (nothing told, or anything but a rest: the answer).</summary>
    public static JsonElement AfterRead(JsonElement read, JsonElement restHeard) => Str(restHeard, "state") is "resting" or "stopped" ? restHeard : read;

    static int? Rev(JsonElement e) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("rev", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;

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
