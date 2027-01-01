// Focus.cs - a click on an app cell: bring it forward, or minimize it if it is already in front
// (the Windows taskbar's rule, and the sidecar's Windows.Toggle).
//
// Why this is simpler than the sidecar's Focus: there, the click lands in Electron and the
// SetForegroundWindow call is made by ANOTHER process (the sidecar), which Windows' foreground
// lock may refuse, hence its AttachThreadInput ladder on a helper thread with a time budget. Here
// the process that received the click is the one that asks, so Windows allows it outright. The
// attach fallback is kept for the case where it does not.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Mantle.App.Native;

internal static class Focus
{
    public static string Toggle(AppEntry app)
    {
        if (app.Windows.Count == 0) return "no window";
        IntPtr fg = Win32.GetForegroundWindow();
        IntPtr target = app.Windows.Contains(fg) ? fg : app.Windows[0];
        if (target == fg && !Win32.IsIconic(target)) {
            Win32.ShowWindow(target, Win32.SW_MINIMIZE);
            return "minimized";
        }
        return Raise(target);
    }

    /// Puts it in front; one of Mantle's own windows then hears its keys, whichever way Windows gave it the front (KeysHome).
    public static string Raise(IntPtr hwnd)
    {
        string how = ToFront(hwnd);
        Mantle.App.Shell.Windowing.KeysHome.Raised(hwnd);
        return how;
    }

    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetLastActivePopup(IntPtr hwnd);

    /// Another window is in front and this one takes no input: a dialog of its own waits for an answer.
    public static bool WaitsForDialog(IntPtr hwnd) => Win32.IsWindow(hwnd) && !IsWindowEnabled(hwnd) && Win32.GetForegroundWindow() != hwnd;

    static string ToFront(IntPtr hwnd)
    {
        if (!Win32.IsWindow(hwnd)) return "window gone";
        if (Win32.IsIconic(hwnd)) Win32.ShowWindow(hwnd, Win32.SW_RESTORE);
        // a window behind its own dialog is really the dialog (the sidecar's ActivationTarget)
        if (!IsWindowEnabled(hwnd) && GetLastActivePopup(hwnd) is var box && box != IntPtr.Zero && Win32.IsWindowVisible(box) && IsWindowEnabled(box)) hwnd = box;
        return Ask(hwnd, null).How;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MouseIn { public uint Type, Pad; public int Dx, Dy; public uint Data, Flags, Time, Pad2; public IntPtr Extra; }   // INPUT with its mouse half, x64
    [DllImport("user32.dll")] static extern uint SendInput(uint n, in MouseIn input, int size);

    /// A mouse event that does nothing: no move, no button. Windows gives the front to the process that sent the last input, and
    /// a key that Mantle's helper took is not Mantle's own; with this right before it, the plain call is granted. Only right after
    /// a key of the user's (the time of the last input is then his own anyway). False: Windows took no input from Mantle, as
    /// when a window with more rights is in front.
    public static bool OwnLastInput() => SendInput(1, new MouseIn(), Marshal.SizeOf<MouseIn>()) == 1;

    /// What came of one Ask: the words for the log, the window that was in front before it, and how long each step took.
    internal readonly record struct Asked(string How, IntPtr Before, double PlainMs, double SharedMs);

    /// The two steps on the calling thread. The second one WAITS FOR THE APP IN FRONT: once the two threads share their input,
    /// Windows tells that app's window it loses the front and comes back only when it has answered, and a full-screen game
    /// may change the display mode first. So a window that opens over whatever is there asks from a thread that is not the UI
    /// thread (the capture overlay). `still` is asked before the second step: nobody wants a front that came too late.
    public static Asked Ask(IntPtr hwnd, Func<bool>? still)
    {
        long t0 = Stopwatch.GetTimestamp();
        IntPtr fg = Win32.GetForegroundWindow();
        bool got = Win32.SetForegroundWindow(hwnd);
        double plain = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        if (got) return new("focused", fg, plain, 0);
        if (still?.Invoke() == false) return new("no longer wanted", fg, plain, 0);
        string how = Shared(hwnd);
        return new(how, fg, plain, Stopwatch.GetElapsedTime(t0).TotalMilliseconds - plain);
    }

    static string Shared(IntPtr hwnd)
    {
        IntPtr fg = Win32.GetForegroundWindow();
        uint me = Win32.GetCurrentThreadId();
        uint to = fg == IntPtr.Zero ? 0 : Win32.GetWindowThreadProcessId(fg, out _);
        bool attached = to != 0 && to != me && !Win32.IsHungAppWindow(fg) && Win32.AttachThreadInput(me, to, true);
        try {
            Win32.BringWindowToTop(hwnd);
            return Win32.SetForegroundWindow(hwnd) ? "focused (after attach)" : "Windows refused the foreground change";
        } finally {
            if (attached) Win32.AttachThreadInput(me, to, false);
        }
    }
}
