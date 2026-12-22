using System;
using System.Text.Json.Nodes;
using Mantle.App.Native;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Launcher;
using Mantle.App.Surfaces.Osd;
using Mantle.Core.Features.Settings;
using Mantle.Core.Look;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue;

namespace Mantle.App.Surfaces.SettingsIsland;

/// <summary>
/// Round 3a, App half: Mantle Settings (Win+I, SETM-001) as ONE big centred island, from the Product Designer's native
/// spec apps-r3/native/SETTINGS.md (proto/designs b1854f3). Not a window of the user's: not on the bar's window list, not in
/// Alt+Tab (a tool window), parked between opens. The surface is only a listener until the first open (no window made at
/// start, so a session that never opens it never pays for one); after that the window is kept, hidden.
/// <list type="bullet">
/// <item>Opens from SettingsFeature (host thread) through <see cref="Ask"/>: Win+I, the top bar's Mantle menu (it runs
/// Win+I), the tray, the desktop menu, the launcher row and any "switch it in Settings" link (nav.row = the feature, focused
/// and scrolled into view).</item>
/// <item>Closes on Esc (field empty), Win+I again (<see cref="Close"/>), a click outside, Close, the switch going off or a
/// game starting; focus goes back to the window that had it. A close it made itself is told to the feature
/// (settings.closed), so the next Win+I opens it.</item>
/// <item>560 wide, its height the content's (320 .. the work area less 96), radius 20, the Levitate layers and the float
/// shadow; centred on the work area of the monitor under the pointer.</item>
/// </list>
/// What it draws comes from Mantle.Core SettingsPage (pure, tested); the rows are in SettingsSurface.List.cs.
/// In --test it follows TestQuiet: never activated; quiet, alpha 0 and click-through.
/// </summary>
[Mantle.App.Shell.Surface("settings", AtStart = true)]
internal sealed partial class SettingsSurface : Mantle.App.Shell.ISurface
{
    public const double WidthDip = 560, Radius = 20, HeaderDip = 56, FieldDip = 36, MarginDip = 48, MinDip = 320;
    static readonly Thickness Room = new(44, 12, 44, 88);   // the shadow's room round the island (the launcher's)

    // ---- the feature's road (host thread) ----

    static volatile SettingsSurface? _live;

    /// <summary>SettingsFeature's Show (host thread): the island opens at <paramref name="nav"/> on its UI thread. Null =
    /// asked (a failure there is logged and told back as settings.closed), else why not.</summary>
    public static string? Ask(JsonObject nav)
    {
        var s = _live;
        if (s == null) return "the Settings island is not set up yet (Mantle is still starting)";
        var copy = (JsonObject)nav.DeepClone();
        return s._ctx.Dispatcher.TryEnqueue(() => s.Open(copy)) ? null : "the UI thread is gone (Mantle is closing)";
    }

    /// SettingsFeature's Hide (host thread): the island closes on its UI thread. Null = asked, else why not.
    public static string? Close(string why)
    {
        var s = _live;
        if (s == null) return "the Settings island is not set up";
        return s._ctx.Dispatcher.TryEnqueue(() => s.HideNow(why, told: true)) ? null : "the UI thread is gone (Mantle is closing)";
    }

    /// <summary>SettingsFeature's PickFolder (host thread): Windows' folder dialog over the island. The island stays open under
    /// it (the dialog takes the focus, which would otherwise close it) and gets the focus back after.</summary>
    public static async System.Threading.Tasks.Task<SettingsFeature.FolderPick> Pick(string title, string? start)
    {
        var s = _live;
        if (s == null || !s._shown) return new(null, SettingsFeature.NotOpen);
        if (s._picking) return new(null, "one is open already");
        s._picking = true;
        try { return await FolderDialog.Pick(s._hwnd, title, start).ConfigureAwait(false); }
        finally
        {
            // the dialog gives the focus back to the island before this runs, so _picking goes last, on the UI thread
            if (!s._ctx.Dispatcher.TryEnqueue(() => { s._picking = false; if (s._shown && !s._ctx.Test) Win32.SetForegroundWindow(s._hwnd); })) s._picking = false;
        }
    }

    // ---- state ----

    volatile bool _picking;                                                // the folder dialog is open
    Mantle.App.Shell.ISurfaceContext _ctx = null!;
    IDisposable? _themeSub, _changedSub;
    Window? _win;
    IntPtr _hwnd, _back;
    Grid _root = null!, _panelGrid = null!, _fieldRow = null!;
    Border _panel = null!, _field = null!;
    Image _shadow = null!;
    TextBlock _title = null!, _fieldIcon = null!;
    Button _close = null!, _clear = null!;
    TextBox _q = null!;
    LevitatePanel? _lev;
    bool _dark, _shown, _activated, _clearHidden;
    double _paneH = MinDip;
    int _seq;
    string _shadowKey = "";
    readonly System.Collections.Generic.Dictionary<string, SolidColorBrush> _qBrushes = new();
    OwnedInk _ink = null!;   // the island's own brushes, repainted in place on a theme change (Shell/Levitate/OwnedInk.cs)

    public bool Shown => _shown;

    Brush Lv(string key) => IslandsInk.Token(_dark, key, _ctx.Log.Line);

    public void Create(Mantle.App.Shell.ISurfaceContext ctx)
    {
        _ctx = ctx;
        _themeSub = ctx.On<ThemePayload>("theme", t =>
        {
            bool d = t.View.Theme == "dark";
            if (d == _dark && _win != null) return;
            _dark = d;
            if (_win != null) ApplyTheme();
        });
        // a switch from anywhere (the tray, a card, a game) redraws the open list, once per burst (SettingsFeature: 120 ms)
        _changedSub = ctx.On<System.Text.Json.JsonElement>(SettingsFeature.ChangedEvent, e => { if (_shown) _ = Load(keepFocus: true); });
        _live = this;
        ctx.Log.Line("listening for Win+I and Settings links; no window until the first open");
    }

    // ---- the window and its tree, made at the first open ----

    void Make()
    {
        Build();
        _win = new Window { Title = "Mantle Settings", Content = _root };
        var p = OverlappedPresenter.Create();
        p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = false; p.IsAlwaysOnTop = true;
        p.SetBorderAndTitleBar(false, false);
        _win.AppWindow.SetPresenter(p);
        _win.AppWindow.IsShownInSwitchers = false;                         // not in Alt+Tab
        _win.SystemBackdrop = new TransparentBackdrop();
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_win);
        int none = Win32.DWMWA_COLOR_NONE; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref none, 4);
        int round = Win32.DWMWCP_DONOTROUND; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
        WindowKinds.Frameless(_hwnd);
        WindowKinds.StripFrame(_hwnd);
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_TOOLWINDOW;   // not on the bar's list
        if (_ctx.Test) ex |= Win32.WS_EX_NOACTIVATE;                       // TestQuiet: never activated
        if (Mantle.App.Host.Quiet) ex |= Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        if (Mantle.App.Host.Quiet) Win32.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32.LWA_ALPHA);
        TransparentBackdrop.MakeSeeThrough(_hwnd);
        _win.Activated += (_, e) =>
        {
            // focus lost to another window = a click outside (live only; a --test island is never active)
            if (e.WindowActivationState == WindowActivationState.Deactivated && _shown && !_ctx.Test && !_picking) HideNow("a click outside", told: false);
        };
        ApplyTheme();
        _ctx.Log.Line("made the island's window (" + (!_ctx.Test ? "live" : Mantle.App.Host.Quiet ? "test: never activated, alpha 0, click-through" : "test, visible: never activated") + ")");
    }

    void Build()
    {
        _ink = new OwnedInk(_dark, _ctx.Log.Line);   // every kept brush is made here, before the window has its content
        // the header: the title at left 16, Close (32) at right 12
        _title = new TextBlock
        {
            Text = SettingsModel.Title, FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 0, 0), FontFamily = Font("LvFontDisplay"), Foreground = _ink.Of("LvBarInk"),
        };
        AutomationProperties.SetAutomationId(_title, "settings.title");
        _close = IconButton("", 32, 16, "Close");
        _close.HorizontalAlignment = HorizontalAlignment.Right; _close.Margin = new Thickness(0, 0, 12, 0);
        _close.TabIndex = 2;
        _close.Click += (_, _) => HideNow("Close", told: false);
        _ink.Dress(_close, "", "LvBarInk2", keep: true);
        AutomationProperties.SetAutomationId(_close, "settings.close");
        var header = new Grid { Height = HeaderDip };
        header.Children.Add(_title);
        header.Children.Add(_close);

        // the find field: 36 tall, full width less 24, radius 8, fill-2; the search icon at left 12, the clear button at right
        _q = new TextBox
        {
            VerticalAlignment = VerticalAlignment.Center, FontSize = 13, BorderThickness = new Thickness(0), Padding = new Thickness(0),
            MinHeight = 0, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false, PlaceholderText = SettingsPage.FindPlaceholder,
            TabIndex = 0, Foreground = _ink.Of("LvBarInk"),
        };
        foreach (var k in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBackgroundDisabled",
                     "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused", "TextControlBorderBrushDisabled",
                     "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused",
                     "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused" })
        {
            var b = new SolidColorBrush(default);
            _qBrushes[k] = b;
            _q.Resources[k] = b;
        }
        try { _q.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0); }
        catch (Exception e) { _ctx.Log.Line("the find field's focus border could not be turned off (" + e.Message + ")"); }
        AutomationProperties.SetAutomationId(_q, "settings.find");
        AutomationProperties.SetName(_q, SettingsPage.FindPlaceholder);
        _q.Loaded += (_, _) => HideTemplateClear();
        _q.TextChanging += (_, e) => { if (e.IsContentChanging) { _clear.Visibility = _q.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; Render(); } };
        _q.PreviewKeyDown += OnFieldKey;
        _fieldIcon = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 16, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Foreground = _ink.Of("LvBarInk2") };
        _clear = IconButton("", 28, 12, "Clear");
        _clear.Visibility = Visibility.Collapsed;
        _clear.IsTabStop = false;
        _clear.Click += (_, _) => { _q.Text = ""; _q.Focus(FocusState.Programmatic); };
        _ink.Dress(_clear, "", "LvBarInk2", keep: true);
        AutomationProperties.SetAutomationId(_clear, "settings.find.clear");
        _fieldRow = new Grid { ColumnSpacing = 8, Padding = new Thickness(12, 0, 4, 0) };
        _fieldRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _fieldRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _fieldRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_q, 1); Grid.SetColumn(_clear, 2);
        _fieldRow.Children.Add(_fieldIcon); _fieldRow.Children.Add(_q); _fieldRow.Children.Add(_clear);
        _field = new Border { Height = FieldDip, Margin = new Thickness(12, 0, 12, 0), CornerRadius = new CornerRadius(8), Child = _fieldRow, Background = _ink.Of("LvBarFillOn") };
        Grid.SetRow(_field, 1);

        BuildList();                                                       // SettingsSurface.List.cs: _scroll, row 2
        Grid.SetRow(_scroll, 2);

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.Children.Add(header); body.Children.Add(_field); body.Children.Add(_scroll);

        // the island: the Levitate layers (picture, dim, film, separation, sheen), then the content
        var r = new CornerRadius(Radius);
        _lev = new LevitatePanel("settings", r);
        _panelGrid = new LauncherGrid(AutomationControlType.Window) { CornerRadius = r, Background = new SolidColorBrush(default) };   // clear but hit-testable
        foreach (var l in _lev.Layers) _panelGrid.Children.Add(l);
        _panelGrid.Children.Add(body);
        _panelGrid.PointerEntered += (_, _) => _lev?.Hover(true);
        _panelGrid.PointerExited += (_, _) => _lev?.Hover(false);
        AutomationProperties.SetAutomationId(_panelGrid, "settings.island");
        AutomationProperties.SetName(_panelGrid, SettingsModel.Title);
        _panel = new Border
        {
            Width = WidthDip, Height = _paneH, CornerRadius = r, Child = _panelGrid, Margin = new Thickness(Room.Left, Room.Top, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        };
        _shadow = new Image { Stretch = Stretch.Fill, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        _root = new Grid { Background = new SolidColorBrush(default) };   // the shadow's room takes a press: an outside click
        _root.Children.Add(_shadow);
        _root.Children.Add(_panel);
        _root.PointerPressed += (_, e) =>
        {
            if (!_shown) return;
            var at = e.GetCurrentPoint(_panel).Position;
            if (at.X >= 0 && at.Y >= 0 && at.X < _panel.ActualWidth && at.Y < _panel.ActualHeight) return;
            e.Handled = true;
            HideNow("a click outside the island", told: false);
        };
        _root.KeyDown += OnRootKey;
    }

    /// A round toolbar button with one Segoe Fluent Icons glyph (Close, Clear).
    Button IconButton(string glyph, double size, double icon, string name)
    {
        var b = new Button
        {
            Width = size, Height = size, Padding = new Thickness(0), CornerRadius = new CornerRadius(size / 2), BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = icon, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        AutomationProperties.SetName(b, name);
        ToolTipService.SetToolTip(b, name);
        return b;
    }

    static FontFamily Font(string key) =>
        Application.Current.Resources.TryGetValue(key, out var v) && v is FontFamily f ? f : new FontFamily("Segoe UI Variable Display, Segoe UI");

    /// The TextBox template's own clear (x) button: the field draws its own.
    void HideTemplateClear()
    {
        if (_clearHidden) return;
        if (Named(_q, "DeleteButton", 0) is FrameworkElement b)
        {
            b.Width = 0; b.MinWidth = 0; b.Margin = new Thickness(0); b.Opacity = 0; b.IsHitTestVisible = false; b.IsTabStop = false;
            _clearHidden = true;
        }
        else _ctx.Log.Line("the find field's own clear button was not found in its template, so two may show while you type");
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

    // ---- theme: every ink and fill is the theme dictionary's LvBar* (no literal colours) ----

    /// <summary>The theme in effect. The island's own brushes (the title, the field, Close and Clear: made once in Build,
    /// written into Close's and Clear's Resources once there) take its colours IN PLACE (OwnedInk.Theme); no Resources key
    /// is written after the window has its content (the r3-all task manager's COMException 0x800F0902 came from that).
    /// The rows are made again in the theme. --test says the colours the title and Close draw with now.</summary>
    void ApplyTheme()
    {
        _root.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        _lev?.Theme(_dark);
        _ink.Theme(_dark);
        foreach (var (k, b) in _qBrushes)
            b.Color = k.Contains("Placeholder") ? IslandsInk.Color(_dark, "LvBarInk2", _ctx.Log.Line)
                : k.Contains("Foreground") ? IslandsInk.Color(_dark, "LvBarInk", _ctx.Log.Line) : default;
        _q.SelectionHighlightColor = IslandsInk.AccentBrush(_dark, _ctx.Log.Line);
        ListTheme();                                                       // the rows are made again in this theme
        if (_shown) Render();
        if (_ctx.Test)
            _ctx.Log.Line("theme " + (_dark ? "dark" : "light") + ": title ink " + Ink(_title.Foreground) + ", Close ink "
                + Ink(_close.Resources.TryGetValue("ButtonForeground", out var cf) ? cf : null) + " (" + _ink.Count + " brushes repainted in place)");
    }

    /// "#AARRGGBB" of a solid brush, else what it is (a --test line).
    static string Ink(object? b) => b is SolidColorBrush s ? OwnedInk.Hex(s.Color) : b == null ? "(none)" : b.GetType().Name;

    // ---- open, place, close ----

    /// <summary>Open (or front) at <paramref name="nav"/>: the row a link asked for is focused and scrolled into view, a
    /// query goes into the field; else the field has the focus (Win+I).</summary>
    void Open(JsonObject nav)
    {
        bool making = _win == null;
        try
        {
            if (making) { Make(); making = false; }
            string? row = nav["row"]?.GetValue<string>();
            string query = nav["query"]?.GetValue<string>() ?? "";
            _wantRow = row;
            if (!_shown)
            {
                IntPtr fg = Win32.GetForegroundWindow();
                _back = fg != _hwnd ? fg : IntPtr.Zero;
                _q.Text = query;
                Place();
                if (_ctx.Test) _win!.AppWindow.Show(false);                // TestQuiet: never activated
                else if (!_activated) _win!.Activate();
                else { Win32.ShowWindow(_hwnd, Win32.SW_SHOW); Win32.SetForegroundWindow(_hwnd); }
                _activated = true;
                WindowKinds.StripFrame(_hwnd);
                _shown = true;
                ++_seq;
                LevitateMotion.Play(_root, Motion.LiftIn, null, 0.5, 0.5);     // LiftIn about the centre; reduced motion: Motion.Reduce
                _ctx.Log.Line("shown" + (row != null ? " at the row " + row : ""));
            }
            else if (query.Length > 0) _q.Text = query;
            if (row == null && !_ctx.Test) _q.Focus(FocusState.Programmatic);
            _ = Load(keepFocus: false);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            _ctx.Log.Line($"did not open ({e.GetType().Name}: {e.Message})");
            if (making) LetGo();                                           // a window that failed while it was made is never reused
            _shown = false;
            _ = _ctx.CallAsync("settings.closed");
        }
    }

    Win32.RECT _work, _whole;
    double _scale = 1, _maxH = 10000;
    bool _placed;

    /// The monitor under the pointer at this open (its work area and its whole rect), then the island on it.
    void Place()
    {
        _scale = Math.Max(1, Win32.GetDpiForWindow(_hwnd)) / 96.0;
        FrameNative.GetCursorPos(out var pt);
        IntPtr mon = Win32.MonitorFromPoint(pt, 2 /* NEAREST */);
        var mi = new Win32.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Win32.MONITORINFO>() };
        if (mon != IntPtr.Zero && Win32.GetMonitorInfoW(mon, ref mi)) { _work = mi.rcWork; _whole = mi.rcMonitor; }
        else
        {
            var a = DisplayArea.Primary;
            if (a == null || a.WorkArea.Width <= 0) { _ctx.Log.Line("no monitor reports a size; opening where it was"); return; }
            _work = new Win32.RECT { Left = a.WorkArea.X, Top = a.WorkArea.Y, Right = a.WorkArea.X + a.WorkArea.Width, Bottom = a.WorkArea.Y + a.WorkArea.Height };
            _whole = new Win32.RECT { Left = a.OuterBounds.X, Top = a.OuterBounds.Y, Right = a.OuterBounds.X + a.OuterBounds.Width, Bottom = a.OuterBounds.Y + a.OuterBounds.Height };
            _ctx.Log.Line("the pointer's monitor could not be read; the primary display's work area is used");
        }
        _placed = true;
        Lay();
    }

    /// <summary>The island centred on the work area picked at this open: its height the content's, at least 320 and at most
    /// the work area less 96 (48 above and below); the window round it is the shadow's room. Again when the list's height
    /// is known (the first answer), never per keystroke.</summary>
    void Lay()
    {
        if (!_placed) return;
        double s = _scale;
        _maxH = (_work.Bottom - _work.Top) / s - 2 * MarginDip;
        _paneH = Math.Max(MinDip, Math.Min(ContentHeight(), _maxH));
        _panel.Height = _paneH;
        int pw = (int)Math.Round(WidthDip * s), ph = (int)Math.Round(_paneH * s);
        int w = (int)Math.Round((WidthDip + Room.Left + Room.Right) * s), h = (int)Math.Round((_paneH + Room.Top + Room.Bottom) * s);
        int x = _work.Left + (_work.Right - _work.Left - pw) / 2 - (int)Math.Round(Room.Left * s);
        int y = _work.Top + (_work.Bottom - _work.Top - ph) / 2 - (int)Math.Round(Room.Top * s);
        Win32.SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
        Shadow(w, h, s);
        _lev?.Place((_whole.Right - _whole.Left) / s, (_whole.Bottom - _whole.Top) / s,
            (x - _whole.Left) / s + Room.Left, (y - _whole.Top) / s + Room.Top, WidthDip, _paneH, _dark);
    }

    /// The island's height for what it shows now: the header, the field and the list (or its state line), the bottom inset.
    double ContentHeight() => HeaderDip + FieldDip + ListTopDip + ListHeight() + 12;

    /// The float shadow round the island (LevitateShadow.Float), one bitmap per window size and scale, made off the UI thread.
    void Shadow(int wp, int hp, double s)
    {
        if (wp <= 0 || hp <= 0) return;
        string key = FormattableString.Invariant($"{wp}x{hp}@{s}:{_paneH}");
        if (key == _shadowKey) return;
        _shadowKey = key;
        var boxes = new[] { new CssShadow.Box(Room.Left, Room.Top, WidthDip, _paneH, Radius) };
        var dq = DispatcherQueue.GetForCurrentThread();
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            var px = new byte[Math.Max(1, wp) * Math.Max(1, hp) * 4];
            CssShadow.Into(px, wp, hp, s, boxes, LevitateShadow.Float);
            dq?.PostUi("the settings shadow", () =>
            {
                if (key != _shadowKey) return;
                _shadow.Source = CssShadow.FromPixels(px, wp, hp);
                _shadow.Width = wp / s; _shadow.Height = hp / s;
            });
        });
    }

    /// surface.show settings: through the feature, so it stays the one that knows the island is up (Win+I then closes it).
    public void Show(string why) => _ = _ctx.CallAsync("settings.open", new JsonObject { ["via"] = why });

    public void Hide(string why) => HideNow(why, told: false);

    /// <summary>The island goes: SinkOut, then the window hides; focus goes back to the window that had it. <paramref name="told"/>:
    /// the feature asked (Win+I, a rest, the switch), so it is not told back.</summary>
    void HideNow(string why, bool told)
    {
        if (!_shown) return;
        _shown = false;
        int seq = ++_seq;
        _refusedTimer?.Stop();
        _loadingTimer?.Stop();
        _ctx.Log.Line("hidden (" + why + ")");
        if (!told) _ = _ctx.CallAsync("settings.closed");
        bool ours = Win32.GetForegroundWindow() == _hwnd;
        LevitateMotion.Play(_root, Motion.SinkOut, () =>
        {
            if (seq != _seq || _shown) return;                             // opened again meanwhile
            _win?.AppWindow.Hide();
            _lev?.Down();
        }, 0.5, 0.5);
        if (ours && _back != IntPtr.Zero && !_ctx.Test) Win32.SetForegroundWindow(_back);   // focus goes back where it was
        _back = IntPtr.Zero;
    }

    /// A window that failed while it was made: closed, its layers released, its handles cleared, so the next open makes a
    /// new one instead of showing a half-made one.
    void LetGo()
    {
        var w = _win;
        _win = null; _hwnd = IntPtr.Zero; _activated = false; _placed = false; _shadowKey = ""; _clearHidden = false;
        _lev?.Release(); _lev = null;
        try { w?.Close(); } catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        _ctx.Log.Line("let the half-made window go; the next open makes a new one");
    }

    public void Destroy(string why)
    {
        if (ReferenceEquals(_live, this)) _live = null;
        _shown = false;
        _refusedTimer?.Stop(); _loadingTimer?.Stop();
        _themeSub?.Dispose(); _changedSub?.Dispose();
        _lev?.Release();
        try { _win?.Close(); } catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        _win = null;
        _ctx?.Log.Line("destroyed (" + why + ")");
    }

    // ---- keys: the field, then the whole island ----

    void OnFieldKey(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Down: if (FocusRow(0)) e.Handled = true; break;   // Down from the field enters the list
            case VirtualKey.Escape: Esc(); e.Handled = true; break;
        }
    }

    void OnRootKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape) { Esc(); e.Handled = true; }
    }

    /// Esc clears the field if it has text, else closes.
    void Esc()
    {
        if (_q.Text.Length > 0) { _q.Text = ""; _q.Focus(FocusState.Programmatic); return; }
        HideNow("Esc", told: false);
    }
}
