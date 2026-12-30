// FlashLab.cs - THROWAWAY (lane flash2): what a closing window leaves on the screen, tried with one change at a time.
// Off unless MANTLE_FLASH_LAB names a file with the flags of the next window. Never shipped.
using System;
using System.Runtime.InteropServices;
using System.Text;
using Mantle.App.Native;
using Microsoft.UI.Dispatching;

namespace Mantle.App.Shell.Windowing;

internal static class FlashLab
{
    static readonly string? s_path = Environment.GetEnvironmentVariable("MANTLE_FLASH_LAB");
    public static bool On => !string.IsNullOrEmpty(s_path);
    static string[] s_flags = Array.Empty<string>();
    static bool Has(string f) => Array.IndexOf(s_flags, f) >= 0;
    static Action<string> s_log = _ => { };

    [StructLayout(LayoutKind.Sequential)] struct MARGINS { public int l, r, t, b; }
    [StructLayout(LayoutKind.Sequential)] struct BLUR { public uint flags; public int enable; public IntPtr rgn; public int max; }
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS m);
    [DllImport("dwmapi.dll")] static extern int DwmEnableBlurBehindWindow(IntPtr h, ref BLUR b);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] static extern IntPtr CreateSolidBrush(uint bgr);
    [DllImport("gdi32.dll")] static extern IntPtr GetStockObject(int i);
    [DllImport("user32.dll")] static extern int FillRect(IntPtr hdc, ref Win32.RECT r, IntPtr brush);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out Win32.RECT r);
    [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr h, IntPtr r, IntPtr rgn, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern IntPtr GetClassLongPtrW(IntPtr h, int i);
    [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr h, out uint key, out byte alpha, out uint flags);
    delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp, UIntPtr id, IntPtr data);
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, IntPtr data);
    [DllImport("comctl32.dll")] static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp);
    static SubclassProc? s_sub;
    static int s_erased, s_calc, s_styled, s_dwm;

    static void Extend(IntPtr h, int by) { var m = new MARGINS { l = by, r = by, t = by, b = by }; int hr = DwmExtendFrameIntoClientArea(h, ref m); s_log($"flashlab {Environment.TickCount64} margins {by}: 0x{hr:X8}"); }
    /// Per-pixel see-through without the sheet of glass: "blur behind" on, over a region that is outside the window.
    static void Clear(IntPtr h)
    {
        IntPtr rgn = CreateRectRgn(-2, -2, -1, -1);
        var b = new BLUR { flags = 1 | 2, enable = 1, rgn = rgn };
        int hr = DwmEnableBlurBehindWindow(h, ref b);
        DeleteObject(rgn);
        s_log($"flashlab {Environment.TickCount64} blur-behind, empty region: 0x{hr:X8}");
    }
    static void Redraw(IntPtr h) => RedrawWindow(h, IntPtr.Zero, IntPtr.Zero, 0x0001 | 0x0004 | 0x0100 | 0x0200);   // INVALIDATE ERASE UPDATENOW ERASENOW
    static void Layered(IntPtr h, byte alpha)
    {
        long ex = Win32.GetWindowLongPtr(h, Win32.GWL_EXSTYLE).ToInt64();
        if ((ex & Win32.WS_EX_LAYERED) == 0) Win32.SetWindowLongPtr(h, Win32.GWL_EXSTYLE, new IntPtr(ex | Win32.WS_EX_LAYERED));
        Win32.SetLayeredWindowAttributes(h, 0, alpha, Win32.LWA_ALPHA);
    }

    public static void Say(IntPtr h, string when)
    {
        if (!On) return;
        var sb = new StringBuilder();
        for (IntPtr c = GetWindow(h, 5); c != IntPtr.Zero; c = GetWindow(c, 2))
        {
            var n = new StringBuilder(128); Win32.GetClassNameW(c, n, n.Capacity);
            sb.Append($" [{n} 0x{Win32.GetWindowLongPtr(c, Win32.GWL_STYLE).ToInt64():X8} ex 0x{Win32.GetWindowLongPtr(c, Win32.GWL_EXSTYLE).ToInt64():X8}]");
        }
        int nc = Win32.DwmGetWindowAttribute(h, 1, out int ncOn, 4);
        bool lay = GetLayeredWindowAttributes(h, out _, out byte a, out uint f);
        s_log($"flashlab {Environment.TickCount64} {when}: style 0x{Win32.GetWindowLongPtr(h, Win32.GWL_STYLE).ToInt64():X8} ex 0x{Win32.GetWindowLongPtr(h, Win32.GWL_EXSTYLE).ToInt64():X8} class brush 0x{GetClassLongPtrW(h, -10).ToInt64():X} nc {(nc == 0 ? ncOn : nc)} cloaked {WindowKinds.IsCloaked(h)} layered {(lay ? $"{a} (0x{f:X})" : "no")}; erased {s_erased}, calc {s_calc}, style changes {s_styled}, dwm {s_dwm}; children{(sb.Length == 0 ? " none" : sb)}");
    }

    /// The window is made, nothing shown yet.
    public static void Made(IntPtr h, Action<string> log)
    {
        if (!On) return;
        s_log = log;
        try { s_flags = System.IO.File.ReadAllText(s_path!).Split(' ', StringSplitOptions.RemoveEmptyEntries); } catch (System.IO.IOException) { s_flags = Array.Empty<string>(); }
        s_erased = s_calc = s_styled = s_dwm = 0;
        log($"flashlab {Environment.TickCount64} flags: {string.Join(" ", s_flags)}");
        s_sub = (w, msg, wp, lp, id, data) =>
        {
            if (msg == 0x0014)
            {
                s_erased++;
                if (Has("erase")) { if (GetClientRect(w, out var rc)) { IntPtr b = CreateSolidBrush(0x00FF00FF); FillRect(wp, ref rc, b); DeleteObject(b); } return new IntPtr(1); }
            }
            if (msg == 0x0083) s_calc++;
            if (msg == 0x007D) s_styled++;
            if (msg is 0x031E or 0x031F or 0x0320 or 0x0321) s_dwm++;
            return DefSubclassProc(w, msg, wp, lp);
        };
        SetWindowSubclass(h, s_sub, new UIntPtr(77), IntPtr.Zero);
        if (Has("m0")) Extend(h, 0);
        if (Has("m1")) Extend(h, 1);
        if (Has("blur")) Clear(h);
        if (Has("cap")) { int magenta = 0x00FF00FF; int hr = Win32.DwmSetWindowAttribute(h, 35, ref magenta, 4); log($"flashlab {Environment.TickCount64} caption colour: 0x{hr:X8}"); }
        if (Has("layered")) Layered(h, 255);
        if (Has("popup")) WindowFrame.Off(h);
        Say(h, "made");
    }
    public static void BeforeShow(IntPtr h)
    {
        if (!On) { WindowFrame.Off(h); return; }
        if (!Has("o-bare")) WindowFrame.Off(h);
        Say(h, "before the show");
    }
    public static Action AfterShow(IntPtr h)
    {
        if (!On) return WindowFrame.BackAfter(h);
        Say(h, "after the show");
        Action back = Has("o-bare") ? () => { } : WindowFrame.BackAfter(h);
        if (Has("popup")) back = () => { };
        Say(h, "after the show, the frame off again");
        return () => { back(); Say(h, "open, at rest"); };
    }
    /// The way out. True = the lab plays it.
    public static bool Closing(IntPtr h, Action<bool, Action?> play, Action done)
    {
        if (!On) return false;
        Say(h, "closing");
        if (!Has("c-bare")) WindowFrame.Off(h);
        if (Has("c-ext")) Extend(h, -1);
        if (Has("c-m0")) Extend(h, 0);
        if (Has("c-blur")) Clear(h);
        if (Has("c-redraw")) Redraw(h);
        Say(h, "closing, changed");
        var q = DispatcherQueue.GetForCurrentThread();
        void After(int ms, Action a) { var t = q.CreateTimer(); t.IsRepeating = false; t.Interval = TimeSpan.FromMilliseconds(ms); t.Tick += (s, _) => { s.Stop(); if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; a(); }; t.Start(); }
        void End() { Say(h, "going"); done(); }
        if (Has("fade"))
        {
            // the whole window at once, the island standing still: opaque, then half for a while, then nothing for a while
            Layered(h, 255);
            After(120, () => { Say(h, "layered, still opaque"); Layered(h, 128); After(400, () => { Say(h, "half"); Layered(h, 0); After(400, End); }); });
            return true;
        }
        if (Has("cloak")) { WindowKinds.Cloak(h, true); Say(h, "cloaked"); After(300, End); return true; }
        play(false, () =>
        {
            Say(h, "sunk");
            if (Has("kids")) { for (IntPtr c = GetWindow(h, 5); c != IntPtr.Zero; c = GetWindow(c, 2)) Win32.ShowWindow(c, 0); Say(h, "children hidden"); }
            if (Has("late-redraw")) { After(200, () => { Redraw(h); Say(h, "redrawn late"); After(300, End); }); return; }
            After(400, End);
        });
        return true;
    }
}
