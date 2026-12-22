using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.Core.Commands;
using Mantle.Core.Features.ScreenRec;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;

namespace Mantle.App.Surfaces.ScreenRec;

// Picking what to record (the record half of ui/screenshot's overlay; REC-009..REC-016): everything dims but the area dragged,
// or the window or screen a click would take. RecPicker in Mantle.Core does the thinking; this draws it and hands it the mouse.
// One window over the whole virtual screen, made for one pick and destroyed after it, BEFORE the recording is asked for, so the
// dimming can never be the first frame. Lane n-shot's Screenshots overlay has its own selection; the two are to be joined there.
// UI Automation / tests: window "Mantle pick what to record"; rec.pick.words.
internal sealed class RecPickOverlay
{
    const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out Win32.RECT r, int size);

    readonly ISurfaceContext _ctx;
    Window? _win;
    IntPtr _hwnd, _before;
    RecPicker? _pick;
    int _seq, _x, _y, _w, _h;
    bool _dark;
    Grid? _root;
    FrameworkElement? _t, _b, _l, _r, _edge, _tip;
    TextBlock? _words;
    double _s = 1;

    public RecPickOverlay(ISurfaceContext ctx) => _ctx = ctx;

    public void Theme(bool dark) { _dark = dark; if (_root != null) _root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light; }

    public void Open(int seq)
    {
        Close("a new pick");
        _seq = seq;
        try {
            (_x, _y, _w, _h) = (GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));   // SM_*VIRTUALSCREEN
            _pick = new RecPicker(Windows(), Screens());
            Make();
            Draw();
            _ = Tell("screenrec.pickShown", new JsonObject { ["seq"] = seq }, closeIfRefused: true);
            _ctx.Log.Line("the picker is up");
        } catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException or XamlParseException) {
            _ctx.Log.Line($"the picker could not open ({e.GetType().Name}: {e.Message})");
            Close("it failed");
            _ = Tell("screenrec.pickEnd", new JsonObject { ["seq"] = seq, ["why"] = "the picker could not open (" + e.GetType().Name + ")" });
        }
    }

    static List<RecRect> Screens()
    {
        var l = new List<RecRect>();
        var all = DisplayArea.FindAll();
        for (int i = 0; i < all.Count; i++) {   // by index: WinRT's enumerator over this list throws
            var b = all[i].OuterBounds;
            l.Add(new(b.X, b.Y, b.Width, b.Height));
        }
        return l;
    }

    /// The windows there are now, front one first, by their visible frame: no Mantle surface, nothing cloaked, nothing without a face.
    static List<RecPickWindow> Windows()
    {
        var l = new List<RecPickWindow>();
        uint me = (uint)Environment.ProcessId;
        Win32.EnumWindows((h, _) => {
            if (!Win32.IsWindowVisible(h) || Win32.IsIconic(h) || Win32.IsCloaked(h)) return true;
            Win32.GetWindowThreadProcessId(h, out uint pid);
            if (pid == me) return true;
            long ex = Win32.GetWindowLongPtr(h, Win32.GWL_EXSTYLE).ToInt64();
            if ((ex & Win32.WS_EX_TRANSPARENT) != 0 || (ex & Win32.WS_EX_TOOLWINDOW) != 0 && (ex & Win32.WS_EX_APPWINDOW) == 0) return true;
            if (Win32.ClassName(h) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
            if (DwmGetWindowAttribute(h, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out Win32.RECT r, 16) != 0) return true;
            int w = r.Right - r.Left, t = r.Bottom - r.Top;
            if (w >= ScreenRecCore.MinSide && t >= ScreenRecCore.MinSide) l.Add(new(h.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture), new(r.Left, r.Top, w, t)));
            return true;
        }, IntPtr.Zero);
        return l;
    }

    static string Dim(string id) => $"<Border x:Name='{id}' Background='{{ThemeResource LgScrim}}' HorizontalAlignment='Left' VerticalAlignment='Top'/>";

    void Make()
    {
        // the veil's near-invisible fill takes the mouse over the bright part too: a fully clear pixel would let the click through
        _root = (Grid)XamlReader.Load($"<Grid {Ns} Background='Transparent'><Border Background='{{ThemeResource LgScrim}}' Opacity='0.02'/>" + Dim("T") + Dim("B") + Dim("L") + Dim("R") +
            "<Border x:Name='Edge' BorderBrush='{ThemeResource LgAcc}' BorderThickness='2' HorizontalAlignment='Left' VerticalAlignment='Top'/>" +
            "<Border x:Name='Tip' HorizontalAlignment='Left' VerticalAlignment='Top' CornerRadius='16' Padding='14,7' BorderThickness='1' BorderBrush='{ThemeResource LgEdgeOut}' Background='{ThemeResource LgFillPop}'>" +
            "<TextBlock x:Name='Words' FontFamily='{ThemeResource LgFont}' FontSize='12.5' Foreground='{ThemeResource LgInk}' Typography.NumeralAlignment='Tabular' AutomationProperties.LiveSetting='Polite'/></Border></Grid>");
        _root.IsTabStop = true;
        _t = (FrameworkElement)_root.FindName("T"); _b = (FrameworkElement)_root.FindName("B"); _l = (FrameworkElement)_root.FindName("L"); _r = (FrameworkElement)_root.FindName("R");
        _edge = (FrameworkElement)_root.FindName("Edge"); _tip = (FrameworkElement)_root.FindName("Tip"); _words = (TextBlock)_root.FindName("Words");
        AutomationProperties.SetAutomationId(_words, "rec.pick.words");
        Theme(_dark);
        _root.PointerMoved += (_, _) => Did(P(_pick!.Move));
        _root.PointerPressed += (_, e) => {
            if (e.GetCurrentPoint(_root).Properties.IsRightButtonPressed) { Did(P(_pick!.Back)); return; }
            _root.CapturePointer(e.Pointer);
            Did(P(_pick!.Down));
        };
        _root.PointerReleased += (_, e) => { _root.ReleasePointerCapture(e.Pointer); Did(P(_pick!.Up)); };
        _root.KeyDown += (_, e) => {
            if (e.Key == global::Windows.System.VirtualKey.Escape) { e.Handled = true; Did(P(_pick!.Back)); }
            else if (e.Key == global::Windows.System.VirtualKey.Enter) { e.Handled = true; Did(_pick!.Enter()); }
        };
        _win = new Window { Title = "Mantle pick what to record", Content = _root };
        _hwnd = RecWindow.Shape(_win, _ctx, noActivate: false);
        _before = Win32.GetForegroundWindow();
        Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, _x, _y, _w, _h, Win32.SWP_NOACTIVATE);
        _win.Activate();
        // Windows may move it by a DPI change on the way up: say the place again
        Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, _x, _y, _w, _h, Win32.SWP_NOACTIVATE);
        WindowKinds.StripFrame(_hwnd);
        if (!Host.Quiet && Win32.GetForegroundWindow() != _hwnd) {   // Esc and Enter; the mouse works without it
            string said = Focus.Raise(_hwnd);
            if (!said.StartsWith("focused", StringComparison.Ordinal)) _ctx.Log.Line("the picker does not have the keyboard: " + said);
        }
        _root.Loaded += (_, _) => _root?.Focus(FocusState.Programmatic);
        _win.Activated += (_, a) => {
            if (a.WindowActivationState != WindowActivationState.Deactivated) _root?.Focus(FocusState.Programmatic);
            // something else took the keyboard (Win, Alt+Tab): a dimmed screen nobody is looking at must not stay
            if (a.WindowActivationState == WindowActivationState.Deactivated && _pick is { Result: null } && !Host.Quiet) Cancel("another window took over");
        };
        // where the pointer already is
        P(_pick!.Move);
    }

    RecPickDid P(Func<int, int, RecPickDid> f) { FrameNative.GetCursorPos(out var p); return f(p.X, p.Y); }

    void Did(RecPickDid d)
    {
        if (_pick == null) return;
        if (d == RecPickDid.Changed) { Draw(); return; }
        if (d == RecPickDid.Cancelled) { Cancel("cancelled"); return; }
        if (d != RecPickDid.Picked || _pick.Result is not { } got) return;
        var a = new JsonObject {
            ["seq"] = _seq, ["kind"] = got.Kind, ["hwnd"] = got.Hwnd,
            ["rect"] = new JsonObject { ["x"] = got.Rect.X, ["y"] = got.Rect.Y, ["w"] = got.Rect.W, ["h"] = got.Rect.H },
        };
        Close("picked: " + got.Kind);
        // one more frame for Windows to take the dimming off the screen
        DispatcherQueueTimer t = _ctx.Dispatcher.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(60);
        t.IsRepeating = false;
        t.Tick += (_, _) => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; t.Stop(); _ = Tell("screenrec.picked", a); };
        t.Start();
    }

    void Cancel(string why)
    {
        int seq = _seq;
        Close(why);
        _ = Tell("screenrec.pickEnd", new JsonObject { ["seq"] = seq });
    }

    void Draw()
    {
        if (_pick == null || _root == null) return;
        _s = Win32.GetDpiForWindow(_hwnd) / 96.0;
        double W = _w / _s, H = _h / _s;
        // the bright part, cut to the virtual screen
        double x = Math.Clamp((_pick.Shown.X - _x) / _s, 0, W), y = Math.Clamp((_pick.Shown.Y - _y) / _s, 0, H);
        double r = Math.Clamp((_pick.Shown.X + _pick.Shown.W - _x) / _s, x, W), b = Math.Clamp((_pick.Shown.Y + _pick.Shown.H - _y) / _s, y, H);
        Put(_t!, 0, 0, W, y);
        Put(_b!, 0, b, W, H - b);
        Put(_l!, 0, y, x, b - y);
        Put(_r!, r, y, W - r, b - y);
        Put(_edge!, x, y, r - x, b - y);
        if (_words!.Text != _pick.Words) _words.Text = _pick.Words;
        _tip!.Measure(new global::Windows.Foundation.Size(W, H));
        double sx = (_pick.Screen.X - _x) / _s, sy = (_pick.Screen.Y - _y) / _s, sw = _pick.Screen.W / _s;
        _tip.Margin = new Thickness(sx + (sw - _tip.DesiredSize.Width + _tip.Margin.Left) / 2, sy + 28, 0, 0);
    }

    static void Put(FrameworkElement e, double x, double y, double w, double h)
    {
        e.Margin = new Thickness(x, y, 0, 0);
        e.Width = Math.Max(0, w);
        e.Height = Math.Max(0, h);
    }

    public void Close(string why)
    {
        if (_win == null) return;
        Window w = _win;
        IntPtr h = _hwnd, back = _before;
        _win = null; _root = null; _pick = null; _hwnd = IntPtr.Zero;
        bool held = Win32.GetForegroundWindow() == h;
        Win32.ShowWindow(h, 0);
        // give the keyboard back to what had it, or the recording would start over an app that lost its focus
        if (held && back != IntPtr.Zero && back != h && Win32.IsWindow(back)) Win32.SetForegroundWindow(back);
        try { w.Close(); } catch (Exception e) when (e is InvalidOperationException or COMException) { }
        _ctx.Log.Line("the picker closed (" + why + ")");
    }

    async Task Tell(string verb, JsonObject a, bool closeIfRefused = false)
    {
        CommandResult r = await _ctx.CallAsync(verb, a);
        if (r.Ok) return;
        _ctx.Log.Line($"{verb} was refused: {r.Error}");
        if (closeIfRefused) Close("it was not wanted any more");
    }
}
