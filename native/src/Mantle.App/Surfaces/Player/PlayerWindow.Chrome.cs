using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.App.Surfaces.TaskManagerWindow;
using Mantle.Core.Features.Player;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;

namespace Mantle.App.Surfaces.Player;

/// <summary>The window's ground: title bar, rail, the parts that lie over the rest (menu, message, dialog, drop), and how it is laid out in each of its shapes.</summary>
internal sealed partial class PlayerWindow
{
    const double TitleH = 40, BarH = 84, RailW = 212, RailSmall = 64, MiniBarH = 64;

    Grid _root = null!, _body = null!, _over = null!, _title = null!, _rail = null!;
    LauncherGrid _panelGrid = null!;
    Border _panel = null!, _main = null!;
    TextBlock _titleT = null!;
    TaskButton _miniB = null!, _maxB = null!, _backB = null!;
    TextBlock _maxG = null!;
    Border _searchBox = null!;
    TextBox _search = null!;
    readonly Dictionary<PlayerView, (TaskButton B, TextBlock T, TextBlock N, Border Mark)> _nav = new();
    bool _up, _narrow, _tight;

    static FrameworkElement Icon(TaskUi ui, string name, double size = 16, string ink = "LvBarInk")
    {
        var e = PlayerIcons.Make(ui, name, size, ink);
        e.HorizontalAlignment = HorizontalAlignment.Center; e.VerticalAlignment = VerticalAlignment.Center; e.IsHitTestVisible = false;
        return e;
    }

    static TaskButton IconButton(TaskUi ui, string icon, string name, string id, Action act, double size = 32, double at = 16)
    {
        var b = new TaskButton(ui) { Width = size, Height = size, Act = act, VerticalAlignment = VerticalAlignment.Center };
        b.Plate.Child = Icon(ui, icon, at);
        return TaskUi.Named(b, name, id, name);
    }

    /// The name and tooltip of a button, written only when they changed.
    static void Say(FrameworkElement b, string words)
    {
        if (AutomationProperties.GetName(b) == words) return;
        AutomationProperties.SetName(b, words);
        ToolTipService.SetToolTip(b, words);
    }
    static void Put(TextBlock t, string? words) { words ??= ""; if (t.Text != words) t.Text = words; }
    static void Vis(UIElement e, bool on) { var v = on ? Visibility.Visible : Visibility.Collapsed; if (e.Visibility != v) e.Visibility = v; }
    static ColumnDefinition Star(double n, double min = 0) => new() { Width = new GridLength(n, GridUnitType.Star), MinWidth = min };
    static ColumnDefinition Wide(double n) => new() { Width = new GridLength(n) };
    static ColumnDefinition AutoCol() => new() { Width = GridLength.Auto };
    static RowDefinition Tall(double n) => new() { Height = new GridLength(n) };
    static RowDefinition StarRow() => new() { Height = new GridLength(1, GridUnitType.Star) };
    static RowDefinition AutoRow() => new() { Height = GridLength.Auto };

    /// Something the window itself has to say, on the model's own strip.
    void Say(string why)
    {
        Log("a message of the window's own was shown");
        _own = why;
        DrawToast();
        Again(ref _ownT, 6000, () => { _own = null; DrawToast(); });
    }
    /// Behind everything while another window has the keyboard: a plain ground instead of the wallpaper.
    Border _idle = null!;
    string? _own;
    DispatcherQueueTimer? _ownT;

    void Build()
    {
        var r = new CornerRadius(8);
        _lev = new LevitatePanel("player", r);
        _panelGrid = new LauncherGrid(AutomationControlType.Window) { CornerRadius = r, Background = _ui.B("") };
        TaskUi.Named(_panelGrid, PlayerModel.Name, "player.window");
        foreach (var l in _lev.Layers) _panelGrid.Children.Add(l);
        _idle = new Border { Background = _ui.B("LgGround"), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _panelGrid.Children.Add(_idle);
        _body = new Grid();
        _body.RowDefinitions.Add(Tall(TitleH)); _body.RowDefinitions.Add(StarRow()); _body.RowDefinitions.Add(Tall(BarH));
        _body.ColumnDefinitions.Add(Wide(RailW)); _body.ColumnDefinitions.Add(Star(1));
        _main = new Border { CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 12, 0), Background = _ui.B("LvBarFillHover") };
        _body.Children.Add(TaskUi.At(_main, 1, 1));
        BuildTitle(); BuildRail(); BuildViews(); BuildBar();
        _panelGrid.Children.Add(_body);
        _over = new Grid();
        _panelGrid.Children.Add(_over);
        BuildOver();
        _panel = new Border { CornerRadius = r, Child = _panelGrid };
        _root = new Grid { Children = { _panel }, RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light, AllowDrop = true };
        _root.PreviewKeyDown += OnKey;
        _root.PointerMoved += OnStir;
        _root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => { MouseDown(); _m.Stirred(); }), true);
        _root.DragEnter += OnDrag; _root.DragOver += OnDrag;
        _root.DragLeave += (_, _) => _m.DragLeave();
        _root.Drop += OnDrop;
        _up = true;
    }

    Windows.Foundation.Point _lastAt;
    void OnStir(object s, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(null).Position;
        if (Math.Abs(p.X - _lastAt.X) < 1 && Math.Abs(p.Y - _lastAt.Y) < 1) return;   // Windows says "moved" when only the picture under it did
        _lastAt = p;
        _m.Stirred();
    }

    // ---- title bar and rail ----

    void BuildTitle()
    {
        _title = new Grid { ColumnSpacing = 8 };
        foreach (var c in new[] { AutoCol(), AutoCol(), AutoCol(), Star(1), AutoCol() }) _title.ColumnDefinitions.Add(c);
        var i = Icon(_ui, "music", 16, "LvBarInk2"); i.Margin = new Thickness(14, 0, 0, 0);
        _title.Children.Add(TaskUi.At(i, 0));
        _titleT = _ui.T("", 12, "LvBarInk2"); _titleT.VerticalAlignment = VerticalAlignment.Center; _titleT.TextTrimming = TextTrimming.CharacterEllipsis; _titleT.TextWrapping = TextWrapping.NoWrap;
        AutomationProperties.SetAutomationId(_titleT, "player.title");
        _title.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Auto);
        _title.Children.Add(TaskUi.At(_titleT, 0, 1));
        if (_m.Test)
        {
            var chip = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 2), Background = _ui.B("LvBarFillStrong"), VerticalAlignment = VerticalAlignment.Center, Child = _ui.T("Test", 11, "LvBarInk2") };
            _title.Children.Add(TaskUi.At(TaskUi.Named(chip, "Test copy", "player.test"), 0, 2));
        }
        var caps = new StackPanel { Orientation = Orientation.Horizontal };
        TaskButton Cap(TextBlock? g, string? icon, string name, string id, Action act)
        {
            var b = new TaskButton(_ui, 0) { Width = 46, Height = TitleH, Act = act };
            b.Plate.Child = g != null ? g : Icon(_ui, icon!, 15);
            if (g != null) { g.HorizontalAlignment = HorizontalAlignment.Center; g.VerticalAlignment = VerticalAlignment.Center; }
            caps.Children.Add(TaskUi.Named(b, name, id, name));
            return b;
        }
        _miniB = Cap(null, "mini", "Mini player (Ctrl+M)", "player.mini", () => _m.SetMini(!_m.Mini));
        Cap(_ui.G(TaskUi.GlyphMin, 10), null, "Minimize", "player.minimize", () => _m.Minimize());
        _maxB = Cap(_maxG = _ui.G(TaskUi.GlyphMax, 10), null, "Maximize", "player.maximize", () => _m.ToggleMaximize());
        var x = Cap(_ui.G(TaskUi.GlyphClose, 10), null, "Close", "player.close", () => CloseSoon("closed"));
        x.Plate.CornerRadius = new CornerRadius(0, 8, 0, 0);
        _title.Children.Add(TaskUi.At(caps, 0, 4));
        Grid.SetColumnSpan(_title, 2);
        _body.Children.Add(_title);
    }

    void BuildRail()
    {
        _rail = new Grid { Padding = new Thickness(12, 4, 10, 12), RowSpacing = 2 };
        _rail.RowDefinitions.Add(AutoRow());
        _search = _ui.Bare("Search");
        TaskUi.Named(_search, "Search (Ctrl+F)", "player.search");
        _search.TextChanged += (_, _) => { if (_search.Text != _m.Query) _m.Search(_search.Text); };
        var sg = new Grid { ColumnSpacing = 8, Padding = new Thickness(10, 0, 10, 0) };
        sg.ColumnDefinitions.Add(AutoCol()); sg.ColumnDefinitions.Add(Star(1));
        var find = _ui.G(TaskUi.GlyphFind, 12, "LvBarInk3"); find.VerticalAlignment = VerticalAlignment.Center;
        sg.Children.Add(find); sg.Children.Add(TaskUi.At(_search, 0, 1));
        _searchBox = new Border { Height = 32, CornerRadius = new CornerRadius(6), Background = _ui.B("LvBarSunk"), Child = sg, Margin = new Thickness(0, 0, 0, 8) };
        _searchBox.PointerPressed += (_, e) => { _search.Focus(FocusState.Pointer); e.Handled = true; };
        _rail.Children.Add(_searchBox);
        int row = 1;
        foreach (var (v, icon) in new[] { (PlayerView.Now, "now"), (PlayerView.Songs, "music"), (PlayerView.Videos, "video"), (PlayerView.Playlists, "list"), (PlayerView.Queue, "queue") })
        {
            _rail.RowDefinitions.Add(AutoRow());
            Nav(v, icon, row++);
        }
        _rail.RowDefinitions.Add(StarRow());
        _rail.RowDefinitions.Add(AutoRow());
        _openB = Line("open", "Open files", "Open files (Ctrl+O)", "player.open", PickFiles, out _openT, out _, out _);
        _rail.Children.Add(TaskUi.At(_openB, row + 1));
        _body.Children.Add(TaskUi.At(_rail, 1));
    }
    TaskButton _openB = null!;
    TextBlock _openT = null!;

    TaskButton Line(string icon, string words, string name, string id, Action act, out TextBlock t, out TextBlock n, out Border mark)
    {
        var b = new TaskButton(_ui) { Height = 34, Act = act };
        var g = new Grid { ColumnSpacing = 10, Padding = new Thickness(10, 0, 10, 0) };
        g.ColumnDefinitions.Add(Wide(16)); g.ColumnDefinitions.Add(Star(1)); g.ColumnDefinitions.Add(AutoCol());
        g.Children.Add(Icon(_ui, icon));
        t = _ui.T(words); t.VerticalAlignment = VerticalAlignment.Center;
        n = _ui.T("", 11, "LvBarInk3"); n.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(TaskUi.At(t, 0, 1)); g.Children.Add(TaskUi.At(n, 0, 2));
        mark = new Border { Width = 3, Height = 16, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Background = _ui.B(OwnedInk.AccentKey), Visibility = Visibility.Collapsed };
        b.Plate.Child = new Grid { Children = { g, mark } };
        return TaskUi.Named(b, name, id, name);
    }

    void Nav(PlayerView v, string icon, int row)
    {
        string id = "player.nav." + v.ToString().ToLowerInvariant();
        var b = Line(icon, PlayerModel.ViewName(v), PlayerModel.ViewName(v), id, () => { _m.Go(v); }, out var t, out var n, out var mark);
        b.Checked = false;
        _nav[v] = (b, t, n, mark);
        _rail.Children.Add(TaskUi.At(b, row));
    }

    void DrawNav()
    {
        foreach (var (v, x) in _nav)
        {
            bool on = _m.View == v;
            x.B.Checked = on; Vis(x.Mark, on);
        }
        Put(_nav[PlayerView.Queue].N, _m.Items.Count > 0 ? _m.Items.Count.ToString() : "");
        Put(_nav[PlayerView.Playlists].N, _m.Playlists.Count > 0 ? _m.Playlists.Count.ToString() : "");
    }

    // ---- what the model says changed ----

    void Render(PlayerPart p)
    {
        if (!_up || Closing || p == 0) return;
        if ((p & (PlayerPart.Session | PlayerPart.Now | PlayerPart.Transport | PlayerPart.Position)) != 0) _session?.Render();
        // the window itself stays "Mantle Player": Alt+Tab and the bar know it by its exact title (what plays is said in the bar at its top)
        if (_minimized) { _owed |= p; return; }
        if ((p & (PlayerPart.Window | PlayerPart.Now | PlayerPart.View)) != 0) Layout();
        if ((p & (PlayerPart.Now | PlayerPart.Window)) != 0) Put(_titleT, _m.WindowTitle);
        if ((p & (PlayerPart.View | PlayerPart.Queue | PlayerPart.Playlists)) != 0) DrawNav();
        DrawViews(p);
        DrawBar(p);
        if ((p & (PlayerPart.Subtitle | PlayerPart.Transport | PlayerPart.Now)) != 0) { DrawSubtitle(); SubtitleClock(); }
        if ((p & PlayerPart.Notice) != 0) DrawNotice();
        if ((p & PlayerPart.Toast) != 0) DrawToast();
        if ((p & PlayerPart.Menu) != 0) DrawMenu();
        if ((p & PlayerPart.Dialog) != 0) DrawDialog();
        if ((p & PlayerPart.Drop) != 0) DrawDrop();
    }

    bool IsVideo => _m.NowShown is { Video: true };
    bool OnPicture => _m.Full || _m.Mini && IsVideo;

    /// Each shape of the window from the model's facts and the room there is; the same shape twice writes nothing.
    string _shape = "";
    void Layout()
    {
        if (!_up) return;
        double w = _root.ActualWidth;
        _narrow = w > 0 && w < PlayerWindowRules.RailCollapses; _tight = w > 0 && w < 560;
        string shape = $"{_m.Full} {_m.Mini} {IsVideo} {_narrow} {_tight} {_m.Maximized} {_m.ControlsHidden} {_m.View == PlayerView.Now}";
        if (shape != _shape)
        {
            _shape = shape;
            bool full = _m.Full, mini = _m.Mini, plain = !full && !mini, over = OnPicture;
            Vis(_title, plain); Vis(_rail, plain);
            Vis(_main, !mini || IsVideo);
            _body.RowDefinitions[0].Height = new GridLength(plain ? TitleH : 0);
            _body.RowDefinitions[1].Height = mini && !IsVideo ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            _body.RowDefinitions[2].Height = over ? new GridLength(0) : mini ? new GridLength(1, GridUnitType.Star) : new GridLength(BarH);
            _body.ColumnDefinitions[0].Width = new GridLength(!plain ? 0 : _narrow ? RailSmall : RailW);
            _main.Margin = plain ? new Thickness(0, 0, 12, 0) : new Thickness(0);
            _main.CornerRadius = new CornerRadius(plain ? 12 : full ? 0 : 8);
            Vis(_searchBox, !_narrow);
            Vis(_openT, !_narrow);
            foreach (var (v, n) in _nav)
            {
                Vis(n.T, !_narrow); Vis(n.N, !_narrow);
                // The name as a tooltip only where the line does not show it: over the open list it said the same word twice
                // and lay on the line above, where it took the next click.
                ToolTipService.SetPlacement(n.B, Microsoft.UI.Xaml.Controls.Primitives.PlacementMode.Right);
                ToolTipService.SetToolTip(n.B, _narrow ? PlayerModel.ViewName(v) : null);
            }
            var r = new CornerRadius(full ? 0 : 8);
            _panel.CornerRadius = r; _panelGrid.CornerRadius = r; _lev?.Radius(r);
            Vis(_backB, mini);
            Say(_maxB, _m.MaximizeTitle); Put(_maxG, _m.Maximized ? TaskUi.GlyphBack : TaskUi.GlyphMax);
            Say(_miniB, _m.MiniTitle);
            LayBar(over);
            LayNotice();
            RoomChanged();
            Inks();
            Cursor(!(full && _m.ControlsHidden));
            if (_win != null) LevPlace();
        }
        double room = Math.Max(40, w - 4 * 46 - (_m.Test ? 110 : 60));
        if (w > 0 && _titleT.MaxWidth != room) _titleT.MaxWidth = room;
        Drags();
    }

    /// The transport and the picture's ground have their own inks: white over a picture in both themes.
    void Inks()
    {
        _tui.Theme(_dark || OnPicture);
        _sui.Theme(_dark || IsVideo || _m.Full);
        var ground = _ui.B(IsVideo || _m.Full ? "PlStage" : "");
        if (!ReferenceEquals(_stage.Background, ground)) _stage.Background = ground;
        _playIcon = "";
        DrawPlay();
    }

    RectInt32[]? _drag;
    void Drags()
    {
        if (_win == null || _root.ActualWidth <= 0) return;
        double w = _root.ActualWidth, h = _root.ActualHeight, s = _root.XamlRoot?.RasterizationScale ?? _scale;
        RectInt32 R(double x, double y, double rw, double rh) => new((int)(x * s), (int)(y * s), (int)(Math.Max(0, rw) * s), (int)(Math.Max(0, rh) * s));
        var rects = _m.Full || _dim != null ? Array.Empty<RectInt32>()
            : !_m.Mini ? new[] { R(0, 0, w - 4 * 46, TitleH) }
            : IsVideo ? new[] { R(0, 0, w - 44, 44), R(0, 44, w, h - 44 - MiniBarH) }
            : new[] { R(0, 0, w - 44, 40) };
        _edges?.Cover();
        if (_drag != null && _drag.AsSpan().SequenceEqual(rects)) return;
        try { InputNonClientPointerSource.GetForWindowId(_win.AppWindow.Id).SetRegionRects(NonClientRegionKind.Caption, rects); _drag = rects; }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException) { Log($"the part it is dragged by: {e.GetType().Name} 0x{e.HResult:X8}"); }
    }

    // ---- over the rest: a card, the message, the notice, the dialog, the drop ----

    sealed record Card(LevitatePanel Lev, LauncherGrid Box);
    readonly List<Card> _cards = new();
    Card? _toast, _notice, _menu, _dialog;
    Border? _catch, _dim, _drop;
    Control? _menuFrom;
    UIElement? _dialogFrom;
    bool _menuByMouse, _dialogByMouse;

    void BuildOver()
    {
        _backB = IconButton(_tui, "expand", "Back to the full window (Esc)", "player.back", () => _m.SetMini(false), 32);
        _backB.HorizontalAlignment = HorizontalAlignment.Right; _backB.VerticalAlignment = VerticalAlignment.Top; _backB.Margin = new Thickness(6);
        _backB.Visibility = Visibility.Collapsed;
        _over.Children.Add(_backB);
    }

    Card NewCard(string name, string words, AutomationControlType type, UIElement inside, double radius = 8)
    {
        var r = new CornerRadius(radius);
        var lev = new LevitatePanel("player " + name, r);
        lev.Theme(_dark);
        var box = new LauncherGrid(type) { CornerRadius = r, TabFocusNavigation = KeyboardNavigationMode.Cycle };
        foreach (var l in lev.Layers) box.Children.Add(l);
        box.Children.Add(new Border { Background = _ui.B("LvBarFillHover"), CornerRadius = r, IsHitTestVisible = false });
        box.Children.Add(inside);
        box.Children.Add(new Border { BorderBrush = _ui.B("LvBarHair"), BorderThickness = new Thickness(1), CornerRadius = r, IsHitTestVisible = false });
        TaskUi.Named(box, words, "player." + name);
        box.PointerPressed += (_, e) => e.Handled = true;
        box.Tapped += (_, e) => e.Handled = true;
        var c = new Card(lev, box);
        box.SizeChanged += (_, _) => PlaceLev(lev, box);
        _cards.Add(c);
        _over.Children.Add(box);
        return c;
    }

    void Drop(ref Card? c, bool still = false)
    {
        if (c is not { } x) return;
        c = null;
        _cards.Remove(x);
        x.Box.IsHitTestVisible = false;
        void Gone() { _over.Children.Remove(x.Box); x.Lev.Release(); }
        if (still || Closing) Gone(); else LevitateMotion.PopOut(x.Box, Gone);
    }

    void CloseCards()
    {
        Drop(ref _menu, true); Drop(ref _toast, true); Drop(ref _notice, true); Drop(ref _dialog, true);
    }

    void DrawNotice()
    {
        Drop(ref _notice, true);
        if (_m.Notice is not { } words) return;
        var g = new Grid { ColumnSpacing = 10, Padding = new Thickness(14, 6, 6, 6) };
        g.ColumnDefinitions.Add(AutoCol()); g.ColumnDefinitions.Add(Star(1)); g.ColumnDefinitions.Add(AutoCol());
        g.Children.Add(Icon(_ui, "alert", 15, "LvBarInk2"));
        var t = _ui.T(words, 12.5, wrap: true); t.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAutomationId(t, "player.notice.words");
        g.Children.Add(TaskUi.At(t, 0, 1));
        g.Children.Add(TaskUi.At(IconButton(_ui, "x", "Dismiss", "player.notice.dismiss", _m.DismissNotice, 26, 12), 0, 2));
        _notice = NewCard("notice", words, AutomationControlType.Group, g, 18);
        _notice.Box.HorizontalAlignment = HorizontalAlignment.Center; _notice.Box.VerticalAlignment = VerticalAlignment.Top;
        _notice.Box.MaxWidth = 640;
        LayNotice();
        LevitateMotion.PopIn(_notice.Box);
        TaskUi.Live(t, words);
    }

    /// It stands under the title bar, or at the top of a picture that has none. The mini window has no room for it, and it goes with the full screen's controls.
    void LayNotice()
    {
        if (_notice?.Box is not { } box) return;
        box.Margin = new Thickness(20, _m.Full ? 14 : TitleH + 14, 20, 0);
        Vis(box, !_m.Mini && !(_m.Full && _m.ControlsHidden));
    }

    void DrawToast()
    {
        Drop(ref _toast);
        string? words = _m.Toast?.Text ?? _own;
        if (words == null) return;
        var warn = _m.Toast is null or { Warn: true };
        var g = new Grid { ColumnSpacing = 10, Padding = new Thickness(14, 8, 8, 8) };
        g.ColumnDefinitions.Add(AutoCol()); g.ColumnDefinitions.Add(Star(1)); g.ColumnDefinitions.Add(AutoCol());
        g.Children.Add(Icon(_ui, warn ? "alert" : "check", 15, "LvBarInk2"));
        var t = _ui.T(words, wrap: true); t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(0, 4, 6, 4);
        g.Children.Add(TaskUi.At(t, 0, 1));
        if (_m.Toast?.Action is { } act) g.Children.Add(TaskUi.At(_ui.Pill(act, "player.toast.action", _m.ToastAction), 0, 2));
        _toast = NewCard("toast", words, AutomationControlType.Group, g);
        _toast.Box.HorizontalAlignment = HorizontalAlignment.Center; _toast.Box.VerticalAlignment = VerticalAlignment.Bottom;
        _toast.Box.Margin = new Thickness(12, 0, 12, (_m.Mini ? MiniBarH : _m.Full ? BarH + 24 : BarH) + 14); _toast.Box.MaxWidth = 520;
        LevitateMotion.PopIn(_toast.Box);
        TaskUi.Live(t, words);
    }

    readonly List<TaskButton> _menuItems = new();
    void DrawMenu()
    {
        bool had = _menu != null;
        Drop(ref _menu, _m.Menu != null);
        _menuItems.Clear();
        if (_catch != null) { _over.Children.Remove(_catch); _catch = null; }
        if (_m.Menu is not { } menu)
        {
            if (had && !Closing) GiveBack(_menuFrom, _menuByMouse);
            _menuFrom = null;
            return;
        }
        var from = menu.Kind switch { PlayerMenuKind.Speed => _speedB, PlayerMenuKind.Subtitles => _ccB, _ => _soundB };
        _menuFrom = from;
        if (!had) _menuByMouse = _keyOwner.Mouse;
        _catch = new Border { Background = _ui.B("") };
        _catch.PointerPressed += (_, e) => { e.Handled = true; _m.CloseMenu(); };
        _over.Children.Add(_catch);
        var list = new StackPanel { Padding = new Thickness(5), MinWidth = 180 };
        var head = _ui.T(menu.Head, 11, "LvBarInk3"); head.Margin = new Thickness(10, 5, 10, 5);
        list.Children.Add(head);
        int n = 0;
        foreach (var item in menu.Items)
        {
            var b = new TaskButton(_ui, 5, AutomationControlType.MenuItem) { Height = 30, Act = item.Pick, Checked = item.On };
            var g = new Grid { ColumnSpacing = 8, Padding = new Thickness(10, 0, 12, 0) };
            g.ColumnDefinitions.Add(Wide(14)); g.ColumnDefinitions.Add(Star(1));
            if (item.On) g.Children.Add(Icon(_ui, "check", 12, OwnedInk.AccentKey));
            var t = _ui.T(item.Label); t.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(TaskUi.At(t, 0, 1));
            b.Plate.Child = g;
            list.Children.Add(TaskUi.Named(b, item.Label, $"player.menu.{n++}"));
            _menuItems.Add(b);
        }
        if (menu.Note is { } note) { var t = _ui.T(note, 11.5, "LvBarInk3", wrap: true); t.Margin = new Thickness(10, 6, 10, 6); t.MaxWidth = 260; list.Children.Add(t); }
        _menu = NewCard("menu", menu.Head, AutomationControlType.Menu, new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var box = _menu.Box;
        box.HorizontalAlignment = HorizontalAlignment.Left; box.VerticalAlignment = VerticalAlignment.Bottom;
        var at = from.TransformToVisual(_root).TransformPoint(new(from.ActualWidth / 2, 0));
        box.MaxHeight = Math.Max(80, at.Y - 16);
        double W() => box.ActualWidth > 0 ? box.ActualWidth : 180;
        void Move() => box.Margin = new Thickness(Math.Clamp(at.X - W() / 2, 8, Math.Max(8, _root.ActualWidth - W() - 8)), 0, 0, Math.Max(8, _root.ActualHeight - at.Y + 8));
        Move();
        box.SizeChanged += (_, _) => Move();
        LevitateMotion.PopIn(box);
        var first = _menuItems.FirstOrDefault(b => b.Checked == true) ?? _menuItems.FirstOrDefault();
        if (first != null) box.Loaded += (_, _) => first.Focus(FocusState.Keyboard);
    }

    bool MenuKey(int by)
    {
        if (_menu == null || _menuItems.Count == 0) return false;
        int i = _menuItems.FindIndex(b => b.FocusState != FocusState.Unfocused);
        _menuItems[i < 0 ? 0 : (i + by + _menuItems.Count) % _menuItems.Count].Focus(FocusState.Keyboard);
        return true;
    }

    TextBox? _nameBox;
    void DrawDialog()
    {
        if (_m.SaveDialog == (_dialog != null)) return;
        if (!_m.SaveDialog)
        {
            Drop(ref _dialog);
            if (_dim != null) { _over.Children.Remove(_dim); _dim = null; }
            _nameBox = null;
            _body.IsHitTestVisible = true; _body.TabFocusNavigation = KeyboardNavigationMode.Local;
            if (!Closing) GiveBack(_dialogFrom as Control, _dialogByMouse);
            _dialogFrom = null;
            Drags();
            return;
        }
        _dialogFrom = FocusManager.GetFocusedElement(_root.XamlRoot) as UIElement;
        _dialogByMouse = _keyOwner.Mouse;
        _dim = new Border { Background = _ui.B("PlOver") };
        _dim.PointerPressed += (_, e) => { e.Handled = true; _m.CancelSave(); };
        _over.Children.Add(_dim);
        var g = new StackPanel { Padding = new Thickness(18), Spacing = 12, Width = 340 };
        g.Children.Add(_ui.T(PlayerModel.SaveDialogHead, 15, semi: true));
        _nameBox = _ui.Bare(PlayerModel.SaveDialogHint);
        _nameBox.MaxLength = 80;
        TaskUi.Named(_nameBox, PlayerModel.SaveDialogHint, "player.save.name");
        g.Children.Add(new Border { Height = 34, Padding = new Thickness(10, 0, 10, 0), CornerRadius = new CornerRadius(6), Background = _ui.B("LvBarSunk"), BorderBrush = _ui.B("LvBarHair"), BorderThickness = new Thickness(1), Child = _nameBox });
        var ends = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        ends.Children.Add(_ui.Pill("Cancel", "player.save.cancel", _m.CancelSave, height: 30));
        ends.Children.Add(_ui.Pill("Save", "player.save.ok", SaveIt, height: 30, primary: true));
        g.Children.Add(ends);
        _dialog = NewCard("save", PlayerModel.SaveDialogHead, AutomationControlType.Window, g, 12);
        _dialog.Box.HorizontalAlignment = HorizontalAlignment.Center; _dialog.Box.VerticalAlignment = VerticalAlignment.Center;
        LevitateMotion.PopIn(_dialog.Box);
        var name = _nameBox;
        _dialog.Box.Loaded += (_, _) => name.Focus(FocusState.Programmatic);
        Drags();
    }
    async void SaveIt()
    {
        if (_nameBox is not { } box) return;
        if (!await _m.SaveQueueAsAsync(box.Text) && !Closing) box.Focus(FocusState.Programmatic);
    }

    void DrawDrop()
    {
        if (_drop != null) { _over.Children.Remove(_drop); _drop = null; }
        if (_m.DropText is not { } words) return;
        var t = _ui.T(words, 18, semi: true); t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center;
        var plate = new Border { Background = _ui.B("LvBarFillStrong"), CornerRadius = new CornerRadius(8), Padding = new Thickness(18, 10, 18, 12), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = t };
        _drop = new Border { Margin = new Thickness(10), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(2), BorderBrush = _ui.B(OwnedInk.AccentKey), IsHitTestVisible = false, Child = plate };
        _over.Children.Add(TaskUi.Named(_drop, words, "player.drop"));
    }

    static bool ShiftDown => (InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;

    void OnDrag(object s, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.IsCaptionVisible = false;
        e.Handled = true;
        _m.DragOver((e.Modifiers & Windows.ApplicationModel.DataTransfer.DragDrop.DragDropModifiers.Shift) != 0);
    }

    async void OnDrop(object s, DragEventArgs e)
    {
        e.Handled = true;
        bool shift = (e.Modifiers & Windows.ApplicationModel.DataTransfer.DragDrop.DragDropModifiers.Shift) != 0;
        var wait = e.GetDeferral();
        List<string> paths = new();
        try { foreach (var i in await e.DataView.GetStorageItemsAsync()) if (i.Path is { Length: > 0 } p) paths.Add(p); }
        catch (Exception x) when (x is COMException or UnauthorizedAccessException or InvalidOperationException) { Log($"a drop could not be read: {x.GetType().Name} 0x{x.HResult:X8}"); }
        finally { wait.Complete(); }
        if (Closing) return;
        if (paths.Count == 0) { _m.DragLeave(); Say("Windows did not say which files were dropped"); return; }
        await _m.DropAsync(paths, shift);
    }

    // ---- covers ----

    static void Cover(Image at, string? path, int wide)
    {
        if (at.Tag as string == (path ?? "")) return;
        at.Tag = path ?? "";
        at.Source = path is null ? null : PictureFile.Open(path, wide, DecodePixelType.Logical);
    }
}
