using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Osd;
using Mantle.Core.Features.TopBar;
using Mantle.Core.Look;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.TopBar;

// The top bar: the native form of ui/topbar (index.html, topbar.css, topbar.js). ONE window titled exactly "Mantle top
// bar" (sidecar/MenuBar.cs checks the title before it ever removes a stale app bar), made at start and parked hidden,
// placed at the PRIMARY display's top-left, its full width, 28 DIP tall (physical px = round(28 x scale)). Frameless,
// not resizable (no sizing bands: the hit test is CLIENT everywhere), no taskbar button, shown without activating.
// Live it is topmost; a --test window is never topmost.
//
// It only draws. The feature (Mantle.Core/Features/TopBar) decides: "topbar.visible" shows or hides it, "topbar.place"
// re-places it at a height (an open menu, a display change), "topbar.focus" / "topbar.stats" are what the strip says.
// It reports where it is ("topbar.placed", with its hwnd, which the feature's app bar needs) and what the display did
// ("topbar.display": WM_DISPLAYCHANGE, WM_DPICHANGED, SPI_SETWORKAREA), and re-places itself at once on each.
//
// The strip (TOP-002, TOP-018..027): the Mantle glyph, the focused app's bold name, its own menus (or "Window"), fitted
// with TopBarModel.FitTitles (the app name gives way first, then "»"); on the right the stat cells (CPU, RAM, GPU,
// NET, PING) and the two tool buttons (timer, notes). Light: --lg-fill-fb over what is behind with the inset
// --lg-edge-out line at its bottom; dark: --lg-fill-pop, no line. The see-through look (look.md SEE-012, the user's
// 2026-11-11 decision) replaces Electron's blurred strip and its colour under: the desktop still, sharp and lined up
// with the screen (the bar is the top strip of it), under one tint, in both themes; those fills stay for no still.
// The islands look (lane r18-topbar-islands, every run but MANTLE_TEST_GLASS=electron): the strip is ground (the still
// at Dim over rgb(9, 10, 11), never raised) with the menus, the stats and the tools straight on it, no islands (r19-topbar-stats;
// TopBarSurface.Islands.cs).
// The dropdowns and their keys are TopBarSurface.Menus.cs, the stat dropdowns TopBarSurface.Stats.cs. Not drawn yet
// (docs/lanes/topbar.md "Left"): app power, the ping test, the menus' motion and glass.
[Surface("topbar", AtStart = true)]
internal sealed partial class TopBarSurface : ISurface
{
    const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'";
    const double Pad = 8, Gap = 10;
    static FontFamily? _textFont;
    static FontFamily TextFont => _textFont ??= new("Segoe UI Variable Text, Segoe UI Variable, Segoe UI");   // a XAML object: made at its first use, on the UI thread
    const string GlyphPath = "M4.5,2.5 H11.5 A2.5,2.5 0 0 1 14,5 V11 A2.5,2.5 0 0 1 11.5,13.5 H4.5 A2.5,2.5 0 0 1 2,11 V5 A2.5,2.5 0 0 1 4.5,2.5 Z M2,6 H14";
    const string TimerPath = "M13.25,9.25 A5.25,5.25 0 1 1 2.75,9.25 A5.25,5.25 0 1 1 13.25,9.25 Z M8,9.25 V6.5 M6.25,1.75 H9.75 M12.3,4.45 L13.25,3.5";
    const string NotePath = "M3.25,2.25 H9.75 L12.75,5.25 V13.75 H3.25 Z M9.5,2.5 V5.5 H12.5 M5.75,8.25 H10.25 M5.75,11 H8.75";

    ISurfaceContext _ctx = null!;
    Window _win = null!;
    IntPtr _hwnd;
    Grid _root = null!, _bar = null!;
    Border _face = null!, _line = null!;
    Grid _faceGrid = null!;
    Mantle.App.Shell.Glass.GlassLayer? _glass;     // the strip's see-through look; null with MANTLE_TEST_GLASS=electron
    Mantle.App.Shell.Glass.MenuGlass? _menuGlass;  // the dropdowns' (TopBarSurface.Menus.cs, .Stats.cs)
    bool _glassUp, _themed;                         // the picture is up (the face's own fill is off); a theme was painted
    StackPanel _left = null!, _right = null!;
    readonly List<IDisposable> _subs = new();
    readonly HashSet<string> _missing = new();
    bool _dark, _shown, _activated, _test;
    int _height = TopBarRules.BarDip;
    string? _openKey;
    JsonObject? _focus, _menu; JsonObject? _stats; string? _paused;
    IReadOnlyList<TopBarTitle> _titles = Array.Empty<TopBarTitle>();
    FrameNative.SubclassProc? _proc;
    string _lastPlaced = "";

    public bool Shown => _shown;

    // ------------------------------------------------------------------ create

    public void Create(ISurfaceContext ctx)
    {
        try { CreateCore(ctx); }
        catch (Exception e)
        {
            // the host logs only the message; the frames say WHERE (a bare "Specified cast is not valid" said nothing)
            var at = (e.StackTrace ?? "").Split('\n').Select(PlatformWords.Frame).Where(l => l.Length > 0).Take(4);
            ctx.Log.Line($"made: failed: {PlatformWords.Kind(e)} at {string.Join(" < ", at)}");
            throw;
        }
    }

    void CreateCore(ISurfaceContext ctx)
    {
        _ctx = ctx;
        _test = ctx.Test;
        Build();
        _win = new Window { Title = TopBarRules.Title, Content = _root };
        var p = OverlappedPresenter.Create();
        p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = false; p.IsAlwaysOnTop = !_test;   // TOP-212/213, TOP-222
        p.SetBorderAndTitleBar(false, false);
        _win.AppWindow.SetPresenter(p);
        _win.AppWindow.IsShownInSwitchers = false;
        _win.SystemBackdrop = new SeeThroughBackdrop(ctx.Log.Line);
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_win);
        int pref = Win32.DWMWCP_DONOTROUND; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, 4);
        int none = Win32.DWMWA_COLOR_NONE; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref none, 4);
        WindowKinds.Frameless(_hwnd);
        WindowKinds.StripFrame(_hwnd);
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_TOOLWINDOW;   // no taskbar button
        if (Host.Quiet) ex |= Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;   // WIN-028: a quiet test window draws nothing
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        if (Host.Quiet) Win32.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32.LWA_ALPHA);
        TransparentBackdrop.MakeSeeThrough(_hwnd);
        MakeGlass();
        IslandsMade();
        // display changes: re-place at once, and tell the feature (its verdict and burst decide the app bar's part)
        _proc = Proc;
        FrameNative.SetWindowSubclass(_hwnd, _proc, new UIntPtr(0x5442), IntPtr.Zero);

        SetTheme(false);   // the theme event (replayed at once) repaints in dark
        _subs.Add(ctx.On<ThemePayload>("theme", t => SetTheme(t.View.Theme == "dark")));
        _subs.Add(ctx.On<TopBarVisible>("topbar.visible", OnVisible));
        _subs.Add(ctx.On<TopBarPlace>("topbar.place", pl => { _height = pl.Height; Place(pl.Why); if (_open != null) Reveal(); }));
        _subs.Add(ctx.On<TopBarFocus>("topbar.focus", OnFocus));
        _subs.Add(ctx.On<TopBarStats>("topbar.stats", OnStats));
        _subs.Add(ctx.On<TopBarClose>("topbar.close", c => CloseAll(false, c.Why)));
        _subs.Add(ctx.On<TopBarNote>("topbar.note", n => SetNote(n.Text)));
        InstallMenus();
        Place("made");
        Prime();   // TOP-221: the one Activate, now, before the first show can meet a pop-up
        ctx.Log.Line("made hidden and parked (" + (Host.Quiet ? "test: quiet" : _test ? "test: visible" : "live") + ")");
    }

    void Build()
    {
        _root = new Grid { Background = ClearBrush(), VerticalAlignment = VerticalAlignment.Top };
        _bar = new Grid { Height = TopBarRules.BarDip, VerticalAlignment = VerticalAlignment.Top, Padding = new Thickness(Pad, 0, Pad, 0), ColumnSpacing = Gap };
        AutomationProperties.SetName(_bar, "Menu bar");
        AutomationProperties.SetAutomationId(_bar, "topbar.bar");
        _bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _face = new Border { Height = TopBarRules.BarDip, VerticalAlignment = VerticalAlignment.Top };
        _line = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom };   // inset 0 -1px 0 --lg-edge-out (light)
        var faceGrid = _faceGrid = new Grid { Height = TopBarRules.BarDip, VerticalAlignment = VerticalAlignment.Top };
        faceGrid.Children.Add(_face); faceGrid.Children.Add(_line);
        _left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        Grid.SetColumn(_right, 1);
        _bar.Children.Add(_left); _bar.Children.Add(_right);
        if (!Mantle.App.Shell.Glass.DesktopGlass.ElectronLook) BuildIslands();   // TopBarSurface.Islands.cs
        _root.Children.Add(faceGrid);
        _root.Children.Add(_bar);
        BuildMenus();
        _root.SizeChanged += (_, _) => Fit();
        _root.RequestedTheme = ElementTheme.Light;
    }

    // ------------------------------------------------------------------ the theme tokens (Theme/Tokens.xaml)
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
    Brush Br(string key) => Tok(key) as Brush ?? new SolidColorBrush();
    /// A clear brush that still takes clicks (a null Background would not hit-test). A new SolidColorBrush's colour is
    /// all-zero ARGB, so no colour literal is needed.
    static Brush ClearBrush() => new SolidColorBrush();
    double Dbl(string key, double dflt) => Tok(key) is double v ? v : dflt;

    void SetTheme(bool dark)
    {
        if (_dark == dark && _themed) return;
        _dark = dark; _themed = true;
        _ch = 0;   // measured at the other theme's text size
        _root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        // TOP-004: 12.5 px light, 13 px dark
        _face.Background = _glassUp ? null : Br(dark ? "LgFillPop" : "LgFillFb");
        Line();
        _glass?.Theme(dark);
        Render();
        IslandsTheme();
        RepaintOpen();   // TOP-199: an open menu in the new theme's sizes (TopBarSurface.Edges.cs)
        _ctx.Log.Line("theme " + (dark ? "dark" : "light"));
    }

    /// The light bottom line (inset 0 -1px 0 --lg-edge-out): light only, and in the islands look only over the plain fill
    /// (the ground over the picture is Dim and nothing else).
    void Line() => _line.Background = _dark || (_islands && _glassUp) ? null : Br("LgEdgeOut");

    // ------------------------------------------------------------------ the strip
    /// A strip button: the fixed parts through XAML (a template of a Border and a ContentPresenter, no focus visuals, press
    /// to open), the themed parts in code. Each code step is guarded: a step that throws is logged once with what it was
    /// (the first runner build threw a bare "Specified cast is not valid" from this method) and the button still comes.
    Button MakeButton(string id, string name, bool bold = false)
    {
        var b = (Button)XamlReader.Load($"<Button {Ns} Height='22' Padding='9,0,9,0' VerticalAlignment='Center' ClickMode='Press' IsTabStop='True' UseSystemFocusVisuals='False'>"
            + "<Button.Template><ControlTemplate TargetType='Button'><Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='{TemplateBinding CornerRadius}' Padding='{TemplateBinding Padding}'>"
            + "<ContentPresenter Content='{TemplateBinding Content}' Foreground='{TemplateBinding Foreground}' VerticalAlignment='Center' HorizontalAlignment='Left'/></Border></ControlTemplate></Button.Template></Button>");
        Step("fill", () => b.Background = ClearBrush());
        Step("font", () => b.FontFamily = TextFont);
        Theme(b, id);
        if (_islands) Step("bar size", () => { b.Height = TopBarIslands.BtnH; b.Padding = new Thickness(TopBarIslands.BtnPadX, 0, TopBarIslands.BtnPadX, 0); });   // topbar.css:130 .t 22 tall, 0 9px
        Step("weight", () => b.FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal);
        Step("automation id", () => AutomationProperties.SetAutomationId(b, id));
        Step("automation name", () => AutomationProperties.SetName(b, name));
        Step("focus ring", () => { b.BorderThickness = new Thickness(0); FocusRing(b); });   // TOP-028 (TopBarSurface.Motion.cs)
        Step("hover", () =>
        {
            b.PointerEntered += (_, _) => { if (TopBarTitleOff.HoverFill(!TitleOff(b), IsOpen(b))) b.Background = Ib(id, "LgHover"); };   // TOP-021: none on a disabled title
            b.PointerExited += (_, _) => { if (!IsOpen(b)) b.Background = ClearBrush(); };
        });
        return b;
    }
    /// The parts of a strip button that follow the theme and the side its item wears: MakeButton sets them once, and a
    /// kept right-side button (it is never made again, TopBarRight) gets them again on every redraw.
    void Theme(Button b, string id)
    {
        Step("corner", () => b.CornerRadius = new CornerRadius(_islands ? TopBarIslands.BtnRadius : Dbl("LgRCtl", 6)));   // topbar.css:130, glass-light.css:187
        Step("ink", () => b.Foreground = Ib(id, "LgInk"));   // the side the item wears (TopBarSurface.Ink.cs)
        Step("font size", () => b.FontSize = _islands ? TopBarIslands.TextFs(_dark) : _dark ? 13 : 12.5);   // topbar.css:22 / :280
    }
    readonly HashSet<string> _stepFailed = new();
    void Step(string what, Action a)
    {
        try { a(); }
        catch (Exception e) when (e is InvalidCastException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            if (_stepFailed.Add(what)) _ctx.Log.Line($"a strip button's {what} could not be set: {PlatformWords.Kind(e)}");
        }
    }
    bool IsOpen(Button b) => _openKey != null && (b.Tag as string) == _openKey;

    static Viewbox Glyph(string data, double size, Brush ink, double stroke = 1.5)
    {
        // the path data through XAML (as QsPanel does): XamlBindingHelper.ConvertValue to Geometry threw "Specified cast is
        // not valid" on the runner, so the surface was never made
        var path = (Microsoft.UI.Xaml.Shapes.Path)XamlReader.Load($"<Path {Ns} Data='{data}'/>");
        path.Stroke = ink; path.StrokeThickness = stroke;
        path.StrokeStartLineCap = PenLineCap.Round; path.StrokeEndLineCap = PenLineCap.Round; path.StrokeLineJoin = PenLineJoin.Round;
        path.Width = 16; path.Height = 16;
        var c = new Canvas { Width = 16, Height = 16 }; c.Children.Add(path);
        return new Viewbox { Width = size, Height = size, Child = c };
    }

    /// The left side's buttons, made ONCE per title key and restyled in place on every Render (Core TopBarLeft / KeptPool,
    /// as the right side's): a press on a title or on "»" never lands on a button a redraw threw away (the ink's side
    /// change, TopBarSurface.Ink.cs, re-renders the whole strip). The panel changes only through TopBarLeft.Steps.
    KeptPool<Button>? _titlePool;
    Button? _moreBtn;
    /// What _left holds now, by automation id, in order; and the label each title showed when it was last styled.
    readonly List<string> _leftNow = new();
    readonly Dictionary<string, string> _titleShown = new(StringComparer.Ordinal);

    void Render()
    {
        if (_ctx == null) return;
        _titles = TopBarModel.Titles(_focus, _menu, _overGames, _peeking, _layouts, _glassWhy);
        _titlePool ??= new KeptPool<Button>(MakeTitle);
        int was = _fitShown;
        _fitShown = int.MaxValue;
        foreach (var t in _titles) StyleTitle(_titlePool.Get(TopBarLeft.Title(t.Key)), t);
        // "»" stays where it is only when Fit runs on past its first check right after this and places it again; otherwise
        // it comes out, as the old Clear() took it out (fewer than two titles: Fit returns at once). A redraw with a menu
        // open (a theme or ink change) fits too, or "»" and what it holds would be gone until the menu closed.
        bool fitWillPlace = _titles.Count >= 2;
        Arrange(_left, "left side", _leftNow, TopBarLeft.Order(_titles.Select(t => t.Key), fitWillPlace ? TopBarLeft.MoreAt(_leftNow) : null), left: true);
        RenderRight();
        Fit(force: true);
        if (_open != null) OpenFollows(was);   // TopBarSurface.Edges.cs
    }

    /// A title button, made once per title key: its Click, drag and hover-slide are wired here and never again. The index
    /// is found from the key when the click fires (TopBarLeft.Pick), never captured when the button was made.
    Button MakeTitle(string id)
    {
        string key = TopBarLeft.KeyOf(id);
        var b = MakeButton(id, key);
        b.Tag = key;
        MenuRole(b);
        b.Click += (_, _) => OnTitleKey(key);
        ArmDrag(b);
        b.PointerEntered += (_, _) => SlideKey(key);
        b.PointerExited += (_, _) => HideOffTip(key, "the pointer left");   // TOP-021: a press's tooltip goes with the pointer
        return b;
    }

    // ---- TOP-021: a disabled title (native v2, the PD's spec t_907855; Core TopBarTitleOff). At rest it looks like any
    // title (same ink, weight, face); IsEnabled stays true so it hovers, focuses and keeps its tooltip; no hover or press
    // fill; its tooltip says it isn't available; a press opens nothing and shows that tooltip at once for 4 s.
    readonly HashSet<string> _titleOff = new(StringComparer.Ordinal);
    readonly Dictionary<string, ToolTip> _offTips = new(StringComparer.Ordinal);
    DispatcherQueueTimer? _offTipT;
    string? _offTipKey;

    /// A kept title button that stands for a disabled title now.
    bool TitleOff(Button b) => b.Tag is string k && _titleOff.Contains(k);

    /// A press on a disabled title: nothing opens; its tooltip shows at once and goes after 4 s or on pointer leave.
    void OffPress(TopBarTitle t)
    {
        _ctx.Log.Line(TopBarTitleOff.PressLine(t.Key));
        if (!_offTips.TryGetValue(t.Key, out var tip)) return;
        HideOffTip(_offTipKey, "another press");
        tip.IsOpen = true;
        _offTipKey = t.Key;
        _offTipT ??= _ctx.Dispatcher.CreateTimer();
        _offTipT.Stop();
        _offTipT.IsRepeating = false;
        _offTipT.Interval = TimeSpan.FromMilliseconds(TopBarTitleOff.PressTipMs);
        _offTipT.Tick -= OffTipTick; _offTipT.Tick += OffTipTick;
        _offTipT.Start();
    }
    void OffTipTick(DispatcherQueueTimer t, object e) { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; t.Stop(); HideOffTip(_offTipKey, "4 s"); }
    void HideOffTip(string? key, string why)
    {
        if (key == null || key != _offTipKey || !_offTips.TryGetValue(key, out var tip) || !tip.IsOpen) return;
        tip.IsOpen = false;
        _offTipKey = null;
        _offTipT?.Stop();
        if (_test) _ctx.Log.Line($"title tooltip hidden: {key} ({why})");
    }

    /// A kept title restyled for this Render: everything a new button had (visible, no width cap, the clear or pressed
    /// fill), its face (the glyph or its words), weight, ink, name and tooltip.
    void StyleTitle(Button b, TopBarTitle t)
    {
        string id = TopBarLeft.Title(t.Key);
        Theme(b, id);
        b.Visibility = Visibility.Visible; b.MaxWidth = double.PositiveInfinity;
        Step("weight", () => b.FontWeight = t.Bold ? FontWeights.SemiBold : FontWeights.Normal);
        AutomationProperties.SetName(b, t.Glyph ? "Mantle" : t.Label);
        if (t.Glyph) { b.Padding = new Thickness(TopBarIslands.GlyphPadX, 0, TopBarIslands.GlyphPadX, 0); b.Content = Glyph(GlyphPath, TopBarIslands.Glyph, Ib(id, "LgInk"), TopBarIslands.IconStroke(_dark)); ToolTipService.SetToolTip(b, TopBarTitleOff.TipFor(t)); }
        else
        {
            b.Padding = _islands ? new Thickness(TopBarIslands.BtnPadX, 0, TopBarIslands.BtnPadX, 0) : new Thickness(9, 0, 9, 0);   // MakeButton's
            if (b.Content is TextBlock tb) { tb.Text = t.Label; tb.FontWeight = b.FontWeight; }
            else b.Content = new TextBlock { Text = t.Label, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, FontWeight = b.FontWeight };
            ToolTipService.SetToolTip(b, null);
        }
        // TOP-021 (native v2, the PD's spec): a disabled title wears the same ink as any title (no LgInk3); its cue is no fill
        // and its tooltip. A ToolTip object, so a press can show it at once (OffPress).
        bool off = !TopBarTitleOff.PressOpens(t);
        if (off) { _titleOff.Add(t.Key); var tip = _offTips.TryGetValue(t.Key, out var was) ? was : (_offTips[t.Key] = new ToolTip()); tip.Content = TopBarTitleOff.TipFor(t); ToolTipService.SetToolTip(b, tip); }
        else { _titleOff.Remove(t.Key); if (_offTips.Remove(t.Key, out var gone)) { gone.IsOpen = false; if (_offTipKey == t.Key) _offTipKey = null; } if (!t.Glyph) ToolTipService.SetToolTip(b, null); }
        AutomationProperties.SetItemStatus(b, TopBarTitleOff.StatusFor(t));
        b.Background = IsOpen(b) ? Ib(id, "LgPress") : ClearBrush();
        _titleShown[t.Key] = t.Label;
    }

    /// "»", made once: its Click and hover-slide read where it stands (_fitShown) when they fire.
    Button MakeMore()
    {
        var more = MakeButton(TopBarLeft.More, "More menus"); more.Tag = "more";
        MenuRole(more);
        _ctx.Log.Line("» made (once per run: Fit keeps it and only moves it)");   // the keep test's witness (TopBarKeepTests)
        more.Content = new TextBlock { Text = "»", FontSize = TopBarIslands.MoreFs };
        ToolTipService.SetToolTip(more, "More menus");
        more.Click += (_, _) => OnTitlePress(_fitShown);
        more.PointerEntered += (_, _) => Slide(_fitShown);
        return more;
    }

    /// The kept "»" restyled for this Fit: theme, padding, ink and the clear fill a new one had.
    void StyleMore(Button more)
    {
        Theme(more, TopBarLeft.More);
        more.Padding = new Thickness(TopBarIslands.MorePadX, 0, TopBarIslands.MorePadX, 0);   // topbar.css:136
        if (more.Content is TextBlock tb) tb.Foreground = Ib(TopBarLeft.More, "LgInk2");
        more.Background = IsOpen(more) ? Ib(TopBarLeft.More, "LgPress") : ClearBrush();
    }

    /// One drawn stat cell, kept so a 1 s sample only changes its words (rebuilding the right side every second cost
    /// the idle bar its CPU budget in the UI tests' idle-CPU check).
    sealed class Cell { public Button B = null!; public TextBlock K = null!; public Microsoft.UI.Xaml.Documents.Run V = null!; public TextBlock T = null!; public string Ink = "", Name = "", Tip = ""; }
    /// The stat cells shown now (by stat key): the kept instances from _cellPool, refilled on every redraw.
    readonly Dictionary<string, Cell> _cells = new();
    /// The right side's buttons, made ONCE per key and restyled in place on every redraw (Core TopBarRight / KeptPool): a
    /// press on one never lands on a button a redraw threw away. (The timer's UIA 0x8000000B in run 20261130-013304-4447c2
    /// was its own Click throwing, KeyOf(-1) in TopBarSurface.Menus.cs, not a thrown-away button.)
    KeptPool<Cell>? _cellPool;
    KeptPool<Button>? _toolPool;
    /// What each panel holds now, by key, in order (the strip note and "stats paused" get a new key each time they are made).
    readonly List<string> _rightNow = new(), _toolsNow = new();
    readonly Dictionary<string, UIElement> _words = new(StringComparer.Ordinal);
    int _wordsSeq;

    void RenderRight()
    {
        _cellPool ??= new KeptPool<Cell>(MakeCell);
        _toolPool ??= new KeptPool<Button>(MakeTool);
        _cells.Clear();
        _words.Clear();
        string? noteKey = null, pausedKey = null;
        if (_note != null) { noteKey = "topbar.note#" + (++_wordsSeq); _words[noteKey] = NoteView(_note); }
        if (_paused != null)   // TOP-099: "stats paused", the reason as its tooltip
        {
            var p = new TextBlock { Text = TopBarStatMenu.PausedWords, Foreground = Ib("topbar.stats.paused", "LgInk2"), FontFamily = TextFont, FontSize = TopBarIslands.WordsFs(_dark), Margin = new Thickness(TopBarIslands.PausedPadX, 0, TopBarIslands.PausedPadX, 0), VerticalAlignment = VerticalAlignment.Center };   // topbar.css:156
            ToolTipService.SetToolTip(p, _paused);
            AutomationProperties.SetAutomationId(p, "topbar.stats.paused"); AutomationProperties.SetName(p, TopBarStatMenu.PausedWords + ": " + _paused);
            pausedKey = "topbar.stats.paused#" + (++_wordsSeq); _words[pausedKey] = p;
        }
        var stats = _paused != null ? new List<TopBarCell>() : TopBarModel.StatCells(_stats).ToList();
        foreach (var c in stats) { var cell = _cellPool.Get(c.Key); StyleCell(cell, c); _cells[c.Key] = cell; }
        // TOP-161/162: a running or paused timer or stopwatch shows its time (TopBarSurface.Timer.cs TimerFace)
        var timer = _toolPool.Get(TopBarRight.Timer);
        var notes = _toolPool.Get(TopBarRight.Notes);
        _timerBtn = timer; _notesBtn = notes;
        StyleTools(timer, notes);
        Arrange(_right, "right side", _rightNow, TopBarRight.Order(noteKey, pausedKey, stats.Select(c => c.Key), toolsHere: !_islands));
        if (_islands) Arrange(_tools, "right side", _toolsNow, new[] { TopBarRight.Timer, TopBarRight.Notes });
    }

    /// A stat cell, made once per stat key: its Click and drag are wired here and never again.
    Cell MakeCell(string key)
    {
        string sid = TopBarRight.Stat(key);
        var b = MakeButton(sid, key);
        b.Tag = "stat:" + key;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = TopBarIslands.StatGap };   // .st gap 5px
        var k = new TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var v = new TextBlock { TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var run = Tabular("");
        v.Inlines.Add(run);
        row.Children.Add(k); row.Children.Add(v);
        b.Content = row;
        b.Click += (_, _) => OnStat(key);
        ArmDrag(b);
        return new Cell { B = b, K = k, V = run, T = v };
    }

    /// A kept stat cell restyled for this redraw: its words, inks, sizes, tooltip, name and fill.
    void StyleCell(Cell cell, TopBarCell c)
    {
        string sid = TopBarRight.Stat(c.Key);
        var b = cell.B;
        Theme(b, sid);
        b.Padding = new Thickness(TopBarIslands.StatPadX, 0, TopBarIslands.StatPadX, 0);   // topbar.css:145 .st padding 0 8px
        cell.K.Text = c.Label;
        cell.K.FontSize = _islands ? TopBarIslands.StatKeyFs : 11;
        cell.K.CharacterSpacing = _islands ? TopBarIslands.StatKeySpacing : 20;
        cell.K.Foreground = Ib(sid, "LgInk2");
        double min = c.Key switch { "cpu" or "gpu" => 4.6, "mem" => 11.5, "net" => 20.5, "ping" => 6.1, _ => 0 } * Ch();
        string ink = c.Why != null ? "LgInk2" : c.Warn ? "LgWarn" : "LgInk";
        var v = cell.T;
        v.MinWidth = min;
        v.Foreground = Ib(sid, ink);
        if (_islands) v.FontSize = TopBarIslands.TextFs(_dark);   // topbar.css:149 .st .v: no size of its own, the body's 12.5 / 13 (:22, :280)
        if (cell.V.Text != c.Value) cell.V.Text = c.Value;
        var tip = c.Title ?? c.Why ?? "";
        ToolTipService.SetToolTip(b, tip.Length > 0 ? tip : null);
        string name = c.Label + " " + c.Value;
        AutomationProperties.SetName(b, name);
        cell.Ink = ink; cell.Name = name; cell.Tip = tip;
        b.Background = IsOpen(b) ? Ib(sid, "LgPress") : ClearBrush();
    }

    /// The timer and the notes button, made once each: their Click is wired here and never again.
    Button MakeTool(string key)
    {
        if (key == TopBarRight.Timer)
        {
            var timer = MakeButton(TopBarRight.Timer, "Timer and stopwatch");
            timer.Tag = "tool:timer";
            timer.Click += (_, _) => OnTimerPress();   // TOP-165: its menu (TopBarSurface.Timer.cs)
            return timer;
        }
        var notes = MakeButton(TopBarRight.Notes, "Quick notes");
        notes.Tag = "tool:notes";
        notes.Click += (_, _) => OnNotesPress();   // TOP-174: notes.toggle {x, app, via, wasOpen} (TopBarSurface.Notes.cs)
        return notes;
    }

    /// The kept timer and notes buttons restyled for this redraw: face, tooltip, name, inks, sizes and fill.
    void StyleTools(Button timer, Button notes)
    {
        var tcell = TopBarTimer.Cell(TopBarTimer.StateOf(_timerView), WallMs);
        _timerRun = null;
        Theme(timer, TopBarRight.Timer);
        string title = tcell?.Title ?? "Timer and stopwatch";
        AutomationProperties.SetName(timer, title);
        timer.Padding = new Thickness(7, 0, 7, 0); timer.Margin = new Thickness(4, 0, 0, 0);
        timer.Content = tcell == null ? (UIElement)Glyph(TimerPath, TopBarIslands.Glyph, Ib("topbar.tool.timer", "LgInk"), TopBarIslands.IconStroke(_dark)) : TimerFace(tcell);
        ToolTipService.SetToolTip(timer, title);
        timer.Background = IsOpen(timer) ? Ib("topbar.tool.timer", "LgPress") : ClearBrush();
        var nb = TopBarModel.NotesButton(_notesView);   // TOP-173: from notes.state (TopBarSurface.Notes.cs)
        Theme(notes, TopBarRight.Notes);
        notes.Padding = new Thickness(7, 0, 7, 0);
        var noteGlyph = Glyph(NotePath, TopBarIslands.Glyph, Ib("topbar.tool.notes", nb.Bad ? "LgWarn" : "LgInk"), TopBarIslands.IconStroke(_dark));
        notes.Content = nb.Bad ? NotesBadFace(noteGlyph) : (UIElement)noteGlyph;   // topbar.css:309-310: a failed save is amber with a dot
        notes.Background = nb.Open || IsOpen(notes) ? Ib("topbar.tool.notes", "LgPress") : ClearBrush();   // pressed while the pad is open (topbar.css:140)
        ToolTipService.SetToolTip(notes, nb.Title);
        if (_islands)
        {
            // the tools (topbar.css:303 .t.tool padding 0 7px, :304 the timer's margin-left 4px; the 14 glyph, :138)
            foreach (var tool in new[] { timer, notes }) { tool.Padding = new Thickness(TopBarIslands.ToolPadX, 0, TopBarIslands.ToolPadX, 0); tool.Width = double.NaN; tool.Margin = new Thickness(0); }
            timer.Margin = new Thickness(TopBarIslands.TimerGap, 0, 0, 0);
        }
        if (tcell != null) timer.Padding = new Thickness(7, 0, 8, 0);   // topbar.css:305 .t.tm padding 0 8px 0 7px
    }

    /// The element a key stands for: this redraw's words, else the kept title, "»", tool or stat cell.
    UIElement ElementFor(string key) =>
        _words.TryGetValue(key, out var w) ? w
        : TopBarLeft.IsTitle(key) ? _titlePool!.Get(key)
        : key == TopBarLeft.More ? (_moreBtn ??= MakeMore())
        : key == TopBarRight.Timer || key == TopBarRight.Notes ? _toolPool!.Get(key)
        : _cellPool!.Get(key["topbar.stat.".Length..]).B;

    /// Bring a panel to <paramref name="want"/> by TopBarRight.Steps (the left side: TopBarLeft.Steps, which moves only
    /// "»"): only what comes or goes is inserted or removed, so a kept button stays in the tree through the redraw (its
    /// pointer capture and a press in flight are kept). <paramref name="side"/> names the panel in the log.
    void Arrange(Panel p, string side, List<string> now, IReadOnlyList<string> want, bool left = false)
    {
        if (p.Children.Count != now.Count)
        {
            // the panel was changed behind this list's back: start it again (logged, so a test sees it)
            _ctx.Log.Line($"{side}: the panel holds {p.Children.Count} children but {now.Count} were laid; laid again");
            p.Children.Clear(); now.Clear();
        }
        int moved;
        var steps = left ? TopBarLeft.Steps(now, want, out moved) : TopBarRight.Steps(now, want, out moved);
        foreach (var s in steps)
        {
            if (s.Insert) p.Children.Insert(s.At, ElementFor(s.Key));
            else p.Children.RemoveAt(s.At);
        }
        now.Clear(); now.AddRange(want);
        if (moved > 0) _ctx.Log.Line($"{side}: {moved} kept button(s) moved, their order changed");
    }

    bool _tabularSaid;
    /// font-variant-numeric: tabular-nums. Typography.NumeralAlignment set on a TextBlock threw "Specified cast is not
    /// valid" on the runner (the attached property wants a text element), so it goes on a Run; a refusal is logged once
    /// and the cell keeps its fixed MinWidth either way.
    Microsoft.UI.Xaml.Documents.Run Tabular(string text)
    {
        var run = new Microsoft.UI.Xaml.Documents.Run { Text = text };
        try { Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(run, FontNumeralAlignment.Tabular); }
        catch (Exception e) when (e is InvalidCastException or System.Runtime.InteropServices.COMException)
        {
            if (!_tabularSaid) { _tabularSaid = true; _ctx.Log.Line($"stat figures: tabular numerals could not be set ({PlatformWords.Kind(e)}); the cells keep their fixed widths"); }
        }
        return run;
    }

    double _ch;
    /// CSS's 1ch at the strip's font: the advance of "0".
    double Ch()
    {
        if (_ch > 0) return _ch;
        var t = new TextBlock { Text = "0000000000", FontFamily = TextFont, FontSize = _islands ? TopBarIslands.TextFs(_dark) : _dark ? 13 : 12.5 };   // 1ch of the figures' own font
        t.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return _ch = Math.Max(1, t.DesiredSize.Width / 10);
    }

    /// TOP-024/025: the app name gives way first, then menus go into "»" from the right. Frozen while a menu is open (TOP-026),
    /// except when a redraw laid the titles anew (<paramref name="force"/>).
    void Fit(bool force = false)
    {
        if ((!force && _openKey != null) || _left.Children.Count < 2) return;
        var inf = new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
        var btns = _left.Children.OfType<Button>().Where(b => (b.Tag as string) != "more").ToList();
        foreach (var b in btns) { b.Visibility = Visibility.Visible; b.MaxWidth = double.PositiveInfinity; }   // Electron caps no title (topbar.css:134)
        // the titles Fit places "»" among: the ones laid now (Fit never adds or removes a title; Render does)
        var keys = TopBarLeft.TitleKeys(_leftNow);
        // the titles touch (topbar.css:123 #left: no gap), in both faces
        double gap = _islands ? TopBarIslands.LeftGap : 0;
        var w = btns.Select(b => { b.Measure(inf); return b.DesiredSize.Width + gap; }).ToList();
        double avail;
        if (_islands && _statsHost != null && _toolsHost != null) { _statsHost.Measure(inf); _toolsHost.Measure(inf); avail = TopBarIslands.LeftRoom(_root.ActualWidth, _statsHost.DesiredSize.Width, _toolsHost.DesiredSize.Width) + gap; }
        else { _right.Measure(inf); avail = _root.ActualWidth - 2 * Pad - Gap - _right.DesiredSize.Width; }
        _fitRoom = avail;
        // no room: "»" comes out and every title stays shown, as before (the stale _fitShown is kept: a follow-up)
        if (avail <= 0) { Arrange(_left, "left side", _leftNow, TopBarLeft.Order(keys, null), left: true); return; }
        var more = _moreBtn ??= MakeMore();
        StyleMore(more);
        more.Measure(inf);
        var fit = TopBarModel.FitTitles(w, more.DesiredSize.Width + gap, avail);
        if (fit.AppW is double aw && btns.Count > 1) btns[1].MaxWidth = Math.Max(0, aw - gap);
        for (int i = fit.Shown; i < btns.Count; i++) btns[i].Visibility = Visibility.Collapsed;
        _fitShown = fit.Shown;
        // the kept "»" goes in at fit.Shown, moves there, or comes out; no title is taken out (TopBarLeft.Steps)
        Arrange(_left, "left side", _leftNow, TopBarLeft.Order(keys, fit.Shown < fit.N ? fit.Shown : null), left: true);
        if (_test) Note($"fit: {fit.Shown} of {fit.N} titles shown{(fit.AppW is double a ? $", app name at most {a:0} DIP" : "")}{(fit.Shown < fit.N ? ", the rest in »" : "")} ({avail:0} DIP of room)");
    }
    string _lastFit = "";
    void Note(string line) { if (line == _lastFit) return; _lastFit = line; _ctx.Log.Line(line); }

    // ------------------------------------------------------------------ the controls (the dropdowns are a later part)
    /// TOP-030: with a menu open, hovering another title opens that one (not from a stat or tool dropdown).
    void Slide(int ti)
    {
        switch (TopBarTitleOff.Slide(_open != null && _open.Tool == null && _open.Stat == null, _open?.Ti == ti, TitleEnabled(ti)))
        {
            case TitleSlide.Open: OpenMenu(ti); break;
            case TitleSlide.Close: CloseAll(true, "slid onto a disabled title"); _ctx.Log.Line($"title slide: {KeyOf(ti)} is disabled; the open menu closed"); break;   // TOP-021
        }
    }

    /// A bar title's Enabled by its index; null for "»" or no title.
    bool? TitleEnabled(int ti) => ti == _fitShown && _fitShown < _titles.Count ? null : ti >= 0 && ti < _titles.Count ? TopBarTitleOff.PressOpens(_titles[ti]) : null;

    /// A press on a kept title: its index is found from its key when the click fires (TopBarLeft.Pick). A title whose
    /// label changed since it was drawn (the titles moved on under the press: an app switch relabelling "m2", or
    /// RefreshTitles with a menu open) is dropped with one line, and no menu is opened.
    void OnTitleKey(string key)
    {
        var pick = TopBarLeft.Pick(_titles, key, _titleShown.TryGetValue(key, out var shown) ? shown : null);
        if (!pick.Ok) { _ctx.Log.Line($"title press dropped: {key} ({pick.Dropped}); no menu opened"); return; }
        OnTitlePress(pick.Index);
    }

    /// TOP-030's hover-slide from a kept title, by its key now; a title whose label changed does not slide (said in --test).
    void SlideKey(string key)
    {
        if (_open == null) return;
        var pick = TopBarLeft.Pick(_titles, key, _titleShown.TryGetValue(key, out var shown) ? shown : null);
        if (pick.Ok) Slide(pick.Index);
        else if (_test) _ctx.Log.Line($"title slide skipped: {key} ({pick.Dropped})");
    }
    async void OnTool(string tool)
    {
        var r = await _ctx.CallAsync(tool == "notes" ? "notes.toggle" : "timer.state");
        _ctx.Log.Line($"tool pressed: {tool}" + (r.Ok ? "" : $" ({r.Error})"));
    }

    // ------------------------------------------------------------------ the strip note (TOP-175)
    const string WarnPath = "M8,2.2 L14.2,13.1 H1.8 Z M8,6.4 V9.4 M8,11.2 V11.21";
    string? _note; DispatcherQueueTimer? _noteT;

    /// A note on the right before the stats (ui/topbar/topbar.js#setNote): it clears itself after 8 s if unchanged.
    /// namesLayout: the words carry a saved layout's name, so the log never gets them (TopBarMenu.LogNote).
    void SetNote(string? text, bool namesLayout = false)
    {
        if (string.IsNullOrEmpty(text) && _note == null) return;   // the replay of "no note" at subscribe
        _note = string.IsNullOrEmpty(text) ? null : text;
        _noteT?.Stop();
        NoteWholeDown();
        RenderRight(); Fit();
        _ctx.Log.Line(_note == null ? "note cleared" : "note: " + TopBarMenu.LogNote(_note, _test, namesLayout));
        if (_note == null) return;
        string shown = _note;
        _noteT = _ctx.Dispatcher.CreateTimer();
        _noteT.Interval = TimeSpan.FromSeconds(8); _noteT.IsRepeating = false;
        _noteT.Tick += (t, _) => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; t.Stop(); if (_note == shown) { _note = null; NoteWholeDown(); RenderRight(); Fit(); _ctx.Log.Line("note cleared after 8 s"); } };
        _noteT.Start();
    }

    /// The whole sentence of a note the strip cuts (native; Electron needs a hover): the note's own tooltip, opened by
    /// itself under it for as long as the note stands. It is the row's tooltip, so the words wrap and wear the theme.
    ToolTip? _noteTip; FrameworkElement? _noteRow; TextBlock? _noteWords;

    /// Asked again after everything that may have changed the answer; Low: the row has its width by then.
    void NoteWholeSoon()
    {
        if (_note != null) _ctx.Dispatcher.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, NoteWhole);
    }
    void NoteWhole()
    {
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed || _noteTip is not { IsOpen: false } tip || _noteRow is not { IsLoaded: true }) return;
        if (!TopBarMenu.NoteOpensWhole(_note, _noteWords?.IsTextTrimmed == true, _shown, _open != null)) return;
        if (Host.Quiet) { _ctx.Log.Line("note: too long for the strip; the whole sentence is not opened in a quiet run"); return; }
        tip.IsOpen = true;
        _ctx.Log.Line("note: too long for the strip; the whole sentence is open under it");   // never the words
    }
    void NoteWholeDown() { if (_noteTip is { IsOpen: true } tip) tip.IsOpen = false; }

    /// The warn glyph and the words in ink, one line, cut at 60 characters with "…", the whole text as the tooltip
    /// (.warn: max-width min(360px, 28vw)).
    FrameworkElement NoteView(string text)
    {
        NoteWholeDown();   // a redraw makes a new row: the old row's tooltip goes with it
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Padding = new Thickness(7, 2, 7, 2), VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(Glyph(WarnPath, 12, Ib("topbar.note", "LgWarn"), 1.3));
        double vw = _root.ActualWidth > 0 ? _root.ActualWidth : 1280;
        var words = new TextBlock
        {
            Text = TopBarMenu.NoteShort(text), FontFamily = TextFont, FontSize = TopBarIslands.WordsFs(_dark), Foreground = Ib("topbar.note", "LgInk"),
            TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = Math.Min(360, vw * 0.28) - 30,
            VerticalAlignment = VerticalAlignment.Center,
        };
        row.Children.Add(words);
        var tip = new ToolTip { Content = text, Placement = Microsoft.UI.Xaml.Controls.Primitives.PlacementMode.Bottom };
        ToolTipService.SetToolTip(row, tip);
        _noteTip = tip; _noteRow = row; _noteWords = words;
        row.Loaded += (_, _) => NoteWholeSoon();
        AutomationProperties.SetAutomationId(row, "topbar.note");
        AutomationProperties.SetName(row, text);
        return row;
    }

    // ------------------------------------------------------------------ the feature's pushes
    void OnFocus(TopBarFocus f)
    {
        if (!_reported) Report();
        var was = _focus?["hwnd"]?.ToJsonString();
        _focus = f.Json != null ? JsonNode.Parse(f.Json) as JsonObject : null;
        _menu = f.MenuJson != null ? JsonNode.Parse(f.MenuJson) as JsonObject : null;
        if (_open != null && was != _focus?["hwnd"]?.ToJsonString()) CloseAll(false, "another app came to the front");
        if (_open != null) { _focusDirty = true; RefreshTitles(); return; }   // the open menu and its title stay put; redrawn on close
        Render();
        _ctx.Log.Line($"focus: {(_focus == null ? "none" : TopBarModel.AppName(_focus))}, {_titles.Count} titles{(f.Fixture ? " (test fixture)" : "")}");
    }
    void OnStats(TopBarStats s)
    {
        var j = s.Json != null ? JsonNode.Parse(s.Json) as JsonObject : null;
        // TOP-099: a paused push (or the sampler off with its reason) keeps the last readings and shows "stats paused"
        string? paused = TopBarStatMenu.Paused(j) ?? (j == null ? s.Paused : null);
        if (paused != null)
        {
            bool same = _paused == paused;
            _paused = paused;
            if (TopBarStatMenu.Paused(j) == null) _stats = null;
            if (!same || _cells.Count > 0) { RenderRight(); Fit(); }
            return;
        }
        bool wasPaused = _paused != null;
        _stats = j; _paused = null;
        if (_open is { Stat: not null } o && _stats != null) { RenderStatMenu(o); RenewDetail(o); }   // in place: same element, scroll kept (TOP-102)
        if (_cells.Count > 0 && !wasPaused) { UpdateCells(); return; }   // cells stay cells: words only
        RenderRight();
        Fit();
    }

    /// A sample on cells already drawn: only what changed is set (fixed decimals and fixed minimum widths, so no re-fit).
    void UpdateCells()
    {
        bool warnFlip = false;   // a stat turned warn or back: its inks are the warn pair now (or no more), so it is decided again
        foreach (var c in TopBarModel.StatCells(_stats))
        {
            if (!_cells.TryGetValue(c.Key, out var cell)) continue;
            if (cell.V.Text != c.Value) cell.V.Text = c.Value;
            string ink = c.Why != null ? "LgInk2" : c.Warn ? "LgWarn" : "LgInk";
            if (cell.Ink != ink) { warnFlip |= (cell.Ink == "LgWarn") != (ink == "LgWarn"); cell.Ink = ink; cell.T.Foreground = Ib("topbar.stat." + c.Key, ink); }
            string name = c.Label + " " + c.Value;
            if (cell.Name != name) { cell.Name = name; AutomationProperties.SetName(cell.B, name); }
            string tip = c.Title ?? c.Why ?? "";
            if (cell.Tip != tip) { cell.Tip = tip; ToolTipService.SetToolTip(cell.B, tip.Length > 0 ? tip : null); }
        }
        if (warnFlip) Inks("a stat's warn ink changed");   // after the loop: a re-draw rebuilds _cells
    }
    void OnVisible(TopBarVisible v)
    {
        if (!_reported) Report();
        if (v.Show) ShowWin(v.Why); else HideWin(v.Why);
    }

    /// TOP-221: WinUI takes keys into a window's XAML only once Window.Activate() has run on it: a bar first shown
    /// inactive and then clicked was in front with the XAML focus on the pressed button, and no key came (runs
    /// 43866395320..43869659697, even with an Activate at the first press). So the bar is activated ONCE here, at its
    /// making: parked off-screen, before its first show (that waits for the sidecar), the foreground handed straight
    /// back, then hidden again. Its first show is then inactive like every later one ("first show: shown inactive").
    /// The Activated / Deactivated this raises are not the user's: _priming keeps them from the menus' handler.
    /// Never from under a game or anything else full screen (Core's FrontHold): for a moment the Activate takes the front, and
    /// that is enough to throw one out. Then it waits for the next time the bar comes up, still hidden (ShowWin); a bar that is
    /// up without it takes its Activate as the mouse first presses it (KeysOnPress).
    void Prime()
    {
        if (_primed) return;
        if (Mantle.App.Shell.Windowing.KeyProbe.Prime == "none") { _primed = true; _ctx.Log.Line("primed: left out (probe)"); return; }   // THROWAWAY
        if (Mantle.Core.Features.BarShell.FrontHold.Why(Mantle.App.Surfaces.Bar.Frame.BarFront.Read()) is { } held)
        {
            if (held != _heldWhy) _ctx.Log.Line("not made ready for keys yet: " + held + "; tried again when the bar comes up");
            _heldWhy = held;
            return;
        }
        _primed = true;
        Win32.SetWindowPos(_hwnd, IntPtr.Zero, -32000, -32000, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
        IntPtr prev = Win32.GetForegroundWindow();
        _priming = true;
        _win.Activate();
        bool took = Win32.GetForegroundWindow() == _hwnd;
        if (Mantle.App.Shell.Windowing.KeyProbe.Prime == "stay") { if (!took) took = Win32.SetForegroundWindow(_hwnd); _ctx.Log.Line("probe: before the hide: " + Mantle.App.Shell.Windowing.KeyProbe.State(_hwnd, _root)); Win32.ShowWindow(_hwnd, 0); _ctx.Log.Line("probe: after the hide: " + Mantle.App.Shell.Windowing.KeyProbe.State(_hwnd, _root)); }   // THROWAWAY
        else if (took && prev != IntPtr.Zero && prev != _hwnd) Win32.SetForegroundWindow(prev);
        Win32.ShowWindow(_hwnd, 0 /* SW_HIDE */);
        Place("primed");
        _ctx.Dispatcher.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _priming = false);
        if (_test) _ctx.Log.Line("primed: activated once off-screen and hidden again (" + (took ? (prev != IntPtr.Zero && Win32.GetForegroundWindow() == prev ? "the foreground handed back" : "the foreground NOT handed back") : "it never took the foreground") + ")");
    }
    bool _priming, _primed;
    string? _heldWhy;

    /// The mouse presses a bar that came up while its Activate had to wait. Now, before Windows puts the bar in front: a window
    /// already there gets no message from Activate and stays deaf to keys (QuietShow.Keys, the same rule).
    void KeysOnPress()
    {
        if (_primed || !_shown || Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
        _primed = true;
        try { _win.Activate(); _ctx.Log.Line("made ready for keys as it was pressed"); }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException) { _ctx.Log.Line("could not be made ready for keys: " + PlatformWords.Kind(e)); }
    }

    void ShowWin(string why)
    {
        if (_shown && Win32.IsWindowVisible(_hwnd)) return;
        if (!Win32.IsWindowVisible(_hwnd)) Prime();   // only when it had to wait at the making
        Place("before show");   // never drawn out of place (TOP-232)
        if (_timerRun != null) TickCell();   // TIMER-007: the time stood still while hidden, so it is right before the bar is seen
        if (!_activated)
        {
            // TOP-221 showInactive, the FIRST show too: an Activate here (handing the foreground back after) took the
            // keyboard for a moment, so a pop-up the user opened in Mantle's first second lost it and closed (the
            // downloads shelf, the notification centre; lane native-r8-startup run 43859364384). A non-resizable
            // presenter draws without an Activate (DesktopSurface's finding). The one Activate WinUI needs for keys ran at
            // the making (Prime), off-screen, or waits for a press; from here the window is activated only by the user: a click on it, or its
            // keys (the "window activated; keys go to" road).
            _activated = true;
            _win.AppWindow.Show(false);
            if (_test) _ctx.Log.Line(Win32.GetForegroundWindow() == _hwnd ? "first show: the bar took the foreground" : "first show: shown inactive, the foreground stays where it was");
        }
        else Win32.ShowWindow(_hwnd, Win32.SW_SHOWNOACTIVATE);
        WindowKinds.StripFrame(_hwnd);
        if (!_test) Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
        else if (Host.Quiet) Win32.SetWindowPos(_hwnd, new IntPtr(1) /* HWND_BOTTOM */, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);   // TOP-222
        // a VISIBLE --test strip (UI tests, pairs): handing the foreground back above raised that window over the strip
        // (a full-screen backdrop hid it), so the strip goes to the top of the plain z-order, still not topmost or active
        else Win32.SetWindowPos(_hwnd, IntPtr.Zero /* HWND_TOP */, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
        _shown = true;
        NoteWholeSoon();
        Retick();   // TOP-163: a timer that ran before the first show starts ticking now (TopBarSurface.Timer.cs)
        _glass?.Up(_dark);   // placed already: the still for its monitor, lined up, in this theme
        SayLayout("shown");   // where the three groups are (TopBarSurface.Islands.cs)
        _ = _ctx.CallAsync("topbar.shown", new JsonObject { ["on"] = true });
        _ctx.Log.Line("shown (" + why + ")");
    }
    void HideWin(string why)
    {
        if (!_shown && !Win32.IsWindowVisible(_hwnd)) return;
        Win32.ShowWindow(_hwnd, 0 /* SW_HIDE */);
        _shown = false;
        _timerTick?.Stop();   // TIMER-006: nothing ticks while the bar is hidden; ShowWin sets the time and starts it again
        NoteWholeDown();
        _glass?.Down();
        CloseAll(false, "the bar was hidden");
        _ = _ctx.CallAsync("topbar.shown", new JsonObject { ["on"] = false });
        _ctx.Log.Line("hidden (" + why + ")");
    }

    // ------------------------------------------------------------------ the see-through look (look.md SEE-012)
    /// The strip paints look.json's desktop.still SHARP, cover-fit to the primary and lined up with the screen (the bar
    /// is its top strip), under one tint: the ground (lane r18-topbar-islands, look-sync v2 "The ground has no raise"),
    /// rgb(9, 10, 11) at exactly Dim, never raised by the native guard, so it meets every app's frame below without a seam (it was
    /// raised over the bar's 140 DIP band, e.g. 0.30 to 0.64 on a bright still). Shared with every window (Shell/Glass): one
    /// decoded picture, a move only shifts its brush, nothing runs at rest (no timer; the 1 s stats only redraw text).
    /// No still: the earlier fills (TOP-180) and the log says why. The light bottom line stays in both cases on the electron
    /// face; in the islands look it is drawn only over the plain fill.
    void MakeGlass()
    {
        if (Mantle.App.Shell.Glass.DesktopGlass.ElectronLook) return;   // the Electron screenshot pairs keep the earlier look
        _glass = new Mantle.App.Shell.Glass.GlassLayer("top bar", _hwnd, new CornerRadius(0),
            s => FrameNative.GetWindowRect(_hwnd, out var r) ? (r.Left, r.Top) : (0.0, 0.0),
            plain => { _glassUp = !plain; _face.Background = plain ? Br(_dark ? "LgFillPop" : "LgFillFb") : null; Line(); },
            ground: true);   // look-sync v2 "The ground has no raise": the strip is the picture x (1 - Dim) + rgb(9, 10, 11) x Dim, never raised
        _glass.Relaid += why => { GlassSaid(); Inks(why); };   // per-item ink: decided again only when the ground is (TopBarSurface.Ink.cs)
        _faceGrid.Children.Insert(0, _glass.Tint);
        _faceGrid.Children.Insert(0, _glass.Picture);
        _menuGlass = new Mantle.App.Shell.Glass.MenuGlass("top bar menu", _hwnd);
        _win.AppWindow.Changed += (_, e) => { if (e.DidPositionChange) { _glass?.Moved(); _menuGlass?.Moved(); } };
    }

    // ------------------------------------------------------------------ placement (TOP-215, TOP-240, TOP-218)
    void Place(string why)
    {
        IntPtr mon = Win32.MonitorFromPoint(default, 1 /* MONITOR_DEFAULTTOPRIMARY */);
        var mi = new Win32.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Win32.MONITORINFO>() };
        if (mon == IntPtr.Zero || !Win32.GetMonitorInfoW(mon, ref mi)) { _ctx.Log.Line("the primary display reports no size; the bar is not placed (" + why + ")"); return; }
        uint dpi = Win32.GetDpiForMonitor(mon, 0, out uint dx, out _) == 0 && dx > 0 ? dx : 96;
        double s = dpi / 96.0;
        var r = mi.rcMonitor;
        int w = r.Right - r.Left, h = (int)Math.Round(_height * s, MidpointRounding.AwayFromZero);
        _bar.Height = TopBarRules.BarDip;
        _root.Height = _height;
        _want = (r.Left, r.Top, w, s);   // TOP-227: where it belongs (TopBarSurface.Drift.cs)
        Win32.SetWindowPos(_hwnd, IntPtr.Zero, r.Left, r.Top, w, h, Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
        FrameNative.GetWindowRect(_hwnd, out var got);
        int gh = got.Bottom - got.Top;
        // TOP-218: a window Windows keeps taller than the bar is cropped to it, so nothing below draws or takes clicks
        string shape = "";
        bool cropped = gh > h && WindowKinds.ClipToShape(_hwnd, 0, 0, got.Right - got.Left, h, 0);
        if (cropped) shape = $"; the window is {gh} px tall, cropped to {h}";
        Uncrop(gh, h);
        _workBottom = (mi.rcWork.Bottom - got.Top) / s;
        string line = $"placed at {got.Left},{got.Top} {got.Right - got.Left}x{h} px at {Math.Round(s * 100)} % (dpi {dpi}){shape}";
        if (line != _lastPlaced || why.StartsWith("display", StringComparison.Ordinal)) { _lastPlaced = line; _ctx.Log.Line(line + " (" + why + ")"); }
        _report = new JsonObject { ["hwnd"] = _hwnd.ToInt64().ToString(CultureInfo.InvariantCulture), ["scale"] = s, ["x"] = got.Left, ["y"] = got.Top, ["w"] = got.Right - got.Left, ["h"] = h,
            ["shape"] = TopBarRules.ShapeWhy(gh / s, h / s, cropped, "Windows refused the window region"), ["glass"] = _glass == null ? "off" : _glassUp ? "still" : "plain" };
        if (why.StartsWith("display", StringComparison.Ordinal) && _shown) _glass?.Moved("the display changed");   // TOP-239: the same place on a new screen still needs its picture lined up again
        Report();
    }

    JsonObject? _report; bool _reported;
    /// Tell the feature where the window is (its hwnd for the app bar). The feature may install after the surface is
    /// made: until one report is answered, every push from the feature sends it again.
    async void Report()
    {
        if (_report == null) return;
        var r = await _ctx.CallAsync("topbar.placed", (JsonObject)_report.DeepClone());
        if (r.Ok && !_reported) { _reported = true; _ctx.Log.Line("the feature knows the window"); }
    }

    IntPtr Proc(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp, UIntPtr id, IntPtr data)
    {
        if (msg == 0x0021 /* WM_MOUSEACTIVATE */) KeysOnPress();
        var res = FrameNative.DefSubclassProc(hwnd, msg, wp, lp);
        string? kind = null; string[]? changed = null;
        switch (msg)
        {
            case 0x007E: kind = "metrics"; changed = new[] { "bounds" }; break;                               // WM_DISPLAYCHANGE
            case 0x02E0: kind = "metrics"; changed = new[] { "scaleFactor" }; break;                          // WM_DPICHANGED (after WinUI's own handler)
            case 0x001A when wp == new IntPtr(0x2F): kind = "metrics"; changed = new[] { "workArea" }; break;  // WM_SETTINGCHANGE SPI_SETWORKAREA
            case 0x0047: _ctx.Dispatcher.TryEnqueue(DriftHeard); break;                                       // WM_WINDOWPOSCHANGED: TOP-227 drift
            case var m when m == TaskbarCreatedMsg && m != 0:                                                  // TOP-250: Explorer restarted
                _ctx.Dispatcher.TryEnqueue(() => { _ctx.Log.Line("Explorer is back (TaskbarCreated)"); _ = _ctx.CallAsync("topbar.shell", new JsonObject { ["why"] = "Explorer restarted" }); });
                break;
        }
        if (kind != null)
        {
            var ch = changed!;
            _ctx.Dispatcher.TryEnqueue(() =>
            {
                Place("display: " + string.Join(", ", ch));
                _ = _ctx.CallAsync("topbar.display", new JsonObject { ["kind"] = kind, ["changed"] = new JsonArray(ch.Select(c => (JsonNode)c).ToArray()), ["primary"] = true });
            });
        }
        return res;
    }

    // ------------------------------------------------------------------ ISurface
    /// The test road (--test-surface=show:topbar) and the host: the window itself; the feature's rules decide otherwise.
    public void Show(string why) => ShowWin(why);
    public void Hide(string why) => HideWin(why);

    public void Destroy(string why)
    {
        DriftStop();
        NotesGone();   // TopBarSurface.Notes.cs: the notes pad stops reading this bar's button
        foreach (var s in _subs) s.Dispose();
        _subs.Clear();
        _noteT?.Stop(); _noteT = null; NoteWholeDown();
        _glass?.Release(); _menuGlass?.Down();   // the see-through look: no look change reaches a closed window
        try { _win?.Close(); } catch (Exception) { /* already gone */ }
        _shown = false;
        _ctx?.Log.Line("destroyed (" + why + ")");
    }
}
