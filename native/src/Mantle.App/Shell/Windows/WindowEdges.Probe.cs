// WindowEdges.Probe.cs - three roads to a window's edges, behind MANTLE_EDGE_PROBE. Not to stay.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace Mantle.App.Shell.Windowing;

internal sealed class EdgeProbe
{
    [StructLayout(LayoutKind.Sequential)] struct Box { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct Pt { public int X, Y; }
    delegate bool ChildProc(IntPtr hwnd, IntPtr data);
    delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp, UIntPtr id, IntPtr top);
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, IntPtr data);
    [DllImport("comctl32.dll")] static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, ChildProc proc, IntPtr data);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Box r);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Pt p);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr GetCapture();
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int c, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")] static extern int GetClassName(IntPtr h, [Out] char[] s, int n);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

    static readonly SubclassProc s_spy = Spy;
    static Action<string>? s_log;
    static string s_last = "";

    readonly string _road;
    readonly IntPtr _top;
    readonly Window _win;
    readonly Action<string> _log;
    readonly Func<bool> _fixed;
    readonly double _s;
    readonly int _mw, _mh;
    RectInt32[] _caps = Array.Empty<RectInt32>();
    readonly List<FrameworkElement> _strips = new();
    bool _listed;

    EdgeProbe(string road, IntPtr top, Window win, double s, double mw, double mh, Func<bool> isFixed, Action<string> log)
    { _road = road; _top = top; _win = win; _s = s; _mw = (int)Math.Round(mw * s); _mh = (int)Math.Round(mh * s); _fixed = isFixed; _log = s_log = log; }

    public static EdgeProbe? Start(IntPtr top, Window win, double s, double mw, double mh, Func<bool> isFixed, Action<string> log)
    {
        string? road = Environment.GetEnvironmentVariable("MANTLE_EDGE_PROBE");
        if (string.IsNullOrEmpty(road)) return null;
        var p = new EdgeProbe(road, top, win, s, mw, mh, isFixed, log);
        log($"edge probe: road {road}, UI thread {GetCurrentThreadId()}, scale {s}");
        if (road is "B" or "B2" or "C") p.Strips();
        if (win.Content is FrameworkElement r) r.SizeChanged += (_, _) => p.Place();
        try { InputNonClientPointerSource.GetForWindowId(win.AppWindow.Id).EnteringMoveSize += (_, a) => log($"edge probe: EnteringMoveSize {a.MoveSizeOperation}"); }
        catch (Exception e) { log("edge probe: no EnteringMoveSize " + e.GetType().Name); }
        return p;
    }

    public void Regions(RectInt32[] caps) { _caps = caps; Place(); }

    void Place()
    {
        try
        {
            GetWindowRect(_top, out var r);
            int w = r.R - r.L, h = r.B - r.T, e = (int)Math.Round(5 * _s), a = (int)Math.Round(16 * _s);
            var src = InputNonClientPointerSource.GetForWindowId(_win.AppWindow.Id);
            bool off = _fixed();
            var caps = off ? _caps : _caps.Select(c =>
            {
                int x = Math.Max(c.X, e), y = Math.Max(c.Y, e);
                return new RectInt32(x, y, Math.Min(c.X + c.Width, w - e) - x, Math.Min(c.Y + c.Height, h - e) - y);
            }).Where(c => c.Width > 0 && c.Height > 0).ToArray();
            src.SetRegionRects(NonClientRegionKind.Caption, caps);
            foreach (var s in _strips) s.Visibility = off ? Visibility.Collapsed : Visibility.Visible;
            if (_road == "A")
            {
                RectInt32 R(int x, int y, int ww, int hh) => new(x, y, ww, hh);
                void Set(NonClientRegionKind k, params RectInt32[] v) => src.SetRegionRects(k, off ? Array.Empty<RectInt32>() : v);
                Set(NonClientRegionKind.TopBorder, R(0, 0, w, e), R(0, 0, e, a), R(w - e, 0, e, a));
                Set(NonClientRegionKind.BottomBorder, R(0, h - e, w, e), R(0, h - a, e, a), R(w - e, h - a, e, a));
                Set(NonClientRegionKind.LeftBorder, R(0, 0, e, h), R(0, 0, a, e), R(0, h - e, a, e));
                Set(NonClientRegionKind.RightBorder, R(w - e, 0, e, h), R(w - a, 0, a, e), R(w - a, h - e, a, e));
            }
            if (_listed) return;
            _listed = true;
            var t = _win.DispatcherQueue.CreateTimer();
            t.IsRepeating = false; t.Interval = TimeSpan.FromSeconds(1);
            t.Tick += (_, _) => List();
            t.Start();
        }
        catch (Exception x) { _log($"edge probe: place threw {x.GetType().Name} 0x{x.HResult:X8} {x.Message}"); }
    }

    void List()
    {
        One(_top);
        EnumChildWindows(_top, (h, _) => { One(h); return true; }, IntPtr.Zero);
        void One(IntPtr h)
        {
            GetWindowRect(h, out var r);
            bool ok = SetWindowSubclass(h, s_spy, new UIntPtr(0x4550), _top);
            uint thread = GetWindowThreadProcessId(h, out uint pid);
            _log($"edge probe: window {Name(h)} thread {thread} pid {pid} (own {Environment.ProcessId}) rect {r.L},{r.T},{r.R},{r.B} spied {ok}");
        }
    }

    static string Name(IntPtr h) { var c = new char[128]; int n = GetClassName(h, c, 128); return $"0x{h.ToInt64():X} {new string(c, 0, n)}"; }

    static IntPtr Spy(IntPtr h, uint msg, IntPtr wp, IntPtr lp, UIntPtr id, IntPtr top)
    {
        var said = DefSubclassProc(h, msg, wp, lp);
        string? what = msg switch
        {
            0x84 => "NCHITTEST -> " + said.ToInt64(),
            0x20 => $"SETCURSOR ht {lp.ToInt64() & 0xFFFF} -> {said.ToInt64()}",
            0xA1 => "NCLBUTTONDOWN " + wp.ToInt64(),
            0x112 => $"SYSCOMMAND 0x{wp.ToInt64():X}",
            0x231 => "ENTERSIZEMOVE",
            0x232 => "EXITSIZEMOVE",
            0x215 => "CAPTURECHANGED",
            0x246 => "POINTERDOWN",
            0x242 => "NCPOINTERDOWN",
            0x201 => "LBUTTONDOWN",
            _ => null,
        };
        if (what != null)
        {
            string line = $"edge probe: {Name(h)} {what}";
            if (line != s_last) { s_last = line; s_log?.Invoke(line); }
        }
        return said;
    }

    void Strips()
    {
        if (_win.Content is not Grid g) { _log("edge probe: the content is no Grid"); return; }
        const HorizontalAlignment L = HorizontalAlignment.Left, R = HorizontalAlignment.Right, SX = HorizontalAlignment.Stretch;
        const VerticalAlignment T = VerticalAlignment.Top, B = VerticalAlignment.Bottom, SY = VerticalAlignment.Stretch;
        const InputSystemCursorShape Nwse = InputSystemCursorShape.SizeNorthwestSoutheast, Nesw = InputSystemCursorShape.SizeNortheastSouthwest;
        Add(10, L, SY, 5, double.NaN, InputSystemCursorShape.SizeWestEast);
        Add(11, R, SY, 5, double.NaN, InputSystemCursorShape.SizeWestEast);
        Add(12, SX, T, double.NaN, 5, InputSystemCursorShape.SizeNorthSouth);
        Add(15, SX, B, double.NaN, 5, InputSystemCursorShape.SizeNorthSouth);
        foreach (var (ht, x, y, c) in new[] { (13, L, T, Nwse), (14, R, T, Nesw), (16, L, B, Nesw), (17, R, B, Nwse) })
        { Add(ht, x, y, 16, 5, c); Add(ht, x, y, 5, 16, c); }

        void Add(int ht, HorizontalAlignment x, VerticalAlignment y, double w, double h, InputSystemCursorShape c)
        {
            var s = new ProbeStrip(c) { HorizontalAlignment = x, VerticalAlignment = y, Width = w, Height = h, Background = new SolidColorBrush(default) };
            Canvas.SetZIndex(s, 1000);
            Grid.SetColumnSpan(s, 100); Grid.SetRowSpan(s, 100);
            g.Children.Add(s); _strips.Add(s);
            Box from = default; Pt at = default; bool on = false;
            s.PointerPressed += (_, a) =>
            {
                if (!a.GetCurrentPoint(s).Properties.IsLeftButtonPressed) return;
                a.Handled = true;
                GetCursorPos(out at); GetWindowRect(_top, out from);
                var lp = new IntPtr((at.Y << 16) | (at.X & 0xFFFF));
                _log($"edge probe: strip {ht} pressed, capture 0x{GetCapture().ToInt64():X}");
                if (_road == "B") { ReleaseCapture(); PostMessage(_top, 0xA1, new IntPtr(ht), lp); }
                else if (_road == "B2") { ReleaseCapture(); SendMessage(_top, 0x112, new IntPtr(0xF000 + ht - 9), lp); _log("edge probe: SC_SIZE came back"); }
                else on = s.CapturePointer(a.Pointer);
            };
            s.PointerMoved += (_, a) =>
            {
                if (!on) return;
                GetCursorPos(out var p);
                int dx = p.X - at.X, dy = p.Y - at.Y;
                var r = from;
                if (ht is 10 or 13 or 16) r.L = Math.Min(r.L + dx, r.R - _mw);
                if (ht is 11 or 14 or 17) r.R = Math.Max(r.R + dx, r.L + _mw);
                if (ht is 12 or 13 or 14) r.T = Math.Min(r.T + dy, r.B - _mh);
                if (ht is 15 or 16 or 17) r.B = Math.Max(r.B + dy, r.T + _mh);
                SetWindowPos(_top, IntPtr.Zero, r.L, r.T, r.R - r.L, r.B - r.T, 0x0014);
            };
            s.PointerReleased += (_, a) => { if (on) { on = false; s.ReleasePointerCapture(a.Pointer); _log("edge probe: released"); } };
            s.PointerCaptureLost += (_, _) => { if (on) { on = false; _log("edge probe: capture lost"); } };
        }
    }
}

internal sealed partial class ProbeStrip : Grid
{
    public ProbeStrip(InputSystemCursorShape c) => ProtectedCursor = InputSystemCursor.Create(c);
}
