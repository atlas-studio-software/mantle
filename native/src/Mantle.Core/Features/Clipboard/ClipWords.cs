using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.Clipboard;

/// <summary>A standing caveat under the filter box. <paramref name="Info"/>: no warning mark, softer ink.</summary>
public sealed record ClipBanner(string Text, bool Info = false);

/// <summary>The clipboard panel's words (ui/clipboard/clipboard.js): the count, the banner, the empty state, the row's
/// parts, the footer keys and the notices. Pure, so each line is tested without a window.</summary>
public static class ClipWords
{
    public const string PanelName = "Clipboard history", ListName = "Clipboard items", FilterName = "Filter the clipboard history";
    public const string SwitchedOff = "Clipboard history is switched off in the Mantle tray menu.";
    public const string Observing = "Test mode: new copies are counted, not kept.";
    public const string Elevated = "The window you came from runs as administrator. Windows does not let Mantle type into it: choose an item, then press Ctrl+V.";
    public const string Blank = "Only spaces or line breaks";
    public const string DidNotWork = "That did not work", NoAnswer = "Mantle did not answer; try again";
    public const string NoThumb = "This picture's preview could not be drawn";
    public const string UnpinTip = "Unpin (P)", DeleteTip = "Delete (Del)";

    /// <paramref name="saved"/>: native has a pins file (<see cref="ClipHost.PinsFor"/>); without one a pin lasts for this run.
    public static string PinTip(bool saved) => saved ? "Pin: keep it after Clear all and restarts (P)" : "Pin: keep it after Clear all, until Mantle closes (P)";
    public const string ClearTip = "Remove every item that is not pinned", ClearNone = "Nothing to clear: pinned items stay";
    public const int FilesShown = 3;
    static readonly Regex Extension = new(@"\.[A-Za-z0-9]{1,6}$", RegexOptions.CultureInvariant);

    /// "3 items", "1 item, 1 pinned"; nothing for an empty history (the panel says that in words)
    public static string Count(int items, int pinned) => items == 0 ? "" :
        items.ToString(CultureInfo.InvariantCulture) + (items == 1 ? " item" : " items") + (pinned > 0 ? ", " + pinned.ToString(CultureInfo.InvariantCulture) + " pinned" : "");

    /// Why the last copy is not in the list; null = a reason this build does not know (say nothing rather than guess).
    public static string? Skip(string? reason) => reason switch {
        "private" => "the app that copied it marked it private (password managers do), so Mantle never keeps it",
        "busy" => "another app was holding the clipboard when it changed",
        "tooLarge" => "it is larger than the 4 MB an item can be",
        "unreadableImage" => "its picture could not be read",
        "unsupported" => "it holds no text, picture or files that Mantle can keep",
        "error" => "it could not be read",
        _ => null,
    };

    /// <summary>The one caveat worth the space, the most serious first; null = none. <paramref name="list"/> is clip.list's
    /// answer, <paramref name="arm"/> clip.arm's (or its {error}).</summary>
    public static ClipBanner? Banner(JsonElement? list, JsonElement? arm)
    {
        string mode = Str(list, "mode") ?? "";
        if (mode == "off" && Str(list, "error") is { } err) return new("Not recording new copies: " + Stop(err));
        if (mode == "off" && True(list, "stopped")) return new(SwitchedOff);
        if (mode == "observe") return new(Observing, true);
        if (Str(list, "pinsError") is { } pins) return new("Pinned items: " + Stop(pins));
        if (True(arm, "elevated") && !True(arm, "selfElevated")) return new(Elevated);
        if (Str(arm, "error") is { } armError) return new(Stop(armError));
        if (LastSkip(list) is { } why && Skip(why) is { } words) return new("Your last copy is not here: " + words + ".", why == "private");
        return null;
    }

    static string? LastSkip(JsonElement? list)
    {
        if (list is not { ValueKind: JsonValueKind.Object } l || !l.TryGetProperty("stats", out var st) || st.ValueKind != JsonValueKind.Object) return null;
        if (!st.TryGetProperty("recent", out var rec) || rec.ValueKind != JsonValueKind.Array || rec.GetArrayLength() == 0) return null;
        JsonElement last = rec[0];
        return Str(last, "result") == "skipped" ? Str(last, "reason") : null;
    }

    /// How a failed read starts in the log and in a notice; the empty state has it as its title and shows only the reason.
    public const string UnreadPrefix = "the clipboard history could not be read: ";

    /// The list's place when there is nothing in it: a title and a line. <paramref name="saved"/> as in <see cref="PinTip"/>.
    public static (string Title, string Line) Empty(string? query, string? loadError, bool saved) =>
        !string.IsNullOrEmpty(loadError) ? ("The clipboard history could not be read", Sentence(loadError.StartsWith(UnreadPrefix, StringComparison.Ordinal) ? loadError[UnreadPrefix.Length..] : loadError)) :
        !string.IsNullOrEmpty(query) ? ($"Nothing matches “{query}”", "Backspace edits the filter.") :
        ("Nothing copied yet", "Copy text, a picture or files and it shows up here. Mantle keeps this history in memory only" + (saved ? "; pinned items are saved, encrypted." : ", and pinned items are kept only until Mantle closes this time."));

    public static bool LooksLikeFolder(ClipFile f) => f.Dir || !Extension.IsMatch(f.Name);

    /// "+ 4 more", or null when every file is on the row.
    public static string? MoreFiles(ClipItem it)
    {
        int left = Math.Max(it.FileCount, it.Files.Count) - Math.Min(FilesShown, it.Files.Count);
        return left > 0 ? "+ " + left.ToString(CultureInfo.InvariantCulture) + " more" : null;
    }

    public static string Picture(ClipItem it) => $"Picture, {it.W.ToString(CultureInfo.InvariantCulture)} by {it.H.ToString(CultureInfo.InvariantCulture)}";

    /// The footer's keys. P is a letter while the filter has the typing, so the pin key is Ctrl+P there.
    public static IReadOnlyList<(string Key, string Verb)> Foot(string? query, bool armed) => new[] {
        ("↑↓", "Choose"), ("Enter", "Paste"), (string.IsNullOrEmpty(query) && !armed ? "P" : "Ctrl+P", "Pin"), ("Del", "Delete"), ("Esc", "Close"),
    };

    /// lib/surface-gate.js noKeyboardWords
    public static string NoKeyboard(string? reason) =>
        (string.IsNullOrWhiteSpace(reason) ? "Windows kept the keyboard on the app in front" : reason.TrimEnd('.', ' ')) + ". Click here to type; click outside or press Esc to close.";

    /// A picture's bytes from its data URI ("data:image/jpeg;base64,..."); null = not one.
    public static byte[]? Thumb(string? uri)
    {
        if (uri == null || !uri.StartsWith("data:image/", StringComparison.Ordinal)) return null;
        int at = uri.IndexOf(";base64,", StringComparison.Ordinal);
        if (at < 0) return null;
        try { byte[] b = Convert.FromBase64String(uri[(at + 8)..]); return b.Length > 0 ? b : null; } catch (FormatException) { return null; }
    }

    /// A reason as a sentence of its own: a capital first, one full stop.
    public static string Sentence(string s) => s.Length == 0 ? s : Stop(char.ToUpperInvariant(s[0]) + s[1..]);
    static string Stop(string s) => s.TrimEnd('.', ' ') + ".";

    static string? Str(JsonElement? o, string k) =>
        o is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
    static bool True(JsonElement? o, string k) => o is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
}
