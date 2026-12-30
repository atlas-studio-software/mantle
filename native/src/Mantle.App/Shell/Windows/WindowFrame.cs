// WindowFrame.cs - the system frame of Mantle's own windows, and the one way they come to the screen and leave it.
//
// Task Manager, Settings, Files, Wallpapers, the clips gallery and the player keep the system's border (resize grips, shadow,
// round corners) round an island that Mantle draws. Something of the window therefore lies under the island: a solid sheet of
// frame, once, all that was left on the screen when the island had faded by itself: a white (light) or black (dark) rectangle
// for a quarter of a second at every close, and before the island was there at every open. The first two keep that away, and either
// is enough by itself:
//   - Make: nothing is drawn under the island (TransparentBackdrop.MakeFramedSeeThrough), at rest too: the four corners outside it.
//   - Unseen / Arrive / Leave: the window comes and goes as ONE picture, blended by Windows. The island is never taken away from
//     over what lies under it, whatever that is on some other PC: it stands still and whole while the window fades.
//   - Keep / Close: off the screen first (cloaked, then hidden: neither plays a motion of Windows'), only then torn down.
//   - Theme: the dark frame in the dark theme, for what Windows does draw of it.
// The frame itself is never taken off: snapping, resizing, the taskbar and the window order know the same window all the time.
// UI thread only.
using System;
using Mantle.App.Native;
using Mantle.App.Shell.Levitate;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Xaml;

namespace Mantle.App.Shell.Windowing;

internal static class WindowFrame
{
    const int SwHide = 0;

    /// <summary>For a window that was just made and not shown: nothing under its island, and a layered window for good (put on and
    /// taken off at each motion, Windows would build the window's picture anew each time). It is not there until it arrives.
    /// <paramref name="quiet"/> = it never is: a test's window, which must not be seen.</summary>
    public static void Make(IntPtr h, bool quiet, Action<string> log)
    {
        if (!TransparentBackdrop.MakeFramedSeeThrough(h, out int hr)) log($"the ground under the window stays solid: refused (0x{hr:X8})");
        Layered(h);
        WindowFade.Add(h, quiet);
    }

    /// <summary>The frame of a dark window is dark. The four corners outside the island were solid white in the dark theme on a PC
    /// where Windows does not round the window; asking for the dark frame ended it. A caption colour of "none" is taken by
    /// Windows and changes nothing (it is for borders only).</summary>
    public static void Theme(IntPtr h, bool dark, Action<string> log)
    {
        int on = dark ? 1 : 0;
        int r = Win32.DwmSetWindowAttribute(h, Win32.DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, 4);
        if (r < 0) log($"no dark frame: refused (0x{r:X8}), the window's corners may show white");
    }

    /// <summary>Before a show: Windows shows the window, with the keyboard and its place in the taskbar, and nothing of it is seen
    /// before <see cref="Arrive"/>.</summary>
    public static void Unseen(IntPtr h)
    {
        Motions(h, false);
        Layered(h);
        WindowFade.Empty(h);
    }

    /// <summary>After a show: the window fades in as one picture from its first drawn frame on, while <paramref name="island"/>
    /// lifts into place in it.</summary>
    public static void Arrive(IntPtr h, UIElement island)
    {
        LevitateMotion.Play(island, WindowMotion.Island, null, 0.5, 0.5);
        WindowFade.Run(h, true, last => { if (last) Motions(h, true); });
    }

    /// <summary>The window fades out as one picture, from however much of it is there; then <paramref name="gone"/>, which takes it off
    /// the screen (<see cref="Keep"/>, <see cref="Hide"/> or <see cref="Close"/>). It always comes, also when the window was opened
    /// again meanwhile: the caller knows which window it let go.</summary>
    public static void Leave(IntPtr h, Action gone)
    {
        Motions(h, false);
        WindowFade.Run(h, false, _ => gone());
    }

    /// <summary>Off the screen at once, and it stays made for the next open: nothing of it there, and nothing cloaked.</summary>
    public static void Keep(IntPtr h)
    {
        Hide(h);
        WindowFade.Empty(h);
        Motions(h, true);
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
            WindowFade.Forget(h);
            win.Close();
            return true;
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException) { return false; }
    }

    static void Layered(IntPtr h)
    {
        long ex = Win32.GetWindowLongPtr(h, Win32.GWL_EXSTYLE).ToInt64();
        if ((ex & Win32.WS_EX_LAYERED) == 0) Win32.SetWindowLongPtr(h, Win32.GWL_EXSTYLE, new IntPtr(ex | Win32.WS_EX_LAYERED));
    }

    /// Windows' own fade of a window that is shown or hidden: off while Mantle plays its own.
    static void Motions(IntPtr h, bool on) { int off = on ? 0 : 1; Win32.DwmSetWindowAttribute(h, Win32.DWMWA_TRANSITIONS_FORCEDISABLED, ref off, 4); }
}
