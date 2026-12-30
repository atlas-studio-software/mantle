// THROWAWAY (lane n-keys): reads who has the keys of a window, and tries one opener at a time. Never merged.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Mantle.App.Native;
using Mantle.App.Surfaces.Bar.Frame;
using Microsoft.UI.Content;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Shell.Windowing;

internal static class KeyProbe
{
    [DllImport("user32.dll")] static extern IntPtr GetFocus();
    [DllImport("user32.dll")] static extern IntPtr GetActiveWindow();
    [DllImport("user32.dll")] static extern IntPtr SetFocus(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr SetActiveWindow(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string? cls, string? title);

    public static string? Prime => Host.Args.Test ? Host.Env("MANTLE_TEST_PRIME") : null;
    static readonly List<FrameNative.SubclassProc> s_keep = new();
    static Microsoft.UI.Dispatching.DispatcherQueueTimer? s_t;
    static string s_last = "";

    static IntPtr Site(IntPtr h) => FindWindowExW(h, IntPtr.Zero, "Microsoft.UI.Content.DesktopChildSiteBridge", null);
    static IntPtr Input(IntPtr h) => Site(h) is var s && s != IntPtr.Zero ? FindWindowExW(s, IntPtr.Zero, "InputSiteWindowClass", null) : IntPtr.Zero;

    static InputFocusController? Ifc(IntPtr h)
    {
        var id = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(h);
        foreach (var i in ContentIsland.FindAllForCurrentThread())
            if (i.Environment.AppWindowId == id) return InputFocusController.GetForIsland(i);
        return null;
    }

    public static string State(IntPtr h, UIElement root)
    {
        IntPtr fg = Win32.GetForegroundWindow(), f = GetFocus(), a = GetActiveWindow();
        string has;
        try { has = Ifc(h) is { } c ? (c.HasFocus ? "yes" : "NO") : "no island found"; } catch (Exception e) { has = e.GetType().Name + " " + e.Message; }
        var x = root.XamlRoot != null ? FocusManager.GetFocusedElement(root.XamlRoot) : null;
        string xn = x is FrameworkElement fe ? fe.GetType().Name + "#" + Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(fe) + " " + (fe as Control)?.FocusState : x?.GetType().Name ?? "nothing";
        return $"front {(fg == h ? "ME" : fg == IntPtr.Zero ? "none" : Win32.ClassName(fg))}; active {(a == h ? "ME" : a == IntPtr.Zero ? "none" : Win32.ClassName(a) + " '" + Win32.WindowText(a) + "'")}; " +
               $"Win32 focus {(f == IntPtr.Zero ? "none" : f == h ? "the TOP window" : f == Site(h) ? "the site" : f == Input(h) ? "the INPUT window" : "other " + Win32.ClassName(f) + " of '" + Win32.WindowText(a) + "'")}; island has focus {has}; XAML focus {xn}";
    }

    static readonly Dictionary<uint, string> Named = new()
    {
        [0x0006] = "ACTIVATE", [0x0007] = "SETFOCUS", [0x0008] = "KILLFOCUS", [0x0021] = "MOUSEACTIVATE", [0x024B] = "POINTERACTIVATE", [0x0246] = "POINTERDOWN",
        [0x0201] = "LBUTTONDOWN", [0x0086] = "NCACTIVATE", [0x001C] = "ACTIVATEAPP", [0x0100] = "KEYDOWN", [0x0102] = "CHAR", [0x0018] = "SHOWWINDOW",
    };

    static void Sub(IntPtr h, string who, string name)
    {
        if (h == IntPtr.Zero) { Host.Log.Line($"keyprobe: {name}: no {who}"); return; }
        FrameNative.SubclassProc p = (w, m, wp, lp, id, d) =>
        {
            bool n = Named.TryGetValue(m, out var s);
            if (n) Host.Log.Line($"keyprobe: msg {name}.{who} {s} wp 0x{wp.ToInt64():X}");
            var r = FrameNative.DefSubclassProc(w, m, wp, lp);
            if (n && m is 0x0021 or 0x024B) Host.Log.Line($"keyprobe: msg {name}.{who} {s} answered {r}");
            return r;
        };
        s_keep.Add(p);
        bool ok = FrameNative.SetWindowSubclass(h, p, new UIntPtr(0x4B50), IntPtr.Zero);
        if (!ok) Host.Log.Line($"keyprobe: {name}.{who}: the subclass could not be put on (another thread's window?)");
    }

    public static void Install(Window win, IntPtr h, UIElement root, string name)
    {
        if (!Host.Args.Test || Host.Env("MANTLE_TEST_KEYPROBE") is not { Length: > 0 } file) return;
        Sub(h, "top", name); Sub(Site(h), "site", name); Sub(Input(h), "input", name);
        if (name != "topbar") return;
        s_t = win.DispatcherQueue.CreateTimer(); s_t.Interval = TimeSpan.FromMilliseconds(30);
        s_t.Tick += (_, _) =>
        {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
            string c; try { c = File.ReadAllText(file).Trim(); } catch (IOException) { return; }
            if (c.Length == 0 || c == s_last || !c.EndsWith('.')) return;
            s_last = c;
            string cmd = c.TrimEnd('.').Split(' ')[1], said = "";
            try
            {
                switch (cmd)
                {
                    case "read": break;
                    case "xaml": said = "XAML focus on a button: " + (First(root)?.Focus(FocusState.Programmatic).ToString() ?? "no button"); break;
                    case "setfocus": SetFocus(Input(h)); break;
                    case "away": SetFocus(h); said = "on the top window first (" + State(h, root) + ")"; SetFocus(Input(h)); break;
                    case "none": SetFocus(IntPtr.Zero); SetFocus(Input(h)); break;
                    case "ifc": said = "TrySetFocus " + Ifc(h)?.TrySetFocus(); break;
                    case "activate": win.Activate(); break;
                    case "setactive": SetActiveWindow(h); break;
                    case "again": SetActiveWindow(IntPtr.Zero); SetActiveWindow(h); break;
                    case "raise": said = Focus.Raise(h); break;
                    case "bare": said = "SetForegroundWindow " + Win32.SetForegroundWindow(h); break;
                    default: said = "?"; break;
                }
            }
            catch (Exception e) { said = e.GetType().Name + ": " + e.Message; }
            Host.Log.Line($"keyprobe: did {c} {said} => {State(h, root)}");
        };
        s_t.Start();
        Host.Log.Line("keyprobe: on");
    }

    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string? cls, string? title);
    static bool ZOn => Host.Args.Test && Host.Env("MANTLE_TEST_KEYPROBE") is { Length: > 0 };

    /// Where the bar lies: over or under Windows' taskbar, and who is in front.
    public static void Z(IntPtr h, string when)
    {
        if (!ZOn) return;
        IntPtr tray = FindWindowW("Shell_TrayWnd", null), fg = Win32.GetForegroundWindow();
        bool under = false; int above = 0; string first = "";
        for (IntPtr w = GetWindow(h, 3); w != IntPtr.Zero && above < 500; w = GetWindow(w, 3))
        {
            if (w == tray) under = true;
            if (!Win32.IsWindowVisible(w)) continue;
            above++; if (above <= 4) first += (first.Length > 0 ? ", " : "") + Win32.ClassName(w);
        }
        Host.Log.Line($"zprobe: {when}: the bar is {(under ? "UNDER" : "over")} the taskbar; visible {Win32.IsWindowVisible(h)}; topmost {(Win32.GetWindowLongPtr(h, Win32.GWL_EXSTYLE).ToInt64() & 8) != 0}; {above} visible windows above ({first}); in front: {(fg == IntPtr.Zero ? "none" : Win32.ClassName(fg))}");
    }

    public static void ZLater(IntPtr h, Microsoft.UI.Dispatching.DispatcherQueue q)
    {
        if (!ZOn) return;
        int n = 0;
        s_z = q.CreateTimer(); s_z.Interval = TimeSpan.FromMilliseconds(700);
        s_z.Tick += (_, _) =>
        {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
            const uint f = 0x1 | 0x2 | 0x10;
            n++;
            if (n <= 3) { Z(h, $"{n * 700} ms after"); return; }
            if (n > 8 || Host.Env("MANTLE_TEST_KEYPROBE") != "z") { s_z!.Stop(); return; }
            IntPtr tray = FindWindowW("Shell_TrayWnd", null);
            // back under the taskbar first, so each road is tried from the same place
            Win32.SetWindowPos(h, tray, 0, 0, 0, 0, f); Z(h, "put under for try " + n);
            bool ok; string how;
            switch (n)
            {
                case 4: how = "HWND_TOPMOST"; ok = Win32.SetWindowPos(h, new IntPtr(-1), 0, 0, 0, 0, f); break;
                case 5: how = "HWND_TOP"; ok = Win32.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, f); break;
                case 6: how = "NOTOPMOST then TOPMOST"; ok = Win32.SetWindowPos(h, new IntPtr(-2), 0, 0, 0, 0, f) & Win32.SetWindowPos(h, new IntPtr(-1), 0, 0, 0, 0, f); break;
                case 7: how = "after the window over the taskbar"; ok = Win32.SetWindowPos(h, GetWindow(tray, 3), 0, 0, 0, 0, f); break;
                default: how = "hidden and shown again, SW_SHOWNOACTIVATE"; Win32.ShowWindow(h, 0); ok = Win32.ShowWindow(h, Win32.SW_SHOWNOACTIVATE); break;
            }
            Z(h, $"tried {how} (said {ok})");
        };
        s_z.Start();
    }
    static Microsoft.UI.Dispatching.DispatcherQueueTimer? s_z;

    static Button? First(DependencyObject d)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is Button { IsEnabled: true, IsTabStop: true } b) return b;
            if (First(c) is { } x) return x;
        }
        return null;
    }
}
