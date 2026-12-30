// CaptionWatch.cs - whether a program that reads windows (a screen reader) has asked a window's hidden caption buttons for what they are.
//
// A window with the system's border and no title bar gets a hidden child window from the Windows App SDK for its caption buttons. When that
// child is taken away, the SDK frees what it had given to UI Automation, also while a reader still holds it: when the reader lets go of
// it after that, UI Automation calls the freed object and Mantle ends. UiaReturnRawElementProvider before it does not help. So a child
// that was asked stays (some drawing objects until Mantle ends), and one that nobody asked can go. UI thread only.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Mantle.App.Surfaces.Bar.Frame;

namespace Mantle.App.Shell.Windowing;

internal static class CaptionWatch
{
    const uint WmGetObject = 0x003D, WmNcDestroy = 0x0082;
    const int UiaRootObjectId = -25;
    static readonly UIntPtr Id = new(0x4D43);
    static readonly string[] Classes = ["ReunionWindowingCaptionControls", "ReunionCaptionControlsWindow"];

    static readonly Dictionary<IntPtr, bool> s_asked = new();     // the children watched now
    static readonly FrameNative.SubclassProc s_proc = Proc;       // kept: the windows call it for their whole life

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("comctl32.dll")] static extern bool RemoveWindowSubclass(IntPtr hwnd, FrameNative.SubclassProc proc, UIntPtr id);

    /// <summary>Watches the caption buttons the window has now. Again for one that is watched already changes nothing.</summary>
    public static void Watch(IntPtr window)
    {
        foreach (var h in Of(window))
            if (!s_asked.ContainsKey(h) && FrameNative.SetWindowSubclass(h, s_proc, Id, IntPtr.Zero)) s_asked[h] = false;
    }

    /// <summary>Whether the window's caption buttons may be taken away. One that was not watched may have been asked.</summary>
    public static bool MayGo(IntPtr window)
    {
        foreach (var h in Of(window))
            if (!s_asked.TryGetValue(h, out bool asked) || asked) return false;
        return true;
    }

    static List<IntPtr> Of(IntPtr window)
    {
        var all = new List<IntPtr>();
        foreach (string cls in Classes)
            for (IntPtr h = IntPtr.Zero; (h = FindWindowExW(window, h, cls, null)) != IntPtr.Zero;) all.Add(h);
        return all;
    }

    static IntPtr Proc(IntPtr h, uint msg, IntPtr wp, IntPtr lp, UIntPtr id, IntPtr data)
    {
        if (msg == WmGetObject && unchecked((int)lp.ToInt64()) == UiaRootObjectId) s_asked[h] = true;
        if (msg == WmNcDestroy) { s_asked.Remove(h); RemoveWindowSubclass(h, s_proc, Id); }
        return FrameNative.DefSubclassProc(h, msg, wp, lp);
    }
}
