// TopBand.cs - into the always-on-top windows when Windows only says it did (BAR-031, WIN-001). SetWindowPos(HWND_TOPMOST) from
// a program that is not in front can answer "done" and leave WS_EX_TOPMOST off: the bar then stands among the ordinary windows
// and the next one that opens lies over it. So the bit is read back, and a window it is missing from is put in another way.
using System;
using System.Runtime.InteropServices;
using Mantle.App.Native;

namespace Mantle.App.Shell.Windowing;

internal static class TopBand
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);

    const uint Stay = Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE;

    /// Puts the window among the always-on-top ones, without the front, and says how it got there ("" = it did not).
    /// On the window's own thread.
    public static string Enter(IntPtr h)
    {
        if (WindowKinds.IsTopmost(h)) return "it was already";
        Win32.SetWindowPos(h, Win32.HWND_TOPMOST, 0, 0, 0, 0, Stay);
        if (WindowKinds.IsTopmost(h)) return "asked for";
        // a window MADE always-on-top is one, whoever is in front; the bar is then put right behind it
        IntPtr first = CreateWindowExW(0x8 /* WS_EX_TOPMOST */ | (uint)Win32.WS_EX_TOOLWINDOW | (uint)Win32.WS_EX_NOACTIVATE, "Static", "", unchecked((uint)Win32.WS_POPUP), 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (first == IntPtr.Zero) return "";
        try
        {
            Win32.SetWindowPos(h, first, 0, 0, 0, 0, Stay);
            if (WindowKinds.IsTopmost(h)) return "put behind one that was made so";
            WindowKinds.SetOwner(h, first);
            try { Win32.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, Stay); }
            finally { WindowKinds.SetOwner(h, IntPtr.Zero); }
            return WindowKinds.IsTopmost(h) ? "owned for a moment by one that was made so" : "";
        }
        finally { DestroyWindow(first); }
    }
}
