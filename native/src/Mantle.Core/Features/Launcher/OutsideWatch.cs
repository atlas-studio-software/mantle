using System;

namespace Mantle.Core.Features.Launcher;

/// <summary>
/// While the launcher is up WITHOUT the keyboard, nothing tells it about a click elsewhere or Esc (they go to the app in
/// front), so the button and Esc state is read a few times a second (lib/surface-gate.js watchOutside). This is the decision:
/// a press already held when the watch starts is not new; Esc going down closes; a button going down outside the window
/// closes; one inside does not (the window gets the keyboard from it, and the caller stops the watch).
/// </summary>
public sealed class OutsideWatch(bool left, bool right, bool middle, bool esc)
{
    bool _l = left, _r = right, _m = middle, _e = esc;

    /// Null: nothing to do. Else why the launcher closes ("Esc", "a click outside").
    public string? Tick(bool left, bool right, bool middle, bool esc, bool inside)
    {
        bool pressed = (left && !_l) || (right && !_r) || (middle && !_m), escaped = esc && !_e;
        (_l, _r, _m, _e) = (left, right, middle, esc);
        if (escaped) return "Esc";
        return pressed && !inside ? "a click outside" : null;
    }
}

/// <summary>The Start button's press can close an open launcher (it loses the keyboard) before the click arrives: that click opens
/// nothing (lib/surface-gate.js). Both times are of one clock; the press and the close come in either order.</summary>
public static class SameClick
{
    public const int SlackMs = 250;
    public static bool Closed(long pressAt, long clickedAwayAt) => pressAt >= 0 && clickedAwayAt >= 0 && clickedAwayAt >= pressAt - SlackMs;
}

/// <summary>The background rebuild of the index (LAU-018): at most every 30 s, and a new search only when a source's count changed.</summary>
public sealed class IndexFreshen
{
    public const int EveryMs = 30_000, AfterMs = 250;
    long _last = long.MinValue / 2;

    public bool Due(long nowMs)
    {
        if (nowMs - _last < EveryMs) return false;
        _last = nowMs;
        return true;
    }

    /// The per-source counts as one text: two of them differ exactly when a source has more or fewer rows.
    public static string Counts(System.Collections.Generic.IEnumerable<LauncherIndex.IndexSource> sources)
    {
        var parts = new System.Collections.Generic.List<string>();
        foreach (var s in sources) parts.Add(s.Name + ":" + s.Count);
        return string.Join('|', parts);
    }
}
