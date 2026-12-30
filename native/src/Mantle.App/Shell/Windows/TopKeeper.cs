// TopKeeper.cs - a window that has to stay among Windows' always-on-top ones (the bar, the top bar). WindowKinds.KeepOnTop asks
// for it; when no way of it works, it is asked again each time another window comes to the front, until it does.
using System;
using Mantle.App.Native;
using Microsoft.UI.Dispatching;

namespace Mantle.App.Shell.Windowing;

/// `name` starts each log line; `there` runs each time the window was asked for and is there. UI thread only.
internal sealed class TopKeeper(IntPtr hwnd, DispatcherQueue q, string name, Action<string> log, Action<string>? there = null)
{
    IntPtr _hook;
    Win32.WinEventProc? _proc;   // kept alive: Windows calls it

    public void Ask(string why)
    {
        if (WindowKinds.IsTopmost(hwnd) || WindowKinds.KeepOnTop(hwnd, name)) {
            if (_hook != IntPtr.Zero) { Rest(); log($"{name} on top ({why}): it is an always-on-top window now"); }
            there?.Invoke(why);
            return;
        }
        if (_hook != IntPtr.Zero) return;   // said, and still asked
        log($"{name} on top ({why}): Windows does not make it an always-on-top window while a {Win32.ClassName(Win32.GetForegroundWindow())} window is in front; asked again when another one comes to the front");
        _proc = (_, _, _, _, _, _, _) => q.PostUi("on top", DispatcherQueuePriority.Low, () => { if (_hook != IntPtr.Zero) Ask("another window came to the front"); });
        _hook = Win32.SetWinEventHook(Win32.EVENT_SYSTEM_FOREGROUND, Win32.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0, 0x0 /* out of context; Mantle's own windows count too */);
        if (_hook == IntPtr.Zero) log($"{name} on top: Windows refused the hook that says another window came to the front, so it can end up under other windows until it is raised");
    }

    /// Not asked for any more: it is there, or the window is hidden or gone.
    public void Rest()
    {
        if (_hook == IntPtr.Zero) return;
        Win32.UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
    }
}
