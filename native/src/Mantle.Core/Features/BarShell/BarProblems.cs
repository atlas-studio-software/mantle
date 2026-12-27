using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Platform;
using Mantle.Core.State;

namespace Mantle.Core.Features.BarShell;

/// <summary>One problem the bar says: ui/bar/bar.js chipData. Tone "warn" or "".</summary>
public sealed record Chip(string Key, string Label, string Reason, string Tone);

/// <summary>
/// The bar's problem list (ui/bar/bar.js fail / clearFail / chipData / renderChips), pure: what went wrong at run time, then
/// what the shell's own state says. The islands have no strip, so ONE pip on the "more" button stands in for every chip,
/// warn-coloured when any chip is a warning, and its tooltip says each one in words.
/// </summary>
public class ChipList
{
    readonly List<Chip> _failures = new();   // in the order they came, as the page's object keys
    string _sig = "";

    /// bar.js fail(): the reason in plain words; re-reporting the SAME failure is a no-op. True when the list changed.
    public bool Fail(string key, string label, string reason, string tone = "")
    {
        var c = new Chip(key, PlainWords.Plain(label), PlainWords.Cap(PlainWords.Plain(reason)), tone);
        int at = _failures.FindIndex(f => f.Key == key);
        if (at < 0) { _failures.Add(c); return true; }
        if (_failures[at] == c) return false;
        _failures[at] = c;
        return true;
    }

    public bool Clear(string key) => _failures.RemoveAll(f => f.Key == key) > 0;

    /// BAR-189: the bar stands still where it should tuck away, whoever noticed it.
    public const string StuckLabel = "Bar may not hide", StuckReason = "The bar may stay up instead of tucking away. Restarting Mantle usually fixes this";

    /// The tray strip's "unavailable" reason, or null: the More menu's "Tray icons not shown" line.
    public string? TrayUnavailable { get; set; }

    /// bar.js chipData(): failures first (a dead link to Mantle explains the others, so it reads first), then the shell state.
    public List<Chip> List(ShellState? s)
    {
        var o = _failures.OrderBy(c => c.Key == "bridge" ? 0 : 1).ToList();
        if (s == null) return o;
        if (s.Sidecar.Status != PlatformState.Ok)
            o.Add(s.Sidecar.Status == PlatformState.Starting
                ? new Chip("sidecar", "Starting up", "Mantle is still connecting to Windows; apps, sound and network fill in within a few seconds", "")
                : new Chip("sidecar", "Windows link lost", "Mantle cannot reach Windows right now, so apps, sound and network may not update. If it does not come back, restart Mantle from this menu", "warn"));
        if (TaskbarProblem.Showing(s))   // r19 item 6: not in the start-up gap (not started yet), not after the put-back
            o.Add(new Chip("taskbar", "Windows taskbar showing", PlainWords.Said(s.Taskbar.Reason, "Windows would not let Mantle hide its taskbar. Restarting Mantle usually fixes this"), ""));
        // not started yet is not known to be detached; a test run never attaches the layer on purpose, so it is no problem there
        if (!s.Desktop.Attached && s.Desktop.Reason != ShellState.NotStartedYet && s.Mode != ShellMode.Test)
            o.Add(new Chip("desktop", "Desktop not attached", PlainWords.Said(s.Desktop.Reason, "Mantle's desktop could not sit on the wallpaper, so desktop icons may not show. Restarting Mantle usually fixes this"), ""));
        if (!s.Hotkey.WinTap && !s.Hotkey.Resting && s.Mode != ShellMode.Test)   // resting for a game: Windows has the key on purpose
            o.Add(new Chip("hotkey", "Windows key not taken", "Tapping the Windows key opens Windows' Start, not Mantle's launcher. Restarting Mantle usually fixes this", ""));
        if (!string.IsNullOrEmpty(s.Bar.Reason) && !s.Bar.Ok && s.Bar.Reason != ShellState.NotStartedYet && _failures.All(f => f.Key != "bar"))
            o.Add(new Chip("bar", StuckLabel, PlainWords.Said(s.Bar.Reason, StuckReason), ""));
        // The tray piece's watch is the bar's own raise over the Windows taskbar (StatePieces.TaskbarWatch), not the tray icons:
        // Electron's chip compared it with false where it is 'on'/'off', so it never showed, and named the wrong thing.
        if (!s.Tray.Watch && s.Tray.WatchReason != ShellState.NotStartedYet && s.Mode != ShellMode.Test)
            o.Add(new Chip("taskbarwatch", "Bar may be covered", PlainWords.Said(s.Tray.WatchReason, "The Windows taskbar can come up over the bar. Restarting Mantle usually fixes this"), ""));
        return o;
    }

    /// renderChips(): (shown, warn, tooltip) for the "more" button's pip, or null when nothing changed since the last call.
    public (bool Shown, bool Warn, string Tip)? Pip(ShellState? s)
    {
        var l = List(s);
        string sig = string.Join("\u0001", l.Select(c => c.Tone + "|" + c.Label + "|" + c.Reason));
        if (sig == _sig) return null;
        _sig = sig;
        return (l.Count > 0, l.Any(c => c.Tone == "warn"), Tip(l));
    }

    /// The "more" button's tooltip: "More", or how many things need attention and each one in words.
    public static string Tip(IReadOnlyList<Chip> l) => l.Count == 0 ? "More"
        : "More — " + l.Count + (l.Count == 1 ? " thing needs" : " things need") + " attention:\n" + string.Join("\n", l.Select(c => c.Label + ": " + c.Reason));
}
