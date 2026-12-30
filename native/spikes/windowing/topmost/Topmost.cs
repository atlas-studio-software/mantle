// Topmost.cs - which way makes Windows give WS_EX_TOPMOST to a window of a process that was refused it (../README.md, risk 1).
// Compiled by topmost.ps1 with the in-box csc (C# 5). CLOUD ONLY: it opens windows and sends input.
//   Topmost.exe way <0..4> <dir>     the process that plays Mantle; writes <dir>\way.txt, and <dir>\ready when it wants the other app
//   Topmost.exe front <dir>          an ordinary maximized window of another process, brought to the front
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class Topmost
{
    delegate IntPtr WndProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASS { public uint style; public WndProc proc; public int cls, wnd; public IntPtr inst, icon, cursor, brush; public string menu, name; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr h; public uint m; public IntPtr w, l; public uint t; public POINT p; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint data, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public MOUSEINPUT mi; }
    [StructLayout(LayoutKind.Sequential)] struct MSLL { public POINT pt; public uint data, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct LASTINPUT { public uint size, time; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassW(ref WNDCLASS c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr DefWindowProcW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtrW(IntPtr h, int i);
    [DllImport("user32.dll")] static extern IntPtr SetWindowLongPtrW(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool on);
    [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr h);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] i, int size);
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUT i);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern bool SystemParametersInfoW(uint a, uint b, ref uint v, uint f);
    [DllImport("user32.dll")] static extern bool PeekMessageW(out MSG m, IntPtr h, uint a, uint b, uint r);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref MSG m);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookExW(int id, HookProc p, IntPtr mod, uint tid);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int c, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string n);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

    static readonly IntPtr TOPMOST = new IntPtr(-1);
    const uint NoMove = 0x1 | 0x2 | 0x10;   // NOSIZE NOMOVE NOACTIVATE
    static WndProc s_proc = DefWindowProcW;   // kept alive
    static string s_dir;
    static readonly StringBuilder s_log = new StringBuilder();
    static readonly List<string> s_sum = new List<string>();

    static void Say(string s) { s_log.AppendLine(s); }
    static bool Bit(IntPtr h) { return (GetWindowLongPtrW(h, -20).ToInt64() & 8) != 0; }
    static string OnOff(bool b) { return b ? "ON" : "off"; }
    static uint Pid(IntPtr h) { uint p; GetWindowThreadProcessId(h, out p); return p; }
    static string Class(IntPtr h) { if (h == IntPtr.Zero) return "(none)"; var s = new StringBuilder(128); GetClassNameW(h, s, 128); return s.ToString(); }
    static uint LastInput() { var i = new LASTINPUT { size = 8 }; return GetLastInputInfo(ref i) ? i.time : 0; }
    static void Pump(int ms)
    {
        var t = Stopwatch.StartNew();
        do { MSG m; while (PeekMessageW(out m, IntPtr.Zero, 0, 0, 1)) DispatchMessageW(ref m); Thread.Sleep(5); } while (t.ElapsedMilliseconds < ms);
    }
    static void State(string when)
    {
        IntPtr fg = GetForegroundWindow(); uint lockMs = 0; SystemParametersInfoW(0x2000, 0, ref lockMs, 0);
        Say(when + ": in front " + Class(fg) + (fg == IntPtr.Zero ? "" : " of " + Name(Pid(fg))) + ", last input " + unchecked((uint)Environment.TickCount - LastInput()) + " ms ago, foreground lock " + lockMs + " ms");
    }
    static string Name(uint pid) { try { return pid == (uint)Process.GetCurrentProcess().Id ? "this process" : Process.GetProcessById((int)pid).ProcessName; } catch (Exception) { return "a process that ended"; } }

    static void Class(string name, IntPtr brush)
    {
        var c = new WNDCLASS { proc = s_proc, inst = GetModuleHandleW(null), brush = brush, name = name };
        RegisterClassW(ref c);
    }
    static int s_x = 100;
    /// A window as Mantle's: a pop-up without a button on the taskbar that is never activated, shown without activation.
    static IntPtr Make(bool born)
    {
        IntPtr h = CreateWindowExW(0x08000000u | 0x80u | (born ? 8u : 0u), "TopmostProbe", "probe", 0x80000000u, s_x, 300, 60, 60, IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
        s_x += 80;
        ShowWindow(h, 8 /* SHOWNA */);
        return h;
    }
    static bool Plain(IntPtr h, string what)
    {
        bool said = SetWindowPos(h, TOPMOST, 0, 0, 0, 0, NoMove);
        bool on = Bit(h);
        Say(what + ": Windows says " + (said ? "yes" : "no") + ", the bit is " + OnOff(on));
        return on;
    }
    static bool Empty() { var i = new INPUT[1]; return SendInput(1, i, Marshal.SizeOf(typeof(INPUT))) == 1; }
    static string At(IntPtr h, int x)
    {
        IntPtr on = WindowFromPoint(new POINT { X = x + 30, Y = 330 });
        return on == h ? "OURS" : Class(on);
    }

    static int Way(int way)
    {
        Class("TopmostProbe", new IntPtr(6));
        State("at the start");
        int xc = s_x; IntPtr control = Make(false);
        bool c = Plain(control, "the control window, plain call");
        Pump(300);
        Say("the control window 300 ms later: " + OnOff(Bit(control)));
        s_sum.Add("control " + OnOff(c));

        int xt = s_x; IntPtr treated = IntPtr.Zero;
        if (way == 1) {
            treated = Make(true);
            Say("born with the style: " + OnOff(Bit(treated)));
            s_sum.Add("born " + OnOff(Bit(treated)));
        }
        else if (way == 2 || way == 4) {
            treated = Make(false);
            s_sum.Add("again-before " + OnOff(Plain(treated, "the treated window, plain call")));
            bool sent = Empty();
            bool on = Plain(treated, "after the empty mouse input (sent " + sent + "), at once");
            var t = Stopwatch.StartNew();
            while (!on && t.ElapsedMilliseconds < 1000) { Pump(10); SetWindowPos(treated, TOPMOST, 0, 0, 0, 0, NoMove); on = Bit(treated); }
            Say("after the empty mouse input: " + OnOff(on) + " after " + t.ElapsedMilliseconds + " ms");
            s_sum.Add("empty-input " + OnOff(on) + " " + t.ElapsedMilliseconds + "ms");
        }
        else if (way == 3) {
            treated = Make(false);
            s_sum.Add("again-before " + OnOff(Plain(treated, "the treated window, plain call")));
            IntPtr fg = GetForegroundWindow(); uint pid, to = fg == IntPtr.Zero ? 0 : GetWindowThreadProcessId(fg, out pid), me = GetCurrentThreadId();
            bool did = to != 0 && to != me && !IsHungAppWindow(fg) && AttachThreadInput(me, to, true);
            bool on = Plain(treated, "attached (" + did + ") to " + Class(fg));
            if (did) AttachThreadInput(me, to, false);
            Say("detached: " + OnOff(Bit(treated)));
            s_sum.Add("attach(" + did + ") " + OnOff(Bit(treated)));
        }
        int xs = s_x; IntPtr second = Make(false);
        bool s2 = Plain(second, "a second window, plain call");
        s_sum.Add("second " + OnOff(s2));
        if (way == 1) {
            IntPtr owned = Make(false);
            SetWindowLongPtrW(owned, -8, treated);
            Say("owned by the born one, not asked: " + OnOff(Bit(owned)));
            bool o = Plain(owned, "owned by the born one, plain call");
            IntPtr after = Make(false);
            SetWindowPos(after, treated, 0, 0, 0, 0, NoMove);
            Say("put right behind the born one: " + OnOff(Bit(after)));
            IntPtr styled = Make(false);
            SetWindowLongPtrW(styled, -20, new IntPtr(GetWindowLongPtrW(styled, -20).ToInt64() | 8));
            Say("the style written into it: " + OnOff(Bit(styled)));
            s_sum.Add("owned " + OnOff(o) + " behind " + OnOff(Bit(after)) + " written " + OnOff(Bit(styled)));
        }
        State("before the other app");

        File.WriteAllText(Path.Combine(s_dir, "ready"), "");
        var w = Stopwatch.StartNew();
        while (Class(GetForegroundWindow()) != "TopmostFront" && w.ElapsedMilliseconds < 20000) Pump(20);
        Pump(700);
        State("the other app came after " + w.ElapsedMilliseconds + " ms");
        bool front = Class(GetForegroundWindow()) == "TopmostFront";
        string tc = At(control, xc), ts = At(second, xs), tt = treated == IntPtr.Zero ? "-" : At(treated, xt);
        Say("at the control window's place: " + tc + "; at the treated one's: " + tt + "; at the second one's: " + ts);
        s_sum.Add("other-in-front " + (front ? "yes" : "NO") + " top-at control " + tc + " treated " + tt + " second " + ts);
        IntPtr third = Make(false);
        s_sum.Add("third(other app in front) " + OnOff(Plain(third, "a third window with the other app in front, plain call")));
        if (way == 0 || way == 1) s_sum.Add("control-asked-again " + OnOff(Plain(control, "the control window asked again")));

        // what an empty mouse input looks like to the rest of the PC (idle timers, a low-level mouse hook, the pointer)
        int heard = 0; string how = "";
        HookProc p = (code, wp, lp) => { if (code >= 0) { heard++; var d = (MSLL)Marshal.PtrToStructure(lp, typeof(MSLL)); how = "message 0x" + wp.ToInt64().ToString("X") + " flags " + d.flags + " at " + d.pt.X + "," + d.pt.Y; } return CallNextHookEx(IntPtr.Zero, code, wp, lp); };
        IntPtr hook = SetWindowsHookExW(14, p, GetModuleHandleW(null), 0);
        Pump(300);
        POINT a, b; GetCursorPos(out a); uint i0 = LastInput(); heard = 0;
        Empty(); Pump(400);
        GetCursorPos(out b);
        string seen = "a low-level mouse hook heard " + heard + (heard > 0 ? " (" + how + ")" : "") + ", last input moved " + (LastInput() != i0) + ", pointer " + a.X + "," + a.Y + " -> " + b.X + "," + b.Y + ", in front " + Class(GetForegroundWindow());
        UnhookWindowsHookEx(hook);
        GC.KeepAlive(p);
        Say("one empty mouse input: " + seen);
        s_sum.Add("[input: " + seen + "]");
        return 0;
    }

    static int Front()
    {
        Class("TopmostFront", new IntPtr(2));
        IntPtr h = CreateWindowExW(0, "TopmostFront", "Other app", 0x00CF0000u, 50, 50, 600, 400, IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
        ShowWindow(h, 3 /* MAXIMIZED */);
        string how = "by its own start";
        Pump(1000);
        if (GetForegroundWindow() != h) { SetForegroundWindow(h); Pump(500); how = "by asking"; }
        if (GetForegroundWindow() != h) {   // a person's click on it
            SetCursorPos(500, 500);
            var i = new INPUT[2]; i[0].mi.flags = 2; i[1].mi.flags = 4;
            SendInput(2, i, Marshal.SizeOf(typeof(INPUT))); Pump(500); how = "by a click, which " + (GetForegroundWindow() == h ? "worked" : "did not work");
        }
        File.WriteAllText(Path.Combine(s_dir, "front.txt"), "the other app came to the front " + how);
        var t = Stopwatch.StartNew();
        while (!File.Exists(Path.Combine(s_dir, "way.txt")) && t.ElapsedMilliseconds < 40000) Pump(50);
        return 0;
    }

    static int Main(string[] a)
    {
        s_dir = a[a.Length - 1];
        if (a[0] == "front") return Front();
        try { Way(int.Parse(a[1])); }
        catch (Exception e) { Say(e.ToString()); s_sum.Add("FAILED " + e.GetType().Name); }
        File.WriteAllText(Path.Combine(s_dir, "way.tmp"), s_log + "TOPMOST way " + a[1] + ": " + string.Join(" | ", s_sum.ToArray()));
        File.Move(Path.Combine(s_dir, "way.tmp"), Path.Combine(s_dir, "way.txt"));
        return 0;
    }
}
