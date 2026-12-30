// BarWindow.TopBand.cs - the bar is an always-on-top window, and stays one (BAR-031): read back after the show, asked for in the
// ways TopBand knows, and, while Windows still refuses, asked again each time another window comes to the front.
using System;
using Mantle.App.Native;
using Mantle.App.Shell.Windowing;
using Microsoft.UI.Dispatching;

namespace Mantle.App;

public sealed partial class BarWindow
{
    IntPtr _bandHook;
    Win32.WinEventProc? _bandProc;   // kept alive: Windows calls it

    void EnterTopBand(string why)
    {
        bool had = WindowKinds.IsTopmost(_hwnd);
        if (had && _bandHook == IntPtr.Zero) return;
        string how = TopBand.Enter(_hwnd);
        if (how.Length > 0) {
            Host.Log.Line($"bar on top ({why}): Windows had not made the bar an always-on-top window; it is one now ({how})");
            LeaveBandWatch();
            return;
        }
        if (_bandHook != IntPtr.Zero) return;   // said, and still asked
        Host.Log.Line($"bar on top ({why}): Windows does not make the bar an always-on-top window while a {Win32.ClassName(Win32.GetForegroundWindow())} window is in front; asked again when another one comes to the front");
        _bandProc = (_, _, _, _, _, _, _) => DispatcherQueue.PostUi("bar on top", DispatcherQueuePriority.Low, () => { if (_bandHook != IntPtr.Zero) EnterTopBand("another window came to the front"); });
        _bandHook = Win32.SetWinEventHook(Win32.EVENT_SYSTEM_FOREGROUND, Win32.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _bandProc, 0, 0, 0x0 | 0x2 /* out of context, not Mantle's own */);
        if (_bandHook == IntPtr.Zero) Host.Log.Line("bar on top: Windows refused the hook that says another window came to the front, so it is not asked again before the bar is next shown");
    }

    void LeaveBandWatch()
    {
        if (_bandHook == IntPtr.Zero) return;
        Win32.UnhookWinEvent(_bandHook);
        _bandHook = IntPtr.Zero;
    }
}
