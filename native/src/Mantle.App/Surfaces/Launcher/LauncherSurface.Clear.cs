using System;
using System.Runtime.InteropServices;
using Mantle.App.Native;

namespace Mantle.App.Surfaces.Launcher;

/// <summary>
/// The room round the island stays see-through. TransparentBackdrop answers the window's ERASE with black (alpha 0); the
/// window's own PAINT still filled what was uncovered with the theme's colour, which showed as white bands in the shadow's
/// room. This window has nothing of its own to paint (all of it is composition), so a paint is the same black.
/// </summary>
internal sealed partial class LauncherSurface
{
    delegate IntPtr PaintProc(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp, UIntPtr id, IntPtr data);
    [StructLayout(LayoutKind.Sequential)] unsafe struct PAINTSTRUCT { public IntPtr Hdc; public int Erase; public Win32.RECT Paint; public int Restore, IncUpdate; public fixed byte Reserved[32]; }
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(IntPtr hwnd, PaintProc proc, UIntPtr id, IntPtr data);
    [DllImport("comctl32.dll")] static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] static extern IntPtr BeginPaint(IntPtr hwnd, out PAINTSTRUCT ps);
    [DllImport("user32.dll")] static extern bool EndPaint(IntPtr hwnd, ref PAINTSTRUCT ps);
    [DllImport("user32.dll")] static extern int FillRect(IntPtr hdc, ref Win32.RECT r, IntPtr brush);
    [DllImport("gdi32.dll")] static extern IntPtr GetStockObject(int i);
    static PaintProc? s_paint;                                              // kept alive: Windows calls it

    static void PaintNothing(IntPtr hwnd)
    {
        s_paint ??= (h, msg, wp, lp, _, _) =>
        {
            if (msg != 0x000F /* WM_PAINT */) return DefSubclassProc(h, msg, wp, lp);
            var dc = BeginPaint(h, out var ps);
            if (dc != IntPtr.Zero) FillRect(dc, ref ps.Paint, GetStockObject(4 /* BLACK_BRUSH */));
            EndPaint(h, ref ps);
            return IntPtr.Zero;
        };
        SetWindowSubclass(hwnd, s_paint, new UIntPtr(0x4C41), IntPtr.Zero);
    }
}
