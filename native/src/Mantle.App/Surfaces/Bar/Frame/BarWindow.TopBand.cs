// BarWindow.TopBand.cs - the bar is an always-on-top window (BAR-031, BAR-078). While the desktop itself is in front, which is how
// a sign-in starts Mantle, Windows answers "done" to SetWindowPos(HWND_TOPMOST) and leaves WS_EX_TOPMOST off, and no other way of
// asking changes that (PlainWindow.SayWhatMovingDoes tries them). So the bit is read back, and while it is missing it is asked for
// again each time another window comes to the front: nothing but the desktop is behind the bar until then.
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
        if (!WindowKinds.IsTopmost(_hwnd)) Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
        if (WindowKinds.IsTopmost(_hwnd)) {
            if (_bandHook == IntPtr.Zero) return;
            Win32.UnhookWinEvent(_bandHook);
            _bandHook = IntPtr.Zero;
            Host.Log.Line($"bar on top ({why}): the bar is an always-on-top window now");
            return;
        }
        if (_bandHook != IntPtr.Zero) return;   // said, and still asked
        Host.Log.Line($"bar on top ({why}): Windows does not make the bar an always-on-top window while a {Win32.ClassName(Win32.GetForegroundWindow())} window is in front; asked again when another one comes to the front");
        _bandProc = (_, _, _, _, _, _, _) => DispatcherQueue.PostUi("bar on top", DispatcherQueuePriority.Low, () => { if (_bandHook != IntPtr.Zero) EnterTopBand("another window came to the front"); });
        _bandHook = Win32.SetWinEventHook(Win32.EVENT_SYSTEM_FOREGROUND, Win32.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _bandProc, 0, 0, 0x0 /* out of context; Mantle's own windows count too */);
        if (_bandHook == IntPtr.Zero) Host.Log.Line("bar on top: Windows refused the hook that says another window came to the front, so the bar can end up under other windows until it is raised");
    }
}
