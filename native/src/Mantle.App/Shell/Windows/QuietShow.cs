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
        win.AppWindow.Show(false);
        // only a net, for a Windows that gives it the front anyway: said in the log, because a game has already felt it
        if (over == IntPtr.Zero || over == h || Win32.GetForegroundWindow() != h) return;
        bool back = Win32.SetForegroundWindow(over);
        Host.Log.Line($"{name}: Windows put it in front although it was shown without that; " + (back ? "the front was handed back" : "the front could NOT be handed back"));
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
