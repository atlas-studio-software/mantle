using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.App.Native;
using Mantle.App.Shell.Windowing;
using Mantle.Core.Features.LauncherIndex;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.Core.Features.Launcher;
using Mantle.Core.Features.Search;
using Mantle.Core.Look;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.Launcher;

/// <summary>
/// The launcher (ui/launcher): one frameless, see-through, always-on-top, non-resizable, no-taskbar window,
/// 680x460 DIP, centred on the primary display at every open, the pane inset 10 px (LAU-001/002). Created at
/// start and parked, so an open is a show (LAU-017). It renders only: rows come from <c>apps.search</c> on the
/// host, Enter is <c>apps.launch</c>; the grouping is Electron's groups.js (LauncherGroups), run here as the
/// page runs it. UI Automation ids are Electron's DOM ids: panel, q, results, hint, counts, notice.
/// Every element is made in code (never XamlReader + FindName: in the AOT build an element that comes back as a
/// plain object may be a bare COM object, and the cast to its class throws "Specified cast is not valid").
/// In --test it follows TestQuiet: never activated, alpha 0 and click-through unless MANTLE_TEST_VISIBLE=1;
/// MANTLE_TEST_LAUNCHER_KEYS=1 (with MANTLE_TEST_VISIBLE=1, a CI runner only) lets a UI test give it the keyboard.
/// Part 1/2: apps mode only (search/run/quick modes, the fold, the backdrop picture, file rows, calc: later).
/// </summary>
[Mantle.App.Shell.Surface("launcher", AtStart = true)]
internal sealed partial class LauncherSurface : Mantle.App.Shell.ISurface, Mantle.App.Shell.ISurfaceSaysGone
{
    public const double WidthDip = 680, HeightDip = 460, InsetDip = 10;
    public const string KeysEnv = "MANTLE_TEST_LAUNCHER_KEYS";

    /// A pooled row: made once, then refilled in place on every search (no new elements per keystroke).
    sealed class Row
    {
        public required Grid Root;
        public required Border Wash, Tile;
        public required Grid Tick;                                        // a Grid: the islands look gives it a UIA peer (row-tick)
        public Grid? Main;                                                // the islands look: its padding changes for a Quick links row
        public required TextBlock Letter, Name, Sub;
        public required Grid GlyphBox;
        public required Image Pic;
        public int Index;
        public string? Id, Tip, GlyphName, IconUrl;
        public LauncherItem? Item;
    }

    /// The host's index, searched on this thread (set by the host's launcher block before the surfaces start). Null: apps.search on the bus.
    public static Mantle.Core.Features.Run.LauncherService? Service { get; set; }

    Mantle.App.Shell.ISurfaceContext _ctx = null!;
    LauncherTokens _tok = null!;
    Window _win = null!;
    IntPtr _hwnd;
    Grid _root = null!;
    Border _panel = null!, _edge = null!, _lip = null!, _slot = null!, _foot = null!;
    Grid _focusLine = null!;                                              // a Grid: the islands look gives it a UIA peer (field-line)
    TextBox _q = null!;
    StackPanel _list = null!;
    ScrollViewer _scroll = null!;
    StackPanel _hint = null!;
    Grid _panelGrid = null!;
    Grid _hintRow = null!;
    TextBlock _counts = null!, _notice = null!;
    Grid _noticeRow = null!;
    Grid _noticeGlyph = null!;
    Border _bdrop = null!, _fill = null!, _dim = null!;
    Image _shadow = null!;
    readonly Dictionary<string, SolidColorBrush> _qBrushes = new();
    IDisposable? _themeSub;
    bool _shown, _activated, _dark, _keys, _clearHidden;
    bool _userMoved;                                                      // the selection is the user's, so it stays on its row as rows come and go
    bool _answered;                                                       // a search has answered since the start (else "Loading")
    bool _calcBad;                                                        // the calculator row holds a reason, not an answer
    List<SearchHit> _hits = [];
    IReadOnlyList<IndexSource> _sources = [];
    Win32.POINT _cursor;
    int _seq;
    long _openTs, _typedTs, _lastKeyTs;
    DispatcherQueueTimerLike? _debounce;
    LauncherGroups.Result _view = new([], []);
    int _sel;
    readonly List<Row> _rows = [];                                        // the rows on screen now, in order
    readonly List<Row> _pool = [];                                        // every row made in this theme (reused in order)
    readonly List<TextBlock> _heads = [];                                 // group headings, pooled the same way
    readonly List<UIElement> _want = [];
    readonly Dictionary<string, Microsoft.UI.Xaml.Media.Imaging.BitmapImage?> _pics = new(StringComparer.Ordinal);
    LauncherLook? _look;

    public bool Shown => _shown;
    Mantle.App.Shell.Diagnostics.OpenWatch? _timing;                         // PKG-047: how long an open takes, one log line

    /// For the bench and the UI tests: ms from Show() to the first frame with rows, and from a keystroke to its rows on screen.
    public static double LastOpenMs { get; private set; } = -1;
    public static double LastTypedToRowsMs { get; private set; } = -1;

    static double Ms(long from) => (Stopwatch.GetTimestamp() - from) * 1000.0 / Stopwatch.Frequency;

    public void Create(Mantle.App.Shell.ISurfaceContext ctx)
    {
        _ctx = ctx;
        _timing = new(ctx.Dispatcher, ctx.Log.Line, () => _hwnd, ctx.Test);
        _tok = new LauncherTokens(ctx.Log);
        _answers = ctx.Test ? Environment.GetEnvironmentVariable(AnswersEnv) : null;
        _keys = ctx.Test && !Mantle.App.Host.Quiet && Environment.GetEnvironmentVariable(KeysEnv) == "1";
        // lane r15-quick-launcher: the islands look (LauncherSurface.Islands.cs) whenever the bar wears it; off (MANTLE_TEST_GLASS=electron,
        // the Electron pairs) the old glass look below, unchanged
        _lv = Mantle.App.Surfaces.Bar.Frame.BarGeometry.Islands;
        if (_lv) _spec = LauncherSpec.Read(ctx.Log);
        Build();
        _look = new LauncherLook(ctx.Dispatcher, ctx.Log, _panel, _bdrop, _shadow, _dim, InsetDip);
        _look.NoPictureChanged += Footer;

        _win = new Window { Title = "Mantle launcher", Content = _root };
        var p = OverlappedPresenter.Create();
        p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = false; p.IsAlwaysOnTop = true;
        p.SetBorderAndTitleBar(false, false);
        _win.AppWindow.SetPresenter(p);
        _win.AppWindow.IsShownInSwitchers = false;
        _win.SystemBackdrop = new TransparentBackdrop();
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_win);
        int none = Win32.DWMWA_COLOR_NONE; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref none, 4);
        int round = Win32.DWMWCP_DONOTROUND; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
        WindowKinds.Frameless(_hwnd);
        WindowKinds.StripFrame(_hwnd);
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_TOOLWINDOW;
        // LAU-020 / WIN-028 (TestQuiet): a --test launcher is never activated; quiet, it is alpha 0 and click-through
        if (ctx.Test && !_keys) ex |= Win32.WS_EX_NOACTIVATE;
        // layered at full alpha always, so ClickThrough can let the pointer past it while it folds away (LAU-026)
        ex |= Win32.WS_EX_LAYERED;
        if (Mantle.App.Host.Quiet) ex |= Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        Win32.SetLayeredWindowAttributes(_hwnd, 0, (byte)(Mantle.App.Host.Quiet ? 0 : 255), Win32.LWA_ALPHA);
        TransparentBackdrop.MakeSeeThrough(_hwnd);
        // the islands look: one levitated island (it replaces the see-through GlassLayer, which ran exactly when this does)
        if (_lv) LvCreate();

        // TextChanging, not TextChanged: it comes synchronously with the edit, so the rows are made before the frame that
        // draws the new text (TextChanged is posted after it, which put some keystrokes' rows one frame late: LAU-016)
        _q.TextChanging += (_, e) => { if (e.IsContentChanging) QueueSearch(); };
        _q.PreviewKeyDown += OnKey;
        _q.GotFocus += (_, _) => FocusLine();                             // .slot:focus-within::after
        _q.LostFocus += (_, _) => FocusLine();
        _q.Loaded += (_, _) => { HideClearButton(); if (Win32.GetForegroundWindow() == _hwnd) LineTakesKeys("it was loaded"); };
        // the query keeps the keyboard while the launcher is up: a press on a row or the list is no reason to lose it (LAU-046)
        _q.LosingFocus += (_, e) => { if (_shown && e.NewFocusedElement != null) e.TryCancel(); };
        // lane r16-trial-fixes: the window is larger than the pane (the shadow's room round it: ShadowRoom in the islands
        // look, InsetDip in the glass look). A press there landed on this window, so it was no outside click: the window
        // kept the focus (no "blur") and nothing closed it. A window region would let the press through but clips the
        // drawing too, and the shadow is drawn in that room, so the room instead takes the press (the root's clear fill)
        // and closes the launcher as an outside click does. A press on the pane is the pane's own (and bubbles here, so
        // only a press outside the pane's rectangle counts).
        _root.Background = new SolidColorBrush(LauncherTokens.None);
        _root.PointerPressed += (_, e) =>
        {
            if (!_shown) return;
            var at = e.GetCurrentPoint(_panel).Position;
            if (at.X >= 0 && at.Y >= 0 && at.X < _panel.ActualWidth && at.Y < _panel.ActualHeight) return;
            e.Handled = true;
            Hide("a click outside the island");
        };
        _win.Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated) { KeyboardArrived(); LineTakesKeysOnActivated(); }
            // LAU-025: focus lost to another window closes it (a --test launcher that takes no keyboard is never active)
            if (e.WindowActivationState == WindowActivationState.Deactivated && _shown && (!_ctx.Test || _keys)) Blurred();
        };
        ApplyTheme(dark: false);
        _themeSub = ctx.On<ThemePayload>("theme", t =>
        {
            bool d = t.View.Theme == "dark";
            if (d != _dark) ApplyTheme(d);
            if (ctx.Test) ctx.Log.Line("theme " + t.View.Theme + " reached it");
        });
        QuickCreate();                                                     // Win+X (LauncherSurface.Quick.cs)
        ModesCreate();                                                     // Win+S (LauncherSurface.Modes.cs)
        RunCreate();                                                       // Win+R (LauncherSurface.Run.cs)
        WatchDisplay();                                                    // LauncherSurface.Keys.cs
        ctx.Log.Line("created, hidden and parked (" + (!ctx.Test ? "live" : Mantle.App.Host.Quiet ? "test: never activated, alpha 0, click-through"
            : _keys ? "test, visible; " + KeysEnv + "=1: it takes the keyboard when shown" : "test, visible: never activated") + ")");
    }

    StackPanel? _hintEnd;

    /// The accent line under the query (.slot:focus-within::after): while the query has focus, whether or not the window is
    /// active (Chromium keeps :focus-within in an inactive window; the parity pairs show Electron's --test launcher with it).
    void FocusLine()
    {
        bool on = _q.FocusState != FocusState.Unfocused;
        _focusLine.Opacity = on ? 1 : 0;
        if (_lv) AutomationProperties.SetItemStatus(_focusLine, on ? "focused" : "");   // UIA reads no opacity
    }

    // ------------------------------------------------------------------ the tree (ui/launcher/index.html + launcher.css)

    void Build()
    {
        _q = new TextBox
        {
            VerticalAlignment = VerticalAlignment.Center, FontSize = 15, BorderThickness = new Thickness(0), Padding = new Thickness(0),
            MinHeight = 0, Background = new SolidColorBrush(LauncherTokens.None), IsSpellCheckEnabled = false, IsTextPredictionEnabled = false,
        };
        Placeholder(LauncherWords.Placeholder(LauncherMemory.Apps));
        // lightweight styling: the TextBox template's own states (hover, focus) keep the line plain, as #q (border 0, transparent)
        foreach (var k in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBackgroundDisabled",
                     "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused", "TextControlBorderBrushDisabled",
                     "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused",
                     "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused" })
        {
            var b = new SolidColorBrush(LauncherTokens.None);
            _qBrushes[k] = b;
            _q.Resources[k] = b;
        }
        try { _q.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0); }
        catch (Exception e) { _ctx.Log.Line("the search line's focus border could not be turned off (" + PlatformWords.Kind(e) + "); it may draw a line under the text"); }

        // bottom: -1px of the slot's padding box = ON the divider's own row (the pane does not change height), not below it
        _focusLine = _lv ? new LauncherGrid(Microsoft.UI.Xaml.Automation.Peers.AutomationControlType.Group) : new Grid();
        _focusLine.Height = 1; _focusLine.VerticalAlignment = VerticalAlignment.Bottom; _focusLine.Opacity = 0; _focusLine.IsHitTestVisible = false;
        var slotGrid = new Grid();
        _slot = new Border { Height = 58, Padding = new Thickness(16, 0, 16, 0), BorderThickness = new Thickness(0, 0, 0, 1), Child = _q };
        slotGrid.Children.Add(_slot);
        slotGrid.Children.Add(_focusLine);

        _list = new LauncherStack(Microsoft.UI.Xaml.Automation.Peers.AutomationControlType.List);
        _scroll = new ScrollViewer { Padding = new Thickness(6), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list };
        Grid.SetRow(_scroll, 1);

        _notice = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 600 };
        _hint = new LauncherStack(Microsoft.UI.Xaml.Automation.Peers.AutomationControlType.Group) { Orientation = Orientation.Horizontal, Spacing = 14, VerticalAlignment = VerticalAlignment.Center };
        _counts = new TextBlock { Width = 1, Height = 1, Opacity = 0, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left };   // .sr-only
        _hintRow = new Grid { MinHeight = 20 };
        _hintRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _hintRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _hintRow.Children.Add(_hint);
        _hintRow.Children.Add(_counts);
        var footStack = new StackPanel();
        // .src-error: the warning triangle (launcher.css ::before mask, 12 px) then the words
        _noticeGlyph = new Grid { Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 6, 0) };
        _notice.Margin = new Thickness(0);
        _noticeRow = new Grid { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 6) };
        _noticeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _noticeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });   // the words wrap in what is left
        _noticeLines = new StackPanel();
        _noticeLines.Children.Add(_notice);
        Grid.SetColumn(_noticeLines, 1);
        _noticeRow.Children.Add(_noticeGlyph);
        _noticeRow.Children.Add(_noticeLines);
        footStack.Children.Add(_noticeRow);
        footStack.Children.Add(_hintRow);
        _foot = new Border { Padding = new Thickness(14, 7, 14, 8), BorderThickness = new Thickness(0, 1, 0, 0), Child = footStack };
        Grid.SetRow(_foot, 2);

        var inner = new Grid();
        inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        inner.Children.Add(slotGrid);
        inner.Children.Add(_scroll);
        inner.Children.Add(_foot);

        // .panel: the fill (the pane's layers as one colour), the 1 px edge and the lip (inset 0 1px 0) drawn over it
        _edge = new Border { BorderThickness = new Thickness(1), IsHitTestVisible = false };
        _lip = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(1), IsHitTestVisible = false };
        // .bdrop (the blurred picture of what is behind), then the pane's fill over it, the content, the lip and the edge;
        // the unfold's dim on the moving leaf (the right half) above everything, off at rest
        _bdrop = new Border { IsHitTestVisible = false };
        _fill = new Border { IsHitTestVisible = false };
        _dim = new Border
        {
            IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Right, Width = (WidthDip - 2 * InsetDip) / 2,
            Background = LauncherTokens.HingeDim(),
        };
        _panelGrid = new LauncherGrid(Microsoft.UI.Xaml.Automation.Peers.AutomationControlType.Group); var panelGrid = _panelGrid;
        panelGrid.Children.Add(_bdrop);
        panelGrid.Children.Add(_fill);
        panelGrid.Children.Add(inner);
        panelGrid.Children.Add(_lip);
        panelGrid.Children.Add(_edge);
        panelGrid.Children.Add(_dim);
        _panel = new Border { Margin = new Thickness(InsetDip), Child = panelGrid };
        // the light drop shadow fills the window round the pane (nothing under the pane itself)
        _shadow = new Image { Width = WidthDip, Height = HeightDip, Stretch = Stretch.Fill, IsHitTestVisible = false };
        _root = new Grid();
        _root.Children.Add(_shadow);
        _root.Children.Add(_panel);
        if (_lv) LvBuild();                                               // the islands look's field, list and foot sizes

        foreach (var (el, id) in new (FrameworkElement, string)[] { (_panelGrid, "panel"), (_q, "q"), (_list, "results"), (_hint, "hint"), (_counts, "counts"), (_notice, "notice") })
            AutomationProperties.SetAutomationId(el, id);
        AutomationProperties.SetName(_q, "Search apps, files, settings, commands, power actions, or a URL");
        AutomationProperties.SetName(_list, "Results");
        AutomationProperties.SetLiveSetting(_counts, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
    }

    /// The TextBox template's clear (x) button: #q is a plain text input with none.
    void HideClearButton()
    {
        if (_clearHidden) return;
        if (Named(_q, "DeleteButton", 0) is FrameworkElement b)
        {
            b.Width = 0; b.MinWidth = 0; b.Margin = new Thickness(0); b.Opacity = 0; b.IsHitTestVisible = false; b.IsTabStop = false;
            _clearHidden = true;
        }
        else _ctx.Log.Line("the search line's clear button was not found in its template, so it may show while you type");
    }

    static DependencyObject? Named(DependencyObject d, string name, int depth)
    {
        int n = VisualTreeHelper.GetChildrenCount(d);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is FrameworkElement fe && fe.Name == name) return c;
            if (depth < 16 && Named(c, name, depth + 1) is { } f) return f;
        }
        return null;
    }

    // ------------------------------------------------------------------ theme (LAU-037/038)

    void ApplyTheme(bool dark)
    {
        _dark = dark;
        var t = _tok;
        _root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        // the pooled rows and headings carry this theme's sizes and brushes: made again on the next render
        NotesTheme();
        _pool.Clear(); _heads.Clear(); _empty = null; _none = null; _list?.Children.Clear(); _rows.Clear(); _hintKey = "";
        if (!_shown && _look?.Folding == true) _win?.AppWindow.Hide();        // a fold cut short by the theme still ends hidden
        _look?.Rest();
        _look?.ClearPicture();
        if (_lv) { LvTheme(dark); Render(); RenderHint(); Footer(); return; }      // the islands look (LauncherSurface.Islands.cs)
        double r = dark ? 18 : 20;                                           // --lg-r-xl in dark, --panel-r in light
        _panel.CornerRadius = _edge.CornerRadius = _bdrop.CornerRadius = _fill.CornerRadius = new CornerRadius(r);
        _dim.CornerRadius = new CornerRadius(0, r, r, 0);
        if (_shadow != null) _shadow.Visibility = dark ? Visibility.Collapsed : Visibility.Visible;   // no outer shadow in dark
        _lip.CornerRadius = new CornerRadius(r - 1);
        // .panel::after over what is behind (the window is see-through; the blurred backdrop picture is part 2):
        // light: --pane-fill, --lg-fill, --pane-fill, the --lg-sunk recess, bottom to top; dark: one --lg-fill
        _fill.Background = new SolidColorBrush(dark ? t.Of("LgFill", true)
            : LauncherTokens.Over(t.Of("LgFillStrong", false), t.Of("LgFill", false), t.Of("LgFillStrong", false), t.Of("LgSunk", false)));
        _edge.BorderBrush = t.Brush("LgEdgeOut", dark);
        _lip.BorderBrush = t.Brush("LgLip", dark);                          // --lg-lip-up: inset 0 1px 0
        var line = t.Brush(dark ? "LgDivider" : "LgEdgeOut", dark);
        _slot.BorderBrush = line;
        _foot.BorderBrush = line;
        _focusLine.Background = t.Brush("LgAcc", dark);
        _q.FontSize = dark ? 16 : 15;
        foreach (var (k, b) in _qBrushes)
            b.Color = k.Contains("Placeholder") ? t.Of("LgInk3", dark) : k.Contains("Foreground") ? t.Of("LgInk", dark) : LauncherTokens.None;
        _q.Foreground = t.Brush("LgInk", dark);
        _q.SelectionHighlightColor = new SolidColorBrush(t.Of("LgAcc", dark));
        _notice.Foreground = t.Brush("LgWarn", dark);
        LauncherGlyphs.Warn(_noticeGlyph, t.Brush("LgWarn", dark));
        Render();
        RenderHint();
        Footer();
    }

    /// LAU-002: centred on the primary display as it is NOW, at every open.
    /// Returns the window's physical rectangle, the display's, and the scale (null when the display reports no size).
    (Win32.RECT Win, Win32.RECT Screen, double Scale)? Place()
    {
        if (_lv) return LvPlace();
        var area = DisplayArea.Primary;
        double scale = Win32.GetDpiForWindow(_hwnd) / 96.0;
        int w = (int)Math.Round(WidthDip * scale), h = (int)Math.Round(HeightDip * scale);
        if (area == null || area.WorkArea.Width <= 0) { _ctx.Log.Line("the primary display reports no size; opening where it was"); return null; }
        var o = area.OuterBounds;
        int x = o.X + (o.Width - w) / 2, y = o.Y + (o.Height - h) / 2;
        PutWindow(x, y, w, h);
        return (new Win32.RECT { Left = x, Top = y, Right = x + w, Bottom = y + h }, new Win32.RECT { Left = o.X, Top = o.Y, Right = o.X + o.Width, Bottom = o.Y + o.Height }, scale);
    }

    /// Before the window shows: the light shadow for this size and the picture of what is behind the pane.
    void Glass((Win32.RECT Win, Win32.RECT Screen, double Scale)? at)
    {
        if (_lv) { LvGlass(at); return; }
        if (at is not { } p || _look == null) return;
        int ins = (int)Math.Round(InsetDip * p.Scale);
        _look.Shadow(_dark, p.Win.Right - p.Win.Left, p.Win.Bottom - p.Win.Top, p.Scale, InsetDip, _dark ? 18 : 20);
        if (_look.Folding) return;                                          // still on screen from a fold: keep the picture it has
        var pane = new Win32.RECT { Left = p.Win.Left + ins, Top = p.Win.Top + ins, Right = p.Win.Right - ins, Bottom = p.Win.Bottom - ins };
        _look.Picture(pane, p.Screen, p.Scale, _dark);
    }

    public void Show(string why)
    {
        if (_shown) return;                                                 // LAU-009/011: an open over an open launcher does nothing
        _openTs = Stopwatch.GetTimestamp();
        LastOpenMs = -1;
        _timing?.Start(_openTs, _activated, why);                           // the window is made at the start: cold = its first open
        StartOpen();
        FrameNative.GetCursorPos(out _cursor);
        bool takeKeys = !_ctx.Test || _keys, refused = takeKeys && KeyboardBefore();
        ClickThrough(false);
        Glass(Place());
        if (!takeKeys || refused) _win.AppWindow.Show(false);               // TestQuiet: never activated
        else if (!_activated) _win.Activate();
        else { Win32.ShowWindow(_hwnd, 5 /* SW_SHOW */); Win32.SetForegroundWindow(_hwnd); }
        _activated = true;
        WindowKinds.StripFrame(_hwnd);
        ClearRoom();                                                       // LauncherSurface.Clear.cs
        _shown = true;
        _timing?.Shown();
        if (takeKeys) { _q.Focus(FocusState.Programmatic); KeysToTheLine("on the show"); }   // LAU-046
        _q.SelectAll();
        _ctx.Log.Line("shown (" + why + ")");
        if (_lv) LvIn();                                                   // the islands look: the pop-over in
        else _look?.Unfold(WidthDip - 2 * InsetDip);             // ui/shared/unfold-live.js open, size 'pop'
        if (takeKeys) KeyboardCheck();                                       // LAU-268: looked at 80 ms from now
        CheckIndex();                                                       // LAU-018: re-checked on every open
        if (QuickOpening() || RunOpening()) _timing?.Rows();                // drawn at once from what is known; a search says it in Apply
        else { RunSearch(_q.Text, 0, opening: true); if (_q.Text.Length > 0) QueueFiles(); }
    }

    /// The launcher's own state is asked for on every open, and no open waits for it (LAU-080: a failure is said in the foot).
    async void CheckIndex()
    {
        var r = await Call("apps.index");
        string? bad = r.Ok ? null : r.Error ?? "no reason came back";
        if (bad == _indexError) return;
        _indexError = bad;
        Footer();
    }

    /// While it goes, a click lands on what is under it (LAU-026: setIgnoreMouseEvents during the fold).
    void ClickThrough(bool on)
    {
        if (Mantle.App.Host.Quiet) return;                                  // a quiet test window is always click-through
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64();
        long want = on ? ex | Win32.WS_EX_TRANSPARENT : ex & ~(long)Win32.WS_EX_TRANSPARENT;
        if (want != ex) Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(want));
    }

    /// When a click elsewhere last closed the launcher (the Start button's own press is one): SameClick reads it on the bar's thread.
    static long s_awayAt = -1;
    internal static long ClickedAwayAt { get => System.Threading.Volatile.Read(ref s_awayAt); private set => System.Threading.Volatile.Write(ref s_awayAt, value); }
    /// One close answers for one click: the next press on Start is a new request.
    internal static void ClickedAwayUsed() => ClickedAwayAt = -1;

    /// Lane n-bar-panels: the way out is drawn and its window is hidden (a press on the bar during a game: it rests again).
    public Action? Gone { get; set; }

    public void Hide(string why)
    {
        bool rest = why.Contains("rests", StringComparison.Ordinal);        // a game: gone at once, no fold, no hand-back (LAU-272)
        if (!_shown)
        {
            if (rest && _lv) { _lvSeq++; _win.AppWindow.Hide(); _lvPanel?.Down(); }
            Gone?.Invoke();
            return;
        }
        FlushSearch();
        _shown = false;
        _timing?.Gone();
        if (why is "blur" or "a click outside") ClickedAwayAt = Environment.TickCount64;
        KeyboardBack(why, rest);                                            // first, before the way out is drawn (LAU-271)
        string mode = _mode;
        QuickHidden();
        if (mode == RunMode) RunStop();
        _memory.Closed(mode, _q.Text, NowMs);
        _fileTimer?.Stop(); _fileTimer = null;
        _getting?.Stop(); _getting = null;
        Disarm(); _note = null;                                             // gone from the rows at the next open's render
        ClickThrough(true);
        _ctx.Log.Line("hidden (" + why + ")");
        if (rest)
        {
            if (_lv) { _lvSeq++; _win.AppWindow.Hide(); _lvPanel?.Down(); }
            else { _win.AppWindow.Hide(); _look?.Rest(); _look?.ClearPicture(); }
            Gone?.Invoke();
            return;
        }
        if (_lv)
        {
            // the islands look: the pop-over out, then the window goes (an open first cancels it)
            LvOut(() => { if (_shown) return; _win.AppWindow.Hide(); _lvPanel?.Down(); Gone?.Invoke(); });
            return;
        }
        if (_look == null) { _win.AppWindow.Hide(); Gone?.Invoke(); return; }
        // main.js: MantleLauncherFold() before the hide; the window goes when the fold has landed (an open first cancels it)
        _look.Fold(WidthDip - 2 * InsetDip, () =>
        {
            if (_shown) return;
            _win.AppWindow.Hide();
            _look.Rest();
            _look.ClearPicture();                                            // panelDown: clearBackdrop()
            Gone?.Invoke();
        });
    }

    public void Destroy(string why)
    {
        _shown = false;
        _timing?.Gone();
        _debounce?.Stop(); _fileTimer?.Stop(); _getting?.Stop();
        QuickDestroy();
        RunDestroy();
        Mantle.Core.Features.Search.SearchFeature.OpenLauncher = null;
        KeyboardDone(); _freshTimer?.Stop(); UnwatchDisplay();
        _themeSub?.Dispose(); _themeSub = null;
        try { _win?.Close(); } catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        _ctx?.Log.Line("destroyed (" + why + ")");
    }

    // ------------------------------------------------------------------ search (LAU-016: 12 ms debounce)

    string? _viewQ;                                                       // the query the rows on screen answer
    string? _queuedQ;                                                     // the last query searched or waiting on the debounce

    void QueueSearch()
    {
        long typedAt = Stopwatch.GetTimestamp();
        string text = _q.Text;
        // the same text again (a second change event for one edit) is not a new search: a duplicate answer that landed
        // after an arrow key put the selection back on row 1 (the intermittent "Down did not move to row 2")
        if (text == _queuedQ) return;
        _queuedQ = text;
        if (_mode == RunMode) { RunTyped(text); return; }
        if (_mode != QuickMode) Typed();
        if (_typedTs == 0) _typedTs = typedAt;                               // the first keystroke of a burst the debounce folds
        // A lone key searches at once; a key within 12 ms of the last one (auto-repeat, a paste) is folded into one
        // search 12 ms later, as Electron's queueSearch does. (Electron waits 12 ms on every key; a WinUI timer rounds
        // 12 ms up to the next 15.6 ms tick, so waiting here would put native behind it.)
        bool burst = _lastKeyTs != 0 && Ms(_lastKeyTs) < 12;
        _lastKeyTs = typedAt;
        _debounce?.Stop(); _debounce = null;
        if (!burst) { RunSearch(text, _typedTs); return; }
        _debounce = DispatcherQueueTimerLike.After(_ctx.Dispatcher, 12, FlushSearch);
    }

    /// New text: whatever was asked or said about the old rows is over, and the selection starts at the top.
    void Typed()
    {
        _memory.Typed();
        _userMoved = false;
        _hideTimer?.Stop(); _hideTimer = null;
        bool stale = Disarm() || _note != null;
        _note = null;
        if (stale) Render();
        if (_scroll.VerticalOffset > 0) _scroll.ChangeView(null, 0, null, true);
        QueueFiles();
    }

    /// The search the debounce is holding, now (its timer, or a key that must act on the rows for what is typed).
    void FlushSearch()
    {
        if (_debounce == null) return;
        _debounce.Stop(); _debounce = null;
        RunSearch(_q.Text, _typedTs);
    }

    void RunSearch(string q, long typedAt, bool opening = false)
    {
        if (Special) return;                                               // Quick links' and Run's rows are not a search
        int seq = ++_seq;
        if (typedAt != 0) _typedTs = 0;
        _queuedQ = q;
        // the host's index searched right here (pure, read-only, well under 1 ms for 12 rows): no thread hop per keystroke
        var svc = Service;
        if (svc != null && svc.Current.Items.Count > 0 && (_answers == null || Faked("apps.search") == null))
        {
            long t0 = Stopwatch.GetTimestamp();
            List<SearchHit> hits;
            try { hits = svc.Search(q); }
            catch (Exception e) { ShowProblem("The search did not answer (" + PlatformWords.Why(e) + "). Type again to retry; files and the web may still work."); return; }
            Apply(q, hits, svc.Current.Sources, typedAt, opening, Ms(t0));
            return;
        }
        _ = RunSearchOnBus(q, typedAt, opening, seq);
    }

    async System.Threading.Tasks.Task RunSearchOnBus(string q, long typedAt, bool opening, int seq)
    {
        long t0 = Stopwatch.GetTimestamp();
        if (_view.Flat.Count == 0) WaitForRows(seq);
        var r = await Call("apps.search", new JsonObject { ["q"] = q });
        if (seq != _seq) return;                                             // a superseded query's answer is dropped (LAU-077)
        if (!r.Ok)
        {
            _viewQ = q;
            ShowProblem(r.RequestFailed ? "The search did not run: Mantle did not answer. Type again to retry; if it keeps happening, restart Mantle."
                : "The search did not answer (" + r.Error + "). Type again to retry; files and the web may still work.");
            return;
        }
        var hits = new List<SearchHit>();
        foreach (var e in r.Result.GetProperty("items").EnumerateArray()) hits.Add(new SearchHit(ItemOf(e), e.TryGetProperty("score", out var s) ? s.GetInt32() : null));
        var sources = new List<IndexSource>();
        foreach (var s in r.Result.GetProperty("sources").EnumerateArray())
            sources.Add(new IndexSource(s.GetProperty("name").GetString() ?? "", s.TryGetProperty("count", out var c) ? c.GetInt32() : 0, s.GetProperty("status").GetString() ?? "", s.GetProperty("reason").GetString() ?? ""));
        Apply(q, hits, sources, typedAt, opening, Ms(t0));
    }

    void Apply(string q, List<SearchHit> hits, IReadOnlyList<IndexSource> sources, long typedAt, bool opening, double searchMs)
    {
        if (Special) return;                                               // a late apps answer never replaces Quick links' or Run's rows
        long t0 = Stopwatch.GetTimestamp();
        _getting?.Stop(); _getting = null;
        _answered = true;
        _hits = hits;
        _sources = sources;
        _viewQ = q;
        Merge();
        Footer();
        double renderMs = Ms(t0);
        int n = _view.Flat.Count;
        if (typedAt != 0)
            NextFrame(() =>
            {
                LastTypedToRowsMs = Ms(typedAt);
                if (_ctx.Test) _ctx.Log.Line($"typed \"{q}\": {n} row(s) on screen {LastTypedToRowsMs:0.0} ms after the keystroke (search {searchMs:0.0} ms, rows {renderMs:0.0} ms)");
            });
        if (opening && _shown)
        {
            _timing?.Rows();
            double rowsMs = Ms(_openTs);
            NextFrame(() =>
            {
                LastOpenMs = Ms(_openTs);
                _ctx.Log.Line($"first frame with rows {LastOpenMs:0.0} ms after the open (rows ready at {rowsMs:0.0} ms; {n} row(s))");
                Freshen();                                                   // LAU-018: after the first rows, never before them
            });
        }
    }

    /// The rows for what is known now (launcher.js mergeRows): the index's hits, the files, the sum and the web row. A search
    /// and a file answer both end here. The selection stays on its row once the user has moved it, else it is the first.
    void Merge()
    {
        string q = _viewQ ?? "";
        string? keep = (_userMoved || _arm.Id != null) && _view.Flat.Count > _sel ? _view.Flat[_sel].Item.Id : null;
        var calc = LauncherFiles.CalcRow(q, out _calcBad);
        _view = LauncherGroups.Build(q, _hits, FilesFor(q), _fileState, _filePending, calc);
        _sel = LauncherKeys.Keep(keep, _view.Flat);
        string? on = _view.Flat.Count > _sel ? _view.Flat[_sel].Item.Id : null;
        if (_arm.Id != null && _arm.Id != on) Disarm();
        if (_note is { } n && !_view.Flat.Any(r => r.Item.Id == n.Id)) _note = null;
        Render();
    }

    /// The next frame the UI thread draws (CompositionTarget.Rendering), once.
    static void NextFrame(Action done)
    {
        EventHandler<object>? h = null;
        h = (_, _) => { CompositionTarget.Rendering -= h; done(); };
        CompositionTarget.Rendering += h;
    }

    static LauncherItem ItemOf(JsonElement e)
    {
        string? S(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return new LauncherItem { Id = S("id") ?? "", Kind = S("kind") ?? "", Name = S("name") ?? "", Subtitle = S("subtitle") ?? "", Path = S("path") ?? "", Glyph = S("glyph"), IconKey = S("iconKey"), Icon = S("icon"), Confirm = S("confirm") };
    }

    // ------------------------------------------------------------------ rows (LAU-063/067/068/071)

    /// The rows for _view, refilled into the pooled elements in order; only the children that changed are swapped.
    void Render()
    {
        if (_list == null) return;
        _rows.Clear(); _want.Clear();
        int i = 0, gi = 0;
        Row? asked = null;
        foreach (var g in _view.Groups)
        {
            if (gi == _heads.Count)
                _heads.Add(_lv ? LvHead() : new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = _tok.Brush("LgInk", _dark) });
            var head = _heads[gi];
            if (head.Text != g.Label) head.Text = g.Label;
            head.Margin = _lv ? LvHeadMargin(gi == 0) : gi == 0 ? new Thickness(12, 4, 12, 3) : new Thickness(12, 12, 12, 3);   // .grp (+2 after a row)
            gi++;
            _want.Add(head);
            foreach (var row in g.Rows)
            {
                var r = i < _pool.Count ? _pool[i] : NewRow();
                FillRow(r, row.Item, i);
                _rows.Add(r);
                _want.Add(r.Root);
                if (_arm.Is(row.Item.Id)) asked = r;
                if (NoteUnder(row.Item.Id) is { } said) _want.Add(said);
                i++;
            }
            if (g.Status != null) _want.Add(FilesLine(g.Status));            // the Files group's own line, under its heading or its rows
        }
        if (asked != null) ShowArmBar(asked, ArmState.ArmMs - (NowMs - _arm.At)); else DropArmBar();
        if (_view.Flat.Count == 0)
            _want.Add(EmptyLine(_mode == RunMode ? RunPage.Empty : _answered ? LauncherWords.Empty(_q.Text, _mode == LauncherMemory.Search, _filePending) : ""));
        // no match is not a dead end (prototype panels/launcher.js:236-238, launcher.css:26 .lch-none): in apps mode, a typed
        // text whose only row is the web row gets a status line above it. Core's LauncherGroups always adds that web row, so
        // the empty line above can never show once something is typed.
        string typed = _q.Text.Trim();
        if (!Special && typed.Length > 0 && _view.Flat.Count > 0 && _view.Flat.All(x => x.Item.Kind == "web"))
        {
            _want.Insert(0, NoneLine(LauncherWords.OnlyWeb(typed)));
            if (_lv) _heads[0].Margin = LvHeadMargin(false);                 // the first heading is not first any more: the gap of the others
        }
        // keep the common head of the list; swap only the tail that differs
        var ch = _list.Children;
        int k = 0;
        while (k < ch.Count && k < _want.Count && ReferenceEquals(ch[k], _want[k])) k++;
        while (ch.Count > k) ch.RemoveAt(ch.Count - 1);
        for (int j = k; j < _want.Count; j++) ch.Add(_want[j]);
        Select(_sel, false);
        SayCount(LauncherWords.Counts(_answered || Special, _view.Flat.Count));
    }

    TextBlock? _none;
    /// The no-match line (launcher.none): one element, made once and reused; the islands look's 13 in text-2 (LvLine),
    /// else the old look's .empty.is-none. Announced politely, like the result count.
    TextBlock NoneLine(string text)
    {
        if (_none == null)
        {
            _none = _lv ? LvLine("", warn: false) : new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 10, 12, 2) };
            AutomationProperties.SetAutomationId(_none, "launcher.none");
            AutomationProperties.SetLiveSetting(_none, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        }
        if (!_lv) _none.Foreground = _tok.Brush("LgInk2", _dark);
        if (_none.Text != text) _none.Text = text;
        return _none;
    }

    TextBlock? _empty;
    TextBlock EmptyLine(string text)
    {
        _empty ??= _lv ? LvLine("", warn: false) : new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 10, 12, 2) };   // .empty.is-none
        if (AutomationProperties.GetAutomationId(_empty).Length == 0)
        {
            AutomationProperties.SetAutomationId(_empty, "launcher.none");
            AutomationProperties.SetLiveSetting(_empty, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        }
        if (!_lv) _empty.Foreground = _tok.Brush("LgInk2", _dark);
        if (_empty.Text != text) _empty.Text = text;
        return _empty;
    }

    /// One row's elements, made once per theme (LAU-063: icon cell 24, name, subtitle; the wash and the light tick).
    Row NewRow()
    {
        var r = _lv ? LvRow() : GlassRow();
        var g = r.Root;
        g.PointerMoved += (_, _) =>
        {
            // LAU-056: only a pointer that really moved selects; rows that come under a still one (an open, a scroll) do not
            if (FrameNative.GetCursorPos(out var at) && at.X == _cursor.X && at.Y == _cursor.Y) return;
            _cursor = at;
            if (_sel != r.Index) MoveTo(r.Index, scroll: false);
        };
        g.Tapped += (_, _) => { if (_sel != r.Index) MoveTo(r.Index, scroll: false); Activate(reveal: Held(VirtualKey.Control)); };
        r.Name.IsTextTrimmedChanged += (_, _) => RowTip(r);
        r.Sub.IsTextTrimmedChanged += (_, _) => RowTip(r);
        _pool.Add(r);
        return r;
    }

    /// The old glass look's row.
    Row GlassRow()
    {
        var t = _tok;
        double radius = _dark ? 10 : 8;                                      // --lg-r
        var wash = new Border { CornerRadius = new CornerRadius(radius), Opacity = 0 };
        var tick = new Grid { Width = 3, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 13, 0, 13), CornerRadius = new CornerRadius(2), Background = t.Brush("LgAcc", _dark), Opacity = 0 };
        var letter = new TextBlock
        {
            FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = t.Brush("LgInk2", _dark),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var glyphs = new Grid { Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        var pic = new Image { Width = 24, Height = 24, Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
        var cell = new Grid();
        cell.Children.Add(letter); cell.Children.Add(glyphs); cell.Children.Add(pic);
        var tile = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center, Child = cell };
        var name = new TextBlock { FontSize = _dark ? 13 : 14, Foreground = t.Brush("LgInk", _dark), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var sub = new TextBlock { MaxWidth = 290, FontSize = _dark ? 12 : 12.5, Foreground = t.Brush("LgInk3", _dark), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(name, 1); Grid.SetColumn(sub, 2);
        var main = new Grid { Padding = new Thickness(10, 0, 12, 0), ColumnSpacing = 12 };
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        main.Children.Add(tile); main.Children.Add(name); main.Children.Add(sub);
        var g = new LauncherGrid(Microsoft.UI.Xaml.Automation.Peers.AutomationControlType.ListItem) { Height = 44, Background = new SolidColorBrush(LauncherTokens.None) };   // a fill so the whole row takes the pointer
        g.Children.Add(wash); g.Children.Add(tick); g.Children.Add(main);
        return new Row { Root = g, Wash = wash, Tick = tick, Tile = tile, Letter = letter, Name = name, Sub = sub, GlyphBox = glyphs, Pic = pic };
    }

    void FillRow(Row r, LauncherItem it, int index)
    {
        r.Index = index;
        r.Root.Margin = index > 0 && !_lv ? new Thickness(0, 1, 0, 0) : new Thickness(0);   // the islands rows touch (launcher.css .lch-row)
        r.Item = it;
        bool asked = _arm.Is(it.Id);                                        // LAU-097: an armed row says what the next Enter does
        string name = asked ? it.Confirm! : LauncherWords.RowName(it), sub = asked ? "Esc cancels" : it.Subtitle;
        if (!QuickName(r, it, name) && r.Name.Text != name) r.Name.Text = name;
        if (r.Sub.Text != sub) r.Sub.Text = sub;
        if (r.Id != it.Id)
        {
            r.Id = it.Id;
            AutomationProperties.SetAutomationId(r.Root, "row-" + it.Id);
        }
        if (AutomationProperties.GetName(r.Root) != name) AutomationProperties.SetName(r.Root, name);
        RowTip(r);
        Icon(r, it);
        if (_lv) LvFill(r, it);
        else { r.Name.Foreground = _tok.Brush(asked ? "LgWarn" : "LgInk", _dark); r.Name.FontWeight = asked ? FontWeights.SemiBold : FontWeights.Normal; }
    }

    /// launcher.js iconCell: the app's own picture, else the row's glyph, else the letter tile. A picture or a glyph
    /// stands on no tile (.ico:not(.is-letter): transparent); a picture that does not decode falls back to the letter.
    void Icon(Row r, LauncherItem it)
    {
        string? url = it.Icon != null && it.Icon.StartsWith("data:image/", StringComparison.Ordinal) ? it.Icon : null;
        BitmapImage? bmp = null;
        if (url != null && !_pics.TryGetValue(url, out bmp)) Decode(url);   // a letter tile until it is decoded
        bool showPic = bmp != null;
        string? glyph = url == null ? LauncherGlyphs.NameFor(it.Glyph, it.Kind) : null;
        bool showGlyph = !showPic && glyph != null;
        if (showPic) { if (!ReferenceEquals(r.Pic.Source, bmp)) r.Pic.Source = bmp; }
        else if (r.Pic.Source != null) r.Pic.Source = null;
        r.IconUrl = url;
        if (showGlyph && r.GlyphName != glyph) { LauncherGlyphs.Fill(r.GlyphBox, glyph!, _lv ? Lv("LvBarInk2") : _tok.Brush("LgInk2", _dark), _dark); r.GlyphName = glyph; }
        string letter = it.Name.Trim() is { Length: > 0 } nm ? nm.Substring(0, 1).ToUpperInvariant() : "?";
        if (r.Letter.Text != letter) r.Letter.Text = letter;
        r.Pic.Visibility = showPic ? Visibility.Visible : Visibility.Collapsed;
        r.GlyphBox.Visibility = showGlyph ? Visibility.Visible : Visibility.Collapsed;
        r.Letter.Visibility = showPic || showGlyph ? Visibility.Collapsed : Visibility.Visible;
        r.Tile.Background = _lv ? LvTile(showPic, showGlyph) : showPic || showGlyph ? null : _tok.Brush(_dark ? "LgTile" : "LgSunk", _dark);
    }

    /// A data URL into a bitmap, once per distinct picture (the rows that wear it are redrawn when it is ready).
    async void Decode(string url)
    {
        if (_pics.ContainsKey(url)) return;
        _pics[url] = null;                                                   // asked: a letter tile until it is in
        BitmapImage? img = null;
        try
        {
            int comma = url.IndexOf(',');
            byte[] bytes = Convert.FromBase64String(comma >= 0 ? url[(comma + 1)..] : url);
            using var ms = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var w = new global::Windows.Storage.Streams.DataWriter(ms.GetOutputStreamAt(0))) { w.WriteBytes(bytes); await w.StoreAsync(); await w.FlushAsync(); w.DetachStream(); }
            ms.Seek(0);
            var b = Mantle.App.Shell.Diagnostics.MemoryMeter.Own("launcher", new BitmapImage());
            await b.SetSourceAsync(ms);
            img = b;
        }
        catch (Exception e) { _ctx.Log.Line("an app icon did not decode (" + PlatformWords.Kind(e) + "); its row shows the letter tile"); }
        if (_pics.Count > 512) _pics.Clear();
        _pics[url] = img;
        if (img == null) return;
        for (int i = 0; i < _rows.Count && i < _view.Flat.Count; i++)
            if (_view.Flat[i].Item.Icon == url) Icon(_rows[i], _view.Flat[i].Item);
    }

    void Select(int index, bool scroll = true)
    {
        if (_rows.Count == 0) { _sel = 0; RenderHint(); return; }
        _sel = Math.Clamp(index, 0, _rows.Count - 1);
        QuickMoved();
        for (int i = 0; i < _rows.Count; i++)
        {
            bool on = i == _sel;
            if (_lv) LvSelect(_rows[i], on);
            else GlassSelect(_rows[i], on);
            string status = on ? "selected" : "";
            if (AutomationProperties.GetItemStatus(_rows[i].Root) != status) AutomationProperties.SetItemStatus(_rows[i].Root, status);
        }
        if (scroll) ScrollTo(_sel);
        RenderHint();
    }

    /// The user's own move (a key, the pointer): the selection is theirs from here on, and an ask or a note on another row goes.
    void MoveTo(int index, bool scroll = true)
    {
        if (_rows.Count == 0) { RenderHint(); return; }
        index = Math.Clamp(index, 0, _rows.Count - 1);
        _userMoved = true;
        string id = _view.Flat[index].Item.Id;
        bool stale = _arm.Id != null && _arm.Id != id && Disarm();
        if (_note is { } n && n.Id != id) { _note = null; stale = true; }
        if (stale) { _sel = index; Render(); if (scroll) ScrollTo(_sel); }
        else Select(index, scroll);
    }

    /// Scrolls no more than it takes to show the whole row, its group's heading when it is the first (LAU-048), and its note.
    void ScrollTo(int index)
    {
        if (index >= _rows.Count) return;
        _scroll.UpdateLayout();
        if (_scroll.ScrollableHeight <= 0) return;
        double Y(FrameworkElement e) => e.TransformToVisual(_list).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
        var row = _rows[index].Root;
        double top = Y(row), bottom = top + row.ActualHeight, at = _scroll.VerticalOffset, to = at;
        if (_note is { } n && n.Id == _rows[index].Id && _noteLine is { } line && _list.Children.Contains(line)) bottom = Y(line) + line.ActualHeight + line.Margin.Bottom;
        if (LauncherKeys.FirstOfGroup(_view.Groups, index, out int g) && g < _heads.Count) top = Y(_heads[g]) - _heads[g].Margin.Top;
        if (index == 0) to = 0;
        else if (top < at) to = top;
        else if (bottom > at + _scroll.ViewportHeight) to = bottom - _scroll.ViewportHeight;
        if (Math.Abs(to - at) >= .5) _scroll.ChangeView(null, to, null, true);
    }

    /// The old glass look's selected row.
    void GlassSelect(Row row, bool on)
    {
        var w = row.Wash;
        // light: --lg-tile wash + 3 px accent tick (LAU-038); dark: --lg-press wash + hairline ring, no tick (LAU-037)
        if (on)
        {
            w.Background = _tok.Brush(_dark ? "LgPress" : "LgTile", _dark);
            w.BorderBrush = _dark ? _tok.Brush("LgEdgeOut", true) : null;
            w.BorderThickness = new Thickness(_dark ? 1 : 0);
        }
        w.Opacity = on ? 1 : 0;
        row.Tick.Opacity = on && !_dark ? 1 : 0;
    }

    // ------------------------------------------------------------------ the footer's keys (launcher.js renderHint)

    string _hintKey = "";

    void RenderHint()
    {
        if (_hint == null) return;
        var item = _view.Flat.Count > _sel ? _view.Flat[_sel].Item : null;
        var keys = LauncherWords.Hint(item, item != null && _arm.Is(item.Id), _calcBad && item?.Kind == "calc", _view.Groups.Count(g => g.Rows.Count > 0));
        if (_mode == QuickMode) { keys.Clear(); keys.AddRange(_quick.Hint()); }
        else if (_mode == RunMode) { keys.Clear(); keys.AddRange(RunPage.Hint(item)); }
        string key = (_dark ? "d|" : "l|") + string.Join("|", keys.Select(k => k.Key + "=" + k.Word));
        if (key == _hintKey) return;
        _hintKey = key;
        _hint.Children.Clear();
        // the last Esc sits at the right edge (.k-end); the rest run left to right, 14 apart
        if (_hintEnd != null) { _hintRow.Children.Remove(_hintEnd); _hintEnd = null; }
        for (int i = 0; i < keys.Count; i++)
        {
            var k = Keycap(keys[i].Key, keys[i].Word);
            if (keys[i].Key == "Esc" && i == keys.Count - 1 && keys.Count > 1) { Grid.SetColumn(k, 1); _hintRow.Children.Add(k); _hintEnd = k; }
            else _hint.Children.Add(k);
        }
        AutomationProperties.SetName(_hint, string.Join("  ", keys.Select(k => k.Key + " " + k.Word)));
    }

    StackPanel Keycap(string key, string word)
    {
        if (_lv) return LvKeycap(key, word);
        var t = _tok;
        var kbd = new Border
        {
            MinWidth = 20, Padding = new Thickness(5, 1, 5, 1), BorderThickness = new Thickness(1), BorderBrush = t.Brush("LgEdgeOut", _dark),
            CornerRadius = new CornerRadius(_dark ? 6 : 4), Background = t.Brush(_dark ? "LgTile" : "LgSunk", _dark), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = key, FontSize = 11, LineHeight = 15, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, Foreground = t.Brush("LgInk2", _dark), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center },
        };
        var s = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        s.Children.Add(kbd);
        s.Children.Add(new TextBlock { Text = word, FontSize = 12, Foreground = t.Brush("LgInk3", _dark), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 0, 0) });
        return s;
    }

    // ------------------------------------------------------------------ keys (LAU-048..054)

    static bool Held(VirtualKey k) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (QuickKey(e)) return;                                           // Quick links' letters, Esc, Left, Right
        if (RunKey(e)) return;                                             // Run's Enter, Ctrl+Shift+Enter, Tab
        int n = _rows.Count;
        int page = LauncherKeys.PageSize(_scroll.ViewportHeight, _lv ? (_mode == QuickMode ? _spec.RowHeightBare : _spec.RowHeight) : 45);   // a page = the rows that fit
        // a key that acts on the rows acts on the rows for what is typed: a search the debounce holds runs first
        if (e.Key is VirtualKey.Down or VirtualKey.Up or VirtualKey.PageDown or VirtualKey.PageUp or VirtualKey.Home or VirtualKey.End or VirtualKey.Tab or VirtualKey.Enter)
        {
            FlushSearch();
            n = _rows.Count;
        }
        switch (e.Key)
        {
            case VirtualKey.Down: if (n > 0) MoveTo(LauncherKeys.Move(_sel, 1, n)); break;          // wraps (LAU-048)
            case VirtualKey.Up: if (n > 0) MoveTo(LauncherKeys.Move(_sel, -1, n)); break;
            case VirtualKey.PageDown: if (n > 0) MoveTo(LauncherKeys.Page(_sel, 1, page, n)); break;   // clamped, never wraps (LAU-049)
            case VirtualKey.PageUp: if (n > 0) MoveTo(LauncherKeys.Page(_sel, -1, page, n)); break;
            case VirtualKey.Home: if (n > 0) MoveTo(0); break;                                     // LAU-050
            case VirtualKey.End: if (n > 0) MoveTo(n - 1); break;
            case VirtualKey.Tab: if (n > 0) MoveTo(LauncherGroups.JumpGroup(_view.Groups, _sel, Held(VirtualKey.Shift) ? -1 : 1)); break;   // LAU-051
            case VirtualKey.Enter: if (!e.KeyStatus.WasKeyDown) Activate(reveal: Held(VirtualKey.Control)); break;   // a held Enter is ignored (LAU-052)
            case VirtualKey.Escape:
                if (Disarm()) { if (_ctx.Test) _ctx.Log.Line("Esc: the ask is taken back"); Render(); break; }   // LAU-099
                Hide("Esc");                                                                         // LAU-054
                break;
            default: return;
        }
        if (e.Key is not (VirtualKey.Enter or VirtualKey.Escape) && n > 0 && _ctx.Test)
            _ctx.Log.Line($"key {e.Key}: row {_sel + 1} of {n} ({Say(_view.Flat[_sel].Item)})");
        e.Handled = true;
    }

}

/// <summary>A one-shot timer on a DispatcherQueue (the 12 ms search debounce).</summary>
internal sealed class DispatcherQueueTimerLike
{
    readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _t;
    DispatcherQueueTimerLike(Microsoft.UI.Dispatching.DispatcherQueueTimer t) { _t = t; }
    public static DispatcherQueueTimerLike After(Microsoft.UI.Dispatching.DispatcherQueue q, int ms, Action run)
    {
        var t = q.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(ms);
        t.IsRepeating = false;
        t.Tick += (_, _) => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; run(); };
        t.Start();
        return new DispatcherQueueTimerLike(t);
    }
    public void Stop() => _t.Stop();
}
