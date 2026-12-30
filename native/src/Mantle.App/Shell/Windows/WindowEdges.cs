// WindowEdges.cs - the edges a person takes hold of to make one of Mantle's own windows larger or smaller (Files, Settings, Task
// Manager, Wallpapers, the clips gallery, the player), and the smallest size it may have.
//
// The smallest size is Windows' own (WM_GETMINMAXINFO), so a drag stops there and does not push the window along.
//
// For any window made by WindowFrame.Make. UI thread only.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Mantle.App.Shell.Windowing;

internal sealed class WindowEdges
{
    const uint WmGetMinMaxInfo = 0x0024, WmNcDestroy = 0x0082;

    delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp, UIntPtr id, IntPtr top);
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, IntPtr data);
    [DllImport("comctl32.dll")] static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);
    [DllImport("comctl32.dll")] static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);

    static readonly UIntPtr Id = new(0x4D47);   // 'MG'
    static readonly SubclassProc s_proc = Proc;                             // kept alive: Windows calls it as long as the window lives
    static readonly Dictionary<IntPtr, WindowEdges> s_all = new();

    readonly IntPtr _top;
    readonly Func<bool> _fixed;
    readonly double _minW, _minH;

    WindowEdges(IntPtr top, double minW, double minH, Func<bool> isFixed) { _top = top; _minW = minW; _minH = minH; _fixed = isFixed; }

    /// <summary>Gives the window its smallest size (DIP). <paramref name="isFixed"/> = its size is not a person's to change just
    /// now (it fills the screen, or it is the small player): no smallest size either.</summary>
    public static WindowEdges Give(IntPtr top, double minW, double minH, Func<bool> isFixed, Action<string> log)
    {
        var e = new WindowEdges(top, minW, minH, isFixed);
        s_all[top] = e;
        if (!SetWindowSubclass(top, s_proc, Id, top)) log("the window has no smallest size (SetWindowSubclass refused): it can be made too small to use");
        return e;
    }

    double Scale => Math.Max(1, GetDpiForWindow(_top)) / 96.0;               // asked each time: the window may have gone to another screen

    static IntPtr Proc(IntPtr h, uint msg, IntPtr wp, IntPtr lp, UIntPtr id, IntPtr top)
    {
        if (msg == WmNcDestroy)
        {
            RemoveWindowSubclass(h, s_proc, Id);
            s_all.Remove(top);
            return DefSubclassProc(h, msg, wp, lp);
        }
        var said = DefSubclassProc(h, msg, wp, lp);
        if (msg == WmGetMinMaxInfo && lp != IntPtr.Zero && s_all.TryGetValue(top, out var m) && !m._fixed())
        {
            double s = m.Scale;                                             // MINMAXINFO: five points, the fourth is the smallest size
            Marshal.WriteInt32(lp, 24, (int)Math.Round(m._minW * s));
            Marshal.WriteInt32(lp, 28, (int)Math.Round(m._minH * s));
        }
        return said;
    }
}
