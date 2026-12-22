using System;
using System.Runtime.InteropServices;
using Mantle.App.Native;

namespace Mantle.App.Surfaces.Launcher;

/// <summary>
/// The room round the island stays see-through. When the window gets another place or size, what it uncovers is new surface
/// that nothing paints (all the launcher draws is composition), and it showed as white bands in the shadow's room. So the
/// window is filled with black (alpha 0) once its new rectangle is settled. An open at the same place fills nothing.
/// </summary>
internal sealed partial class LauncherSurface
{
    [DllImport("user32.dll")] static extern IntPtr GetDCEx(IntPtr hwnd, IntPtr clip, uint flags);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr rgn, uint flags);
    [DllImport("user32.dll")] static extern int FillRect(IntPtr hdc, ref Win32.RECT r, IntPtr brush);
    [DllImport("gdi32.dll")] static extern IntPtr GetStockObject(int i);
    const uint SWP_NOZORDER = 0x0004, SWP_NOCOPYBITS = 0x0100;

    void PutWindow(int x, int y, int w, int h)
    {
        Mantle.App.Surfaces.Bar.Frame.FrameNative.GetWindowRect(_hwnd, out var was);
        bool same = was.Left == x && was.Top == y && was.Right == x + w && was.Bottom == y + h;
        Win32.SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, Win32.SWP_NOACTIVATE | SWP_NOZORDER | SWP_NOCOPYBITS);
        if (same) return;
        RedrawWindow(_hwnd, IntPtr.Zero, IntPtr.Zero, 0x0001 | 0x0004 | 0x0080 | 0x0100);   // invalidate, erase, children too, now: nothing is painted after the fill
        var dc = GetDCEx(_hwnd, IntPtr.Zero, 0x2 /* DCX_CACHE: not clipped to the children */);
        if (dc == IntPtr.Zero) { _ctx.Log.Line("the room round the launcher could not be cleared"); return; }
        var all = new Win32.RECT { Left = 0, Top = 0, Right = w, Bottom = h };
        FillRect(dc, ref all, GetStockObject(4 /* BLACK_BRUSH */));
        ReleaseDC(_hwnd, dc);
    }
}
