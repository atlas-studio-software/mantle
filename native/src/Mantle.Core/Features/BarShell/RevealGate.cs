using System;
using Mantle.Core.Features.GameMode;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.BarShell;

/// <summary>The window in front, as the reveal check needs it. <see cref="Error"/>: it could not be read (the rest is empty).</summary>
public sealed record FrontWindow(int Pid, string Exe = "", string Title = "", bool Self = false, bool Fullscreen = false, string? Error = null)
{
    /// <summary>No app is in front, or only the desktop or the Windows taskbar.</summary>
    public static readonly FrontWindow None = new(0);
}

/// <summary>May the bottom edge reveal the bar now? <see cref="Reason"/>: why not, or what is worth saying while it still may.
/// <see cref="ByGame"/>: a game is why it may (or its hidden pointer why not).</summary>
public readonly record struct RevealVerdict(bool Blocked, string? Reason, bool ByGame = false);

/// <summary>
/// main.js foregroundBlocksReveal, changed for the native app: the bottom bar stays available while a game runs. The window in front
/// decides, in this order:
/// 1. a game (a known one, or one on the user's list), in a window or full screen: the edge brings the bar up over it (BAR-091,
///    BAR-092).
/// 2. any other full-screen window: never (BAR-091).
/// 3. it could not be read: the bar shows anyway, and the reason is said (BAR-093).
/// While a game is what allows it, a hidden pointer stops it: a game that steers with the mouse hides the pointer, and it can sit
/// on the edge unseen. Away from games the pointer is never asked about.
/// The answer about the window in front is kept for 600 ms, or until game mode says something new. Each new reason is logged once.
/// </summary>
public sealed class RevealGate
{
    public const int CacheMs = 600;

    readonly Func<GameNow> _games;
    readonly Func<FrontWindow> _front;
    readonly Action<string> _log;
    readonly Func<bool>? _pointerHidden;
    long _at = -CacheMs;
    bool _asked;
    RevealVerdict _last;
    GameNow? _with;
    string? _said;

    /// <param name="games">what game mode knows now (GameWatch.Now); any thread</param>
    /// <param name="front">reads the window in front; a throw counts as "could not be read"</param>
    /// <param name="pointerHidden">no pointer is on screen now; null or a throw counts as shown</param>
    public RevealGate(Func<GameNow> games, Func<FrontWindow> front, Action<string> log, Func<bool>? pointerHidden = null)
    {
        _games = games; _front = front; _log = log; _pointerHidden = pointerHidden;
    }

    public RevealVerdict Ask(long nowMs)
    {
        if (!_asked || nowMs - _at >= CacheMs || !ReferenceEquals(_games(), _with))
        {
            FrontWindow f;
            try { f = _front(); }
            catch (Exception e) { f = new FrontWindow(0, Error: PlatformWords.Why(e)); }
            _with = _games();   // after the read: what was said meanwhile counts
            _asked = true; _at = nowMs; _last = Judge(f, _with);
        }
        var v = !_last.Blocked && _last.ByGame && PointerHidden()
            ? new RevealVerdict(true, "the pointer is hidden, as games do while you play, so the edge does nothing", ByGame: true) : _last;
        Say(v.Reason);
        return v;
    }

    bool PointerHidden()
    {
        try { return _pointerHidden?.Invoke() == true; }
        catch (Exception) { return false; }
    }

    /// <summary>The rule on one reading of the window in front. <paramref name="games"/>: what game mode knows, or null.</summary>
    public static RevealVerdict Judge(FrontWindow f, GameNow? games = null)
    {
        games ??= GameNow.None;
        if (f.Error != null) return new(false, $"Mantle could not check for a fullscreen window ({f.Error}), so the bar reveals anyway", games.Front != null);
        if (f.Pid != 0 && !f.Self)
        {
            string exe = GameModePlan.BaseName(f.Exe);
            if (GameModePlan.DetectGame(new GameFg(f.Pid, f.Exe, f.Title), null).How == "known" || games.IsGame(f.Exe, f.Title))
                return new(false, $"{exe} is a game, so the edge brings the bar up over it", ByGame: true);
            if (f.Fullscreen)
            {
                string who = exe.Length > 0 ? exe : f.Title.Length > 0 ? f.Title : "an unnamed window";
                return new(true, $"{who} is fullscreen in front, so the bar stays hidden (it is not a known game)");
            }
        }
        return new(false, null);
    }

    /// <summary>
    /// sidecar/Foreground.cs Covers: does a window fill its monitor as a full-screen app does? A maximised window with a frame
    /// overhangs its monitor and is not full screen; Chromium's full screen (and a borderless game) can stay "zoomed" but has
    /// no caption and no sizing frame, so it is.
    /// </summary>
    public static bool Covers(bool zoomed, long style, BarBox window, BarBox monitor)
    {
        const long Caption = 0x00C00000, ThickFrame = 0x00040000;
        if (zoomed && (style & (Caption | ThickFrame)) != 0) return false;
        return window.Left <= monitor.Left && window.Top <= monitor.Top && window.Right >= monitor.Right && window.Bottom >= monitor.Bottom;
    }

    void Say(string? reason)
    {
        if (reason == _said) return;
        _said = reason;
        if (reason != null) _log("bar reveal check: " + reason);
    }
}
