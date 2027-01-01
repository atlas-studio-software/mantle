using System;
using System.Runtime.InteropServices;
using System.Threading;
using Mantle.App.Native;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.Core.Features.Launcher;
using Microsoft.UI.Dispatching;

namespace Mantle.App.Surfaces.Launcher;

/// <summary>
/// The mouse presses of an open's first second. Windows' "pressed since the last read" bit can be used up by any program that
/// reads the button, so a short click could go unseen and the front it moved was asked back. A low-level mouse hook on its own
/// thread notes where a button went down and nothing else: it never swallows, does nothing on a move, and takes no lock. One
/// object per open, so an older open's clicks never count for a newer one. The thread ends by itself. If Windows refuses the hook
/// it is said once and the key bits are all there is, as before.
/// </summary>
internal sealed class FirstClicks
{
    const int Room = 16;                                                   // presses kept; more than a hand makes in a second
    readonly DispatcherQueue _q;
    readonly Action<string> _log;
    readonly FrameNative.HookProc _proc;                                   // kept: Windows holds a bare pointer to it
    readonly Win32.POINT[] _at = new Win32.POINT[Room];                    // written by the hook's thread only, below _count
    volatile int _count;
    volatile uint _tid;
    volatile bool _stop;
    int _read;                                                             // the UI thread's

    FirstClicks(DispatcherQueue q, Action<string> log) { _q = q; _log = log; _proc = MouseProc; }

    /// Never waits: the open goes on while the hook is being put in.
    public static FirstClicks Start(DispatcherQueue q, Action<string> log)
    {
        var c = new FirstClicks(q, log);
        new Thread(c.Run) { IsBackground = true, Name = "launcher first clicks" }.Start();
        return c;
    }

    public void Stop()
    {
        _stop = true;
        Interlocked.MemoryBarrier();                                       // the thread writes its id, then reads _stop: one of the two sees the other
        uint tid = _tid;
        if (tid != 0) FrameNative.PostThreadMessageW(tid, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
    }

    /// The next press not read yet, in the order they came. UI thread.
    public bool Next(out Win32.POINT at)
    {
        bool any = _read < _count;
        at = any ? _at[_read++] : default;
        return any;
    }

    void Run()
    {
        if (_stop) return;
        IntPtr hook = FrameNative.SetWindowsHookExW(14 /* WH_MOUSE_LL */, _proc, FrameNative.GetModuleHandleW(IntPtr.Zero), 0);
        int err = Marshal.GetLastWin32Error();
        Mantle.App.Shell.HookTrace.Installed(_q, _log, "launcher", "WH_MOUSE_LL", hook, "launcher first clicks");
        if (hook == IntPtr.Zero)
        {
            _q.TryEnqueue(() => _log($"Windows refused the mouse hook of the open's first second (error {err}): the key bits alone say whether the user clicked"));
            return;
        }
        // the timer gives this thread its message queue, and ends the wait also when no Stop comes
        UIntPtr end = SetTimer(IntPtr.Zero, UIntPtr.Zero, FrontHold.HoldMs + 200, IntPtr.Zero);
        _tid = FrameNative.GetCurrentThreadId();
        Interlocked.MemoryBarrier();
        if (end != UIntPtr.Zero && !_stop)
            while (FrameNative.GetMessageW(out var m, IntPtr.Zero, 0, 0) > 0 && m.message != 0x0113 /* WM_TIMER */) { }
        _tid = 0;
        FrameNative.UnhookWindowsHookEx(hook);
        if (end != UIntPtr.Zero) KillTimer(IntPtr.Zero, end);
        GC.KeepAlive(this);
    }

    IntPtr MouseProc(int code, IntPtr wp, IntPtr lp)
    {
        if (code >= 0 && (int)wp is 0x0201 or 0x0204 or 0x0207 or 0x020B /* left, right, middle, side button down */ && _count < Room)
        {
            _at[_count] = new Win32.POINT { X = Marshal.ReadInt32(lp, 0), Y = Marshal.ReadInt32(lp, 4) };   // MSLLHOOKSTRUCT.pt
            _count++;                                                      // after the point: who reads the count finds it
        }
        return FrameNative.CallNextHookEx(IntPtr.Zero, code, wp, lp);
    }

    [DllImport("user32.dll")] static extern UIntPtr SetTimer(IntPtr h, UIntPtr id, uint ms, IntPtr proc);
    [DllImport("user32.dll")] static extern bool KillTimer(IntPtr h, UIntPtr id);
}
