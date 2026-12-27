using System;
using System.Diagnostics;

namespace Mantle.Core.Features.Unfold;

/// <summary>
/// One priority class up for Mantle while an unfold plays, and back after. Never above Above Normal (Normal in a test
/// run), never when something else already put it there, and never put back over somebody else's change.
/// </summary>
public sealed class PlayPriority
{
    readonly Func<ProcessPriorityClass> _get;
    readonly Action<ProcessPriorityClass> _set;
    readonly ProcessPriorityClass _cap;
    (ProcessPriorityClass Was, ProcessPriorityClass Set)? _raised;

    public PlayPriority(ProcessPriorityClass cap, Func<ProcessPriorityClass>? get = null, Action<ProcessPriorityClass>? set = null)
    {
        _cap = cap;
        _get = get ?? (static () => { using var p = Process.GetCurrentProcess(); return p.PriorityClass; });
        _set = set ?? (static c => { using var p = Process.GetCurrentProcess(); p.PriorityClass = c; });
    }

    static readonly ProcessPriorityClass[] Ladder =
        { ProcessPriorityClass.Idle, ProcessPriorityClass.BelowNormal, ProcessPriorityClass.Normal, ProcessPriorityClass.AboveNormal, ProcessPriorityClass.High, ProcessPriorityClass.RealTime };

    /// True: it went one up.
    public bool Raise()
    {
        if (_raised != null) return true;
        try
        {
            var was = _get();
            int at = Array.IndexOf(Ladder, was);
            if (at < 0 || at >= Array.IndexOf(Ladder, _cap)) return false;
            _set(Ladder[at + 1]);
            _raised = (was, Ladder[at + 1]);
            return true;
        }
        catch (Exception) { return false; }   // Windows said no: it plays at the priority it has
    }

    public void Restore()
    {
        if (_raised is not { } r) return;
        _raised = null;
        try { if (_get() == r.Set) _set(r.Was); } catch (Exception) { /* nothing left to put back it with */ }
    }
}

/// <summary>How late the host loop's own 10 ms timer comes while an unfold plays (nothing runs outside a play).</summary>
public sealed class LoopLag
{
    const int EveryMs = 10;
    readonly HostClock _clock;
    IDisposable? _next;
    long _due, _max;

    public LoopLag(HostClock clock) => _clock = clock;

    public void Start() { Stop(); _max = 0; Arm(); }

    void Arm()
    {
        _due = _clock.NowMs + EveryMs;
        _next = _clock.Later(TimeSpan.FromMilliseconds(EveryMs), () => { _max = Math.Max(_max, _clock.NowMs - _due); Arm(); });
    }

    /// The worst delay in ms, or null when it was not running.
    public long? Stop()
    {
        if (_next == null) return null;
        _next.Dispose(); _next = null;
        return _max;
    }
}
