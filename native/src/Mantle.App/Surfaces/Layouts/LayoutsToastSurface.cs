using System;
using System.Runtime.InteropServices;
using System.Text.Json;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Osd;
using Mantle.Core.Features.Layouts;
using Mantle.Core.Look;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.Layouts;

// The window layouts result pop-up (lib/features/layouts.js toast, ui/layouts/; SNAP-163..170): "Work: 3 windows put back",
// the reasons for the ones that were not, and Undo. It stands at the volume pop-up's place
// (on the pointer's display, gliding with the bar: LowWindow), never takes the keyboard, and
// lets every click through except while Undo shows, when only the pane itself takes them (a window region). The pointer on
// it holds it; it fades 2 s after the pointer leaves. A backstop hides it whatever happened; 30 s unused destroys it.
// LayoutsToast in Mantle.Core holds the numbers and the words.
// As the keep-on-top pop-up (OnTopToastSurface): the surface is a subscription, and no window exists until a result.
// UI Automation / tests: the window is "Mantle window layouts"; "layouts.toast" the headline (HelpText = the reasons),
// "layouts.toast.line.N" each reason, "layouts.toast.undo" the button.
[Surface("layouts", AtStart = true)]
internal sealed class LayoutsToastSurface : ISurface
{
    const int SwHide = 0;
    const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";
    ISurfaceContext _ctx = null!;
    IDisposable? _sub, _themeSub;
    Window? _win;
    IntPtr _hwnd, _front;  // _front: what was in front when the pointer came
    FrameNative.SubclassProc? _proc;
    Grid? _root;
    Border? _pane;
    TextBlock? _text, _glyph;
    StackPanel? _lines;
    Button? _undo;
    OwnedInk? _ink;
    DispatcherQueueTimer? _hold, _fade, _backstop, _idle;
    LayoutsToast.Shown? _now;
    int _gen;              // one per result shown: an Undo's late answer never writes over a newer one
    bool _dark, _shown, _over, _undoing;

    public bool Shown => _shown;

    public void Create(ISurfaceContext ctx)
    {
        _ctx = ctx;
        _sub = ctx.On<JsonElement>(LayoutsFeature.ToastEvent, p => { if (LayoutsToast.Read(p) is { } s) Say(s); });
        _themeSub = ctx.On<ThemePayload>("theme", t => {
            _dark = t.View.Theme == "dark";
            _ink?.Theme(_dark);
            if (_root != null) _root.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        });
        _follow = new BarFollower("the layouts pop-up", WithBar);   // made at the start: the glide counts from here on
        ctx.Log.Line("listening for layout results; no window until the first one");
    }

    DispatcherQueueTimer Timer(int ms, Action tick)
    {
        var t = _ctx.Dispatcher.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(ms); t.IsRepeating = false;
        t.Tick += (_, _) => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; t.Stop(); tick(); };
        t.Start();
        return t;
    }

    void StopTimers() { _hold?.Stop(); _fade?.Stop(); _backstop?.Stop(); }

    // ------------------------------------------------------------------ the window

    void Make()
    {
        _ink = new OwnedInk(_dark, _ctx.Log.Line);
        _root = (Grid)XamlReader.Load(
            "<Grid " + Ns + " Padding='18'>" +
            "<Border x:Name='Pane' HorizontalAlignment='Center' VerticalAlignment='Bottom' MinHeight='44' MaxWidth='460' Padding='12,8,12,8'" +
            " CornerRadius='{ThemeResource LgRPopCorner}' Background='{ThemeResource LgFillStrong}' BorderBrush='{ThemeResource LgEdgeOut}' BorderThickness='1'>" +
            "<Grid ColumnSpacing='10'><Grid.ColumnDefinitions><ColumnDefinition Width='26'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>" +
            "<TextBlock x:Name='Glyph' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='15' HorizontalAlignment='Center' VerticalAlignment='Center'/>" +
            "<StackPanel Grid.Column='1' VerticalAlignment='Center'>" +
            "<TextBlock x:Name='Text' FontSize='13' FontWeight='SemiBold' TextWrapping='WrapWholeWords' MaxLines='2' TextTrimming='CharacterEllipsis' Foreground='{ThemeResource LgInk}' FontFamily='{ThemeResource LgFont}'/>" +
            "<StackPanel x:Name='Lines'/>" +
            "</StackPanel></Grid></Border></Grid>");
        _pane = (Border)_root.FindName("Pane");
        _text = (TextBlock)_root.FindName("Text");
        _glyph = (TextBlock)_root.FindName("Glyph");
        _lines = (StackPanel)_root.FindName("Lines");
        AutomationProperties.SetAutomationId(_text, "layouts.toast");
        AutomationProperties.SetLiveSetting(_text, AutomationLiveSetting.Polite);
        // the banners' button (ToastsSurface.SmallButton), dressed before it is in a window
        _undo = new Button { Content = LayoutsToast.UndoText, Height = 28, MinWidth = 64, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), CornerRadius = new CornerRadius(6),
            FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, BorderThickness = new Thickness(0), IsTabStop = false, VerticalAlignment = VerticalAlignment.Center };
        _ink.Dress(_undo, "LgSunk", "LgInk", keep: true, hover: "LgHover", pressed: "LgPress", disabled: true);
        AutomationProperties.SetAutomationId(_undo, "layouts.toast.undo");
        ToolTipService.SetToolTip(_undo, "Put the windows back where they were");
        _undo.Click += (_, _) => Undo();
        Grid.SetColumn(_undo, 2);
        ((Grid)_pane.Child).Children.Add(_undo);
        _pane.PointerEntered += (_, _) => { _over = true; if (Win32.GetForegroundWindow() is var f && f != _hwnd) _front = f; if (_undoing) return; _hold?.Stop(); _fade?.Stop(); _pane!.Opacity = 1; };
        _pane.PointerExited += (_, _) => Left();
        _pane.SizeChanged += (_, _) => Shape();
        if (!LevitateMotion.Reduced()) _pane.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(LayoutsToast.FadeMs) };
        _root.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        _win = new Window { Title = "Mantle window layouts", Content = _root };
        var p = OverlappedPresenter.Create();
        p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = false; p.IsAlwaysOnTop = true;
        p.SetBorderAndTitleBar(false, false);
        _win.AppWindow.SetPresenter(p);
        _win.AppWindow.IsShownInSwitchers = false;
        _win.SystemBackdrop = new SeeThroughBackdrop(_ctx.Log.Line);
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_win);
        int pref = Win32.DWMWCP_DONOTROUND; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, 4);
        int none = Win32.DWMWA_COLOR_NONE; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref none, 4);
        WindowKinds.Frameless(_hwnd);
        WindowKinds.StripFrame(_hwnd);
        ClickThrough(true);
        FrameNative.SetWindowSubclass(_hwnd, _proc ??= Proc, new UIntPtr(0x4D4F), IntPtr.Zero);
        Win32.SetLayeredWindowAttributes(_hwnd, 0, (byte)(Host.Quiet ? 0 : 255), Win32.LWA_ALPHA);   // WIN-028: a quiet test window draws nothing
        TransparentBackdrop.MakeSeeThrough(_hwnd);
        _ctx.Log.Line("made the pop-up window");
    }

    /// Never focusable; clicks go through it unless Undo is there to be pressed (never in a quiet test window: nobody sees it).
    void ClickThrough(bool on)
    {
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_LAYERED;
        ex = on || Host.Quiet ? ex | Win32.WS_EX_TRANSPARENT : ex & ~(long)Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
    }

    /// SNAP-166: it never takes the front. NOACTIVATE holds while another app has it, but WinUI gives a pressed window the
    /// keyboard focus, and Windows then puts it in front when Mantle's own bar was: the front goes straight back there.
    IntPtr Proc(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp, UIntPtr id, IntPtr data)
    {
        var res = FrameNative.DefSubclassProc(hwnd, msg, wp, lp);
        if (msg == 0x0006 /* WM_ACTIVATE */ && (wp.ToInt64() & 0xFFFF) != 0)
        {
            IntPtr back = lp != IntPtr.Zero ? lp : _front;
            _ctx.Dispatcher.PostUi("the layouts pop-up's front", () =>
            {
                if (_hwnd != hwnd || Win32.GetForegroundWindow() != hwnd) return;
                bool ok = back != IntPtr.Zero && back != hwnd && Win32.IsWindowVisible(back) && Win32.SetForegroundWindow(back);
                _ctx.Log.Line(ok ? "a press put the pop-up in front; the front went back" : "a press put the pop-up in front, and the front could NOT be handed back");
            });
        }
        return res;
    }

    /// The window is only the pane's shape: the see-through room round it takes no click and hides nothing.
    void Shape()
    {
        if (_win == null || _pane == null || _pane.ActualWidth < 1) return;
        double scale = Win32.GetDpiForWindow(_hwnd) / 96.0;
        var at = _pane.TransformToVisual(_root).TransformPoint(default);
        WindowKinds.ClipToShape(_hwnd, (int)Math.Floor(at.X * scale), (int)Math.Floor(at.Y * scale), (int)Math.Ceiling(_pane.ActualWidth * scale), (int)Math.Ceiling(_pane.ActualHeight * scale),
            (int)Math.Round(_pane.CornerRadius.TopLeft * scale));
    }

    // ------------------------------------------------------------------ one result

    void Say(LayoutsToast.Shown s)
    {
        try {
            if (_win == null) Make();
            _idle?.Stop(); StopTimers();
            _gen++; _now = s; _undoing = false;
            _text!.Text = s.Text;
            _glyph!.Text = s.Warn ? "\uE7BA" : "\uF0E2";
            _glyph.Foreground = _ink!.Loose(s.Warn ? "LgWarn" : "LgAcc");
            _lines!.Children.Clear();
            for (int i = 0; i < s.Lines.Count; i++) {
                var t = (TextBlock)XamlReader.Load("<TextBlock " + Ns + " FontSize='11.5' LineHeight='15' Margin='0,2,0,0' TextWrapping='Wrap' MaxLines='2' TextTrimming='CharacterEllipsis' Foreground='{ThemeResource LgInk2}' FontFamily='{ThemeResource LgFont}'/>");
                t.Text = s.Lines[i];
                ToolTipService.SetToolTip(t, s.Lines[i]);
                AutomationProperties.SetAutomationId(t, "layouts.toast.line." + i);
                _lines.Children.Add(t);
            }
            _undo!.Content = LayoutsToast.UndoText; _undo.IsEnabled = true;
            _undo.Visibility = s.Undo ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetName(_text, s.Text);
            AutomationProperties.SetHelpText(_text, string.Join("\n", s.Lines));
            _pane!.Opacity = 1;
            ClickThrough(!s.Undo);
            if (!s.Undo) _over = false;   // a click-through window gets no pointer
            Place();
            if (!_over) _hold = Timer(s.HoldMs, Fade);
            _backstop = Timer(s.BackstopMs, Backstop);
            if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
                FrameworkElementAutomationPeer.CreatePeerForElement(_text)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            _ctx.Log.Line($"shown ({(s.Warn ? "warn" : "ok")}, {s.Lines.Count} reason line(s), undo {(s.Undo ? "offered" : "no")}; holds {s.HoldMs} ms)");   // never the text: it names apps
        } catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException or XamlParseException) {
            _ctx.Log.Line($"the pop-up could not show ({PlatformWords.Kind(e)}); the result is still in the log and the Mantle menu");
            Drop("it failed to draw");
        }
    }

    async void Undo()
    {
        if (_undoing || _now is not { Undo: true }) return;
        _undoing = true;
        int gen = _gen;
        StopTimers();
        _pane!.Opacity = 1;
        _undo!.Content = LayoutsToast.UndoingText; _undo.IsEnabled = false;
        _ctx.Log.Line("undo pressed");
        _backstop = Timer(LayoutsToast.UndoWaitMs, () => { if (gen == _gen && LayoutsToast.AfterUndo(false, false, null) is { } late) Say(late); });
        try {
            var r = await _ctx.CallAsync("layouts.undo");
            if (gen != _gen || _win == null) return;   // the feature's own result is up already
            bool obj = r.Ok && r.Result.ValueKind == JsonValueKind.Object;
            bool told = obj && (Is(r.Result, "ok") || Is(r.Result, "told"));
            string? why = r.Ok ? (obj && r.Result.TryGetProperty("reason", out var w) && w.ValueKind == JsonValueKind.String ? w.GetString() : null) : r.Error;
            if (LayoutsToast.AfterUndo(true, told, why) is { } next) Say(next);
        } catch (Exception e) when (e is InvalidOperationException or COMException or OperationCanceledException) {
            _ctx.Log.Line($"undo got no answer ({e.GetType().Name})");
            if (gen == _gen && _win != null && LayoutsToast.AfterUndo(false, false, null) is { } next) Say(next);
        }
    }

    static bool Is(JsonElement o, string key) => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.True;

    // ------------------------------------------------------------------ how long

    void Left()
    {
        _over = false;
        if (!_shown || _undoing) return;
        _hold?.Stop(); _fade?.Stop();
        _hold = Timer(LayoutsToast.AfterLeaveMs, Fade);
    }

    void Fade()
    {
        if (_over || _pane == null) return;
        _pane.Opacity = 0;
        _fade = Timer(LayoutsToast.FadeMs, () => HideNow("faded"));
    }

    /// Hidden by now, unless the pointer really is on it (a lost PointerExited never keeps it up).
    void Backstop()
    {
        if (_over && FrameNative.GetCursorPos(out var pt) && _pane != null) {
            double scale = Win32.GetDpiForWindow(_hwnd) / 96.0;
            var at = _pane.TransformToVisual(_root).TransformPoint(default);
            var pos = _win!.AppWindow.Position;
            double x = (pt.X - pos.X) / scale - at.X, y = (pt.Y - pos.Y) / scale - at.Y;
            if (x >= 0 && y >= 0 && x < _pane.ActualWidth && y < _pane.ActualHeight) { _backstop = Timer(LayoutsToast.BackstopExtraMs, Backstop); return; }
        }
        HideNow("the backstop");
    }

    readonly LowWindow _at = new();
    Win32.POINT _pt;
    BarFollower? _follow;

    /// The bar comes or goes under it, or was measured again (BarFollow).
    void WithBar(bool measured)
    {
        if (!_shown) return;
        if (measured) _at.Find(_pt, LayoutsToast.WindowW, LayoutsToast.WindowH);
        _at.Put(_hwnd, moving: !measured);
    }

    void Place()
    {
        _pt = LowWindow.Pointer();
        _pane!.VerticalAlignment = _at.Find(_pt, LayoutsToast.WindowW, LayoutsToast.WindowH).Spot.Below ? VerticalAlignment.Top : VerticalAlignment.Bottom;   // next to the bar, however tall
        _at.Put(_hwnd);
        IntPtr over = Win32.GetForegroundWindow();
        if (over == _hwnd) over = IntPtr.Zero;
        QuietShow.Show(_win!, _hwnd, FrontKind.Never, "layouts");
        WindowKinds.StripFrame(_hwnd);
        _shown = true;
        _root!.UpdateLayout();
        Shape();
        _follow!.On = true;
        WindowKinds.Raise(_hwnd, _ctx.Dispatcher, "layouts", over, (ok, why) => { if (_ctx.Test) _ctx.Log.Line(ok ? "raised: on top of everything" : "raised: NOT on top: " + why); });
    }

    void HideNow(string why)
    {
        StopTimers();
        _over = false; _undoing = false; _now = null;
        if (_follow != null) _follow.On = false;
        if (_shown && _hwnd != IntPtr.Zero) { Win32.ShowWindow(_hwnd, SwHide); _shown = false; _ctx.Log.Line("hidden (" + why + ")"); }
        _idle?.Stop();
        if (_win != null) _idle = Timer(LayoutsToast.IdleMs, () => Drop("30 s unused"));
    }

    /// Destroy the window (30 s unused, or it failed): the next result makes a new one.
    void Drop(string why)
    {
        StopTimers(); _idle?.Stop();
        _shown = false; _over = false; _undoing = false; _now = null; _gen++;
        if (_follow != null) _follow.On = false;
        if (_win == null) return;
        try { _win.Close(); } catch (Exception e) when (e is InvalidOperationException or COMException) { }
        _win = null; _root = null; _pane = null; _text = _glyph = null; _lines = null; _undo = null; _ink = null; _hwnd = IntPtr.Zero;
        _ctx.Log.Line("the pop-up window was destroyed (" + why + ")");
    }

    public void Show(string why) => _ctx.Log.Line("shows only a layout result (" + why + ")");
    public void Hide(string why) { if (_shown) HideNow(why); }
    public void Destroy(string why)
    {
        _sub?.Dispose(); _themeSub?.Dispose();
        Drop(why);
    }
}
