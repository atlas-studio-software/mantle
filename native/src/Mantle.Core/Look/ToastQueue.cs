using System;
using System.Collections.Generic;
using Mantle.Core.Features.BarShell;
using Mantle.Core.Features.GameMode;

namespace Mantle.Core.Look;

/// <summary>
/// main.js lookToastShow's two callers (the shared look, the crash notice) on Mantle's one result pop-up: one message at a time, each
/// up for its whole time, and none over a game or a full-screen video: it waits and is shown after. A message nobody drew stays owed
/// to a pop-up that starts later. With no <c>later</c> (a small test) nothing waits.
/// </summary>
public sealed class ToastQueue
{
    /// How often a waiting message asks again whether the screen is free; how long a published one has to be drawn; the pause between two.
    public const int AskMs = 5000, DrawMs = 3000, GapMs = 1000;
    readonly object _lock = new();
    readonly Func<string?> _busy;
    readonly Action<LookToast> _publish;
    readonly Action<TimeSpan, Action>? _later;
    readonly Action<string> _log;
    readonly Queue<(LookToast Toast, Action? Else)> _q = new();
    (LookToast Toast, Action? Else)? _up;
    LookToast? _owed;
    bool _armed, _waits;

    /// <param name="busy">Why a message must wait now (no name in it: it goes into the log), or null.</param>
    /// <param name="later">Runs an action on the host thread after a time.</param>
    public ToastQueue(Func<string?> busy, Action<LookToast> publish, Action<TimeSpan, Action>? later, Action<string> log) { _busy = busy; _publish = publish; _later = later; _log = log; }

    /// Why nothing may be laid over the screen now: a game, or a window that fills its display (a video, a presentation).
    public static string? Busy(FrontWindow front, string? rest)
    {
        if (GameModePlan.RestIsGame(rest)) return "a game runs";
        if (front.Pid == 0 || front.Self || front.Error != null) return null;
        if (GameModePlan.DetectGame(new GameFg(front.Pid, front.Exe, front.Title), null).How == "known") return "a game is in front";
        return front.Fullscreen ? "a full-screen window is in front" : null;
    }

    /// <paramref name="otherwise"/>: what says it when the pop-up is not there to draw it. Host thread, as everything here but <see cref="Owed"/>.
    public void Say(LookToast t, Action? otherwise = null)
    {
        lock (_lock) { _q.Enqueue((t, otherwise)); if (_armed) return; }
        Step();
    }

    /// For a pop-up that starts now: the message still to be drawn, unless it must wait.
    public LookToast? Owed
    {
        get
        {
            LookToast? t;
            lock (_lock) {
                t = Open(_up?.Toast) ?? Open(_owed);
                if (t == null) foreach (var (q, _) in _q) if (Open(q) is { } o) { t = o; break; }
            }
            if (t == null || Why() == null) return t;
            lock (_lock) { if (ReferenceEquals(t, _owed)) { _owed = null; _q.Enqueue((t, null)); } }
            Arm(AskMs);   // the pop-up is there from now on: it is shown once the screen is free
            return null;
        }
    }

    static LookToast? Open(LookToast? t) => t is { Seen: false, Withdrawn: false } ? t : null;

    string? Why()
    {
        try { return _busy(); }
        catch (Exception e) { _log($"a pop-up could not ask whether a game or a full-screen window is in front ({e.GetType().Name}), so it does not wait"); return null; }
    }

    void Arm(int ms)
    {
        if (_later == null) return;
        lock (_lock) { if (_armed) return; _armed = true; }
        _later(TimeSpan.FromMilliseconds(ms), () => { lock (_lock) _armed = false; Step(); });
    }

    void Step()
    {
        (LookToast Toast, Action? Else)? up;
        lock (_lock) { up = _up; _up = null; }
        if (up is { } u)
        {
            if (Open(u.Toast) != null)
            {
                if (u.Else != null) { u.Toast.Seen = true; _log("the pop-up did not draw a message, so the tray icon says it"); u.Else(); }
                else lock (_lock) _owed = u.Toast;
            }
            else if (_later != null && u.Toast.Seen) { Arm(LookFallback.HoldMs - DrawMs + GapMs); return; }   // it has its whole time first
        }
        lock (_lock) { while (_q.Count > 0 && Open(_q.Peek().Toast) == null) _q.Dequeue(); if (_q.Count == 0) { _waits = false; return; } }
        if (_later != null && Why() is { } why)
        {
            if (!_waits) { _waits = true; _log($"a pop-up waits: {why}"); }
            Arm(AskMs);
            return;
        }
        LookToast t;
        lock (_lock) { _waits = false; _up = _q.Dequeue(); t = _up.Value.Toast; }
        _publish(t);
        Arm(DrawMs);
    }
}
