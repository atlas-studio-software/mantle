using System;
using System.Collections.Generic;
using Microsoft.UI.Dispatching;

namespace Mantle.App;

/// <summary>
/// Work done once, after a wait. A DispatcherQueueTimer that only a local variable knows can be collected before it fires:
/// its work then never runs and nothing says so. This one is held from its start until it has fired or was disposed, so a
/// caller may drop the answer. Core's HeldTimerScanTests holds the rule for every timer in the app. UI thread only.
/// </summary>
internal sealed partial class HeldTimer : IDisposable
{
    static readonly HashSet<HeldTimer> s_waiting = new();

    DispatcherQueueTimer? _t;   // null = fired or disposed; let go of, so the timer and its own handler do not keep each other
    Action? _then;

    HeldTimer(DispatcherQueue q, TimeSpan wait, Action then)
    {
        _then = then;
        _t = q.CreateTimer();
        _t.Interval = wait;
        _t.IsRepeating = false;
        _t.Tick += (_, _) => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; Fire(); };
    }

    /// <summary>Runs <paramref name="then"/> once after <paramref name="wait"/>, unless the answer is disposed first.</summary>
    public static IDisposable Once(DispatcherQueue q, TimeSpan wait, Action then)
    {
        var h = new HeldTimer(q, wait, then);
        s_waiting.Add(h);
        h._t!.Start();
        return h;
    }

    void Fire()
    {
        var then = _then;
        Dispose();       // before the work: work that throws leaves nothing held
        then?.Invoke();  // null = disposed while the tick was on its way
    }

    /// <summary>Not needed any more. Twice, or after it fired, does nothing.</summary>
    public void Dispose()
    {
        if (_t is not { } t) return;
        _t = null;
        _then = null;
        s_waiting.Remove(this);
        t.Stop();
    }
}
