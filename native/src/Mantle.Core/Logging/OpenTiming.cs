using System;
using System.Diagnostics;
using System.Globalization;

namespace Mantle.Core.Logging;

/// <summary>
/// One truthful log line for each open of Settings, Task Manager, Notes, Clips, the clipboard and the launcher (NOTE-906..911; Electron: lib/features/_open-timing.js):
/// <c>opened (cold|warm) via &lt;trigger&gt;&lt;where&gt;: shown X, painted Y, interactive Z ms</c>. All three are ms from the trigger.
/// Native has no page to ask, so the points are the window's own: shown = Windows was asked to show it and came back;
/// painted = the second frame of the UI thread after that (the first one has then been handed to the screen);
/// interactive = its first rows were put in it, never earlier than painted. What did not happen is said as unknown.
/// Holds no timer: who draws the window says when a frame came or a wait ran out. One thread.
/// </summary>
public sealed class OpenTiming
{
    public const int FrameCapMs = 5000, RowsCapMs = 3000;

    readonly Action<string> _log;
    readonly Func<long> _ticks;
    long _at;
    string _head = "";
    int _frames;
    double? _shown, _painted, _rows;

    public OpenTiming(Action<string> log, Func<long>? ticks = null) { _log = log; _ticks = ticks ?? Stopwatch.GetTimestamp; }

    /// An open is being timed: its line is not written yet.
    public bool Open { get; private set; }
    /// It is on screen and waits for its first frame.
    public bool WaitsForFrame => Open && _shown != null && _painted == null;

    /// <param name="at">The trigger's own time (<see cref="Stopwatch.GetTimestamp"/>).</param>
    /// <param name="warm">A hidden window Mantle kept ready, not one made for this open.</param>
    /// <param name="loading">A kept window whose page still waits for its first answers.</param>
    /// <param name="test">A test run: the window is really shown, but nobody can see it.</param>
    public void Start(long at, bool warm, string via, string where = "", bool loading = false, bool test = false)
    {
        Gone();
        _at = at; _frames = 0; _shown = _painted = _rows = null;
        _head = $"opened ({(warm ? "warm" : "cold")}{(loading ? ", still loading" : "")}) via {via}{where}{(test ? " (test: invisible)" : "")}";
        Open = true;
    }

    public void Shown() { if (Open) _shown ??= Ms(); }

    /// The first rows are in the window. Later calls change nothing.
    public void Rows()
    {
        if (!Open || _rows != null) return;
        _rows = Ms();
        if (_painted != null) Write();
    }

    /// A frame of the UI thread; <paramref name="onScreen"/> is asked once, when the window's own frame is through.
    public void Frame(Func<bool> onScreen)
    {
        if (!WaitsForFrame || ++_frames < 2) return;
        if (!onScreen()) { NotOnScreen(); return; }
        _painted = Ms();
        if (_rows != null) Write();
    }

    /// The wait for a frame, or then for the rows, ran out.
    public void TimedOut(Func<bool> onScreen)
    {
        if (!Open) return;
        if (_painted != null) { Write("rows not drawn within 3 s"); return; }
        if (!onScreen()) { NotOnScreen(); return; }
        End($"{_head}: shown {F(_shown)} ms, painted unknown (no frame within {FrameCapMs} ms)");
    }

    /// The window closes, or another open begins: an open still being timed says how far it came.
    public void Gone()
    {
        if (!Open) return;
        if (_painted != null) Write("closed before its rows were drawn"); else NotOnScreen();
    }

    /// The open failed; its own line says why.
    public void Failed() => Open = false;

    void NotOnScreen() => End($"{_head}, but it is NOT on screen (hidden, minimised or closed before its first frame): shown {F(_shown)}{(_shown == null ? "" : " ms")}");
    void Write(string? why = null) =>
        End($"{_head}: shown {F(_shown)}, painted {F(_painted)}, interactive {(_rows is { } r ? F(Math.Max(r, _painted!.Value)) : $"unknown ({why})")} ms");
    void End(string line) { Open = false; _log(line); }
    double Ms() => Math.Max(0, (_ticks() - _at) * 1000.0 / Stopwatch.Frequency);
    static string F(double? ms) => ms is { } v ? Math.Round(v).ToString(CultureInfo.InvariantCulture) : "never";
}
