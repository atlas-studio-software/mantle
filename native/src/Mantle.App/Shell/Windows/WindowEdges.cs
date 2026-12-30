// WindowEdges.cs - the edges a person takes hold of to make one of Mantle's own windows larger or smaller (Files, Settings, Task
// Manager, Wallpapers, the clips gallery, the player), and the smallest size it may have.
//
// Such a window has no non-client area (TransparentBackdrop answers WM_NCCALCSIZE with 0) and WinUI's own windows cover all of it, so
// Windows never finds an edge by itself. InputNonClientPointerSource is told where the edges are, next to the title strip: the
// pointer's arrows, the drag, snapping and a double click are then Windows' own. Where the bands of two edges lie over each other
// it answers with the corner. Answering WM_NCHITTEST by hand, or strips of XAML that start the sizing, does not work.
//
// The smallest size is Windows' own (WM_GETMINMAXINFO), so a drag stops there and does not push the window along.
//
// For any window made by WindowFrame.Make. UI thread only.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace Mantle.App.Shell.Windowing;

internal sealed class WindowEdges
{
    /// The band along an edge, and how far a corner reaches along it (DIP).
    const double Edge = 5, Corner = 16;

    const uint WmSize = 0x0005, WmGetMinMaxInfo = 0x0024, WmNcDestroy = 0x0082;

    delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp, UIntPtr id, IntPtr top);
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, IntPtr data);
    [DllImport("comctl32.dll")] static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);
    [DllImport("comctl32.dll")] static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd, out Win32Rect r);
    [StructLayout(LayoutKind.Sequential)] struct Win32Rect { public int L, T, R, B; }

    static readonly UIntPtr Id = new(0x4D47);   // 'MG'
    static readonly SubclassProc s_proc = Proc;                             // kept alive: Windows calls it as long as the window lives
    static readonly Dictionary<IntPtr, WindowEdges> s_all = new();

    readonly IntPtr _top;
    readonly Func<bool> _fixed;
    readonly Action<string> _log;
    readonly double _minW, _minH;
    RectInt32[]? _strips;
    int _w, _h;
    bool _off;

    WindowEdges(IntPtr top, double minW, double minH, Func<bool> isFixed, Action<string> log) { _top = top; _minW = minW; _minH = minH; _fixed = isFixed; _log = log; }

    /// <summary>Gives the window its smallest size (DIP); its edges come with <see cref="Drags"/>. <paramref name="isFixed"/> = its size is not a person's to change just
    /// now (it fills the screen, or it is the small player): no edges, and no smallest size either.</summary>
    public static WindowEdges Give(IntPtr top, double minW, double minH, Func<bool> isFixed, Action<string> log)
    {
        var e = new WindowEdges(top, minW, minH, isFixed, log);
        s_all[top] = e;
        if (!SetWindowSubclass(top, s_proc, Id, top)) log("the window has no smallest size (SetWindowSubclass refused): it can be made too small to use");
        return e;
    }

    /// <summary>The parts the window is moved by (its own pixels), and round them the edges it is sized by. Call it after every
    /// layout. The outer band is always the edges', also where a strip covers it. The edges follow the window itself, not the layout:
    /// a page that was measured for a wider window is wider than the window for a moment, and the right edge was then out of reach.</summary>
    public void Drags(FrameworkElement root, RectInt32[] strips)
    {
        if (root.ActualWidth <= 0) return;
        if (GetClientRect(_top, out var c) && Math.Abs(c.R - root.ActualWidth * Scale) > 1) _log($"edges: the page is {root.ActualWidth:0} wide, the window {c.R}");
        Put(strips);
        // The layout can come in the middle of filling the screen or going back, before the window says which it is: looked at once more.
        root.DispatcherQueue.TryEnqueue(() => { if (s_all.ContainsValue(this) && _strips is { } now && _off != _fixed()) Put(now); });
    }

    void Put(RectInt32[] strips)
    {
        if (!GetClientRect(_top, out var now) || now.R <= 0 || now.B <= 0) return;   // it has no frame of its own: this is all of it
        double s = Scale;
        int w = now.R, h = now.B;
        bool off = _fixed();
        if (_strips != null && w == _w && h == _h && off == _off && _strips.AsSpan().SequenceEqual(strips)) return;
        int e = (int)Math.Round(Edge * s), c = (int)Math.Round(Corner * s);
        var src = InputNonClientPointerSource.GetForWindowId(Win32Interop.GetWindowIdFromWindow(_top));
        src.SetRegionRects(NonClientRegionKind.Caption, off ? strips : Inside(strips, w, h, e));
        Band(NonClientRegionKind.TopBorder, new(0, 0, w, e), new(0, 0, e, c), new(w - e, 0, e, c));
        Band(NonClientRegionKind.BottomBorder, new(0, h - e, w, e), new(0, h - c, e, c), new(w - e, h - c, e, c));
        Band(NonClientRegionKind.LeftBorder, new(0, 0, e, h), new(0, 0, c, e), new(0, h - e, c, e));
        Band(NonClientRegionKind.RightBorder, new(w - e, 0, e, h), new(w - c, 0, c, e), new(w - c, h - e, c, e));
        (_strips, _w, _h, _off) = (strips, w, h, off);
        void Band(NonClientRegionKind kind, params RectInt32[] at) => src.SetRegionRects(kind, off ? Array.Empty<RectInt32>() : at);
    }

    static RectInt32[] Inside(RectInt32[] strips, int w, int h, int e)
    {
        var all = new List<RectInt32>();
        foreach (var r in strips)
        {
            int x = Math.Max(r.X, e), y = Math.Max(r.Y, e);
            int right = Math.Min(r.X + r.Width, w - e), bottom = Math.Min(r.Y + r.Height, h - e);
            if (right > x && bottom > y) all.Add(new RectInt32(x, y, right - x, bottom - y));
        }
        return all.ToArray();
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
        if (msg == WmSize && s_all.TryGetValue(top, out var sized) && sized._strips is { } strips)
            try { sized.Put(strips); }
            catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException) { sized._log($"the edges it is sized by: {e.GetType().Name} 0x{e.HResult:X8}"); }
        if (msg == WmGetMinMaxInfo && lp != IntPtr.Zero && s_all.TryGetValue(top, out var m) && !m._fixed())
        {
            double s = m.Scale;                                             // MINMAXINFO: five points, the fourth is the smallest size
            Marshal.WriteInt32(lp, 24, (int)Math.Round(m._minW * s));
            Marshal.WriteInt32(lp, 28, (int)Math.Round(m._minH * s));
        }
        return said;
    }
}
