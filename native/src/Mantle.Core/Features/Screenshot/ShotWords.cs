using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Mantle.Core.Features.Ocr;

namespace Mantle.Core.Features.Screenshot;

/// <summary>Windows' own shell UI in front of the overlay. Exe null = the process could not be named.</summary>
public sealed record ShotShellHost(string? Exe, string What, bool Snip);

/// <summary>Where a screenshot is saved. Dir null = <see cref="Why"/> says why not; otherwise it says which folder it is (never a path).</summary>
public sealed record ShotSaveDir(string? Dir, string Why);

/// <summary>What a second press during a capture does: raise the open one, or cancel it and start over.</summary>
public sealed record ShotSecondPress(bool Raise, string Why);

/// <summary>Every rule and every sentence of the screenshot feature that needs no state (screenshot.js's pure functions).</summary>
public static class ShotWords
{
    public const int ReadyMs = 2500, EarlyBlurMs = 1500, HardMs = 60_000, FallbacksBeforeDown = 2, OwnSnipMs = 20_000, LateKeyMs = 5000;
    public const string FallbackUri = "ms-screenclip:";
    static readonly int[] Retake = [30_000, 120_000, 600_000];

    public const string NoSurface = "the capture overlay is not up yet, so Win+Shift+S and PrintScreen are Windows' own until it is";
    public const string GrabMissing = "the sidecar has no shot.grab command (an older build): rebuild it with npm run build:sidecar";
    public const string CopyMissing = "the sidecar has no shot.copy command (an older build): rebuild it with npm run build:sidecar";
    public const string VerbsMissing = "the sidecar has no shot.* commands (an older build): rebuild it with npm run build:sidecar";
    public const string NotOpen = "that capture is no longer open";
    public const string Empty = "the selection is empty";
    public const string NotOnCard = "that screenshot is no longer on the card";
    public const string NothingSaved = "nothing was saved";
    public const string FrameGone = "the picture is no longer kept: take the screenshot again";
    /// <summary>A picture came, but it cannot be shown. The reason is one of <see cref="ShotScreens"/>' (never a path), or null.</summary>
    public static string Unusable(string? why) =>
        "Mantle could not show the picture of this screen" + (why == null ? "" : $" ({why})") + ". Press Esc and take the screenshot again.";

    public const string NoPicture = "Windows did not give Mantle a picture of this screen, so it cannot be captured here. Use another screen, or press Esc.";
    public const string NoScreens = "Mantle could not match your screens to the capture: take it again";
    public const string NotDrawn = "no overlay page drew its frozen frame within 2500 ms";
    /// <summary>The same on the card, for a person.</summary>
    public const string TooSlow = "Mantle did not draw the picture of your screen in time: take it again";
    public const string NotSelected = "nothing was selected within 60 s";
    public const string Backstop = "backstop: the card never said it was dismissed";

    static string F(double v) => v.ToString("0", CultureInfo.InvariantCulture);
    static string F1(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);

    public static string Cap(string? s) => string.IsNullOrEmpty(s) ? "" : char.ToUpperInvariant(s[0]) + s[1..];

    public static bool IsMode(string? m) => m is Shot.Rect or Shot.Window or Shot.Full or Shot.Text;
    /// <summary>Copy text is never where the next capture starts (SHOT-306).</summary>
    public static bool Remembered(string? m) => m is Shot.Rect or Shot.Window or Shot.Full;

    /// <summary>The wait before taking the keys back, by how many times they were taken back already.</summary>
    public static int RetakeDelay(int retakes) => Retake[Math.Clamp(retakes, 0, Retake.Length - 1)];

    /// <summary>Losing the keyboard this long after coming up: a window grabbed it back (fallback), or the user moved on.</summary>
    public static bool BlurIsFallback(double sinceMs) => sinceMs < EarlyBlurMs;

    public static string Span(double ms) => ms >= 60_000 ? $"{F(Math.Round(ms / 60_000, MidpointRounding.AwayFromZero))} min" : $"{F(Math.Round(ms / 1000, MidpointRounding.AwayFromZero))} s";

    public static string ClockAt(DateTime local) => local.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    /// <param name="baseWhy">Why the overlay is given up on.</param>
    /// <param name="retakes">How often the keys were taken back already.</param>
    public static string Down(string baseWhy, int retakes, DateTime takeBackAt, double delayMs) =>
        $"{baseWhy}, so Win+Shift+S and PrintScreen are Windows' own for now. Mantle takes them back by itself at {ClockAt(takeBackAt)} "
        + $"(in {Span(delayMs)}, try {retakes + 1}); the next press then proves the overlay can come forward. Turning the switch off and on takes them back now";

    public static string OnTrial(string baseWhy, int tries) =>
        $"Win+Shift+S and PrintScreen were taken back from Windows by themselves (try {tries}) after: {baseWhy}; the next press proves the overlay can come forward";

    public static string TookBack(double afterMs, int tries, double nextMs) =>
        $"took Win+Shift+S and PrintScreen back from Windows by itself, {Span(afterMs)} after they went back (try {tries}): the next press proves the overlay "
        + $"can come forward; if it cannot, they go back to Windows at once and Mantle tries again in {Span(nextMs)}";

    /// <summary>Is the window in front Windows' own shell UI? Its exe name (or path) and window class; null = an ordinary window.</summary>
    public static ShotShellHost? ShellHost(string? exe, string? cls)
    {
        var e = string.IsNullOrEmpty(exe) ? "" : exe[(exe.LastIndexOfAny(['\\', '/']) + 1)..].ToLowerInvariant();
        string? what = e switch
        {
            "screenclippinghost.exe" => "Windows' own Snipping overlay",
            "startmenuexperiencehost.exe" => "Start",
            "searchhost.exe" or "searchapp.exe" or "searchui.exe" => "Windows Search",
            "shellexperiencehost.exe" => "the notification centre",
            "shellhost.exe" => "Quick settings",
            "textinputhost.exe" => "the touch keyboard / emoji panel",
            "lockapp.exe" => "the lock screen",
            "explorer.exe" when cls == "XamlExplorerHostIslandWindow" => "Task view / Alt+Tab",
            "explorer.exe" when cls == "MultitaskingViewFrame" => "Task view",
            _ => null,
        };
        if (what != null) return new ShotShellHost(e, what, e == "screenclippinghost.exe");
        return e.Length == 0 && cls == "Windows.UI.Core.CoreWindow"
            ? new ShotShellHost(null, "a Windows shell window (Start, Search, the notification centre or Windows' snip; its process could not be named)", false)
            : null;
    }

    /// <summary>Why Windows' own snip is in front (the log's line; it carries no title and no path).</summary>
    public static string Snip((int Seq, double AgoMs)? own, (string Words, double AgoMs)? late)
    {
        const string up = "Windows' own Snipping overlay is in front: ";
        if (late is { } l && l.AgoMs <= LateKeyMs) return $"{up}the press reached Windows too ({l.Words})";
        if (own is { } o && o.AgoMs <= OwnSnipMs)
            return $"{up}the one Mantle opened {F1(o.AgoMs / 1000)} s earlier, when capture #{o.Seq}'s overlay could not come forward, came up late over this capture";
        return $"{up}the press reached Windows too (a key leaked past Mantle's keyboard hook), so Windows opened its own snip for it";
    }

    /// <summary>The one plain card line when Mantle's overlay stepped aside.</summary>
    public static (string Title, string Note) Fallback(ShotShellHost? host, bool snipUp) =>
        snipUp ? ("Windows' Snipping Tool is open", "It was already in front, so Mantle's capture stepped aside")
               : ("Windows' Snipping Tool opened instead", $"{StayedInFront(host)}");

    public static string StayedInFront(ShotShellHost? host) =>
        $"{(host == null ? "Another window" : host.Exe == null ? "A Windows panel" : Cap(host.What))} stayed in front of Mantle's capture";

    public static string NothingOpened(ShotShellHost? host) =>
        $"{StayedInFront(host)}, and Windows' Snipping Tool did not open either: press Win+Shift+S again";

    /// <param name="shown">The overlay is on screen.</param>
    /// <param name="verified">It was once measured in front.</param>
    /// <param name="inFront">Is it in front now; null = it could not be measured.</param>
    public static ShotSecondPress SecondPress(int seq, bool shown, bool verified, bool? inFront, string? why, double sinceMs)
    {
        if (!shown) return new(false, $"capture #{seq} had not come on screen yet ({F(sinceMs)} ms)");
        if (verified && inFront == true) return new(true, $"capture #{seq} is open and verified in front");
        return new(false, $"capture #{seq} was open but not in front ({(verified ? "verified earlier, now: " : "")}{(string.IsNullOrEmpty(why) ? "it could not be measured" : why)})");
    }

    /// <summary>Which window gets the keyboard when the overlay goes. A window that closed, or that nobody can see any more (a
    /// pop-up the capture itself put away, a window on another desktop), would take it and keep it where no key does
    /// anything: then nobody is handed it, and Windows gives it to the next window by itself once the overlay is hidden.
    /// Why = null when it is handed back, or when no window had it.</summary>
    public static (long Hwnd, string? Why) GiveBack(long prev, bool exists, bool visible, bool cloaked) =>
        prev == 0 ? (0, null) : !exists ? (0, "the window that had it is closed") : !visible || cloaked ? (0, "the window that had it is not on the screen any more") : (prev, null);

    static bool Under(string dir, string root)
    {
        var d = Path.GetFullPath(dir).TrimEnd('\\', '/');
        var r = Path.GetFullPath(root).TrimEnd('\\', '/');
        return d.Equals(r, StringComparison.OrdinalIgnoreCase) || d.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The save folder: --test under %TEMP% only, then the setting, then Windows' Screenshots folder.</summary>
    /// <param name="folderReason">Null = Windows' known folder; else why it is Pictures\Screenshots instead.</param>
    public static ShotSaveDir SaveDir(bool test, string? testDir, string? setting, string? folder, bool knownFolder, string? folderReason, string tmp)
    {
        if (test)
        {
            var d = string.IsNullOrEmpty(testDir) ? Path.Combine(tmp, "mantle-shot-test-out") : testDir;
            return Under(d, tmp) ? new(d, "test mode") : new(null, $"test mode only saves under {tmp}, not {d}");
        }
        if (!string.IsNullOrEmpty(setting)) return new(setting, "the saveDir setting");
        if (string.IsNullOrEmpty(folder)) return new(null, "the Screenshots folder is not known yet");
        return new(folder, knownFolder ? "Windows' Screenshots folder" : $@"Pictures\Screenshots ({(string.IsNullOrEmpty(folderReason) ? "no known folder" : folderReason)})");
    }

    /// <summary>The frozen screens, for the log: sizes and scales only.</summary>
    public static string Froze(IReadOnlyList<ShotGrabMonitor> monitors)
    {
        var ok = monitors.Where(m => m.File != null).Select(m => $"{m.Rect.W}x{m.Rect.H}@{m.Scale.ToString("0.##", CultureInfo.InvariantCulture)}").ToList();
        return ok.Count == 0 ? "nothing" : string.Join(" + ", ok);
    }

    /// <summary>THE timing line, one per capture that came up: every number is ms after the chord unless it says otherwise.</summary>
    public static string Timing(int seq, string chord, string froze, int windows, double grab, double blt, double write,
        double framed, double ready, string how, double? shown, double? painted) =>
        $"#{seq} {chord}: froze {froze} ({windows} windows) - grab {F(grab)} ms (BitBlt {F1(blt)}, BMP {F1(write)}), "
        + $"to the overlay {F(framed)} ms, pictures ready {F(ready)} ms ({how}), "
        + (shown is { } s ? $"in front {F(s)} ms after the chord" : "not verified in front")
        + (painted is { } p ? $" (the overlay took {F(p)} ms to come up)" : "");

    static string Kb(long bytes) => F(Math.Round(bytes / 1024.0, MidpointRounding.AwayFromZero));

    public static string SavedPart(ShotSaved s, string where) => $"saved {s.W}x{s.H} ({Kb(s.Bytes)} KB, encode {F(s.EncodeMs)} ms) to {where}";
}
