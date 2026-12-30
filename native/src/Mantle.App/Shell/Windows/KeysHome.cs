// KeysHome.cs - the one rule by which a window of Mantle's hears its keys. Windows sends every key to the one window of the
// thread in front that has its keyboard focus. XAML hears only what comes to the input window inside the frame, and WinUI puts
// the focus there itself, also in a window that was never activated. No try in the cloud ever left one deaf (shown inactive,
// hidden while in front, raised, clicked, its focus taken away: docs/lanes/topbar.md part 10), so this is a guard and not a
// cure: wherever a window may just have been given the keys (a press in it, its activation, Focus.Raise) the focus is read, and
// put where XAML hears it only when it is not there; the log then says so. Which answer means what is Mantle.Core KeysRule.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Mantle.App.Native;
using Mantle.App.Shell.Hosting;
using Mantle.Core.Platform;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace Mantle.App.Shell.Windowing;

internal static class KeysHome
{
    [DllImport("user32.dll")] static extern IntPtr GetFocus();
    [DllImport("user32.dll")] static extern IntPtr SetFocus(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsChild(IntPtr parent, IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string? cls, string? title);
    const string InputClass = "InputSiteWindowClass";   // under the content's site: the window XAML reads its keys from

    /// The windows that are watched, with the log's word for each. UI thread only, as every window is.
    static readonly Dictionary<IntPtr, string> s_names = new();

    /// Once per window that takes keys: looked at after every press in it and after every activation.
    public static void Watch(Window win, IntPtr h, string name)
    {
        if (win.Content is not UIElement root || !s_names.TryAdd(h, name)) return;
        win.Closed += (_, _) => s_names.Remove(h);
        DispatcherQueue q = win.DispatcherQueue;
        void Later(string when) => q.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed || !s_names.ContainsKey(h)) return;
            Look(h, when);
        });
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => { Look(h, "a press"); Later("a press"); }), true);
        // Windows is still handing the focus round while it tells the window so: after this turn
        win.Activated += (_, e) => { if (e.WindowActivationState != WindowActivationState.Deactivated) Later("it was activated"); };
    }

    /// Focus.Raise just asked for the front for this window: another app's window is none of ours.
    public static void Raised(IntPtr h)
    {
        if (Win32.GetWindowThreadProcessId(h, out uint pid) == Win32.GetCurrentThreadId() && pid == (uint)Environment.ProcessId) Look(h, "it was put in front");
    }

    static void Look(IntPtr h, string when)
    {
        if (Bring(h, "its content") is { } said) Host.Log.Line($"{s_names.GetValueOrDefault(h, "a window")}: {said} ({when})");
    }

    /// Null: nothing was to be done. Otherwise what was found and done, for the log; `to` names what hears the keys there.
    public static string? Bring(IntPtr h, string to)
    {
        IntPtr site = FindWindowExW(h, IntPtr.Zero, EarlyClicks.SiteClass, null);
        IntPtr input = site == IntPtr.Zero ? IntPtr.Zero : FindWindowExW(site, IntPtr.Zero, InputClass, null);
        if (input == IntPtr.Zero) input = site;
        IntPtr had = GetFocus();
        switch (KeysRule.Where(h, Win32.GetForegroundWindow(), input, had, IsChild))
        {
            case KeysAt.NoInput: return "it has no input window yet, so its keys have nowhere to go";
            case KeysAt.Astray: break;
            default: return null;
        }
        SetFocus(input);
        IntPtr now = GetFocus();
        string was = had == IntPtr.Zero ? "no window" : had == h ? "its frame" : "a " + Win32.ClassName(had);
        return (now == input || IsChild(input, now) ? "the keys now go to " : "the keys could not be sent to ") + to + "; " + was + " had them";
    }

    /// --test only: the keyboard focus of the window of that title put on its frame, or on no window, for the test that its
    /// next key is heard all the same (TopBarHeldTests).
    public static string LoseOnPurpose(string title)
    {
        IntPtr h = QuietShow.Mine(title);
        if (h == IntPtr.Zero) return "no visible window of that title";
        SetFocus(h);
        if (GetFocus() != h) SetFocus(IntPtr.Zero);   // WinUI handed it straight on: then on no window at all
        IntPtr has = GetFocus();
        return "the keys go to " + (has == h ? "its frame" : has == IntPtr.Zero ? "no window" : "a " + Win32.ClassName(has)) + (Win32.GetForegroundWindow() == h ? "; it is in front" : "; it is NOT in front");
    }
}
