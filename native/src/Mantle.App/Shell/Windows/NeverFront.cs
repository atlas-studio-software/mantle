using System;
using System.Collections.Generic;
using Mantle.App.Native;
using Mantle.App.Shell.Popups;
using Mantle.App.Surfaces.Bar.Frame;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Mantle.App.Shell.Windowing;

/// <summary>
/// A press on one of Mantle's pop-ups never puts it in front. WS_EX_NOACTIVATE holds while another app has the front, but
/// WinUI gives a pressed window the keyboard focus, and Windows activates the window that takes the focus when a window of
/// the same thread (Mantle's own bar) is the one in front. The front then goes straight back to the window that had it.
/// One call per window that is made NOACTIVATE and can be pressed. A window that takes the keyboard on purpose drops
/// NOACTIVATE first (PopupHost.TakeKeyboard, the emoji panel, the snap overlay), and this leaves it alone while it is off.
/// </summary>
internal static class NeverFront
{
    const int Id = 0x4D4F;
    const uint WmActivate = 0x0006, WmNcDestroy = 0x0082;

    sealed class Kept { public required string Name; public required Action<string> Log; public required DispatcherQueue Ui; public IntPtr Front; }

    static readonly Dictionary<IntPtr, Kept> s_kept = new();
    static readonly FrameNative.SubclassProc s_proc = Proc;   // kept: the window calls it for its whole life

    /// <param name="name">What the log calls it: "the volume pill".</param>
    public static void Keep(Window win, IntPtr hwnd, string name, Action<string> log)
    {
        var k = new Kept { Name = name, Log = log, Ui = win.DispatcherQueue, Front = Other(hwnd) };
        if (!FrameNative.SetWindowSubclass(hwnd, s_proc, new UIntPtr(Id), IntPtr.Zero)) {
            log($"{name}: its window could not be watched, so a press on it may put it in front");
            return;
        }
        s_kept[hwnd] = k;
        // what is in front when the pointer comes: the way back when Windows does not name the window that lost it
        if (win.Content is UIElement root) root.PointerEntered += (_, _) => { if (Other(hwnd) is var f && f != IntPtr.Zero) k.Front = f; };
    }

    static IntPtr Other(IntPtr hwnd) { IntPtr f = Win32.GetForegroundWindow(); return f == hwnd ? IntPtr.Zero : f; }

    static bool StaysBack(IntPtr h) => (Win32.GetWindowLongPtr(h, Win32.GWL_EXSTYLE).ToInt64() & Win32.WS_EX_NOACTIVATE) != 0;

    static IntPtr Proc(IntPtr h, uint msg, IntPtr wp, IntPtr lp, UIntPtr id, IntPtr data)
    {
        if (msg == WmNcDestroy) s_kept.Remove(h);
        var res = FrameNative.DefSubclassProc(h, msg, wp, lp);
        if (msg == WmActivate && (wp.ToInt64() & 0xFFFF) != 0 && s_kept.TryGetValue(h, out var k)) {
            IntPtr was = lp != IntPtr.Zero ? lp : k.Front;
            // after this message, so the press itself is not disturbed
            k.Ui.PostUi("the front after a press", () => GoBack(h, k, was));
        }
        return res;
    }

    static void GoBack(IntPtr h, Kept k, IntPtr was)
    {
        if (!s_kept.TryGetValue(h, out var now) || !ReferenceEquals(now, k)) return;   // it is gone
        if (Win32.GetForegroundWindow() != h || !StaysBack(h)) return;                   // not in front, or there on purpose
        var (to, words) = PopupHost.BackTarget(was);
        bool ok = to != IntPtr.Zero && to != h && Win32.SetForegroundWindow(to);
        k.Log(ok ? $"{k.Name}: a press put it in front; the front went back to {words}" : $"{k.Name}: a press put it in front, and the front could NOT be handed back to {words}");
    }
}
