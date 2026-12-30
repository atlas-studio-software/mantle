// WindowKinds.cs - the window primitives every Mantle window kind is built from (spikes/windowing popup 1,
// 5, 7 and bar 3): no frame line (a subclass answering WM_NCCALCSIZE with 0, so the client area IS the
// window, plus a WS_POPUP style with no frame bits), see-through erase, click-through outside the shape
// (SetWindowRgn), parking by DWM cloak, an owner, and the topmost checks.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Mantle.App.Native;
using Mantle.Core.Features.BarShell;

namespace Mantle.App.Shell.Windowing;

internal static class WindowKinds
{
    public const long WS_EX_NOACTIVATE = 0x08000000L, WS_EX_TOPMOST = 0x8L, WS_EX_TRANSPARENT = 0x20L;
    public const long WS_CLIPSIBLINGS = 0x04000000L, WS_CLIPCHILDREN = 0x02000000L;
    const int GWLP_HWNDPARENT = -8;
    const int DWMWA_CLOAK = 13;
    public static readonly IntPtr HWND_TOP = IntPtr.Zero;

    [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowPos")] public static extern bool SetWindowPosE(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    public static bool IsTopmost(IntPtr h) => (Win32.GetWindowLongPtr(h, Win32.GWL_EXSTYLE).ToInt64() & WS_EX_TOPMOST) != 0;

    public static void Cloak(IntPtr h, bool on) { int v = on ? 1 : 0; Win32.DwmSetWindowAttribute(h, DWMWA_CLOAK, ref v, 4); }

    public static bool IsCloaked(IntPtr h) => Win32.DwmGetWindowAttribute(h, Win32.DWMWA_CLOAKED, out int c, 4) == 0 && c != 0;

    /// An owned window always sits above its owner, and the owner's topmost band carries it.
    public static void SetOwner(IntPtr h, IntPtr owner) => Win32.SetWindowLongPtr(h, GWLP_HWNDPARENT, owner);

    /// a is above b in the z-order (walk down from a): the same walk as tools/desk Desk.IsAbove.
    public static bool IsAbove(IntPtr a, IntPtr b)
    {
        if (a == IntPtr.Zero || b == IntPtr.Zero || a == b) return false;
        int n = 0;
        for (IntPtr h = Win32.GetWindow(a, 2 /* GW_HWNDNEXT */); h != IntPtr.Zero && n < 4096; h = Win32.GetWindow(h, 2), n++) if (h == b) return true;
        return false;
    }

    // ------------------------------------------------------------------ on top (lib/raise.js, WIN-011)
    /// Every pop-up is put at the very top on EVERY show: HWND_TOPMOST (into the topmost band) then HWND_TOP
    /// (first in it), both without activation. 60 ms later Windows is asked whether it worked: covered ->
    /// raised once more and checked again; still covered -> ONE plain log line per window, never silent. A window closed
    /// or hidden before the check is not a fault: it says so to its caller and logs nothing as covered.
    /// `over` names the window that should be under it (the app in front when it opened), or zero to
    /// check only that the window is topmost and visible.
    public static void Raise(IntPtr h, Microsoft.UI.Dispatching.DispatcherQueue q, string name, IntPtr over = default, Action<bool, string>? done = null)
    {
        Once(h, name);
        var wait = TimeSpan.FromMilliseconds(60);
        int tries = 0;
        void Check()
        {
            string why = Covered(h, over);
            if (why.Length > 0 && tries++ == 0) { Once(h, name); HeldTimer.Once(q, wait, Check); return; }
            if (why.Length > 0 && s_said.Add(h))
                Host.Log.Line(why == Gone || why == Hidden ? $"raise: {name} had left the screen before it was checked ({why})"
                    : why == OrderUnread ? $"raise: {name} is shown and always on top; {why}, so whether it covers the app in front is not known"
                    : $"raise: {name} is shown but NOT on top ({why}{(why == Under ? ": " + Who(over) : "")}), after a second raise");
            done?.Invoke(why.Length == 0, why);
        }
        HeldTimer.Once(q, wait, Check);
    }
    static readonly HashSet<IntPtr> s_said = new();
    const string Gone = "the window is gone", Hidden = "the window is not visible", Under = "the app in front is still above it", OrderUnread = "the order of the windows could not be read";

    /// Who is above, for the log: whose window it is and whether it is always on top; never a name or a title.
    static string Who(IntPtr over)
    {
        Win32.GetWindowThreadProcessId(over, out uint pid);
        return (pid == (uint)Environment.ProcessId ? "a window of Mantle's own" : Win32.ClassName(over) == "Shell_TrayWnd" ? "the Windows taskbar" : "another app, pid " + pid)
            + (IsTopmost(over) ? ", itself always on top" : ", not always on top");
    }

    static void Once(IntPtr h, string name)
    {
        KeepOnTop(h, name);
        Win32.SetWindowPos(h, HWND_TOP, 0, 0, 0, 0, Still);
    }
    const uint Still = Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE;

    /// Makes the window an always-on-top one, first among them, and reads back whether Windows did: it can answer "done" and
    /// leave it an ordinary window. Then the next way is tried (Core's TopLadder has the order and what may not be disturbed). The front and
    /// the pointer never change. False = no way worked. The log says once per window which one did, or that none did.
    public static bool KeepOnTop(IntPtr h, string name)
    {
        if (!Win32.IsWindow(h)) return false;
        IntPtr front = Win32.GetForegroundWindow();
        var got = TopLadder.Climb(() => IsTopmost(h), step => Ask(h, step), Host.Quiet, Mantle.App.Surfaces.Bar.Frame.BarFront.Read);
        if (got == TopStep.Had) return true;
        bool say;
        lock (s_step) { say = !s_step.TryGetValue(h, out var last) || last != got; s_step[h] = got; }
        if (say) Host.Log.Line($"{name} on top: " + got switch {
            TopStep.Plain => "with the plain call",
            TopStep.Behind => "only once it was put behind a window that is",
            TopStep.Attached => "only while sharing the input of the window in front",
            TopStep.Input => "only after an empty mouse input",
            _ => "NO, no way worked" } + $" (a {Win32.ClassName(front)} window in front)");
        return got != TopStep.None;
    }
    static readonly Dictionary<IntPtr, TopStep> s_step = new();

    static void Ask(IntPtr h, TopStep step)
    {
        IntPtr fg = step == TopStep.Attached ? Win32.GetForegroundWindow() : IntPtr.Zero;
        uint me = Win32.GetCurrentThreadId(), to = fg == IntPtr.Zero ? 0 : Win32.GetWindowThreadProcessId(fg, out _);
        bool attached = to != 0 && to != me && !Win32.IsHungAppWindow(fg) && Win32.AttachThreadInput(me, to, true);   // as in Native/Focus.cs
        try {
            if (step == TopStep.Behind && AnyTopmost(h) is var top && top != IntPtr.Zero) Win32.SetWindowPos(h, top, 0, 0, 0, 0, Still);
            if (step == TopStep.Input) { var none = default(Win32.MOUSEINPUT64); Win32.SendInput(1, ref none, Marshal.SizeOf<Win32.MOUSEINPUT64>()); }
            if (step != TopStep.Behind || IsTopmost(h)) Win32.SetWindowPos(h, Win32.HWND_TOPMOST, 0, 0, 0, 0, Still);
        } finally {
            if (attached) Win32.AttachThreadInput(me, to, false);
        }
    }

    /// Windows' taskbar when it is an always-on-top window, else the first one that is (they come first in the order).
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string? cls, string? title);
    static IntPtr AnyTopmost(IntPtr not)
    {
        IntPtr tray = FindWindowExW(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null);
        if (tray != IntPtr.Zero && IsTopmost(tray)) return tray;
        int n = 0;
        for (IntPtr h = Win32.GetWindow(not, 0 /* GW_HWNDFIRST */); h != IntPtr.Zero && n < 256; h = Win32.GetWindow(h, 2), n++) if (h != not && IsTopmost(h)) return h;
        return IntPtr.Zero;
    }

    /// "" when the window is visible, not cloaked, topmost and (if given) above `over`; else the reason.
    public static string Covered(IntPtr h, IntPtr over)
    {
        if (!Win32.IsWindow(h)) return Gone;
        if (!Win32.IsWindowVisible(h)) return Hidden;
        if (IsCloaked(h)) return "the window is cloaked";
        if (!IsTopmost(h)) return "Windows did not make it topmost";
        if (over == IntPtr.Zero || over == h || !Win32.IsWindowVisible(over)) return "";   // nothing there to be under
        return Mantle.Core.Platform.StackOrder.Above(() => IsAbove(h, over), () => IsAbove(over, h)) switch { true => "", false => Under, null => OrderUnread };
    }

    // ------------------------------------------------------------------ no frame line
    public sealed class HookState { public bool Erase = true, NcCalc = true; public WindowScale.Ear? Display; }
    delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp, UIntPtr id, IntPtr data);
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, IntPtr data);
    [DllImport("comctl32.dll")] static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Win32.RECT r);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out Win32.RECT r);
    [DllImport("user32.dll")] static extern int FillRect(IntPtr dc, ref Win32.RECT r, IntPtr brush);
    [DllImport("gdi32.dll")] static extern IntPtr GetStockObject(int i);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);
    static SubclassProc? s_proc;   // kept alive: Windows calls it
    static readonly Dictionary<IntPtr, HookState> s_state = new();

    /// The client area is the whole window (WM_NCCALCSIZE 0) and the background erases to black, which is
    /// alpha 0 inside the extended DWM frame (see-through). Must be called on the window's own thread.
    public static bool Frameless(IntPtr h, HookState? st = null)
    {
        s_state[h] = st ?? new HookState();
        s_proc ??= Proc;
        bool ok = SetWindowSubclass(h, s_proc, new UIntPtr(0x4D4E), IntPtr.Zero);
        StripFrame(h);
        return ok;
    }

    /// `changed` runs on the window's thread after its display changed its size or scale, shown or not. After Frameless.
    public static void HearDisplay(IntPtr h, Microsoft.UI.Dispatching.DispatcherQueue queue, string what, Action<string> changed)
    {
        if (s_state.TryGetValue(h, out var st)) st.Display = new WindowScale.Ear(queue, what, changed);
    }

    /// WS_POPUP with no caption / thick frame / border bits; the presenter puts some back at a show, so
    /// call it again after every show.
    public static bool StripFrame(IntPtr h)
    {
        long st = Win32.GetWindowLongPtr(h, Win32.GWL_STYLE).ToInt64();
        long want = (st & Win32.WS_VISIBLE) | Win32.WS_POPUP | WS_CLIPSIBLINGS | WS_CLIPCHILDREN;
        if (st == want) return false;
        Win32.SetWindowLongPtr(h, Win32.GWL_STYLE, new IntPtr(want));
        Win32.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_FRAMECHANGED);
        return true;
    }

    static IntPtr Proc(IntPtr h, uint msg, IntPtr wp, IntPtr lp, UIntPtr id, IntPtr data)
    {
        if (s_state.TryGetValue(h, out var st)) {
            switch (msg) {
                case 0x0014 when st.Erase:   // WM_ERASEBKGND
                    if (GetClientRect(h, out var rc)) FillRect(wp, ref rc, GetStockObject(4 /* BLACK_BRUSH */));
                    return new IntPtr(1);
                case 0x0083 when st.NcCalc:  // WM_NCCALCSIZE: client = window, no frame line at all
                    return IntPtr.Zero;
                case 0x0082:                 // WM_NCDESTROY (comctl32 removes the subclass itself)
                    s_state.Remove(h);
                    st.Display?.Gone();
                    break;
                case 0x02E0 when st.Display != null: {   // WM_DPICHANGED: WinUI takes the new scale, and the size stays until its own surface places it
                    IntPtr res;
                    if (GetWindowRect(h, out var own)) {
                        IntPtr keep = Marshal.AllocHGlobal(Marshal.SizeOf<Win32.RECT>());
                        try { Marshal.StructureToPtr(own, keep, false); res = DefSubclassProc(h, msg, wp, keep); }
                        finally { Marshal.FreeHGlobal(keep); }
                    }
                    else res = DefSubclassProc(h, msg, wp, lp);
                    st.Display.Heard($"WM_DPICHANGED {wp.ToInt64() & 0xFFFF}");
                    return res;
                }
                case 0x007E when st.Display != null: {   // WM_DISPLAYCHANGE: every top-level window hears it, a hidden one too
                    IntPtr res = DefSubclassProc(h, msg, wp, lp);
                    st.Display.Heard("WM_DISPLAYCHANGE");
                    return res;
                }
            }
        }
        return DefSubclassProc(h, msg, wp, lp);
    }

    /// Clicks and moves outside the shape go to whatever is below, any process (popup spike 5). Window
    /// pixels, relative to the window; re-apply after every resize. +1 px keeps the anti-aliased corner.
    public static bool ClipToShape(IntPtr h, int x, int y, int w, int hgt, int radius)
    {
        IntPtr rgn = CreateRoundRectRgn(x, y, x + w + 1, y + hgt + 1, radius * 2, radius * 2);
        return rgn != IntPtr.Zero && SetWindowRgn(h, rgn, true) != 0;   // the system owns the region from here
    }
}
