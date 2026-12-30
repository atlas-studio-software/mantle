using System;
using System.Threading;

namespace Mantle.App.Surfaces.Screenshot;

/// <summary>The screenshot card's window, for the capture overlay: it is left out of the windows you can pick
/// (screenshot.surface's "windows"). Any thread; <see cref="Changed"/> is raised on the card's UI thread.</summary>
internal static class ShotCardWindow
{
    static long s_hwnd, s_shadow;

    /// Zero while there is no window (nothing captured lately: the card's window is made for a card and closed after it).
    public static IntPtr Hwnd => new(Interlocked.Read(ref s_hwnd));

    /// The card's shadow, a window of its own (ClickThroughPicture); zero while there is none.
    public static IntPtr Shadow => new(Interlocked.Read(ref s_shadow));

    /// The window was made or closed.
    public static event Action? Changed;

    internal static void Set(IntPtr hwnd, IntPtr shadow)
    {
        Interlocked.Exchange(ref s_shadow, shadow.ToInt64());
        if (Interlocked.Exchange(ref s_hwnd, hwnd.ToInt64()) != hwnd.ToInt64()) Changed?.Invoke();
    }
}
