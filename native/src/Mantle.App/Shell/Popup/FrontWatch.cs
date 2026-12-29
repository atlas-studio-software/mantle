using System;
using Mantle.App.Native;
using Mantle.Core.Features.Snap;

namespace Mantle.App.Shell.Popups;

/// <summary>
/// Tells a pop-up with its own window that the user went elsewhere. WinUI's Deactivated speaks only of its own thread: it
/// also comes when nothing took the front, or while Windows still refuses the pop-up's first ask, and it can be missing
/// when the front is taken right after the open. So Deactivated and Windows' own word (EVENT_SYSTEM_FOREGROUND) both only
/// ask to look, and the window really in front decides (Core's <see cref="PopupFront"/>), as for the window layouts.
/// UI thread only. The hook lives from <see cref="Open"/> to <see cref="Close"/>, so nothing runs while the pop-up is closed.
/// </summary>
internal sealed class FrontWatch
{
    readonly string _name;
    readonly Action<string> _log;
    readonly Action _away;
    readonly PopupFront _rule = new();
    readonly Win32.WinEventProc _onFront;   // kept: Windows holds only the pointer
    IntPtr _hook;
    bool _open, _said, _told;               // _told: the pop-up was told to go; "it stays" would be untrue

    public FrontWatch(string name, Action<string> log, Action away)
    {
        (_name, _log, _away) = (name, log, away);
        _onFront = (_, _, _, _, _, _, _) =>
        {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed || !_open) return;
            try { Look(); }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                _log("looking at the window in front failed: " + Mantle.Core.Platform.PlatformWords.Kind(e));
            }
        };
    }

    /// Before the window shows and asks for the keyboard: whoever comes to the front meanwhile is heard.
    public void Open(IntPtr popup)
    {
        _open = true;
        _said = _told = false;
        if (_hook == IntPtr.Zero)
        {
            _hook = Win32.SetWinEventHook(Win32.EVENT_SYSTEM_FOREGROUND, Win32.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _onFront, 0, 0, Win32.WINEVENT_OUTOFCONTEXT);
            if (_hook == IntPtr.Zero) _log("Windows does not tell " + _name + " which window comes to the front; any loss of the keyboard closes it");
        }
        _rule.Open(popup.ToInt64(), Win32.GetForegroundWindow().ToInt64());
    }

    /// The window is shown and has asked.
    public void Asked() => _rule.Asked(Win32.GetForegroundWindow().ToInt64());

    /// Who is in front now? True = another window took the keyboard, and the pop-up was told.
    public bool Look()
    {
        if (!_open) return false;
        IntPtr front = Win32.GetForegroundWindow();
        uint pid = 0;
        if (front != IntPtr.Zero) Win32.GetWindowThreadProcessId(front, out pid);
        if (!_rule.Away(front.ToInt64(), pid))
        {
            if (_rule.Holds(front.ToInt64())) _told = false;
            return false;
        }
        _told = true;
        _away();
        return true;
    }

    /// WinUI's Deactivated. True = the pop-up was told to close. Without the hook a front that comes later is never heard, so
    /// then Deactivated alone decides.
    public bool Deactivated()
    {
        if (_hook == IntPtr.Zero) { _away(); return true; }
        if (Look()) return true;
        if (!_said && !_told)
        {
            _said = true;
            _log(_name + " lost the keyboard, but no other window has taken it; it stays");
        }
        return false;
    }

    public void Close()
    {
        _open = false;
        if (_hook != IntPtr.Zero) Win32.UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
        _rule.Closed();
    }
}
