using System;
using System.Collections.Generic;
using System.Threading;

namespace Mantle.Core.Lifecycle;

/// <summary>
/// Lane quit-exit (c), the Engineering Manager's t_449fe5: once the app has started to leave its loop, no more work from
/// the host thread or a file watcher reaches the UI thread. CI run 46596771043 (QuitExitTests cycle 2): look.json was
/// written 22 ms AFTER "exit: asked the app loop to end", the data watcher raised the change, the app queued the bar's
/// handler (App.xaml.cs, Host.Data.Changed -> BarWindow.OnDataChanged) onto a closed window, and the process died with
/// 0xC000027B (a stowed WinRT exception) instead of ending its loop.
/// <list type="bullet">
/// <item><see cref="Close"/> (App.LeaveLoop) shuts the gate once, before the exit is queued, and says so once.</item>
/// <item><see cref="Pass"/> answers false from then on; each kind of dropped work is logged once (no flood).</item>
/// <item><see cref="Wrap"/> checks again when the queued work RUNS, so work queued just before the close and run after it
/// is dropped too.</item>
/// </list>
/// Any thread.
/// </summary>
public sealed class UiExitGate
{
    /// The app's one gate (Mantle.App: App.LeaveLoop closes it; the data, theme, glass, surface-host and bar-link roads ask it).
    public static UiExitGate App { get; } = new();

    int _closed;
    string? _why;
    readonly HashSet<string> _said = new(StringComparer.Ordinal);

    /// Where the gate's lines go (the app sets its log at launch). Null = silent.
    public Action<string>? Log { get; set; }

    public bool Closed => Volatile.Read(ref _closed) != 0;
    public string? Why => Volatile.Read(ref _why);

    /// Shut the gate. True the first time; later calls change nothing.
    public bool Close(string why)
    {
        Volatile.Write(ref _why, why);
        if (Interlocked.Exchange(ref _closed, 1) != 0) return false;
        Log?.Invoke($"exit: the UI gate is closed ({why}); data, theme, glass and bar work that arrives from now on is dropped, never run on a closing window");
        return true;
    }

    /// May this work still go to the UI thread? False once the gate is closed (the first drop of each kind is logged).
    public bool Pass(string what)
    {
        if (!Closed) return true;
        bool first;
        lock (_said) first = _said.Add(what);
        if (first) Log?.Invoke($"exit: dropped {what} (the app is leaving)");
        return false;
    }

    /// The work, asked again when it runs.
    public Action Wrap(string what, Action work) => () => { if (Pass(what)) work(); };
}
