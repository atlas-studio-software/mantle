// QuietShow.cs - the one road by which a window that Mantle shows by itself comes on the screen: without taking the front, the
// first time too. A full-screen game that loses the front for a moment minimizes itself or drops out of full screen, and
// handing the front back afterwards does not undo that. The rule is Mantle.Core FirstShow; how a window that came this way
// hears its keys once a person asks for them is KeysHome.cs.
using System;
using System.Collections.Generic;
using Mantle.App.Native;
using Mantle.Core.Platform;
using Microsoft.UI.Xaml;

namespace Mantle.App.Shell.Windowing;

internal static class QuietShow
{
    /// UI thread only, as every window is. A window leaves when it closes.
    static readonly Dictionary<IntPtr, (Window Win, FirstShow First)> s_windows = new();

    /// Puts the window on the screen. `name` is the log's word for it.
    public static void Show(Window win, IntPtr h, FrontKind kind, string name)
    {
        if (!s_windows.TryGetValue(h, out var w) || !ReferenceEquals(w.Win, win))
        {
            s_windows[h] = w = (win, new FirstShow(kind));
            win.Closed += (_, _) => { if (s_windows.TryGetValue(h, out var now) && ReferenceEquals(now.Win, win)) s_windows.Remove(h); };
            if (kind != FrontKind.Never) KeysHome.Watch(win, h, name);
        }
        switch (w.First.Show())
        {
            case ShowRoad.FirstActive: win.Activate(); return;
            case ShowRoad.AgainInactive: Win32.ShowWindow(h, Win32.SW_SHOWNOACTIVATE); return;
        }
        IntPtr over = Win32.GetForegroundWindow();
        win.AppWindow.Show(false);
        // only a net, for a Windows that gives it the front anyway: said in the log, because a game has already felt it
        if (over == IntPtr.Zero || over == h || Win32.GetForegroundWindow() != h) return;
        bool back = Win32.SetForegroundWindow(over);
        Host.Log.Line($"{name}: Windows put it in front although it was shown without that; " + (back ? "the front was handed back" : "the front could NOT be handed back"));
    }

    /// --test only: this app's visible window of that title, put in front on purpose. The tests that a show leaves the front
    /// alone (FrontKeptTests) prove with it that a window taking the front there would have been counted.
    public static string FrontOnPurpose(string title)
    {
        IntPtr at = Mine(title);
        if (at == IntPtr.Zero) return "no visible window of that title";
        bool did = Win32.SetForegroundWindow(at);
        return (did ? "put in front" : "Windows refused it the front") + (Win32.GetForegroundWindow() == at ? ", and it is there" : ", and another window is there");
    }

    /// --test only: this app's visible window of that title, or zero.
    public static IntPtr Mine(string title)
    {
        IntPtr at = IntPtr.Zero;
        Win32.EnumWindows((h, _) =>
        {
            Win32.GetWindowThreadProcessId(h, out uint pid);
            if (pid != (uint)Environment.ProcessId || !Win32.IsWindowVisible(h) || Win32.WindowText(h) != title) return true;
            at = h;
            return false;
        }, IntPtr.Zero);
        return at;
    }
}
