using System;
using System.Threading;
using Mantle.App.Native;
using Mantle.Core.Keys;
using Mantle.Core.Lifecycle;
using Microsoft.UI.Dispatching;

namespace Mantle.App.Shell.Popups;

/// KEY-029: the one Esc lease (Mantle.Core/Keys/EscLease) every PopupWatch shares, and the way between their UI thread and
/// the host thread it lives on. Not wired (a --test run without --test-popwatch, or before the sidecar exists): nothing is
/// asked, and a pop-up closes on Esc while the app in front hears it too.
internal static partial class EscKeep
{
    static volatile EscLease? _lease;
    static IHostScheduler? _host;

    public static void Wire(IHostScheduler host, EscLease lease) { _host = host; _lease = lease; }
    static void Post(Action<EscLease> work) { if (_lease is { } l) _host!.Post(() => work(l)); }

    /// Mantle's window with the keyboard, or 0 (the desktop never has it: it is a child of Windows' own).
    public static long Front()
    {
        IntPtr h = Win32.GetForegroundWindow();
        if (h == IntPtr.Zero) return 0;
        Win32.GetWindowThreadProcessId(h, out uint pid);
        return pid == (uint)Environment.ProcessId ? h.ToInt64() : 0;
    }

    public static void Game(bool on) => Post(l => l.Game(on));

    /// One watch's share of the lease, from its Arm to its Disarm (UI thread).
    internal sealed partial class Share : IDisposable
    {
        readonly DispatcherQueue _q;
        readonly IntPtr _window;
        readonly Action _esc;
        readonly Win32.WinEventProc _onFront;   // kept alive: Windows calls it
        IntPtr _hook;
        int _asked, _answered;

        /// <param name="window">The pop-up's window, or 0 when it has none to look at.</param>
        /// <param name="esc">Runs on the host thread.</param>
        public Share(DispatcherQueue q, IntPtr window, Action esc)
        {
            _q = q; _window = window; _esc = esc;
            _onFront = (_, _, _, _, _, _, _) => Post(l => l.FrontChanged());
            if (_lease == null) return;
            _hook = Win32.SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, _onFront, 0, 0, 0 /* EVENT_SYSTEM_FOREGROUND, OUTOFCONTEXT */);
            Post(l => { l.Esc += _esc; l.Open(this, Up); });
        }

        public void Dispose()
        {
            if (_hook != IntPtr.Zero) Win32.UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
            Post(l => { l.Esc -= _esc; l.Close(this); });
        }

        // Every 2.5 s while open: the window is still on screen, and its UI thread answered the last time it was asked (a hung
        // window may not keep the key from the other apps).
        bool Up()
        {
            if (_window != IntPtr.Zero && !Win32.IsWindowVisible(_window)) return false;
            int n = _asked;
            if (Volatile.Read(ref _answered) != n) return false;
            _asked = ++n;
            return _q.TryEnqueue(() => Volatile.Write(ref _answered, n));
        }
    }
}
