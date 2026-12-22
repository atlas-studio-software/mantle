using System;
using Mantle.Core.Features.GameMode;

namespace Mantle.Core.Features.BarShell;

/// <summary>The window in front, as the reveal check needs it. <see cref="Error"/>: it could not be read (the rest is empty).</summary>
public sealed record FrontWindow(int Pid, string Exe = "", string Title = "", bool Self = false, bool Fullscreen = false, string? Error = null)
{
    /// <summary>No app is in front, or only the desktop or the Windows taskbar.</summary>
    public static readonly FrontWindow None = new(0);
}

/// <summary>May the bottom edge reveal the bar now? <see cref="Reason"/>: why not, or what went wrong while it still may.</summary>
public readonly record struct RevealVerdict(bool Blocked, string? Reason);

/// <summary>
/// main.js foregroundBlocksReveal + gameQuiet: the bar must not paint over a game. In this order:
/// 1. Mantle rests for a game: never, whatever the window in front says (BAR-091, BAR-094). Asked before the cached answer
///    and again after the check, so a game that starts meanwhile still wins (BAR-093).
/// 2. a full-screen window in front (BAR-091).
/// 3. a known game in front, windowed or maximised too (BAR-092): it may be on its way to full screen.
/// 4. the window in front could not be read: the bar shows anyway, and the reason is said (BAR-093).
/// The answer about the window in front is kept for 600 ms. Each new reason is logged once.
/// </summary>
public sealed class RevealGate
{
    public const int CacheMs = 600;

    readonly Func<string?> _resting;
    readonly Func<FrontWindow> _front;
    readonly Action<string> _log;
    long _at = -CacheMs;
    bool _asked;
    RevealVerdict _last;
    string? _said;

    /// <param name="resting">why Mantle rests now, or null (RestCoordinator.RestingWhy)</param>
    /// <param name="front">reads the window in front; a throw counts as "could not be read"</param>
    public RevealGate(Func<string?> resting, Func<FrontWindow> front, Action<string> log)
    {
        _resting = resting; _front = front; _log = log;
    }

    /// <summary>The game Mantle rests for ("&lt;game&gt; runs"), or null. Game mode on by hand with no game is not one.</summary>
    public string? GameQuiet()
    {
        string? why = _resting();
        return GameModePlan.RestIsGame(why) ? why : null;
    }

    public RevealVerdict Ask(long nowMs)
    {
        if (GameQuiet() is { } game) return Quiet(game);
        if (_asked && nowMs - _at < CacheMs) return _last;
        FrontWindow f;
        try { f = _front(); }
        catch (Exception e) { f = new FrontWindow(0, Error: e.Message); }
        _asked = true; _at = nowMs; _last = Judge(f);
        if (GameQuiet() is { } late) return Quiet(late);
        Say(_last.Reason);
        return _last;
    }

    /// <summary>The rule on one reading of the window in front.</summary>
    public static RevealVerdict Judge(FrontWindow f)
    {
        if (f.Error != null) return new(false, $"Mantle could not check for a fullscreen window ({f.Error}), so the bar reveals anyway");
        if (f.Pid == 0 || f.Self) return new(false, null);
        string exe = GameModePlan.BaseName(f.Exe);
        if (f.Fullscreen) {
            string who = exe.Length > 0 ? exe : f.Title.Length > 0 ? f.Title : "an unnamed window";
            return new(true, $"{who} is fullscreen in front, so the bar stays hidden (it must not paint over a game)");
        }
        if (GameModePlan.DetectGame(new GameFg(f.Pid, f.Exe, f.Title), null).How == "known")
            return new(true, $"{exe} (a known game) is in front, so the bar stays hidden even though it is not full screen");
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

    RevealVerdict Quiet(string game)
    {
        var v = new RevealVerdict(true, $"Mantle is resting while {game}, so the edge does not reveal the bar (it must not paint over a game)");
        Say(v.Reason);
        return v;
    }

    void Say(string? reason)
    {
        if (reason == _said) return;
        _said = reason;
        if (reason != null) _log("bar reveal check: " + reason);
    }
}
