// WindowTimers.cs - a window's one-shot timers (lane n-mem).
//
// A timer is Windows' own object, outside the garbage collector's sight: it holds its handler, the handler holds the window, and
// the window holds the timer, so a window that only STOPPED its timers stayed in memory for good after it closed. Here a timer
// lets go of its handler when it is given back, and all of them do when the window closes. UI thread only.
using System;
using System.Collections.Generic;
using Microsoft.UI.Dispatching;

namespace Mantle.App.Shell.Windowing;

internal sealed class WindowTimers
{
    readonly Func<DispatcherQueue> _queue;
    readonly Func<bool> _closing;
    readonly Dictionary<DispatcherQueueTimer, Action> _off = new(ReferenceEqualityComparer.Instance);

    /// <param name="closing">true = the window is going: nothing due is done any more.</param>
    public WindowTimers(Func<DispatcherQueue> queue, Func<bool> closing) => (_queue, _closing) = (queue, closing);

    /// <summary>A one-shot timer, not started: its owner starts it, as often as it likes.</summary>
    public DispatcherQueueTimer Once(double ms, Action act)
    {
        var t = _queue().CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(ms);
        t.IsRepeating = false;
        void OnTick(DispatcherQueueTimer x, object _)
        {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
            if (_closing()) return;
            x.Stop();
            act();
        }
        t.Tick += OnTick;
        _off[t] = () => { t.Stop(); t.Tick -= OnTick; };
        return t;
    }

    /// <summary>This one is not needed again.</summary>
    public void GiveBack(DispatcherQueueTimer? t) { if (t != null && _off.Remove(t, out var off)) off(); }

    /// <summary>The window is closing: none of them fires again and none of them holds it.</summary>
    public void Clear() { foreach (var off in _off.Values) off(); _off.Clear(); }
}
