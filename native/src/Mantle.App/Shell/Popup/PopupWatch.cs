using System;
using System.Runtime.InteropServices;
using System.Threading;
using Mantle.App.Native;
using Mantle.App.Surfaces.Bar.Frame;
using Microsoft.UI.Dispatching;

namespace Mantle.App.Shell.Popups;

/// The outside watch of an open pop-up (WIN-017, WIN-018): mouse buttons and Esc anywhere, whichever app has the
/// keyboard. Low-level hooks on their own thread with its own message loop, armed ONLY while a pop-up is open (no
/// hook, no thread, no CPU otherwise). The hooks only report, they never swallow a click or a key; that a bare Esc does
/// not reach the app in front as well is the sidecar's (KEY-029, EscKeep), which says so itself. If Windows
/// refuses the hooks, a 25 ms GetAsyncKeyState poll takes over (down edges, plus the "pressed since the last read"
/// bit for a tap shorter than the poll). The mode is said once. Reports arrive on the UI thread.
internal sealed class PopupWatch
{
    readonly DispatcherQueue _q;
    readonly Action<string, Win32.POINT> _click;   // "left" | "right" | "middle", screen px
    readonly Action _esc;
    readonly Action<string> _log;
    readonly bool _mouse;                          // false: only Esc is wanted (the timer's done pop-up: a click outside does nothing)
    readonly FrameNative.HookProc _mouseProc, _keyProc;   // kept alive: Windows calls them
    Thread? _thread;
    volatile bool _armed;
    uint _tid;
    string _mode = "", _said = "";
    EscKeep.Share? _keep;
    readonly Mantle.Core.Keys.OnePress _press = new();

    public PopupWatch(DispatcherQueue q, Action<string, Win32.POINT> click, Action esc, Action<string> log, bool mouse = true)
    {
        _mouse = mouse; _q = q; _click = click; _esc = esc; _log = log;
        _mouseProc = MouseProc; _keyProc = KeyProc;
    }

    public string Mode => _mode;

    /// <param name="window">The pop-up's window, if it has one of its own: gone from the screen, it keeps no key.</param>
    public void Arm(IntPtr window = default)
    {
        if (_armed) return;
        _armed = true;
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "pop-up watch" };
        _thread.Start();
        ready.Wait(1000);
        if (_mode != _said) { _said = _mode; _log("pop-up watch: " + _mode); }
        _keep = new EscKeep.Share(_q, window, () => EscOn("sidecar"));
    }

    public void Disarm()
    {
        if (!_armed) return;
        _armed = false;
        _keep?.Dispose(); _keep = null;
        if (_tid != 0) FrameNative.PostThreadMessageW(_tid, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
        _thread = null;
    }

    void Run(ManualResetEventSlim ready)
    {
        _tid = FrameNative.GetCurrentThreadId();
        IntPtr mod = FrameNative.GetModuleHandleW(IntPtr.Zero);
        IntPtr m = _mouse ? FrameNative.SetWindowsHookExW(14 /* WH_MOUSE_LL */, _mouseProc, mod, 0) : IntPtr.Zero;
        int mErr = _mouse ? Marshal.GetLastWin32Error() : 0;
        IntPtr k = FrameNative.SetWindowsHookExW(13 /* WH_KEYBOARD_LL */, _keyProc, mod, 0);
        int kErr = Marshal.GetLastWin32Error();
        if (_mouse) Mantle.App.Shell.HookTrace.Installed(_q, _log, "pop-up watch", "WH_MOUSE_LL", m, "pop-up watch");
        Mantle.App.Shell.HookTrace.Installed(_q, _log, "pop-up watch", "WH_KEYBOARD_LL", k, "pop-up watch");
        if ((m != IntPtr.Zero || !_mouse) && k != IntPtr.Zero) {
            _mode = !_mouse ? "hook (a low-level keyboard hook for Esc only, armed only while the pop-up is open; it reports, never swallows)"
                : "hook (low-level mouse and keyboard hooks, armed only while a pop-up is open; they report, never swallow)";
            ready.Set();
            while (FrameNative.GetMessageW(out _, IntPtr.Zero, 0, 0) > 0) { }
        } else {
            if (m != IntPtr.Zero) FrameNative.UnhookWindowsHookEx(m);
            if (k != IntPtr.Zero) FrameNative.UnhookWindowsHookEx(k);
            m = k = IntPtr.Zero;
            _mode = $"poll (Windows refused the low-level hooks: mouse error {mErr}, keyboard error {kErr}; GetAsyncKeyState every 25 ms)";
            ready.Set();
            Poll();
        }
        if (m != IntPtr.Zero) FrameNative.UnhookWindowsHookEx(m);
        if (k != IntPtr.Zero) FrameNative.UnhookWindowsHookEx(k);
        _tid = 0;
    }

    void Poll()
    {
        var keys = _mouse ? new[] { (0x01, "left"), (0x02, "right"), (0x04, "middle"), (0x1B, "esc") } : new[] { (0x1B, "esc") };
        var down = new bool[keys.Length];
        for (int i = 0; i < keys.Length; i++) FrameNative.GetAsyncKeyState(keys[i].Item1);   // clear the "since last read" bits
        while (_armed) {
            Thread.Sleep(25);
            for (int i = 0; i < keys.Length; i++) {
                short s = FrameNative.GetAsyncKeyState(keys[i].Item1);
                bool now = (s & 0x8000) != 0, tapped = (s & 0x1) != 0;
                if ((now && !down[i]) || (!now && tapped)) Report(keys[i].Item2);
                down[i] = now;
            }
        }
    }

    /// Esc, from this watch's own hook or from the sidecar that kept it: one press closes once.
    void EscOn(string road) => _q.TryEnqueue(() => { if (_armed && _press.Take(road, Environment.TickCount64)) _esc(); });

    void Report(string what)
    {
        if (what == "esc") { EscOn("hook"); return; }
        FrameNative.GetCursorPos(out var pt);
        _q.TryEnqueue(() => { if (_armed) _click(what, pt); });
    }

    IntPtr MouseProc(int code, IntPtr wp, IntPtr lp)
    {
        if (code >= 0 && _armed) {
            int msg = (int)wp.ToInt64();
            string? what = msg == 0x0201 ? "left" : msg == 0x0204 ? "right" : msg == 0x0207 ? "middle" : null;
            if (what != null) {
                var pt = new Win32.POINT { X = Marshal.ReadInt32(lp, 0), Y = Marshal.ReadInt32(lp, 4) };   // MSLLHOOKSTRUCT.pt
                _q.TryEnqueue(() => { if (_armed) _click(what, pt); });
            }
        }
        return FrameNative.CallNextHookEx(IntPtr.Zero, code, wp, lp);
    }

    IntPtr KeyProc(int code, IntPtr wp, IntPtr lp)
    {
        long t0 = code >= 0 ? Mantle.App.Shell.HookTrace.Start() : 0;   // --test only: Shell/HookTrace.cs
        string? seen = t0 != 0 ? Mantle.App.Shell.HookTrace.Key(wp, lp) : null;
        if (code >= 0 && _armed) {
            int msg = (int)wp.ToInt64();
            if ((msg == 0x0100 || msg == 0x0104) && Marshal.ReadInt32(lp, 0) == 0x1B /* KBDLLHOOKSTRUCT.vkCode: Esc */)
                EscOn("hook");
        }
        var next = FrameNative.CallNextHookEx(IntPtr.Zero, code, wp, lp);
        if (seen != null) Mantle.App.Shell.HookTrace.Say(_q, _log, "pop-up watch", seen, false, t0);
        return next;
    }
}
