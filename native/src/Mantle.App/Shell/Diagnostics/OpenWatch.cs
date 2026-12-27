using System;
using Mantle.App.Native;
using Mantle.Core.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Shell.Diagnostics;

/// <summary>What <see cref="OpenTiming"/> needs from the UI thread (NOTE-906..911): two frames after the window was shown, and one
/// timer for the wait. Both are gone once the line is written: a window that stays open costs nothing.</summary>
internal sealed class OpenWatch
{
    readonly OpenTiming _t;
    readonly DispatcherQueue _q;
    readonly Func<bool> _onScreen;
    readonly bool _test;
    DispatcherQueueTimer? _cap;
    bool _frames;

    /// <param name="hwnd">The window now (zero = none).</param>
    public OpenWatch(DispatcherQueue q, Action<string> log, Func<IntPtr> hwnd, bool test)
    {
        _q = q; _test = test;
        _t = new OpenTiming(log);
        _onScreen = () => hwnd() is var h && h != IntPtr.Zero && Win32.IsWindowVisible(h) && !Win32.IsIconic(h);
    }

    public void Start(long at, bool warm, string via, string where = "", bool loading = false) { _t.Start(at, warm, via, where, loading, _test); Settle(); }

    public void Shown()
    {
        if (!_t.Open) return;
        _t.Shown();
        if (!_frames) { _frames = true; CompositionTarget.Rendering += OnFrame; }
        Wait(OpenTiming.FrameCapMs);
    }

    public void Rows() { if (_t.Open) { _t.Rows(); Settle(); } }
    public void Gone() { _t.Gone(); Settle(); }
    public void Failed() { _t.Failed(); Settle(); }

    void OnFrame(object? sender, object e)
    {
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
        _t.Frame(_onScreen);
        if (_t.WaitsForFrame) return;
        Settle();
        if (_t.Open) Wait(OpenTiming.RowsCapMs);
    }

    /// Nothing is left running that nobody waits for.
    void Settle()
    {
        if (_frames && !_t.WaitsForFrame) { _frames = false; CompositionTarget.Rendering -= OnFrame; }
        if (!_t.Open) _cap?.Stop();
    }

    void Wait(int ms)
    {
        if (_cap == null)
        {
            _cap = _q.CreateTimer();
            _cap.IsRepeating = false;
            _cap.Tick += (_, _) => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; _t.TimedOut(_onScreen); Settle(); };
        }
        _cap.Stop();
        _cap.Interval = TimeSpan.FromMilliseconds(ms);
        _cap.Start();
    }
}
