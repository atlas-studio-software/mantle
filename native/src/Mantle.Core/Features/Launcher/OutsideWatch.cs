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

/// What a click on the Start button asks of the launcher.
public enum StartAsk { Open, Close, Nothing }

/// <summary>The launcher as the Start button must see it. The button's own press can close an open launcher (it loses the
/// keyboard) before the click arrives or just after it, and a command takes a moment to get there. So what a click asks for is
/// settled at the click: a plain toggle, run a moment later, opened again what the same click had just closed (a tap on a
/// touchpad is down and up at once).</summary>
public sealed class StartClick
{
    readonly object _gate = new();
    bool _up, _closing;
    long _awayAt = -1;

    public void Opened() { lock (_gate) _up = true; }

    /// clickedAway: it lost the keyboard or a click landed outside it. While a click's own close is on its way that is the same
    /// click, and it answers for no later one.
    public void Closed(bool clickedAway, long nowMs)
    {
        lock (_gate) { _up = false; if (clickedAway && !_closing) _awayAt = nowMs; }
    }

    /// pressAt: when the button went down, on the clock of Closed; -1 for the keyboard or a screen reader.
    public StartAsk Click(long pressAt)
    {
        lock (_gate) {
            if (_up && !_closing) { _closing = true; _awayAt = -1; return StartAsk.Close; }
            if (!SameClick.Closed(pressAt, _awayAt)) return StartAsk.Open;
            _awayAt = -1;                                                   // one close answers for one click
            return StartAsk.Nothing;
        }
    }

    /// The launcher has answered the close that Click asked for, with a yes or a no.
    public void CloseAnswered() { lock (_gate) _closing = false; }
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
