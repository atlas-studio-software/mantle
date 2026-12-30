// QuietShow.cs - the one road by which a window that Mantle shows by itself comes on the screen: without taking the front, the
// first time too. A full-screen game that loses the front for a moment minimizes itself or drops out of full screen, and
// handing the front back afterwards does not undo that. The rule is Mantle.Core FirstShow.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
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
        }
        switch (w.First.Show())
        {
            case ShowRoad.FirstActive: win.Activate(); return;
            case ShowRoad.AgainInactive: Win32.ShowWindow(h, Win32.SW_SHOWNOACTIVATE); return;
        }
        IntPtr over = Win32.GetForegroundWindow();
        if (Host.Args.Test && Host.Env("MANTLE_TEST_OLDSHOW") == "1")   // THROWAWAY: the road before step 113
        {
            win.Activate();
            bool took = Win32.GetForegroundWindow() == h;
            if (took && over != IntPtr.Zero && over != h) Win32.SetForegroundWindow(over);
            Host.Log.Line($"{name}: old show: it {(took ? "TOOK the front" : "did not take the front")}");
            return;
        }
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
        IntPtr at = IntPtr.Zero;
        Win32.EnumWindows((h, _) =>
        {
            Win32.GetWindowThreadProcessId(h, out uint pid);
            if (pid != (uint)Environment.ProcessId || !Win32.IsWindowVisible(h) || Win32.WindowText(h) != title) return true;
            at = h;
            return false;
        }, IntPtr.Zero);
        if (at == IntPtr.Zero) return "no visible window of that title";
        bool did = Win32.SetForegroundWindow(at);
        return (did ? "put in front" : "Windows refused it the front") + (Win32.GetForegroundWindow() == at ? ", and it is there" : ", and another window is there");
    }

    /// A person asked for the keyboard in this window and it is about to be put in front (Focus.Raise): the one Activate() WinUI
    /// needs, before the window is in front, because one that already is gets no message from it and stays deaf. For any
    /// window that did not come through Show there is nothing to do.
    public static void Keys(IntPtr h)
    {
        if (!s_windows.TryGetValue(h, out var w) || !w.First.Asked()) return;
        try { w.Win.Activate(); }
        catch (Exception e) when (e is COMException or InvalidOperationException) { Host.Log.Line("a window could not be activated for the keyboard: " + PlatformWords.Kind(e)); }
    }
}
