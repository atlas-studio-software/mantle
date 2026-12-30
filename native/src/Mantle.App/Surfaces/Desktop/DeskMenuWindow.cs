using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Windowing;
using Mantle.Core.Features.Desktop;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.Desktop;

/// <summary>
/// The desktop right-click menu window (ui/desktop/deskmenu.js + deskmenu.css): no frame, no taskbar button, never
/// takes the keyboard, over every app, the foreground window unchanged on open and close. An island panel 224-320 DIP
/// wide, 5 DIP padding, 32 DIP rows with a 16 DIP Fluent glyph and 13 px text, inside a 20 DIP clear margin. Made on
/// each open and destroyed on close (nothing kept hidden). A failed row keeps the menu up with its reason.
/// </summary>
internal sealed class DeskMenuWindow
{
    const double IconSize = 14;
    static FontFamily? _icons;
    static FontFamily Icons => _icons ??= new("Segoe Fluent Icons, Segoe MDL2 Assets");   // a XAML object: made at its first use, on the UI thread
    // tokens.css --ui-font, which deskmenu.css .dm-body uses (not the panes' Segoe UI Variable): Bahnschrift first
    static FontFamily? _textFont;
    static FontFamily TextFont => _textFont ??= new("Bahnschrift, Segoe UI Variable, Segoe UI");   // a XAML object: made at its first use, on the UI thread

    /// deskmenu.css --dm-shadow: ends within the 20 DIP clear margin (8 offset + 18 blur - 6 spread), Windows' own menu
    /// shadow size; drawn by CssShadow (the CSS formula into a bitmap), nothing under the panel itself.
    static readonly Mantle.App.Surfaces.Osd.CssShadow.Layer[] ShadowLight = {
        new(0, 1, 2, 0, 14, 18, 38, .08), new(0, 8, 18, -6, 14, 18, 38, .26),
    };
    static readonly Mantle.App.Surfaces.Osd.CssShadow.Layer[] ShadowDark = {
        new(0, 1, 2, 0, 0, 0, 0, .30), new(0, 8, 18, -6, 0, 0, 0, .55),
    };

    readonly Mantle.App.Shell.ISurfaceContext _ctx;
    // the menu's own brushes (Shell/Levitate/OwnedInk.cs, the R3 windows' rule): made in the constructor, each row's
    // Resources keys written once there (Dress) before the window shows; a theme change repaints them IN PLACE (Paint)
    // and writes no Resources key
    readonly OwnedInk _ink;
    readonly SolidColorBrush _face, _edge, _inkT, _inkT2, _warn, _hl, _busy;
    readonly Func<DeskMenuRow, Task<string?>> _pick;
    readonly Mantle.App.Shell.Popups.PopupWatch? _watch;
    readonly Window _win;
    readonly IntPtr _hwnd;
    readonly Border _panel;
    readonly Grid _root, _shadowHost = new() { IsHitTestVisible = false };
    string _shadowKey = "";
    readonly StackPanel _list = new();
    readonly TextBlock _note = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(10, 6, 10, 4), Visibility = Visibility.Collapsed };
    readonly List<(DeskMenuRow Row, Button B)> _items = new();
    readonly List<Border> _seps = new();
    bool _dark, _closed;
    readonly Mantle.App.Shell.Glass.GlassBox? _glass;   // null with MANTLE_TEST_GLASS=electron
    int _sel = -1;
    PxRect _at;

    public DeskMenuWindow(Mantle.App.Shell.ISurfaceContext ctx, bool dark, bool widgetsOn,
        Func<DeskMenuRow, Task<string?>> pick, Action outside, Action esc)
    {
        _ctx = ctx; _dark = dark; _pick = pick;
        _ink = new OwnedInk(dark, ctx.Log.Line);   // every kept brush is made here, before the window has its content
        _face = _ink.Of("LgFillPop"); _edge = _ink.Of("LgEdgeOut"); _inkT = _ink.Of("LgInk"); _inkT2 = _ink.Of("LgInk2");
        _warn = _ink.Of("LgWarn"); _hl = _ink.Of("LgHover"); _busy = _ink.Of("LgPress");
        _note.Foreground = _warn;
        foreach (var r in DeskMenu.Rows(widgetsOn)) {
            if (r.Sep) { var s = new Border { Height = 1, Margin = new Thickness(8, 4, 8, 4), Background = _edge }; _seps.Add(s); _list.Children.Add(s); continue; }
            var glyph = new TextBlock { Text = r.Glyph, FontFamily = Icons, FontSize = IconSize, Width = 16, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = _inkT2 };
            var label = new TextBlock { Text = r.Label, FontFamily = TextFont, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Foreground = _inkT };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            row.Children.Add(glyph); row.Children.Add(label);
            var b = new Button {
                Content = row, Height = DeskMenu.RowHeight, Padding = new Thickness(10, 0, 10, 0), HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left, BorderThickness = new Thickness(0), IsTabStop = false, CornerRadius = new CornerRadius(6),
            };
            // its lightweight styling, once, before the window has its content: clear at rest, hover / pressed fills, the ink
            _ink.Dress(b, "", "LgInk", keep: true, hover: "LgHover", pressed: "LgPress");
            AutomationProperties.SetAutomationId(b, "deskmenu." + r.Id);
            AutomationProperties.SetName(b, r.Label);
            var item = (r, b);
            b.Click += async (_, _) => await Run(item);
            int at = _items.Count;
            b.PointerEntered += (_, _) => Select(at);
            _items.Add(item);
            _list.Children.Add(b);
        }
        AutomationProperties.SetAutomationId(_note, "deskmenu.note");
        _list.Children.Add(_note);
        // the hairline is inset in Electron (box-shadow inset 0 0 0 1px, no layout): the Border's 1 DIP comes off the padding
        _panel = new Border { Child = _list, Padding = new Thickness(DeskMenu.Padding - 1), BorderThickness = new Thickness(1), MinWidth = DeskMenu.MinWidth, MaxWidth = DeskMenu.MaxWidth,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(DeskMenu.Inset) };
        _panel.PointerExited += (_, _) => Select(-1);
        AutomationProperties.SetAutomationId(_panel, "deskmenu.panel");
        AutomationProperties.SetName(_panel, "Desktop");
        var root = _root = new Grid { Background = new SolidColorBrush() };
        root.Children.Add(_shadowHost);
        root.Children.Add(_panel);
        _panel.SizeChanged += (_, _) => { Resize(); Shadow(); };
        // DESK-116: it comes in with the design's pop-over motion (a short drop, a small grow and a fade; Windows' animation
        // effects off = the fade only). The close stays instant: the pick has to win the race
        bool entered = false;
        root.Loaded += (_, _) => { if (entered) return; entered = true; LevitateMotion.PopIn(root); };
        root.SizeChanged += (_, _) => Shadow();
        _win = new Window { Title = "Mantle desktop menu", Content = root };
        var p = OverlappedPresenter.Create();
        p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = false; p.IsAlwaysOnTop = true;
        p.SetBorderAndTitleBar(false, false);
        _win.AppWindow.SetPresenter(p);
        _win.AppWindow.IsShownInSwitchers = false;
        _win.SystemBackdrop = new Mantle.App.Surfaces.Osd.SeeThroughBackdrop(ctx.Log.Line);
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_win);
        int pref = Win32.DWMWCP_DONOTROUND; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, 4);
        int none = Win32.DWMWA_COLOR_NONE; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref none, 4);
        Mantle.App.Shell.Windowing.WindowKinds.Frameless(_hwnd);
        Mantle.App.Shell.Windowing.WindowKinds.StripFrame(_hwnd);
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE;
        if (Host.Quiet) ex |= Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        if (Host.Quiet) Win32.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32.LWA_ALPHA);
        TransparentBackdrop.MakeSeeThrough(_hwnd);
        NeverFront.Keep(_win, _hwnd, "the desktop menu", ctx.Log.Line);
        // the see-through look (look.md SEE-013): the panel paints the desktop still lined up with the screen under one tint
        // (its own fill with no still); its picture's corner is the window's plus the clear margin
        if (!Mantle.App.Shell.Glass.DesktopGlass.ElectronLook)
            _glass = Mantle.App.Shell.Glass.GlassBox.Make("desktop menu", _hwnd, _panel,
                s => Mantle.App.Surfaces.Bar.Frame.FrameNative.GetWindowRect(_hwnd, out var r) ? (r.Left + DeskMenu.Inset * s, r.Top + DeskMenu.Inset * s) : (0.0, 0.0));
        // the outside watch (a click elsewhere, Esc) is armed live only: a --test run watches nothing real
        if (!ctx.Test) _watch = new Mantle.App.Shell.Popups.PopupWatch(ctx.Dispatcher, (_, pt) => { if (!Inside(pt.X, pt.Y)) outside(); }, esc, ctx.Log.Line);
        Paint(dark);
    }

    /// The menu's window rect for the point (panel corner on it), shown without taking the keyboard.
    /// <paramref name="sinceMs"/>: ms since the right-click reached the desktop layer; the log gets one line with when the
    /// menu was on screen and when its first frame was drawn (DESK-123).
    public PxRect Open(int x, int y, Func<double> sinceMs)
    {
        double scale = Win32.GetDpiForWindow(_hwnd) / 96.0; if (scale <= 0) scale = 1;
        var (w, h) = Size();
        var mon = Win32.MonitorFromPoint(new Win32.POINT { X = x, Y = y }, 2 /* nearest */);
        var mi = new Win32.MONITORINFO { cbSize = Marshal.SizeOf<Win32.MONITORINFO>() };
        PxRect? area = Win32.GetMonitorInfoW(mon, ref mi) ? new PxRect(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right - mi.rcWork.Left, mi.rcWork.Bottom - mi.rcWork.Top) : null;
        _at = DeskMenu.Place(x, y, w * scale, h * scale, (int)Math.Round(DeskMenu.Inset * scale), area);
        _win.AppWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(_at.X, _at.Y, _at.Width, _at.Height));
        Mantle.App.Shell.Windowing.QuietShow.Show(_win, _hwnd, FrontKind.Never, "desktop menu");   // its keys come from outside (Key)
        Mantle.App.Shell.Windowing.WindowKinds.StripFrame(_hwnd);   // the presenter puts frame bits back at a show
        Mantle.App.Shell.Windowing.WindowKinds.Raise(_hwnd, _ctx.Dispatcher, "desktop menu");
        double shown = sinceMs();
        void First(object? s, object e)
        {
            CompositionTarget.Rendering -= First;
            if (!_closed) _ctx.Log.Line(DeskMenu.OpenedLine(shown, sinceMs()));
        }
        CompositionTarget.Rendering += First;
        _watch?.Arm();
        _glass?.Layer.Up(_dark);
        return _at;
    }

    /// The window's DIP size: the panel (224 wide, 5 rows of 32, two 9 DIP separators, 5 padding, 1 hairline) + the margin.
    (double W, double H) Size()
    {
        double w = _panel.ActualWidth > 0 ? _panel.ActualWidth : DeskMenu.MinWidth;
        double h = _panel.ActualHeight > 0 ? _panel.ActualHeight : 2 * DeskMenu.Padding + _items.Count * DeskMenu.RowHeight + _seps.Count * 9;
        return (w + 2 * DeskMenu.Inset, h + 2 * DeskMenu.Inset);
    }

    void Resize()
    {
        if (_at.Width == 0) return;
        double scale = Win32.GetDpiForWindow(_hwnd) / 96.0; if (scale <= 0) scale = 1;
        var (w, h) = Size();
        int W = (int)Math.Ceiling(w * scale), H = (int)Math.Ceiling(h * scale);
        if (W == _at.Width && H == _at.Height) return;
        _at = new PxRect(_at.X, _at.Y, W, H);
        _win.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(W, H));
    }

    /// The drop shadow round the panel, redrawn only when the size, scale or theme changed. Drawn off the UI thread: the
    /// first one fades in under the menu, a later one takes the place of the one before it.
    void Shadow()
    {
        if (_panel.ActualWidth <= 0 || _root.ActualWidth <= 0 || _root.XamlRoot == null) return;
        double scale = _root.XamlRoot.RasterizationScale;
        int w = (int)Math.Ceiling(_root.ActualWidth * scale), h = (int)Math.Ceiling(_root.ActualHeight * scale);
        var box = new Mantle.App.Surfaces.Osd.CssShadow.Box(DeskMenu.Inset, DeskMenu.Inset, _panel.ActualWidth, _panel.ActualHeight, _panel.CornerRadius.TopLeft);
        string key = FormattableString.Invariant($"{w}x{h}@{scale}:{box}:{_dark}");
        if (key == _shadowKey) return;
        _shadowKey = key;
        Mantle.App.Surfaces.Osd.CssShadow.Later(_win.DispatcherQueue, "the desktop menu's shadow", w, h, scale, new[] { box }, _dark ? ShadowDark : ShadowLight, (bmp, why) => {
            if (_closed || key != _shadowKey) return;   // a newer size or theme is on its way
            if (bmp == null) { _shadowKey = ""; _ctx.Log.Line("the menu's shadow could not be drawn (" + why + ")"); return; }
            var img = new Image {
                Source = bmp, Width = w / scale, Height = h / scale, Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            };
            bool first = _shadowHost.Children.Count == 0;
            _shadowHost.Children.Clear();
            _shadowHost.Children.Add(img);
            if (first) Mantle.App.Surfaces.Osd.CssShadow.Arrive(img);
        });
    }

    bool Inside(int x, int y) => x >= _at.X && x < _at.Right && y >= _at.Y && y < _at.Bottom;

    async Task Run((DeskMenuRow Row, Button B) it)
    {
        if (it.B.Tag is "busy") return;
        it.B.Tag = "busy";
        it.B.Background = _busy;
        string? why;
        try { why = await _pick(it.Row); } catch (Exception e) { why = PlatformWords.Why(e); }
        it.B.Tag = null;
        it.B.Background = new SolidColorBrush();
        if (why != null) {
            _note.Text = DeskMenu.Failed(it.Row.Label, why);
            _note.Visibility = Visibility.Visible;
        }
    }

    /// Up / Down / Home / End move the highlight; Enter runs it (nothing highlighted: closes, runs nothing).
    /// Returns what happened, in words, for the log (the UI tests read it).
    public string Key(string key, Action close)
    {
        if (key == "enter") {
            if (DeskMenu.EnterVerdict(_sel, _items.Count) == "close") { close(); return "Enter with no row highlighted: closed, nothing run"; }
            var it = _items[_sel];
            _ = Run(it);
            return $"Enter: runs {it.Row.Label}";
        }
        Select(DeskMenu.Step(_sel, _items.Count, key));
        return _sel < 0 ? $"{key}: no row highlighted" : $"{key}: {_items[_sel].Row.Label} highlighted";
    }

    /// The highlighted row (-1: none); mouse and keys share it (DESK-120).
    public int Selected => _sel;

    void Select(int i)
    {
        _sel = i;
        for (int k = 0; k < _items.Count; k++) {
            var b = _items[k].B;
            if (b.Tag is "busy") continue;
            b.Background = k == i ? _hl : new SolidColorBrush();
            AutomationProperties.SetItemStatus(b, k == i ? "selected" : "");
        }
        // announced to assistive tech (Electron: aria-activedescendant): the highlighted row's name, as a notification
        if (i >= 0 && i < _items.Count && Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(_items[i].B) is { } peer)
            peer.RaiseNotificationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.Other,
                Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.ImportantMostRecent, _items[i].Row.Label, "deskmenu.highlight");
    }

    public void Paint(bool dark)
    {
        _dark = dark;
        if (_win.Content is FrameworkElement fe) fe.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        _ink.Theme(dark);   // every row, separator, ink and fill the menu owns takes the theme's colour IN PLACE
        _panel.Background = _face;   // the owned face again: GlassBox.Sync below takes it under the picture
        _panel.BorderBrush = _edge;
        _panel.CornerRadius = new CornerRadius(dark ? 10 : 8);   // --lg-r per theme (Tokens.xaml LgR)
        _note.FontFamily = TextFont;
        Shadow();
        _glass?.Sync(); _glass?.Layer.Theme(dark);   // the fill and hairline just set: kept under the picture
        if (_ctx.Test && _items.Count > 0 && _items[0].B.Content is StackPanel sp && sp.Children.Count > 1
            && sp.Children[0] is TextBlock g0 && sp.Children[1] is TextBlock t0)
            _ctx.Log.Line("menu theme " + (dark ? "dark" : "light") + ": row ink " + Ink(t0.Foreground) + ", glyph ink " + Ink(g0.Foreground)
                + ", row hover " + Ink(_items[0].B.Resources.TryGetValue("ButtonBackgroundPointerOver", out var rh) ? rh : null)
                + " (" + _ink.Count + " brushes repainted in place)");
    }

    /// "#AARRGGBB" of a solid brush, else what it is (a --test line).
    static string Ink(object? b) => b is SolidColorBrush s ? OwnedInk.Hex(s.Color) : b == null ? "(none)" : b.GetType().Name;

    public void Close()
    {
        _closed = true;
        _watch?.Disarm();
        WindowFrame.Close(_win);
        _glass?.Layer.Release();
    }
}
