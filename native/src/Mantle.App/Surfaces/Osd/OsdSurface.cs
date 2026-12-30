using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Windowing;
using Mantle.Core.Features.Osd;
using Mantle.Core.Features.QuickSettings;
using Mantle.Core.Features.Toasts;
using Mantle.Core.Look;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Shapes;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.Osd;

// The volume / brightness pop-up: the native form of ui/osd (index.html, osd.css, osd.js). ONE window, made at start
// and parked hidden (a key wants its answer within ~50 ms). Collapsed it is the pill (glyph: a click mutes; the level
// as a bar you can drag; the number; the chevron that opens the apps); expanded, the panel grows away from the bar over
// the pill. The window never takes focus (WS_EX_NOACTIVATE): whatever the user types into keeps the keyboard.
//
// The window is the pane plus --m (18 DIP) of transparent margin for the light drop shadow. It is shown from the
// feature's "osd.show" event and put on top of everything on EVERY show (WindowKinds.Raise: topmost band, then
// first in it, checked 60 ms later). The fade is the page's: in at once, out over --lg-dur-out on --lg-ease (light;
// dark has no transition), then the window hides and "osd.faded {seq}" tells the feature.
//
// --test: the window follows TestQuiet (alpha 0, click-through) unless MANTLE_TEST_VISIBLE=1; a surface.show in a
// --test run with MANTLE_TEST_OSD={json} calls osd.testShow with that made-up reading ("at": [x, y] places the window
// there, physical px, for the screenshot pairs).
//
// OsdSurface.Place.cs: where it stands, the glide with the bar, what closes the open panel, the check that it is seen.
// OsdSurface.Apps.cs: the apps. OsdRange.cs: the level.
[Surface("osd", AtStart = true)]
internal sealed partial class OsdSurface : ISurface, ISurfaceSaysGone
{
    Action? _saysGone;
    Action? ISurfaceSaysGone.Gone { get => _saysGone; set => _saysGone = value; }

    const double M = 18, PillW = 288, OpenW = 348, RowH = 44;
    const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'";
    // osd.css font-family: 'Segoe UI Variable Text' first, as the page names it (the run-osd-parity pairs measure the choice)
    static FontFamily? _textFont;
    static FontFamily TextFont => _textFont ??= new("Segoe UI Variable Text, Segoe UI Variable, Segoe UI");   // a XAML object: made at its first use, on the UI thread
    const string Warn = "M8 2.2l6.2 10.9H1.8z M8 6.4v3M8 11.2v.01";

    ISurfaceContext _ctx = null!;
    Window? _win;
    IntPtr _hwnd;
    Grid _root = null!, _shadowHost = null!, _pill = null!;
    OsdRange _level = null!;
    Border _pane = null!, _lip = null!, _pillLine = null!;
    Grid _inner = null!;
    Mantle.App.Shell.Glass.GlassLayer? _glass;   // the see-through look (look.md SEE-011); null with MANTLE_TEST_GLASS=electron
    bool _glassUp;                               // the picture is painted, so the pane's own face is off
    Button _glyph = null!, _more = null!;
    // the pop-up's own brushes (Shell/Levitate/OwnedInk.cs, the R3 windows' rule): made once in Build, before the window
    // has its content; a theme change repaints them IN PLACE, and no Resources key is written after Build. The text inks
    // are kept by _ink (one key each); the buttons' state fills change with the state too, so Paint sets their Color.
    OwnedInk _ink = null!;
    SolidColorBrush _inkT = null!, _inkT2 = null!, _inkWarn = null!, _fill0 = null!;
    readonly SolidColorBrush _glyphFill = new(), _glyphOver = new(), _glyphPress = new(), _glyphEdge = new();
    readonly SolidColorBrush _moreOver = new(), _morePress = new();
    StackPanel _stack = null!, _panel = null!, _apps = null!;
    Grid _why = null!;   // glyph | words: a Grid, so the words get the pane's width and wrap (a horizontal StackPanel measures them unbounded: one line, clipped)
    TextBlock _num = null!, _whyText = null!, _dev = null!;
    Viewbox _glyphBox = null!, _chev = null!;
    readonly List<IDisposable> _subs = new();
    OsdFader _fader = null!;
    bool _dark, _shown, _open, _pinned, _mutePending, _below, _glyphHover, _moreHover;
    string _kind = "volume";
    string? _why_;
    string? _glyphDrawn, _chevDrawn;
    int _seq;
    double _wheelAcc;
    Storyboard? _fade;
    DispatcherQueueTimerHandle? _fading;
    readonly Dictionary<string, VolumeState> _st = new();

    public bool Shown => _shown;

    // ------------------------------------------------------------------ create

    public void Create(ISurfaceContext ctx)
    {
        _ctx = ctx;
        _fader = new OsdFader(new UiClock(ctx.Dispatcher), FadeOut);
        _subs.Add(ctx.On<ThemePayload>("theme", t => { _dark = t.View.Theme == "dark"; if (_win != null) SetTheme(_dark); }));
        _subs.Add(ctx.On<OsdShow>("osd.show", p => Guard(() => {
            if (_win == null) return;
            OnShow(p);
            _ = ctx.CallAsync("osd.drawn");   // the UI thread got through a show: the pop-up is alive
        })));
        _subs.Add(ctx.On<OsdLevel>("osd.level", p => Guard(() => { if (_win != null) OnLevel(p); })));
        _subs.Add(ctx.On<OsdHide>("osd.hide", h => { if (_win == null) return; StopFade(); Gone(); ctx.Log.Line("hidden: " + h.Why); }));
        _subs.Add(ctx.On<OsdRemake>("osd.remake", _ => { Unmake(); Make(); }));
        Make();
        ctx.Log.Line("made hidden and parked (" + (Host.Quiet ? "test: quiet" : ctx.Test ? "test: visible" : "live") + ")");
    }

    /// The window and what is in it. The feature hears either that it is ready or why it is not: then the volume keys are
    /// Windows' until a new one is up (OsdPage).
    void Make()
    {
        try { MakeWindow(); if (_dark) SetTheme(true); }
        catch (Exception e) { Broke("could not be made", e); return; }
        _ = _ctx.CallAsync("osd.ready");
    }

    void Unmake()
    {
        StopFade();
        try { if (_shown) Gone(); else LetGo(); } catch (Exception e) when (e is InvalidOperationException or COMException) { }
        _glass?.Release(); _glass = null; _glassUp = false;
        _views.Clear(); _block = null;
        _shadowKey = ""; _glyphDrawn = _chevDrawn = null;
        _shown = false; _open = false;
        var w = _win; _win = null;
        try { w?.Close(); } catch (Exception e) when (e is InvalidOperationException or COMException) { }
    }

    void Guard(Action draw) { try { draw(); } catch (Exception e) { Broke("could not be drawn", e); } }

    void Broke(string why, Exception e)
    {
        _ctx.Log.Line($"it {why}: {PlatformWords.Kind(e)}");
        _ = _ctx.CallAsync("osd.broke", new JsonObject { ["why"] = why });
    }

    void MakeWindow()
    {
        Build();
        _win = new Window { Title = "Mantle volume", Content = _root };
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
        // never takes the keyboard (osd.js: a non-activating window that takes clicks)
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE;
        if (Host.Quiet) ex |= Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;   // WIN-028: a quiet test window draws nothing
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        if (Host.Quiet) Win32.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32.LWA_ALPHA);
        TransparentBackdrop.MakeSeeThrough(_hwnd);
        // its own size from the start: Windows makes a new window most of the screen, and it keeps a picture and a shadow that big
        double s = Win32.GetDpiForWindow(_hwnd) / 96.0;
        Win32.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, (int)Math.Ceiling(_w * s), (int)Math.Ceiling(_h * s), Win32.SWP_NOMOVE | Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
        if (!Mantle.App.Shell.Glass.DesktopGlass.ElectronLook) {
            // the pane paints the desktop still lined up with the screen under one tint, under its 1 px edge too; no still:
            // its own face (and the log says why)
            _glass = new Mantle.App.Shell.Glass.GlassLayer("osd", _hwnd, new CornerRadius(0), Mantle.App.Shell.Glass.GlassLayer.At(_hwnd, () => _glass!.Picture),
                plain => { _glassUp = !plain; _pane.Background = plain ? Face() : null; });
            _glass.Picture.Margin = _glass.Tint.Margin = new Thickness(-1);
            _inner.Children.Insert(0, _glass.Tint);
            _inner.Children.Insert(0, _glass.Picture);
        }
    }

    void Build()
    {
        _ink = new OwnedInk(_dark, _ctx.Log.Line);   // every kept brush is made here, before the window has its content
        _inkT = _ink.Of("LgInk"); _inkT2 = _ink.Of("LgInk2"); _inkWarn = _ink.Of("LgWarn"); _fill0 = _ink.Of("LgFill0");
        _root = new Grid { Background = B("LgFill0") };
        // the pane's row is as tall as the pane (Arrange), the window's rest is the other row: in one row the pane could never
        // measure taller than the window it is in, so the window never grew with the open panel and cut its rows off
        _root.RowDefinitions.Add(new RowDefinition()); _root.RowDefinitions.Add(new RowDefinition());
        _shadowHost = new Grid { IsHitTestVisible = false };
        Grid.SetRowSpan(_shadowHost, 2);
        _root.Children.Add(_shadowHost);

        // the pill: glyph | level | number | chevron (grid-template-columns: 28px 1fr 30px 26px; gap 8; padding 0 9 0 8)
        _pill = new Grid { Height = RowH, Padding = new Thickness(8, 0, 9, 0), ColumnSpacing = 8 };
        foreach (var w in new[] { 28.0, -1, 30, 26 }) _pill.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
        _glyphBox = new Viewbox { Width = 16, Height = 16 };
        _glyph = Btn(_glyphBox, 28, "glyph", () => OnGlyph(), on => { _glyphHover = on; Paint(); }, _glyphFill, _glyphOver, _glyphPress, _glyphEdge);
        _pill.Children.Add(_glyph);

        _level = new OsdRange(B("LgFill0")) { Set = Step, Held = on => { Hold(); _fader.Poke(); if (!on) Paint(); } };
        AutomationProperties.SetAutomationId(_level, "level");
        Grid.SetColumn(_level, 1); _pill.Children.Add(_level);

        _num = new TextBlock { FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(_num, "num");
        Grid.SetColumn(_num, 2); _pill.Children.Add(_num);

        _chev = new Viewbox { Width = 14, Height = 14, RenderTransformOrigin = new global::Windows.Foundation.Point(.5, .5), RenderTransform = new RotateTransform() };
        _more = Btn(_chev, 26, "more", () => { SetOpen(!_open); _fader.Poke(); }, on => { _moreHover = on; Paint(); }, _fill0, _moreOver, _morePress, _fill0);
        Grid.SetColumn(_more, 3); _pill.Children.Add(_more);
        _pillLine = new Border { Child = _pill };

        // the why line: a small warn glyph and the words in --lg-warn (margin -3px 14px 9px)
        _whyText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, LineHeight = 16.8, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };   // line-height 1.4, exactly
        AutomationProperties.SetAutomationId(_whyText, "why");
        _why = new Grid { ColumnSpacing = 6, Margin = new Thickness(14, -3, 14, 9), Visibility = Visibility.Collapsed };
        _why.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        _why.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_whyText, 1);

        // the panel (padding 10px 12px 4px): "Sound" + the device, then the apps (or a state block)
        _dev = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        BuildApps();
        // a plain StackPanel has no automation peer: its id and name would reach no screen reader (LauncherUia.cs)
        _panel = new Launcher.LauncherStack(Microsoft.UI.Xaml.Automation.Peers.AutomationControlType.Group) { Padding = new Thickness(12, 10, 12, 4), Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(_panel, "panel");
        AutomationProperties.SetName(_panel, "App volumes");

        _stack = new StackPanel();
        _lip = new Border { IsHitTestVisible = false, BorderThickness = new Thickness(0, 1, 0, 0) };
        var inner = _inner = new Grid();
        inner.Children.Add(_stack); inner.Children.Add(_lip);
        _pane = new Border { BorderThickness = new Thickness(1), BackgroundSizing = BackgroundSizing.OuterBorderEdge, Child = inner, Width = PillW, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(M) };
        AutomationProperties.SetAutomationId(_pane, "osd");
        _pane.PointerEntered += (_, _) => _fader.Hover(true);
        _pane.PointerExited += (_, _) => _fader.Hover(false);
        _pane.PointerPressed += (_, e) => { _fader.Poke(); if (_ctx.Test) _ctx.Log.Line($"pointer pressed at {e.GetCurrentPoint(_pane).Position.X:0},{e.GetCurrentPoint(_pane).Position.Y:0} DIP on the pane"); };
        _pane.PointerWheelChanged += OnWheel;
        _pane.SizeChanged += (_, _) => { Report(); Shadow(); };
        _root.SizeChanged += (_, _) => Shadow();
        _root.Children.Add(_pane);
        Arrange();
    }

    /// A flat icon button (osd.css .glyph/.more): 28 tall, --lg-r-ctl, transparent; hover/press/on painted in Paint().
    /// A real Button (UIA Invoke, keyboard, EarlyClicks-compatible) drawn flat: its own template's states get the
    /// osd.css colours through the Button* resources, written ONCE here (the button is not in a window yet) with the
    /// pop-up's own brushes, whose Color Paint sets (hover, press, "on"); Background is <paramref name="fill"/>.
    Button Btn(UIElement content, double w, string id, Action click, Action<bool> hover, SolidColorBrush fill, SolidColorBrush over, SolidColorBrush press, SolidColorBrush edge)
    {
        var b = new Button { Width = w, Height = 28, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), CornerRadius = new CornerRadius(6), Content = content,
            Background = fill, BorderBrush = edge, BorderThickness = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, IsTabStop = false };
        var r = b.Resources;
        r["ButtonBackgroundPointerOver"] = over;
        r["ButtonBackgroundPressed"] = press;
        r["ButtonBackgroundDisabled"] = _fill0;
        r["ButtonBorderBrushPointerOver"] = edge;
        r["ButtonBorderBrushPressed"] = edge;
        AutomationProperties.SetAutomationId(b, id);
        b.PointerEntered += (_, _) => hover(true);
        b.PointerExited += (_, _) => hover(false);
        b.Click += (_, _) => click();
        return b;
    }

    /// Bottom-docked bar: panel over the pill, the why line under it; top-docked (below): mirrored.
    void Arrange()
    {
        _stack.Children.Clear(); _panel.Children.Clear(); _why.Children.Clear();
        var head = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 0, 0, 4) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var title = new TextBlock { Text = "Sound", FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Tag = "ink" };
        head.Children.Add(title); Grid.SetColumn(_dev, 1); head.Children.Add(_dev);
        _panel.Children.Add(head); _panel.Children.Add(_scroll);
        _why.Children.Add(WarnGlyph()); _why.Children.Add(_whyText);
        if (_below) { _stack.Children.Add(_pillLine); _stack.Children.Add(_panel); _stack.Children.Add(_why); }
        else { _stack.Children.Add(_panel); _stack.Children.Add(_pillLine); _stack.Children.Add(_why); }
        _pane.VerticalAlignment = _below ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        // the free row is on the side away from the bar
        var rest = new GridLength(1, GridUnitType.Star);
        _root.RowDefinitions[0].Height = _below ? GridLength.Auto : rest;
        _root.RowDefinitions[1].Height = _below ? rest : GridLength.Auto;
        Grid.SetRow(_pane, _below ? 0 : 1);
    }

    static Viewbox WarnGlyph()
    {
        var c = new Canvas { Width = 16, Height = 16 };
        c.Children.Add(PathOf(Warn, false, 1.3, "LgWarn"));
        return new Viewbox { Width = 12, Height = 12, Margin = new Thickness(0, 2, 0, 0), VerticalAlignment = VerticalAlignment.Top, Child = c, Tag = "warn" };
    }

    /// One SVG path as XAML (BarWindow.PathEl's road): the data re-spaced (WinUI's path parser refuses SVG's compact
    /// forms such as "1.8z" or ".01"), the ink a {ThemeResource} so it follows the theme; only cast to UIElement.
    static UIElement PathOf(string d, bool fill, double stroke, string brush)
    {
        string line = FormattableString.Invariant($"Stroke='{{ThemeResource {brush}}}' StrokeThickness='{stroke}' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round'");
        string paint = fill ? $"Fill='{{ThemeResource {brush}}}'" + (stroke > 0 ? " " + line : "") : line;   // the sun's disc: filled AND stroked
        return (UIElement)XamlReader.Load($"<Path {Ns} Data='{Norm(d)}' {paint}/>");
    }
    static readonly System.Text.RegularExpressions.Regex Tok_ = new(@"[A-Za-z]|[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?");
    static string Norm(string d)
    {
        var sb = new System.Text.StringBuilder();
        foreach (System.Text.RegularExpressions.Match m in Tok_.Matches(d)) sb.Append(m.Value).Append(' ');
        return sb.ToString().Trim();
    }

    // ------------------------------------------------------------------ theme and brushes

    /// The theme in effect: the pop-up's own brushes take its colours IN PLACE (OwnedInk.Theme; Paint sets the state
    /// fills' Color); no Resources key is written. --test says the colours the number and the glyph's hover draw with now.
    void SetTheme(bool dark)
    {
        _dark = dark;
        _root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        _ink.Theme(dark);
        Paint();
        Shadow();
        _glass?.Theme(dark);
        if (_ctx.Test)
            _ctx.Log.Line("theme " + (dark ? "dark" : "light") + ": number ink " + Ink(_num.Foreground) + ", glyph hover "
                + Ink(_glyph.Resources.TryGetValue("ButtonBackgroundPointerOver", out var gh) ? gh : null) + ", device ink " + Ink(_dev.Foreground)
                + " (" + _ink.Count + " brushes repainted in place)");
    }

    /// "#AARRGGBB" of a solid brush, else what it is (a --test line).
    static string Ink(object? b) => b is SolidColorBrush s ? OwnedInk.Hex(s.Color) : b == null ? "(none)" : b.GetType().Name;

    /// The token's colour in the theme in effect (a clear colour when it is not a solid brush), for an owned brush's Color.
    global::Windows.UI.Color C(string key) => B(key) is SolidColorBrush s ? s.Color : default;

    /// The --lg-* token of the current theme (Theme/Tokens.xaml), read in code so every paint follows a theme change.
    object Tok(string key)
    {
        string theme = _dark ? "Dark" : "Light";
        foreach (var d in Application.Current.Resources.MergedDictionaries)
            if (Find(d, key, theme) is { } v) return v;
        if (_missing.Add(key)) _ctx?.Log.Line($"the theme token {key} is missing from Theme/Tokens.xaml, so that part is drawn clear");
        return new SolidColorBrush();
    }
    static object? Find(ResourceDictionary d, string key, string theme)
    {
        if (d.ThemeDictionaries.TryGetValue(theme, out var td) && td is ResourceDictionary t && t.TryGetValue(key, out var v)) return v;
        foreach (var m in d.MergedDictionaries) if (Find(m, key, theme) is { } x) return x;
        return null;
    }
    Brush B(string key) => Tok(key) as Brush ?? new SolidColorBrush();
    readonly HashSet<string> _missing = new();
    double D(string key) => Tok(key) is double v ? v : 0;

    /// --hud-face: light = --lg-fill-strong three times over (one flat colour), dark = --lg-fill-pop.
    Brush Face()
    {
        if (_dark) return B("LgFillPop");
        var c = ((SolidColorBrush)B("LgFillStrong")).Color;
        double a = c.A / 255.0, three = 1 - Math.Pow(1 - a, 3);
        c.A = (byte)Math.Round(three * 255);   // the token's own colour, three layers of its alpha
        return new SolidColorBrush(c);
    }

    // ------------------------------------------------------------------ painting (osd.js paint)

    VolumeState Cur => _st.TryGetValue(_kind, out var s) ? s : new VolumeState(false, null, false, (_kind == "brightness" ? "brightness" : "volume") + " has not been read yet");
    string Label => _kind == "brightness" ? "Brightness" : "Volume";

    void Paint()
    {
        if (_pane == null) return;
        var s = Cur;
        var d = OsdModel.Describe(_kind, s.Ok, s.Level, s.Muted, s.Reason);
        bool vol = _kind == "volume";
        bool muted = vol && d.Muted;
        _pane.Background = _glassUp ? null : Face();
        _pane.BorderBrush = B("LgEdgeOut");
        double r = _open ? D("LgRPop") : D("LgRPill");
        _pane.CornerRadius = new CornerRadius(r);
        _glass?.Radius(new CornerRadius(r));
        _lip.CornerRadius = new CornerRadius(Math.Max(0, r - 1));
        _lip.BorderBrush = _dark ? B("LgLip") : B("LgFill0");   // dark: --lg-lip-up, no outer shadow
        _pane.Width = _open ? OpenW : PillW;
        _pillLine.BorderThickness = _open ? (_below ? new Thickness(0, 0, 0, 1) : new Thickness(0, 1, 0, 0)) : new Thickness(0);
        _pillLine.BorderBrush = _dark ? B("LgDivider") : B("LgSunk");
        foreach (var t in Texts()) t.FontSize = t == _num ? 14 : t == _whyText ? 12 : t.Tag as string == "ink" ? 14 : _dark ? 13 : 12.5;
        foreach (var t in Texts()) t.FontFamily = TextFont;

        // glyph
        bool on = vol && muted && !d.Dead;
        string ink = _dark ? (on || _glyphHover ? "LgInk" : "LgInk2") : on ? "LgAccOn" : "LgInk";
        if (!vol && _dark) ink = "LgInk2";
        _glyphInk = ink;
        if (!Sending) PaintGlyph(d.Dead ? null : d.Fill, muted);
        // the state fills: the pop-up's own brushes (Btn wrote them into the Resources once); only their Color changes here
        _glyphFill.Color = C(on ? (_dark ? "LgPress" : "LgAcc") : "LgFill0");
        _glyphOver.Color = on ? _glyphFill.Color : C(_dark ? "LgPress" : "LgHover");
        _glyphPress.Color = on ? _glyphFill.Color : C(_dark ? "LgCard" : "LgPress");
        _glyphEdge.Color = C(on && _dark ? "LgEdgeOut" : "LgFill0");
        _moreOver.Color = C(_dark ? "LgPress" : "LgHover");
        _morePress.Color = C(_dark ? "LgCard" : "LgPress");
        _glyph.IsEnabled = vol && !d.Dead;
        _glyph.BorderThickness = new Thickness(on && _dark ? 1 : 0);
        _glyph.Opacity = _mutePending ? .6 : 1;
        AutomationProperties.SetName(_glyph, d.Dead ? d.Aria : !vol ? d.Aria : muted ? "Unmute (mute key)" : "Mute (mute key)");
        ToolTipService.SetToolTip(_glyph, AutomationProperties.GetName(_glyph));

        // the chevron (brightness has none); points away from the bar, turned when open
        _more.Visibility = vol ? Visibility.Visible : Visibility.Collapsed;
        // brightness: three columns (28px 1fr 30px), not a fourth of 0: its column gap would still take 8 DIP from the level
        if (vol && _pill.ColumnDefinitions.Count == 3) _pill.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        else if (!vol && _pill.ColumnDefinitions.Count == 4) _pill.ColumnDefinitions.RemoveAt(3);
        _pill.ColumnSpacing = 8;
        string chev = _dark && _moreHover ? "LgInk" : "LgInk2";
        if (chev != _chevDrawn)
        {
            _chevDrawn = chev;
            var cc = new Canvas { Width = 16, Height = 16 };
            cc.Children.Add(PathOf("M4.5 9.8L8 6.3l3.5 3.5", false, 1.4, chev));
            _chev.Child = cc;
        }
        ((RotateTransform)_chev.RenderTransform).Angle = _open ^ _below ? 180 : 0;
        AutomationProperties.SetName(_more, _open ? "Hide the apps" : "Show every app’s volume");

        // the level, the number
        _level.Ink(B("LgTile"), B(muted ? "LgInk3" : "LgAcc"), B(_dark ? "LgInk" : "LgAccOn"), B("LgEdgeOut"));
        _level.Live = !d.Dead;
        _level.Opacity = d.Dead ? .5 : 1;
        AutomationProperties.SetName(_level, Label);
        if (!Sending) { _level.Value = d.Fill; _num.Text = d.Value; }
        _num.Foreground = d.Dead ? _inkT2 : _inkT;
        _num.FontWeight = d.Dead ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.SemiBold;
        AutomationProperties.SetName(_num, _num.Text);
        AutomationProperties.SetHelpText(_pane, d.Aria);

        // a line of why
        string line = d.Dead ? Sentence(Label + " is unavailable: " + OsdModel.Plain(s.Reason)) : _why_ != null ? Sentence(_why_) : "";
        _whyText.Text = line;
        _why.Visibility = line.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _whyText.Foreground = _inkWarn;
        _dev.Foreground = _inkT2;
        foreach (var t in Texts()) if (t.Tag as string == "ink") t.Foreground = _inkT;
        if (_open) PaintApps();
    }

    IEnumerable<TextBlock> Texts()
    {
        yield return _num; yield return _whyText; yield return _dev;
        if (_panel.Children.Count > 0 && _panel.Children[0] is Grid g && g.Children[0] is TextBlock title) yield return title;
    }

    string _glyphInk = "LgInk";
    void PaintGlyph(int? level, bool muted)
    {
        bool vol = _kind == "volume";
        string key = FormattableString.Invariant($"{_kind}|{level}|{muted}|{_glyphInk}");
        if (key == _glyphDrawn) return;
        _glyphDrawn = key;
        _glyphBox.Child = GlyphCanvas(vol ? OsdModel.VolumeGlyph(level, muted) : OsdModel.SunGlyph(level), _glyphInk);
    }

    static Canvas GlyphCanvas(IReadOnlyList<Mantle.Core.Features.Osd.GlyphPart> parts, string ink)
    {
        var c = new Canvas { Width = 16, Height = 16 };
        foreach (var g in parts) c.Children.Add(PathOf(g.Data, g.Fill, g.Stroke, ink));
        return c;
    }

    static string Sentence(string s) => s.Length == 0 || ".!?…".IndexOf(s[^1]) >= 0 ? s : s + ".";

    // ------------------------------------------------------------------ the panel (apps)

    void SetOpen(bool on)
    {
        on = on && _kind == "volume";
        if (on == _open) return;
        _open = on;
        _panel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on) { _mix.Open(); WatchOutside(); } else { _mix.Close(); UnwatchOutside(); }
        Paint();
        Hold();
    }

    // ------------------------------------------------------------------ what the user does on it

    void OnGlyph()
    {
        _fader.Poke();
        if (_ctx.Test) _ctx.Log.Line("glyph clicked (" + _kind + ")");
        if (_kind != "volume" || _mutePending) return;
        var cur = Cur;
        if (!cur.Ok) return;
        bool want = !cur.Muted;
        _st["volume"] = cur with { Muted = want };   // the click shows at once...
        _mutePending = true;
        Paint();
        _ = Set("mute", want, cur, want ? "Mute" : "Unmute");
    }

    void OnWheel(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (Cur is { Ok: false }) return;
        e.Handled = true;
        int delta = e.GetCurrentPoint(_pane).Properties.MouseWheelDelta;
        var w = OsdModel.Wheel(_wheelAcc, -delta / 120.0 * OsdModel.Notch, 0);
        _wheelAcc = w.Acc;
        if (w.Steps == 0) return;
        double v = _level.Value;
        for (int i = 0; i < Math.Abs(w.Steps); i++) v = w.Steps > 0 ? Math.Floor(v / 2) * 2 + 2 : Math.Ceiling(v / 2) * 2 - 2;
        v = Math.Max(0, Math.Min(100, v));
        if (v == _level.Value) { _fader.Poke(); return; }
        Step((int)v);
    }

    /// One sender per level: the newest value wins, at most one set in flight and one per 16 ms (osd.js master).
    readonly Dictionary<string, LatestSender<int>> _send = new();
    bool SendingOf(string k) => _send.TryGetValue(k, out var s) && s.Busy;
    /// The level is the user's now: no reading takes it from the pointer.
    bool Sending => _level.Dragging || SendingOf(_kind);

    void Hold() => _fader.Hold(_pinned || Sending || _mix.Holding);

    void Step(int v)
    {
        if (Cur is { Ok: false }) return;
        _level.Value = v;
        _num.Text = v.ToString(System.Globalization.CultureInfo.InvariantCulture);
        PaintGlyph(v, _kind == "volume" && Cur.Muted);
        _fader.Poke();
        string k = _kind;
        if (!_send.TryGetValue(k, out var s))
            _send[k] = s = new LatestSender<int>(x => Set(k, x, Cur, k == "brightness" ? "Brightness" : "Volume"),
                (t, a) => _ = new DispatcherQueueTimerHandle(_ctx.Dispatcher, (int)Math.Ceiling(t.TotalMilliseconds), a), () => Environment.TickCount64, 16,
                () => { if (_win != null && _shown) { Hold(); Paint(); } });
        s.Push(v);
    }

    /// A reading that did not come from this pop-up's own sets. The sender forgets what it sent last, or going back to that
    /// level would look like nothing to send.
    void Take(string k, VolumeState st)
    {
        if (SendingOf(k) || (_level.Dragging && k == _kind)) return;
        _send.Remove(k);
        _st[k] = st;
    }

    /// qs.set {part, value} as the page sends it; a refusal is a line of why, never silent.
    async System.Threading.Tasks.Task<bool> Set(string part, object value, VolumeState before, string what)
    {
        var a = new JsonObject { ["part"] = part, ["value"] = value is bool b ? JsonValue.Create(b) : JsonValue.Create((int)value) };
        var r = await _ctx.CallAsync("qs.set", a);
        if (part == "mute") _mutePending = false;
        if (r.Ok && r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("state", out var st) && st.ValueKind == JsonValueKind.Object)
            _st[part == "mute" ? "volume" : part] = new VolumeState(!(st.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.False),
                st.TryGetProperty("level", out var l) && l.ValueKind == JsonValueKind.Number ? l.GetDouble() : null,
                st.TryGetProperty("muted", out var m) && m.ValueKind == JsonValueKind.True, null);
        else if (!r.Ok && part == "mute") _st["volume"] = before;   // refused: spring back
        _why_ = r.Ok ? null : what + (part == "mute" ? " did not take: " : " did not change: ") + OsdModel.Plain(r.Error);
        if (_win != null) Paint();   // Sending: the level and the number stay the user's
        return r.Ok;
    }

    // ------------------------------------------------------------------ show, level, fade (osd.js show/level/fadeOut/gone)

    void OnShow(OsdShow p)
    {
        string k = p.Kind == "brightness" ? "brightness" : "volume";
        // a brightness key does not pull the open panel from under the pointer; the number is still taken, or this pop-up's
        // "faded" would name an older show and the feature would think it is still up
        if (_shown && _open && k != _kind && _fader.State.Hovered) { _seq = p.Seq; Take(k, p.State); return; }
        Take(k, p.State);
        if (k != _kind) { _why_ = null; _kind = k; if (k != "volume") SetOpen(false); }
        _seq = p.Seq;
        bool fresh = !_shown;
        StopFade();
        _pane.Opacity = 1;
        _shown = true;
        if (p.Expand && _kind == "volume") SetOpen(true);
        _pinned = p.Hold;
        Hold();
        Paint();
        _fader.Poke();
        Place(fresh);
        _ctx.Log.Line($"shown ({p.Via}, {k} {(p.State.Ok ? p.State.Level?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?" : "unavailable")}{(p.State.Muted ? ", muted" : "")}{(p.Expand ? ", panel open" : "")}, seq {p.Seq})");
        if (p.Expand && p.Via == "bar") CheckSeen(p.Seq);
    }

    void OnLevel(OsdLevel p)
    {
        string k = p.Kind == "brightness" ? "brightness" : "volume";
        Take(k, p.State);
        if (!_shown || k != _kind) return;
        Paint();
        if (!_fader.State.Hovered) _fader.Poke();
        WindowKinds.Raise(_hwnd, _ctx.Dispatcher, "osd");
    }

    int FadeMs => Reduced() ? 0 : 260;   // --lg-dur-out

    void FadeOut()
    {
        int s = _seq;
        if (FadeMs > 0 && !_dark)
        {
            var a = new DoubleAnimationUsingKeyFrames();
            a.KeyFrames.Add(new SplineDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(FadeMs)), Value = 0, KeySpline = new KeySpline { ControlPoint1 = new global::Windows.Foundation.Point(.22, .68), ControlPoint2 = new global::Windows.Foundation.Point(.30, 1) } });
            Storyboard.SetTarget(a, _pane); Storyboard.SetTargetProperty(a, "Opacity");
            _fade = new Storyboard(); _fade.Children.Add(a); _fade.Begin();
        }
        else _pane.Opacity = 0;   // dark: no transition (osd.css); the window still goes after fadeMs
        _fading = new DispatcherQueueTimerHandle(_ctx.Dispatcher, FadeMs, () =>
        {
            _fading = null;
            Gone();
            _ = _ctx.CallAsync("osd.faded", new JsonObject { ["seq"] = s });
        });
    }

    void StopFade() { _fading?.Dispose(); _fading = null; _fade?.Stop(); _fade = null; }

    void Gone()
    {
        bool was = _shown;
        _shown = false;
        LetGo();
        _why_ = null;
        Win32.ShowWindow(_hwnd, 0 /* SW_HIDE */);
        _glass?.Down();
        if (was && _ctx.Test) _ctx.Log.Line($"faded and hidden (seq {_seq})");
        if (was) _saysGone?.Invoke();
    }

    /// Hidden: nothing of it runs any more.
    void LetGo()
    {
        SetOpen(false);
        UnwatchOutside();
        StopPlace();
        _pinned = false;
        _level?.LetGo();
        _fader.Reset();
    }

    static bool Reduced() { try { return !new global::Windows.UI.ViewManagement.UISettings().AnimationsEnabled; } catch (Exception) { return false; } }

    // ------------------------------------------------------------------ the light drop shadow (--lg-shadow; dark has none)

    /// The light drop shadow: --lg-shadow drawn by CssShadow (the CSS formula into a bitmap) behind the pane, nothing in dark
    /// (the lip only). Composition's DropShadow drew it as a hard dark band (see CssShadow), so it is not used here.
    string _shadowKey = "";
    void Shadow()
    {
        if (_dark || _pane.ActualWidth <= 0 || _root.ActualWidth <= 0) { _shadowHost.Children.Clear(); _shadowKey = ""; return; }
        double scale = _root.XamlRoot?.RasterizationScale ?? 1;
        var o = _pane.TransformToVisual(_root).TransformPoint(new global::Windows.Foundation.Point(0, 0));
        int w = (int)Math.Ceiling(_root.ActualWidth * scale), h = (int)Math.Ceiling(_root.ActualHeight * scale);
        var box = new CssShadow.Box(o.X, o.Y, _pane.ActualWidth, _pane.ActualHeight, _pane.CornerRadius.TopLeft);
        string key = FormattableString.Invariant($"{w}x{h}@{scale}:{box}");
        if (key == _shadowKey) return;
        _shadowKey = key;
        // lane native-r8-startup: the blur runs on a pool thread (it held the UI thread ~0.8 s at start on a CI runner, the
        // first layout of this hidden, parked window); one at a time, into one reused buffer, and when it lands the newest
        // size wins (a size that came while it ran is drawn next). Only the bitmap's one copy is on the UI thread.
        if (_shadowBusy) return;
        _shadowBusy = true;
        int bytes = Math.Max(1, w) * Math.Max(1, h) * 4;
        if (_shadowPx.Length < bytes) _shadowPx = new byte[bytes];
        var px = _shadowPx; var q = _ctx!.Dispatcher;
        System.Threading.Tasks.Task.Run(() => CssShadow.Into(px, w, h, scale, new[] { box }, CssShadow.LightLg)).ContinueWith(t => q.PostUi("the OSD's light shadow", () => {
            _shadowBusy = false;
            if (_shadowGone) return;
            if (t.IsFaulted) { _ctx?.Log.Line("the light shadow could not be drawn: " + PlatformWords.Kind(t.Exception)); _shadowKey = ""; return; }
            if (key != _shadowKey) { _shadowKey = ""; Shadow(); return; }
            var img = new Image { Source = CssShadow.FromPixels(px, w, h), Width = w / scale, Height = h / scale,
                Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
            _shadowHost.Children.Clear();
            _shadowHost.Children.Add(img);
        }), System.Threading.Tasks.TaskScheduler.Default);
    }
    bool _shadowBusy, _shadowGone;
    byte[] _shadowPx = Array.Empty<byte>();

    // ------------------------------------------------------------------ ISurface

    public void Show(string why)
    {
        // a surface.show: ask the feature, so the reading, the seq and the backstop are its (osd.show, the bar's road)
        var spec = _ctx.Test ? TestSpec() : null;
        string cmd = spec != null ? "osd.testShow" : "osd.show";
        var args = spec != null ? (JsonObject)spec.DeepClone() : new JsonObject { ["via"] = why.Length > 40 ? why[..40] : why };
        _ = Ask(cmd, args, why);
    }

    async System.Threading.Tasks.Task Ask(string cmd, JsonObject args, string why)
    {
        var r = await _ctx.CallAsync(cmd, args);
        if (!r.Ok) _ctx.Log.Line($"not shown ({why}): {cmd}: {r.Error}");
    }

    public void Hide(string why)
    {
        if (!_shown) return;
        StopFade();
        int s = _seq;
        Gone();
        _ctx.Log.Line("hidden (" + why + ")");
        _ = _ctx.CallAsync("osd.faded", new JsonObject { ["seq"] = s });
    }

    public void Destroy(string why)
    {
        _shadowGone = true;
        StopFade();
        foreach (var s in _subs) s.Dispose();
        _subs.Clear();
        Unmake();
        _ctx?.Log.Line("destroyed (" + why + ")");
    }

}

/// A one-shot UI-thread timer that can be dropped.
internal sealed partial class DispatcherQueueTimerHandle : IDisposable
{
    Microsoft.UI.Dispatching.DispatcherQueueTimer? _t;
    public DispatcherQueueTimerHandle(Microsoft.UI.Dispatching.DispatcherQueue q, int ms, Action action)
    {
        _t = q.CreateTimer();
        _t.Interval = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        _t.IsRepeating = false;
        _t.Tick += (_, _) => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; if (_t == null) return; Dispose(); action(); };
        _t.Start();
    }
    public void Dispose() { _t?.Stop(); _t = null; }
}

/// The fader's clock on the surface's UI thread.
internal sealed partial class UiClock : IToastClock
{
    readonly Microsoft.UI.Dispatching.DispatcherQueue _q;
    public UiClock(Microsoft.UI.Dispatching.DispatcherQueue q) { _q = q; }
    public double NowMs => Environment.TickCount64;
    public IDisposable Later(int ms, Action action) => new DispatcherQueueTimerHandle(_q, ms, action);
}
