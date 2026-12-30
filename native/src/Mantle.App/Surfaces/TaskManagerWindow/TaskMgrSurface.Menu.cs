using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.App.Native;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace Mantle.App.Surfaces.TaskManagerWindow;

// The floating cards inside the window, and the menus on them: one card per level of the shell's menu model, which holds what is
// lit. The keys are really on the lit line, so a screen reader follows; they go back to where they were when the menu closes.
internal sealed partial class TaskMgrSurface
{
    const double Edge = 6;

    sealed record Floating(LevitatePanel Lev, LauncherGrid Box);
    sealed class MenuCard
    {
        public required Floating Card; public required List<TaskButton?> Lines; public required IReadOnlyList<MenuItem> Items;
        public required FrameworkElement? By; public Point? At;
    }

    readonly List<Floating> _floats = new();
    readonly List<MenuCard> _menus = new();
    ShellMenu? _menu;
    FrameworkElement? _back;
    DispatcherQueueTimer? _subT;
    /// Where the pointer was at the last key: a menu that opens under a pointer that only rests there stays with the keys.
    Win32.POINT? _restsAt;

    // ---- cards ----

    Floating Float(string name, FrameworkElement content, AutomationControlType type, string title, string id)
    {
        var r = new CornerRadius(8);
        var f = new Floating(new LevitatePanel("taskmgr " + name, r), new LauncherGrid(type) { CornerRadius = r, TabFocusNavigation = KeyboardNavigationMode.Cycle });
        foreach (var l in f.Lev.Layers) f.Box.Children.Add(l);
        f.Box.Children.Add(new Border { CornerRadius = r, Background = _ui.B("LvBarFillHover"), IsHitTestVisible = false });
        f.Box.Children.Add(content);
        f.Box.Children.Add(new Border { CornerRadius = r, BorderThickness = new Thickness(1), BorderBrush = _ui.B("LvBarHair"), IsHitTestVisible = false });
        TaskUi.Named(f.Box, title, id);
        f.Box.SizeChanged += (_, _) => PlaceOver();
        f.Box.PointerPressed += (_, e) => e.Handled = true;                 // never through to what is under it
        if (_floats.Count == 0) Catcher();
        _floats.Add(f);
        _over.Children.Add(f.Box);
        _over.Visibility = Visibility.Visible;
        DragRegions();
        return f;
    }

    /// Under the cards: a click beside a menu closes it, and one beside a question does nothing.
    void Catcher()
    {
        var c = new Border { Background = _ui.B("") };
        c.PointerPressed += (_, e) => { _ctx.Log.Line($"diag: press beside the menu, made at {e.GetCurrentPoint(null).Timestamp / 1000}, now {Environment.TickCount64}"); e.Handled = true; if (_shell?.Menu != null) _shell.CloseMenu(); };
        _over.Children.Add(c);
    }

    void Unfloat(Floating f)
    {
        if (!_floats.Remove(f)) return;
        f.Lev.Release();
        _over.Children.Remove(f.Box);
        if (_floats.Count == 0) { _over.Children.Clear(); _over.Visibility = Visibility.Collapsed; DragRegions(); }
    }

    void PlaceOver()
    {
        if (_ask != null) FitAsk(_ask);
        foreach (var m in _menus) PlaceMenu(m);
        foreach (var f in _floats) PlaceLev(f.Lev, f.Box);
        PlaceRail();
    }

    void KeepFocus() { if (_back == null) _back = Focused(); }

    void GiveFocusBack()
    {
        var b = _back;
        _back = null;
        if (b is { IsLoaded: true } && b is Control c && c.Focus(FocusState.Programmatic)) return;
        FocusPage();
    }

    // ---- menus ----

    void DrawMenu()
    {
        var now = _shell?.Menu;
        if (!ReferenceEquals(now, _menu))
        {
            bool had = _menu != null;
            _ctx.Log.Line($"diag: menu {(now == null ? "closed" : "opened")} at {Environment.TickCount64}");
            _menu = now;
            _subT?.Stop();
            while (_menus.Count > 0) PopMenu();
            if (now == null)
            {
                if (had && _shell?.Asks.Now == null) GiveFocusBack();
                _here?.Table?.Hold();
                return;
            }
            KeepFocus();
            Point? at = null;
            FrameworkElement? by = null;
            if (now.Owner is "row" or "head") { at = _here?.Table?.MenuAt; if (at == null) by = now.Row is { } row ? _here?.Table?.RowOf(row.Key) : _ui.AnchorOf("head"); }
            else by = _ui.AnchorOf(now.Owner);
            PushMenu(now.Model.Items, by, at);
        }
        if (now == null) return;
        while (_menus.Count > now.Model.Depth + 1) PopMenu();
        while (_menus.Count < now.Model.Depth + 1) PushMenu(now.Model.Items, Lit(_menus[^1]), null);
        LightMenu();
    }

    static FrameworkElement? Lit(MenuCard m) { foreach (var b in m.Lines) if (b?.HasKeys?.Invoke() == true) return b; return m.Card.Box; }

    void PushMenu(IReadOnlyList<MenuItem> items, FrameworkElement? by, Point? at)
    {
        int depth = _menus.Count;
        var list = new StackPanel { Margin = new Thickness(4) };
        var lines = new List<TaskButton?>();
        bool ticks = items.Any(i => i.Checked != null), keys = items.Any(i => i.Keys != null || i.Items is { Count: > 0 });
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Line) { lines.Add(null); list.Children.Add(_ui.Hair()); continue; }
            var b = MenuLine(items[i], i, depth, ticks, keys);
            lines.Add(b);
            list.Children.Add(b);
        }
        var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled, IsTabStop = false };
        var card = Float("menu", scroll, AutomationControlType.Menu, "Menu", "taskmgr.menu");
        card.Box.HorizontalAlignment = HorizontalAlignment.Left; card.Box.VerticalAlignment = VerticalAlignment.Top;
        card.Box.MinWidth = 180; card.Box.MaxWidth = 340;
        var m = new MenuCard { Card = card, Lines = lines, Items = items, By = by, At = at };
        _menus.Add(m);
        PlaceMenu(m);
        LevitateMotion.Play(card.Box, LevitateMotion.Reduced() ? Fade(true) : Motion.PopIn, null, 0, 0);
    }

    void PopMenu()
    {
        var m = _menus[^1];
        _menus.RemoveAt(_menus.Count - 1);
        Unfloat(m.Card);
    }

    TaskButton MenuLine(MenuItem it, int at, int depth, bool ticks, bool keys)
    {
        var g = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new() { Width = ticks ? new GridLength(16) : new GridLength(0) }, new(), new() { Width = GridLength.Auto } } };
        if (it.Checked == true) g.Children.Add(_ui.G(TaskUi.GlyphTick, 11));
        var words = _ui.T(it.Label, 13, it.Off != null ? "LvBarInk3" : it.Danger ? "LvBarDown" : "LvBarInk");
        words.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(TaskUi.At(words, 0, 1));
        FrameworkElement? end = it.Items is { Count: > 0 } ? _ui.G(TaskUi.GlyphRight, 9, "LvBarInk2") : it.Keys != null ? _ui.T(it.Keys, 12, "LvBarInk3") : null;
        if (end != null) { end.VerticalAlignment = VerticalAlignment.Center; end.Margin = new Thickness(16, 0, 0, 0); g.Children.Add(TaskUi.At(end, 0, 2)); }
        var b = new TaskButton(_ui, 6, it.Radio ? AutomationControlType.RadioButton : AutomationControlType.MenuItem) { Height = 32, Off = it.Off != null, Checked = it.Checked, UseSystemFocusVisuals = false };
        b.Plate.Padding = new Thickness(ticks ? 8 : 4, 0, 10, 0);
        b.Plate.Child = g;
        if (it.Items is { Count: > 0 }) b.Opened = () => _menus.Count > depth + 1 && _menus[depth].Lines[at]?.HasKeys?.Invoke() == true;
        bool lit = false;
        b.HasKeys = () => _menus.Count > depth && (_menus.Count - 1 == depth ? _menu?.Model.At == at : lit);
        b.PointerEntered += (_, _) => { if (Rests()) return; _restsAt = null; lit = true; PointMenu(depth, at); };
        b.PointerMoved += (_, _) => { if (_restsAt == null || Rests()) return; _restsAt = null; lit = true; PointMenu(depth, at); };
        b.GotFocus += (_, _) => lit = true;
        b.LostFocus += (_, _) => { if (_menus.Count - 1 == depth) lit = false; };
        b.Act = () => { if (OutTo(depth)) { _menu!.Model.Point(at); _ = _shell?.PressMenuAsync(); } };
        return TaskUi.Named(b, it.Label, "taskmgr.menu." + IdOf(it, at), it.Off ?? it.Tip);
    }

    /// A line's id: what it does; a line that opens more is named after the kind of its first ("priority:low" -> "sub:priority").
    static string IdOf(MenuItem it, int at) => it.Do is { Length: > 0 } d ? d
        : it.Items is { Count: > 0 } more && more[0].Do is { } first && first.IndexOf(':') is > 0 and var n ? "sub:" + first[..n] : "sub" + at;

    /// The cards above this level close; false when the menu is gone.
    bool OutTo(int depth)
    {
        if (_menu is not { } m) return false;
        while (m.Model.Depth > depth && m.Model.Out()) { }
        return m.Model.Depth == depth;
    }

    /// The pointer has not moved since the last key.
    bool Rests() => _restsAt is { } was && FrameNative.GetCursorPos(out var now) && now.X == was.X && now.Y == was.Y;

    /// The pointer is on a line: it is lit, a submenu opens after 180 ms, and another line's submenu closes when the pointer has
    /// stayed for 300 ms: the straight way from a line to its submenu crosses the lines beside it.
    void PointMenu(int depth, int at)
    {
        if (_menu is not { } m) return;
        _subT?.Stop();
        if (m.Model.Depth > depth)
        {
            // back on the line whose submenu is open: it stays
            if (_menus[depth].Items[at].Items is { Count: > 0 } sub && ReferenceEquals(sub, _menus[depth + 1].Items)) return;
            MenuLater(300, m, () =>
            {
                if (m.Model.Depth <= depth || _menus[depth].Lines[at] is not { Over: true } || !OutTo(depth)) return;
                m.Model.Point(at);
                if (_menus[depth].Items[at] is { CanPress: true, Items.Count: > 0 }) m.Model.In();
                while (_menus.Count > depth + 1) PopMenu();                  // the old submenu goes even when another comes in its place
                DrawMenu();
            });
            return;
        }
        if (m.Model.Depth != depth) return;
        m.Model.Point(at);
        DrawMenu();
        if (_menus[depth].Items[at] is not { CanPress: true, Items.Count: > 0 }) return;
        MenuLater(180, m, () => { if (m.Model.Depth == depth && m.Model.At == at && m.Model.In()) DrawMenu(); });
    }

    /// Once, after a moment, if this menu is still the open one and the pointer went on no other line.
    void MenuLater(int ms, ShellMenu m, Action then)
    {
        _subT = _ctx.Dispatcher.CreateTimer();
        _subT.Interval = TimeSpan.FromMilliseconds(ms); _subT.IsRepeating = false;
        _subT.Tick += (t, _) =>
        {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
            t.Stop();
            if (ReferenceEquals(_menu, m)) then();
        };
        _subT.Start();
    }

    void LightMenu()
    {
        if (_menu is not { } m || _menus.Count == 0) return;
        for (int d = 0; d < _menus.Count; d++)
            for (int i = 0; i < _menus[d].Lines.Count; i++)
                if (_menus[d].Lines[i] is { } b) b.Fills(b.HasKeys?.Invoke() == true ? "LvBarFillHover" : "", "LvBarFillHover");
        if (m.Model.At >= 0 && m.Model.At < _menus[^1].Lines.Count && _menus[^1].Lines[m.Model.At] is { } lit)
        {
            if (!lit.Focus(FocusState.Programmatic)) lit.DispatcherQueue.TryEnqueue(() => lit.Focus(FocusState.Programmatic));   // not laid out yet
            lit.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        }
    }

    /// Under its button, at the pointer, or beside its line; always 6 px inside the window.
    void PlaceMenu(MenuCard m)
    {
        double W = _root.ActualWidth, H = _root.ActualHeight;
        if (W <= 0) return;
        var box = m.Card.Box;
        box.MaxHeight = Math.Max(80, H - 2 * Edge);
        box.Measure(new Size(340, box.MaxHeight));
        double w = Math.Max(180, box.DesiredSize.Width - box.Margin.Left), h = box.DesiredSize.Height - box.Margin.Top, x = Edge, y = Edge;
        if (m.At is { } p) { x = p.X; y = p.Y; if (y + h > H - Edge) y = p.Y - h; }
        else if (m.By is { IsLoaded: true } by)
        {
            var o = by.TransformToVisual(_root).TransformPoint(default);
            bool side = _menus.IndexOf(m) > 0;
            x = side ? o.X + by.ActualWidth + 2 : o.X;
            y = side ? o.Y - 4 : o.Y + by.ActualHeight + 4;
            if (side && x + w > W - Edge) x = o.X - w - 2;
            if (!side && y + h > H - Edge) y = o.Y - h - 4;
        }
        x = Math.Clamp(x, Edge, Math.Max(Edge, W - w - Edge)); y = Math.Clamp(y, Edge, Math.Max(Edge, H - h - Edge));
        var to = new Thickness(Math.Round(x), Math.Round(y), 0, 0);
        if (box.Margin != to) { box.Margin = to; _root.DispatcherQueue.TryEnqueue(() => { if (_floats.Contains(m.Card)) PlaceLev(m.Card.Lev, box); }); }
    }

    /// True = the menu took the key. While it is open it has them all.
    bool MenuKeys(KeyRoutedEventArgs e)
    {
        if (_menu is not { } m || _shell is not { } s) return false;
        switch (e.Key)
        {
            case VirtualKey.Up: m.Model.Up(); break;
            case VirtualKey.Down: m.Model.Down(); break;
            case VirtualKey.Home: m.Model.Home(); break;
            case VirtualKey.End: m.Model.End(); break;
            case VirtualKey.Right: m.Model.In(); break;
            case VirtualKey.Left: m.Model.Out(); break;
            case VirtualKey.Enter or VirtualKey.Space: _ = s.PressMenuAsync(); return true;
            case VirtualKey.Escape: if (m.Model.Out()) break; s.CloseMenu(); return true;
            case VirtualKey.Tab: s.CloseMenu(); return true;
            default:
                if (KeyName(e.Key) is { Length: 1 } c) m.Model.Letter(c[0]);
                break;
        }
        DrawMenu();
        return true;
    }
}
