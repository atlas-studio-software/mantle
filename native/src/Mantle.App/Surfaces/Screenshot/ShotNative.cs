using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Mantle.App.Native;
using Mantle.App.Shell.Windowing;
using Mantle.Core.Features.Screenshot;

namespace Mantle.App.Surfaces.Screenshot;

/// <summary>
/// The Win32 calls the capture overlay needs and nobody else has. Everything is in PHYSICAL pixels (the process is
/// per-monitor aware v2). Nothing here ever returns a window title: only a class and an exe's file name (SHOT-414).
/// </summary>
internal static class ShotNative
{
    delegate bool MonitorProc(IntPtr mon, IntPtr dc, ref Win32.RECT r, IntPtr data);

    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc proc, IntPtr data);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Win32.RECT r);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Win32.POINT p);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Win32.POINT p);
    [DllImport("dwmapi.dll")] static extern int DwmFlush();

    const uint ProcessQueryLimited = 0x1000, GaRoot = 2, SwpShowWindow = 0x40;
    public const int SwHide = 0;

    /// Every monitor's exact rect, primary or not, in the order Windows gives them.
    public static List<PxRect> Monitors()
    {
        var all = new List<PxRect>(2);
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr _, IntPtr _, ref Win32.RECT r, IntPtr _) =>
        {
            all.Add(new PxRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top));
            return true;
        }, IntPtr.Zero);
        return all;
    }

    public static PxRect? RectOf(IntPtr h) =>
        GetWindowRect(h, out var r) ? new PxRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top) : null;

    /// The top-level window at a physical point (a WinUI window's content is a child window, so the root is what counts).
    public static IntPtr At(int x, int y)
    {
        var h = WindowFromPoint(new Win32.POINT { X = x, Y = y });
        return h == IntPtr.Zero ? h : Win32.GetAncestor(h, GaRoot);
    }

    public static (int X, int Y)? Cursor() => GetCursorPos(out var p) ? (p.X, p.Y) : null;

    /// Waits for DWM's next composed frame. Blocks, so never on the UI thread.
    public static void Flush() { _ = DwmFlush(); }

    public static string ClassOf(IntPtr h)
    {
        if (h == IntPtr.Zero) return "";
        var sb = new StringBuilder(256);
        return Win32.GetClassNameW(h, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }

    /// "explorer.exe": the file name only, never the path. Null when Windows does not say.
    public static string? ExeOf(IntPtr h)
    {
        if (h == IntPtr.Zero) return null;
        Win32.GetWindowThreadProcessId(h, out uint pid);
        if (pid == 0) return null;
        var p = Win32.OpenProcess(ProcessQueryLimited, false, pid);
        if (p == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int n = sb.Capacity;
            return Win32.QueryFullProcessImageNameW(p, 0, sb, ref n) ? Path.GetFileName(sb.ToString()) : null;
        }
        finally { Win32.CloseHandle(p); }
    }

    /// "class X" (or that Windows gives none), for a reason a person can read.
    public static string Name(IntPtr h) => ClassOf(h) is { Length: > 0 } c ? $"class {c}" : "no class";

    /// Places a window at an exact physical rect on top of everything, without giving it the keyboard. True when it is there.
    public static bool Place(IntPtr h, PxRect r, bool show)
    {
        uint flags = Win32.SWP_NOACTIVATE | (show ? SwpShowWindow : 0);
        for (int i = 0; i < 2; i++)
        {
            Win32.SetWindowPos(h, Win32.HWND_TOPMOST, r.X, r.Y, r.W, r.H, flags);
            // Crossing to a monitor with another scale sends WM_DPICHANGED, and WinUI may resize the window to its suggested
            // rect: placing it a second time, on the new monitor, sticks.
            if (RectOf(h) == r) return true;
        }
        return RectOf(h) == r;
    }

    public static double ScaleOf(IntPtr h) { uint d = Win32.GetDpiForWindow(h); return d == 0 ? 1 : d / 96.0; }

    public static bool Topmost(IntPtr h) => WindowKinds.IsTopmost(h);
}
