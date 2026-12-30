// WindowFrame.cs - the system frame of Mantle's own windows, and the one way they leave the screen.
//
// Task Manager, Settings, Files, Wallpapers, the clips gallery and the player keep the system's border (resize grips, shadow,
// round corners) and spread it over the whole window (TransparentBackdrop.MakeSeeThrough). So a whole sheet of system frame lies
// under the island. It is light unless the window asks for the dark one, and it is all that is left where the window was once
// the island has faded: a white rectangle for a moment after every close (and before the island is there, on opening).
//   - Off / BackAfter: no frame while the island comes or goes. Without the frame bits the window is see-through, as the pop-ups are.
//   - Keep / Close: off the screen first (cloaked, then hidden: neither plays a motion of Windows'), only then torn down.
//   - Theme: the dark frame in the dark theme, for what is at rest (the corners outside the island).
// UI thread only.
using System;
using System.Collections.Generic;
using Mantle.App.Native;
using Microsoft.UI.Xaml;

namespace Mantle.App.Shell.Windowing;

internal static class WindowFrame
{
    const long Bits = Win32.WS_CAPTION | Win32.WS_THICKFRAME | Win32.WS_SYSMENU | Win32.WS_MINIMIZEBOX | Win32.WS_MAXIMIZEBOX;
    const int SwHide = 0;

    /// The windows whose frame is off: the bits they had, and which turn it is (a motion that was overtaken puts nothing back).
    static readonly Dictionary<IntPtr, (long Had, int Turn)> s_off = new();
    static int s_turn;

    /// <summary>The frame of a dark window is dark. The four corners outside the island were solid white in the dark theme on a PC
    /// where Windows does not round the window; asking for the dark frame ended it. A caption colour of "none" is taken by
    /// Windows and changes nothing (it is for borders only).</summary>
    public static void Theme(IntPtr h, bool dark, Action<string> log)
    {
        int on = dark ? 1 : 0;
        int r = Win32.DwmSetWindowAttribute(h, Win32.DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, 4);
        if (r < 0) log($"no dark frame: refused (0x{r:X8}), the window's corners may show white");
    }

    /// <summary>The frame goes and nothing else changes: same place, same size (the client is the whole window either way), still
    /// maximised or minimised. Called before a show, and before an island sinks out. Twice is as good as once.</summary>
    public static void Off(IntPtr h)
    {
        if (h == IntPtr.Zero || !Win32.IsWindow(h)) return;
        long now = Win32.GetWindowLongPtr(h, Win32.GWL_STYLE).ToInt64();
        long had = s_off.TryGetValue(h, out var o) ? o.Had : now & (Bits | Win32.WS_POPUP);
        s_off[h] = (had, ++s_turn);
        Motions(h, false);
        Style(h, now, (now & ~Bits) | Win32.WS_POPUP);
    }

    /// <summary>For a window that was just shown (the presenter puts frame bits back at a show): the frame off again, and what
    /// brings it back once the island is there. That does nothing if the window started to close, or went, meanwhile.</summary>
    public static Action BackAfter(IntPtr h)
    {
        Off(h);
        int turn = s_turn;
        return () => { if (s_off.TryGetValue(h, out var o) && o.Turn == turn) Back(h); };
    }

    static void Back(IntPtr h)
    {
        if (!s_off.Remove(h, out var o) || !Win32.IsWindow(h)) return;
        long now = Win32.GetWindowLongPtr(h, Win32.GWL_STYLE).ToInt64();
        Style(h, now, (now & ~(Bits | Win32.WS_POPUP)) | o.Had);
        Motions(h, true);
    }

    /// <summary>Off the screen at once, and it stays made for the next open, with its frame back on and nothing cloaked.</summary>
    public static void Keep(IntPtr h)
    {
        Hide(h);
        Back(h);
        WindowKinds.Cloak(h, false);
    }

    /// <summary>Off the screen in one step. The keyboard goes to the window behind, as it does when a window is destroyed.</summary>
    public static void Hide(IntPtr h)
    {
        if (h == IntPtr.Zero || !Win32.IsWindowVisible(h)) return;
        Motions(h, false);
        WindowKinds.Cloak(h, true);
        Win32.ShowWindow(h, SwHide);
    }

    /// <summary>Off the screen, then closed. Call it BEFORE the island's layers are released: nothing of the taking down is seen.
    /// False = it was gone already.</summary>
    public static bool Close(Window? win)
    {
        if (win == null) return true;
        try {
            IntPtr h = WinRT.Interop.WindowNative.GetWindowHandle(win);
            Hide(h);
            s_off.Remove(h);
            win.Close();
            return true;
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException) { return false; }
    }

    static void Style(IntPtr h, long now, long want)
    {
        if (now == want) return;
        Win32.SetWindowLongPtr(h, Win32.GWL_STYLE, new IntPtr(want));
        Win32.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_FRAMECHANGED);
    }

    /// Windows' own fade of a window that is shown or hidden: off while Mantle plays its own.
    static void Motions(IntPtr h, bool on) { int off = on ? 0 : 1; Win32.DwmSetWindowAttribute(h, Win32.DWMWA_TRANSITIONS_FORCEDISABLED, ref off, 4); }
}
