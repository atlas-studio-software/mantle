// WindowEdges.cs - the edges a person takes hold of to make one of Mantle's own windows larger or smaller (Files, Settings, Task
// Manager, Wallpapers, the clips gallery, the player). A frameless Electron window has them just inside its edge; so do these.
//
// Such a window has no non-client area (TransparentBackdrop answers WM_NCCALCSIZE with 0) and its content island covers all of it, so
// Windows never finds an edge by itself: the pointer always lies on the island. Here every window of the island lets a pointer near
// the edge through, and the window under them says which edge it is. The rest (the pointer's picture, the drag, snapping, a double
// click on the top edge) is then Windows' own. The smallest size is Windows' too, so a drag stops there and does not push the window.
//
// For any window made by WindowFrame.Make. UI thread only.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Mantle.App.Shell.Windowing;

internal sealed class WindowEdges
{
    /// The band along an edge, how far a corner reaches along it, and the square in the corner itself (DIP).
    const double Edge = 5, Along = 16, Corner = 10;

    const uint WmGetMinMaxInfo = 0x0024, WmNcDestroy = 0x0082, WmNcHitTest = 0x0084;
    const int HtTransparent = -1;

    delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp, UIntPtr id, IntPtr top);
    delegate bool ChildProc(IntPtr hwnd, IntPtr data);
    [StructLayout(LayoutKind.Sequential)] struct Box { public int L, T, R, B; }
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, IntPtr data);
    [DllImport("comctl32.dll")] static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);
    [DllImport("comctl32.dll")] static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, ChildProc proc, IntPtr data);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Box r);

    static readonly UIntPtr Id = new(0x4D47);   // 'MG'
    static readonly SubclassProc s_proc = Proc;                             // kept alive: Windows calls it as long as the window lives
    static readonly Dictionary<IntPtr, WindowEdges> s_all = new();

    readonly IntPtr _top;
    readonly Func<bool> _fixed;
    readonly double _minW, _minH;
    readonly Action<string> _log;
    readonly HashSet<IntPtr> _on = new();
    bool _said;

    WindowEdges(IntPtr top, double minW, double minH, Func<bool> isFixed, Action<string> log)
    {
        _top = top; _minW = minW; _minH = minH; _fixed = isFixed; _log = log;
    }

    /// <summary>Gives the window its edges. <paramref name="isFixed"/> = its size is not a person's to change just now (it fills
    /// the screen, or it is the small player): no edges, and no smallest size either.</summary>
    public static WindowEdges Give(IntPtr top, double minW, double minH, Func<bool> isFixed, Action<string> log)
    {
        var e = new WindowEdges(top, minW, minH, isFixed, log);
        s_all[top] = e;
        e.Take(top);
        e.Cover();
        return e;
    }

    /// <summary>Again after the content was laid out: WinUI adds windows of its own over the island (the drag area is one).</summary>
    public void Cover() => EnumChildWindows(_top, (h, _) => { Take(h); return true; }, IntPtr.Zero);

    void Take(IntPtr h)
    {
        if (_on.Contains(h)) return;
        if (SetWindowSubclass(h, s_proc, Id, _top)) { _on.Add(h); return; }
        if (_said) return;
        _said = true;
        _log("the window's edges could not all be made (SetWindowSubclass refused); it may not change its size by the mouse, only by the keyboard (Alt+Space, Size)");
    }

    double Scale => Math.Max(1, GetDpiForWindow(_top)) / 96.0;               // asked each time: the window may have gone to another screen

    /// Which edge lies at this point of the screen: Windows' own number for it, 0 = none.
    int At(int x, int y)
    {
        if (_fixed() || !GetWindowRect(_top, out var r) || x < r.L || y < r.T || x >= r.R || y >= r.B) return 0;
        double s = Scale;
        int edge = Px(Edge), along = Px(Along), corner = Px(Corner);
        int l = x - r.L, t = y - r.T, rr = r.R - 1 - x, b = r.B - 1 - y;      // how far inside each edge
        bool Near(int a, int c) => (a < corner && c < corner) || (a < edge && c < along) || (c < edge && a < along);
        if (Near(l, t)) return 13;                                          // HTTOPLEFT
        if (Near(rr, t)) return 14;                                         // HTTOPRIGHT
        if (Near(l, b)) return 16;                                          // HTBOTTOMLEFT
        if (Near(rr, b)) return 17;                                         // HTBOTTOMRIGHT
        if (l < edge) return 10;                                            // HTLEFT
        if (rr < edge) return 11;                                           // HTRIGHT
        if (t < edge) return 12;                                            // HTTOP
        return b < edge ? 15 : 0;                                           // HTBOTTOM
        int Px(double dip) => (int)Math.Round(dip * s);
    }

    static IntPtr Proc(IntPtr h, uint msg, IntPtr wp, IntPtr lp, UIntPtr id, IntPtr top)
    {
        if (msg == WmNcDestroy)
        {
            RemoveWindowSubclass(h, s_proc, Id);
            if (s_all.TryGetValue(top, out var gone)) { gone._on.Remove(h); if (h == top) s_all.Remove(top); }
            return DefSubclassProc(h, msg, wp, lp);
        }
        if (msg == WmNcHitTest && s_all.TryGetValue(top, out var e))
        {
            long v = lp.ToInt64();
            int at = e.At((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF));
            if (at != 0) return new IntPtr(h == top ? at : HtTransparent);
        }
        var said = DefSubclassProc(h, msg, wp, lp);
        if (msg == WmGetMinMaxInfo && h == top && lp != IntPtr.Zero && s_all.TryGetValue(top, out var m) && !m._fixed())
        {
            double s = m.Scale;                                             // MINMAXINFO: five points, the fourth is the smallest size
            Marshal.WriteInt32(lp, 24, (int)Math.Round(m._minW * s));
            Marshal.WriteInt32(lp, 28, (int)Math.Round(m._minH * s));
        }
        return said;
    }
}
