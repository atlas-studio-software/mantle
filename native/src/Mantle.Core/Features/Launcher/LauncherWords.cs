using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Mantle.Core.Features.LauncherIndex;

namespace Mantle.Core.Features.Launcher;

/// <summary>A line of words, and the raw text behind it when the two differ (shown on hover).</summary>
public sealed record LauncherLine(string Text, string? Detail);

/// <summary>Everything the launcher says that is not a row (launcher.js render, renderFooter, renderHint, plain). No UI in here.</summary>
public static partial class LauncherWords
{
    public const string Getting = "Getting your apps ready…";
    public const string IndexFailed = "Your apps and settings could not be loaded. Files and the web can still be searched; close and reopen the launcher to try again.";
    /// Why an island wears its flat colour when that is a fault: "fallback: <why>" of its panel, but not the first moments
    /// before the still is read, and not a desktop that has no picture (Windows shows a plain colour).
    public static string? FrostFailed(string? panelState)
    {
        const string flat = "fallback: ";
        if (panelState == null || !panelState.StartsWith(flat, System.StringComparison.Ordinal)) return null;
        string why = panelState[flat.Length..];
        return why.EndsWith(" yet", System.StringComparison.Ordinal) || why == "no desktop still" || why.Contains("plain colour", System.StringComparison.Ordinal) ? null : why;
    }

    public const string NoPicture = "The see-through effect is off: Mantle could not picture the screen behind this window.";
    /// How long an unanswered open stays blank before it says so (LAU-072): most answers land well inside it.
    public const int GettingAfterMs = 150;

    static readonly Dictionary<string, string> Sources = new(StringComparer.Ordinal)
    {
        ["apps"] = "Your apps could not be listed, so only settings, files and the web can be searched.",
        ["commands"] = "Your PowerShell commands could not be read.",
        ["settings"] = "Settings pages could not be listed.",
        ["power"] = "Lock, Sleep and the other power options could not be listed.",
    };

    [GeneratedRegex(@"\b(the running sidecar|the sidecar|sidecar)\b", RegexOptions.IgnoreCase)] private static partial Regex HelperName();
    // Case matters: "(Edge)" and "(Edit)" are words, "(ENOENT)" is a code.
    [GeneratedRegex(@"\s*\((?:E[A-Z]{3,}|0x[0-9a-fA-F]{8}|code -?\d+)\)")] private static partial Regex Bracketed();
    [GeneratedRegex(@"\b(?:spawn\s+)?E(?:NOENT|ACCES|PERM|BUSY|EXIST|NOTDIR|ISDIR)\b:?\s*")] private static partial Regex Errno();
    [GeneratedRegex(@"\s*\b0x[0-9a-fA-F]{8}\b")] private static partial Regex Hresult();
    [GeneratedRegex(@"\s{2,}")] private static partial Regex Spaces();
    [GeneratedRegex(@"^\S*[.\\/:]\S")] private static partial Regex FileLike();

    /// The dots after "Searching your files", one more at each step and then none again.
    public static string Dots(int step) => new('.', step % 4);

    /// LAU-081: a reason as a person reads it. Mantle's own plumbing words and error codes go; the first letter is a capital
    /// unless the text starts with a file name ("wt.exe not found").
    public static string Plain(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var s = HelperName().Replace(text, "Mantle's helper");
        s = Bracketed().Replace(s, "");
        s = Errno().Replace(s, "");
        s = Hresult().Replace(s, "");
        s = Spaces().Replace(s, " ").Trim();
        if (s.Length == 0) return text.Trim();                              // nothing but a code: the code is all there is to say
        return FileLike().IsMatch(s) ? s : char.ToUpperInvariant(s[0]) + s[1..];
    }

    public static LauncherLine Line(string raw) { var p = Plain(raw); return new(p, p == raw ? null : raw); }

    /// The footer's problem lines, in order: the index, each bad source, the backdrop (LAU-078/079).
    /// The keyboard line comes first: it is what stops a person from typing.
    public static List<LauncherLine> Footer(string? indexError, IEnumerable<IndexSource> sources, string? noPicture, LauncherLine? helper = null, string? keyboard = null)
    {
        var lines = new List<LauncherLine>();
        if (keyboard != null) lines.Add(new(keyboard, null));
        if (!string.IsNullOrEmpty(indexError)) lines.Add(new(IndexFailed, indexError));
        foreach (var s in sources.Where(s => s.Status != "ok"))
            lines.Add(new(Sources.TryGetValue(s.Name, out var w) ? w : "Part of the search is unavailable right now.",
                (s.Name.Length > 0 ? s.Name : "?") + ": " + (string.IsNullOrEmpty(s.Reason) ? "no reason given" : s.Reason)));
        if (helper != null) lines.Add(helper);
        if (noPicture != null) lines.Add(new(NoPicture, noPicture));
        return lines;
    }

    /// Mantle's helper is not answering: the rows still work, with letter tiles (launcher.js applyState, LAU-080). Null when it is fine.
    public static LauncherLine? Helper(bool ok, bool starting, string? reason) => ok ? null : new(starting
        ? "Mantle is still starting: app icons appear in a moment."
        : "App icons are unavailable because Mantle's helper stopped; it restarts by itself. Apps still open.",
        string.IsNullOrEmpty(reason) ? "no reason given" : reason);

    /// The launcher is up without the keyboard (lib/surface-gate.js noKeyboardWords, LAU-022/023).
    public static string NoKeyboard(string? reason, bool watching)
    {
        string why = (string.IsNullOrWhiteSpace(reason) ? "Windows kept the keyboard on the app in front" : reason).TrimEnd('.', ' ');
        return "No keyboard: " + why + (watching ? ". Click here to type; click outside or press Esc to close." : ". Click here to type, or click here and press Esc to close.");
    }

    /// The line where the rows would be when there are none (LAU-073/074).
    public static string Empty(string? typed, bool searchMode, bool filesPending)
    {
        var t = (typed ?? "").Trim();
        if (t.Length == 0) return searchMode ? "Type to search apps, files, settings and the web." : "No apps to show yet. Type to search files, settings and the web.";
        return filesPending ? "Nothing matches ‘" + t + "’ yet. Searching your files…" : "Nothing matches ‘" + t + "’";
    }

    /// Above the web row when it is the only one (LAU-075).
    public static string OnlyWeb(string typed) => "No apps, settings or commands match ‘" + typed.Trim() + "’.";

    public static string Counts(bool answered, int rows) => !answered ? "Loading" : rows == 0 ? "No results" : rows == 1 ? "1 result" : rows + " results";

    public static string Placeholder(string mode) => mode switch
    {
        "search" => "Search apps, files, settings and the web",
        "run" => "Type a program, folder, document or website",
        "quick" => "Quick links: press a letter",
        _ => "Apps, files, settings, commands, or a URL",
    };

    public static string RowName(LauncherItem it) => it.Name.Length > 0 ? it.Name : "(unnamed)";

    /// The footer's keys for the selected row (LAU-061/062). An empty word = the key does nothing there and is left out.
    public static List<(string Key, string Word)> Hint(LauncherItem? item, bool armed, bool bad, int groups)
    {
        if (armed) return [("Enter", "Confirm"), ("Esc", "Cancel")];
        var keys = new List<(string, string)>();
        if (item != null)
        {
            string verb = item.Kind switch { "command" => "Run", "web" => "Search the web", "power" => item.Name, "calc" => bad ? "" : "Copy answer", _ => "Open" };
            if (verb.Length > 0) keys.Add(("Enter", verb));
            if (item.Kind == "file") keys.Add(("Ctrl+Enter", "Show in folder"));
        }
        if (groups > 1) keys.Add(("Tab", "Next group"));
        keys.Add(("Esc", "Close"));
        return keys;
    }

    /// What a failed action says under its row (LAU-085/090/092/094/100): the reason, or that none came back.
    public static string Failed(string kind, string name, string? reason, bool requestFailed = false)
    {
        var (request, silent) = kind switch
        {
            "power" => ("the " + name + " request failed: ", name + " did not happen, and no reason came back"),
            "file" => ("the open request failed: ", "it did not open, and no reason came back"),
            "calc" => ("the copy request failed: ", "nothing was copied, and no reason came back"),
            "web" => ("the web search request failed: ", "the search did not open, and no reason came back"),
            _ => ("the launch request failed: ", "it did not open, and no reason came back"),
        };
        return requestFailed ? request + (string.IsNullOrEmpty(reason) ? "no reason given" : reason) : string.IsNullOrEmpty(reason) ? silent : reason;
    }
}
