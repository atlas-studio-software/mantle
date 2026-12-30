using System;
using System.Runtime.InteropServices;
using Mantle.App.Native;
using Mantle.App.Surfaces.Osd;
using Microsoft.UI.Dispatching;

namespace Mantle.App.Shell.Windowing;

/// <summary>A window that stays made while it is not shown keeps up with the scale of its display: it hears that the display changed
/// (WindowKinds.Proc) and, when Windows left it at the old scale, it is made to read the new one. Nothing runs between changes.</summary>
internal static class WindowScale
{
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Win32.RECT r);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    const uint Flags = Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER;

    /// The dots per inch of the display the window is on or nearest to; 0 when Windows does not say.
    static uint OfDisplay(IntPtr h) =>
        MonitorFromWindow(h, 2 /* nearest */) is var m && m != IntPtr.Zero && Win32.GetDpiForMonitor(m, 0, out uint x, out _) == 0 ? x : 0;

    /// True when the window has the scale of its display, or has it now. Windows reads a window's scale again when it moves or
    /// changes its size: one pixel taller and back first, then off the screen and back. It ends where it was.
    public static bool Follow(IntPtr h, Action<string> say)
    {
        uint has = Win32.GetDpiForWindow(h), want = OfDisplay(h);
        if (has == 0 || want == 0 || has == want) return true;
        if (!GetWindowRect(h, out var r)) return false;
        int w = r.Right - r.Left, t = r.Bottom - r.Top;
        void Back() => Win32.SetWindowPos(h, IntPtr.Zero, r.Left, r.Top, w, t, Flags);
        Win32.SetWindowPos(h, IntPtr.Zero, r.Left, r.Top, w, t + 1, Flags);
        Back();
        string how = "a pixel taller and back";
        if (Win32.GetDpiForWindow(h) != want)
        {
            Win32.SetWindowPos(h, IntPtr.Zero, GetSystemMetrics(76) + GetSystemMetrics(78) + 64, r.Top, w, t, Flags);   // right of every display
            Back();
            how = "off the screen and back";
        }
        uint now = Win32.GetDpiForWindow(h);
        say(now == want ? $"Windows left it at {has} dpi on a display of {want}; it has read it again ({how})"
                        : $"Windows keeps it at {now} dpi on a display of {want}, moved or not");
        return now == want;
    }

    /// <summary>What a window does when its display changed: at once, and once more when the burst of messages is over, because the
    /// first can come before the display has its new scale.</summary>
    internal sealed class Ear(DispatcherQueue queue, string what, Action<string> changed)
    {
        const int SettledMs = 500;
        bool _posted, _gone;
        DispatcherQueueTimerHandle? _late;

        public void Heard(string why)
        {
            if (_gone) return;
            if (!_posted)
                _posted = queue.PostUi(what + ": its display changed", DispatcherQueuePriority.High, () => { _posted = false; if (!_gone) changed(why); });
            _late?.Dispose();
            _late = new DispatcherQueueTimerHandle(queue, SettledMs, () => { _late = null; if (!_gone) changed(why + ", settled"); });
        }

        public void Gone() { _gone = true; _late?.Dispose(); _late = null; }
    }
}
