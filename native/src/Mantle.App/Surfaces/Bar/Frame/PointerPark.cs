using System;
using System.Runtime.InteropServices;
using System.Threading;
using Mantle.Core.Features.BarShell;

namespace Mantle.App;

/// The hover poll's wait for the pointer's next move (HoverRest says when it may wait): an out-of-context WinEvent hook on
/// the pointer's own location change, as the hot corners' watch has (Core CornerWatch), on the poll thread itself. It is no
/// mouse hook: it sits outside the input path and cannot slow the pointer. The hook lives only while the pointer rests; the
/// first move takes it down. Every call but Call() is made on the poll thread.
internal sealed class PointerPark
{
    readonly WinEventProc _proc;
    IntPtr _hook;
    uint _tid;
    int _waiting;
    bool _moved;
    int _others;

    public PointerPark() { _proc = OnEvent; }

    /// Wait for a move, <paramref name="called"/> (checked once the wait can be called), or the safety look.
    public ParkEnd Wait(Func<bool> called, int safetyMs)
    {
        if (_tid == 0) { _tid = GetCurrentThreadId(); PeekMessageW(out _, IntPtr.Zero, 0, 0, 0); }   // the thread's queue, before anyone posts to it
        _moved = false; _others = 0;
        if (_hook == IntPtr.Zero) {
            _hook = SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, _proc, 0, 0, WINEVENT_OUTOFCONTEXT);
            if (_hook == IntPtr.Zero) return ParkEnd.Refused;
        }
        Interlocked.Exchange(ref _waiting, 1);   // a full fence: Call() after this posts, a call before it is seen by called()
        UIntPtr timer = SetTimer(IntPtr.Zero, UIntPtr.Zero, (uint)safetyMs, IntPtr.Zero);
        if (timer == UIntPtr.Zero) { Interlocked.Exchange(ref _waiting, 0); Up(); return ParkEnd.Refused; }
        ParkEnd end = ParkEnd.Safety;
        try {
            while (true) {
                if (called()) { end = ParkEnd.Called; break; }
                // GetMessage hands the hook's events to OnEvent and does not return for them, so the event posts WM_NULL itself
                if (GetMessageW(out var m, IntPtr.Zero, 0, 0) <= 0) { end = ParkEnd.Called; break; }
                if (_moved) { end = ParkEnd.Moved; break; }
                if (_others >= HoverRest.BusyEvents) { end = ParkEnd.Busy; break; }
                if (m.message == WM_TIMER) break;
            }
        } finally { Interlocked.Exchange(ref _waiting, 0); KillTimer(IntPtr.Zero, timer); }
        if (end != ParkEnd.Safety) Up();   // the safety look keeps it: nothing moved
        while (PeekMessageW(out _, IntPtr.Zero, 0, 0, PM_REMOVE)) { }   // what was still queued belongs to this wait
        if (_moved && end == ParkEnd.Safety) { end = ParkEnd.Moved; Up(); }
        return end;
    }

    /// End a wait now. Any thread; nothing when none is running.
    public void Call()
    {
        if (Volatile.Read(ref _waiting) == 1) PostThreadMessageW(_tid, WM_NULL, IntPtr.Zero, IntPtr.Zero);
    }

    /// Take the hook down (the poll thread, at its end too).
    public void Up()
    {
        if (_hook != IntPtr.Zero) UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
    }

    void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject == OBJID_CURSOR) { if (_moved) return; _moved = true; }
        else if (++_others != HoverRest.BusyEvents) return;
        PostThreadMessageW(_tid, WM_NULL, IntPtr.Zero, IntPtr.Zero);
    }

    const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B, WINEVENT_OUTOFCONTEXT = 0, WM_NULL = 0, WM_TIMER = 0x0113, PM_REMOVE = 1;
    const int OBJID_CURSOR = -9;
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    [StructLayout(LayoutKind.Sequential)]
    struct MSG { public IntPtr hwnd; public uint message; public UIntPtr wParam; public IntPtr lParam; public uint time; public int x; public int y; }
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr hmod, WinEventProc proc, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern int GetMessageW(out MSG m, IntPtr h, uint lo, uint hi);
    [DllImport("user32.dll")] static extern bool PeekMessageW(out MSG m, IntPtr h, uint lo, uint hi, uint remove);
    [DllImport("user32.dll")] static extern bool PostThreadMessageW(uint tid, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern UIntPtr SetTimer(IntPtr h, UIntPtr id, uint ms, IntPtr proc);
    [DllImport("user32.dll")] static extern bool KillTimer(IntPtr h, UIntPtr id);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
}
