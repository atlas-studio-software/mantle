using System;
using System.Runtime.InteropServices;
using Mantle.App.Native;

namespace Mantle.App.Surfaces.Launcher;

/// <summary>
/// The room round the island stays see-through. All the launcher draws is composition, so what the window's own surface
/// holds shows through wherever that is clear, and a window that was just shown could hold white there (bands in the
/// shadow's room). It is filled with black (alpha 0) right after the show: a hidden window has nothing to draw on.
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
        Win32.SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, Win32.SWP_NOACTIVATE | SWP_NOZORDER | SWP_NOCOPYBITS);
        if (_shown) ClearRoom();
    }

    void ClearRoom()
    {
        RedrawWindow(_hwnd, IntPtr.Zero, IntPtr.Zero, 0x0001 | 0x0004 | 0x0080 | 0x0100);   // invalidate, erase, children too, now: nothing is painted after the fill
        var dc = GetDCEx(_hwnd, IntPtr.Zero, 0x2 /* DCX_CACHE: not clipped to the children */);
        if (dc == IntPtr.Zero) { _ctx.Log.Line("the room round the launcher could not be cleared"); return; }
        Mantle.App.Surfaces.Bar.Frame.FrameNative.GetWindowRect(_hwnd, out var r);
        var all = new Win32.RECT { Left = 0, Top = 0, Right = r.Right - r.Left, Bottom = r.Bottom - r.Top };
        FillRect(dc, ref all, GetStockObject(4 /* BLACK_BRUSH */));
        ReleaseDC(_hwnd, dc);
    }
}
