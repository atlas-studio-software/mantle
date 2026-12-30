using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Mantle.App.Shell.Windowing;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Files;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.TaskManager;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Look.Levitate;
using Mantle.Core.Platform;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace Mantle.App.Surfaces.TaskManagerWindow;

// The island's contents, drawn from the kit's shell model (TaskShell): the header with the search box, the rail, the open page's
// title and commands, the note lines, the page itself (its drawing file and the one table), its states, the foot, and the keys.
// Everything is made once per window; a part is written again only when the shell says that part moved.
internal sealed partial class TaskMgrSurface
{
    const double RailOpen = 200, RailIcons = 48, HideTitleUnder = 780;

    TaskShell? _shell;
    TaskUi _ui = null!;
    Grid _body = null!, _middle = null!, _area = null!, _state = null!, _over = null!, _rail = null!;
    LauncherGrid _railHost = null!;
    ColumnDefinition _railCol = null!;
    TaskButton _railBtn = null!, _maxBtn = null!, _findClear = null!;
    Border _findPlate = null!, _meterFill = null!, _railCatch = null!;
    FrameworkElement _meter = null!;
    StackPanel _caption = null!, _bar = null!, _notes = null!;
    TextBlock _title = null!, _pageTitle = null!, _extra = null!, _memory = null!, _count = null!, _updates = null!;
    TextBox _find = null!;
    LevitatePanel? _railLev;
    readonly List<(string Id, TaskButton Button, FrameworkElement Words, Border Mark)> _railRows = new();
    /// Every page shown since the window opened. A page's drawing and its list are made once and kept.
    readonly Dictionary<string, PageHold> _pages = new(StringComparer.Ordinal);
    PageHold? _here;
    DispatcherQueueTimer? _readingT;
    string _barSaid = "", _noteSaid = "", _stateSaid = "", _countFor = "";
    bool _keysWait;                                                         // the keys were meant for a list that is still being read

    sealed class PageHold
    {
        public required Grid Root; public TaskPageView? View; public TaskTableView? Table;
        public bool Drew;                                                   // its drawing came out at least once
        public int Missed;                                                  // times in a row it did not
    }

    /// Something lies over the header: the rail, a menu, a question.
    bool Covered => _over.Visibility == Visibility.Visible || _railLev != null;

    void Build()
    {
        _barSaid = _noteSaid = _stateSaid = _countFor = ""; _keysWait = false;
        _pages.Clear(); _railRows.Clear(); _here = null; _railLev = null;
        _ui = new TaskUi(_dark, _ctx.Log.Line);
        _madeFor = Mantle.Core.Features.TaskManager.TaskMgrFeature.Current;
        _shell = MakeShell();
        _shell.Changed += OnShell;
        _shell.Asks.Changed += OnAsk;

        var r = new CornerRadius(Radius);
        var clear = _ui.B("");
        _lev = new LevitatePanel("taskmgr", r);
        _panelGrid = new LauncherGrid(AutomationControlType.Window) { CornerRadius = r, Background = clear };
        foreach (var l in _lev.Layers) _panelGrid.Children.Add(l);

        _body = new Grid { RowDefinitions = { new() { Height = new GridLength(HeaderDip) }, new(), new() { Height = new GridLength(32) } } };
        _header = BuildHeader();
        _body.Children.Add(_header);
        _body.Children.Add(TaskUi.At(BuildMiddle(), 1));
        _body.Children.Add(TaskUi.At(BuildFoot(), 2));
        _panelGrid.Children.Add(_body);
        _over = new Grid { Visibility = Visibility.Collapsed };
        _panelGrid.Children.Add(_over);
        _panelGrid.PointerEntered += (_, _) => _lev?.Hover(true);
        _panelGrid.PointerExited += (_, _) => _lev?.Hover(false);
        TaskUi.Named(_panelGrid, TaskMgrLook.Title, "taskmgr.island");
        _panel = new Border { CornerRadius = r, Child = _panelGrid };
        _root = new Grid { Background = clear, Children = { _panel } };
        _root.PreviewKeyDown += OnKeys;
        _root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => _keysWait = false), true);
        DrawRail();
        OnShell(ShellPart.All);
    }

    // ---- the header ----

    Grid BuildHeader()
    {
        var g = new Grid();
        var left = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Spacing = 8 };
        _railBtn = _ui.Round(TaskUi.GlyphNav, "Open navigation", "taskmgr.rail.toggle", () => _shell?.ToggleRail());
        _railBtn.Opened = () => _shell?.RailLook is RailLook.Open or RailLook.Over;
        left.Children.Add(_railBtn);
        var icon = _ui.Line("M2 3h12v8H2zM6 14h4M4 8.5h2l1-3 2 4 1-1h2", 16);
        icon.VerticalAlignment = VerticalAlignment.Center;
        left.Children.Add(icon);
        _title = _ui.T(TaskMgrLook.Title, 14, semi: true);
        _title.VerticalAlignment = VerticalAlignment.Center;
        TaskUi.Named(_title, TaskMgrLook.Title, "taskmgr.title");
        left.Children.Add(_title);
        g.Children.Add(left);

        _find = _ui.Bare(TaskShell.SearchWords);
        TaskUi.Named(_find, "Search", "taskmgr.find");
        _find.TextChanged += (_, _) => { if (_shell is { } s && _find.Text != s.Search) s.SetSearch(_find.Text); };
        _findClear = _ui.Round(TaskUi.GlyphClose, "Clear search", "taskmgr.find.clear", () => { _shell?.SetSearch(""); _find.Focus(FocusState.Programmatic); }, 24, 9);
        ToolTipService.SetToolTip(_findClear, TaskShell.ClearHint);
        var find = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new() { Width = GridLength.Auto }, new(), new() { Width = GridLength.Auto } } };
        find.Children.Add(_ui.G(TaskUi.GlyphFind, 13, "LvBarInk2"));
        find.Children.Add(TaskUi.At(_find, 0, 1));
        find.Children.Add(TaskUi.At(_findClear, 0, 2));
        _findPlate = new Border { Height = 36, CornerRadius = new CornerRadius(8), Background = _ui.B("LvBarFillOn"), Padding = new Thickness(12, 0, 6, 0), Child = find, VerticalAlignment = VerticalAlignment.Center };
        _findPlate.PointerPressed += (_, e) => { if (_shell?.CanSearch == true && e.OriginalSource is not TaskButton) _find.Focus(FocusState.Pointer); };
        g.Children.Add(_findPlate);

        _caption = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Spacing = 2 };
        _maxBtn = _ui.Round(TaskUi.GlyphMax, "Maximise", "taskmgr.maximise", ToggleMax, font: 10, ink: "LvBarInk2");
        _caption.Children.Add(_ui.Round(TaskUi.GlyphMin, TaskMgrLook.Minimise, "taskmgr.minimise", MinimizeWindow, font: 10, ink: "LvBarInk2"));
        _caption.Children.Add(_maxBtn);
        _caption.Children.Add(_ui.Round(TaskUi.GlyphClose, TaskMgrLook.CloseWindow, "taskmgr.close", () => CloseNow("its close button", told: false), font: 10, ink: "LvBarInk2", hoverInk: "LvBarDown"));
        g.Children.Add(_caption);
        return g;
    }

    void DrawMax()
    {
        if (_maxBtn.Plate.Child is TextBlock t) t.Text = _ownMax ? TaskUi.GlyphBack : TaskUi.GlyphMax;
        TaskUi.Named(_maxBtn, _ownMax ? "Restore" : "Maximise", "taskmgr.maximise", _ownMax ? "Restore" : "Maximise");
    }

    /// The window's size moved: the shell folds by it, and the header makes room.
    void Fit()
    {
        double w = _root.ActualWidth;
        if (w <= 0) return;
        if (_shell is { } s) { s.CloseMenu(); s.Width = w; }
        _title.Visibility = w < HideTitleUnder ? Visibility.Collapsed : Visibility.Visible;
        bool tight = w <= 700;
        _findPlate.HorizontalAlignment = tight ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        _findPlate.Margin = tight ? new Thickness(80, 0, 126, 0) : default;
        _findPlate.Width = tight ? double.NaN : Math.Min(420, w - 280);
        DrawFoot();
        LevPlace();
        PlaceOver();
        _root.DispatcherQueue.TryEnqueue(DragRegions);                      // after this layout: the strips go by where things are
    }

    // ---- rail and page ----

    Grid BuildMiddle()
    {
        _railCol = new ColumnDefinition { Width = new GridLength(RailOpen) };
        _middle = new Grid { ColumnDefinitions = { _railCol, new() } };

        var page = new Grid { Margin = new Thickness(4, 0, 12, 0), RowDefinitions = { new() { Height = new GridLength(40) }, new() { Height = GridLength.Auto }, new() } };
        var top = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new(), new() { Width = GridLength.Auto } } };
        var named = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        _pageTitle = _ui.T("", 16, semi: true);
        _pageTitle.FontFamily = TaskUi.Display;
        AutomationProperties.SetHeadingLevel(_pageTitle, AutomationHeadingLevel.Level1);
        AutomationProperties.SetAutomationId(_pageTitle, "taskmgr.page.title");
        _extra = _ui.T("", 12, "LvBarInk2");
        _extra.VerticalAlignment = VerticalAlignment.Center;
        TaskUi.Named(_extra, "", "taskmgr.extra");
        named.Children.Add(_pageTitle); named.Children.Add(_extra);
        top.Children.Add(named);
        _bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        top.Children.Add(TaskUi.At(_bar, 0, 1));
        page.Children.Add(top);
        _notes = new StackPanel { Spacing = 4 };
        page.Children.Add(TaskUi.At(_notes, 1));
        _area = new Grid();
        page.Children.Add(TaskUi.At(_area, 2));
        _state = new Grid { Visibility = Visibility.Collapsed };
        page.Children.Add(TaskUi.At(_state, 2));
        _middle.Children.Add(TaskUi.At(page, 0, 1));

        _railCatch = new Border { Background = _ui.B(""), Visibility = Visibility.Collapsed };
        _railCatch.PointerPressed += (_, e) => { e.Handled = true; _shell?.CloseRail(); };
        Grid.SetColumnSpan(_railCatch, 2);
        _middle.Children.Add(_railCatch);
        _railHost = new LauncherGrid(AutomationControlType.Pane) { HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(8), Children = { (_rail = BuildRail()) } };
        TaskUi.Named(_railHost, "Pages", "taskmgr.rail");
        _railHost.SizeChanged += (_, _) => PlaceRail();
        Grid.SetColumnSpan(_railHost, 2);
        _middle.Children.Add(_railHost);
        return _middle;
    }

    /// The pages in their order, a line before the ones that stand apart, Settings held at the foot however low the window is.
    Grid BuildRail()
    {
        var g = new Grid { RowDefinitions = { new(), new() { Height = GridLength.Auto } } };
        StackPanel list = new() { Spacing = 2, Margin = new Thickness(6, 4, 6, 4) }, foot = new() { Spacing = 2, Margin = new Thickness(6, 0, 6, 4) };
        var place = PagePlace.Main;
        foreach (var e in _shell!.Rail)
        {
            if (e.Place == PagePlace.Apart && place != PagePlace.Apart && list.Children.Count > 0) list.Children.Add(_ui.Hair());
            if (e.Place != PagePlace.Foot) place = e.Place;
            (e.Place == PagePlace.Foot ? foot : list).Children.Add(RailRow(e));
        }
        g.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled, IsTabStop = false });
        g.Children.Add(TaskUi.At(foot, 1));
        return g;
    }

    TaskButton RailRow(RailEntry e)
    {
        var mark = new Border { Width = 3, Height = 16, CornerRadius = new CornerRadius(1.5), Background = _ui.B(OwnedInk.AccentKey), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        var icon = _ui.Line(e.Icon.Length > 0 ? e.Icon : "M8 3v6M8 12v1", 16);
        icon.VerticalAlignment = VerticalAlignment.Center;
        var words = _ui.T(e.Title, 13);
        words.VerticalAlignment = VerticalAlignment.Center; words.Margin = new Thickness(12, 0, 0, 0);
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 0, 0), Children = { icon, words } };
        var b = new TaskButton(_ui, 8, AutomationControlType.ListItem) { Height = 36 };
        // a click leaves the keys on the entry, so Up and Down go on from it (a XAML control takes no focus from a click by itself)
        b.Act = () => { _shell?.Go(e.Id); if (b.FocusState == FocusState.Unfocused) b.Focus(FocusState.Pointer); };
        b.Plate.Child = new Grid { Children = { mark, line } };
        TaskUi.Named(b, e.Title, "taskmgr.rail." + e.Id);
        _railRows.Add((e.Id, b, words, mark));
        return b;
    }

    void DrawRail()
    {
        if (_shell is not { } s) return;
        var look = s.RailLook;
        _railCol.Width = new GridLength(look == RailLook.Open ? RailOpen : RailIcons);
        _railHost.Width = look == RailLook.Icons ? RailIcons : RailOpen;
        TaskUi.Named(_railBtn, s.RailTip, "taskmgr.rail.toggle", s.RailTip);
        foreach (var (id, b, words, mark) in _railRows)
        {
            bool here = id == s.PageId;
            b.Fills(here ? "LvBarFillOn" : "", here ? "LvBarFillOn" : "LvBarFillHover");
            mark.Opacity = here ? 1 : 0;
            words.Visibility = look == RailLook.Icons ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetItemStatus(b, here ? "open" : "");
            ToolTipService.SetToolTip(b, look == RailLook.Icons ? AutomationProperties.GetName(b) : null);
        }
        bool over = look == RailLook.Over;
        _railCatch.Visibility = over ? Visibility.Visible : Visibility.Collapsed;
        if (over && _railLev == null)
        {
            var r = new CornerRadius(8);
            _railLev = new LevitatePanel("taskmgr rail", r);
            int at = 0;
            foreach (var l in _railLev.Layers) _railHost.Children.Insert(at++, l);
            _railHost.Children.Insert(at, new Border { CornerRadius = r, Background = _ui.B("LvBarFillHover"), BorderThickness = new Thickness(1), BorderBrush = _ui.B("LvBarHair"), IsHitTestVisible = false });
            PlaceRail();
            LevitateMotion.Play(_rail, Fade(true), null, 0, 0.5);
        }
        else if (!over && _railLev != null)
        {
            while (_railHost.Children.Count > 1) _railHost.Children.RemoveAt(0);   // the rail's own list is the last
            _railLev.Release(); _railLev = null;
        }
        DragRegions();
    }

    void PlaceRail() { if (_railLev != null) PlaceLev(_railLev, _railHost); }

    PageHold Hold(TaskPage page)
    {
        if (_pages.TryGetValue(page.Id, out var had)) return had;
        var root = new Grid { RowDefinitions = { new() { Height = GridLength.Auto }, new() } };
        var hold = new PageHold { Root = root };
        try { Fill(hold, page); }
        catch (Exception e) when (e is not OutOfMemoryException) { Broken(hold, page.Id, "made", e); }
        _area.Children.Add(root);
        _pages[page.Id] = hold;
        return hold;
    }

    /// <summary>A page that could not be made or drawn says so in its own place, with the reason and a way to try again; the
    /// rail and every other page go on working. The log gets the kind of failure and where, never what was on the page.</summary>
    void Broken(PageHold hold, string id, string at, Exception e)
    {
        _ctx.Log.Line($"page {id} could not be {at}: {Brief(e)}");
        foreach (var line in Details(e)) _ctx.Log.Line("  " + line);
        var view = hold.View;
        hold.View = null;
        if (view != null) { view.Broke = null; try { view.Hidden(); } catch (Exception x) when (x is not OutOfMemoryException) { _ctx.Log.Line($"page {id} did not stop: {Brief(x)}"); } }
        LetGo(id, hold);
        var said = "This page could not be shown: " + PlatformWords.Why(e);
        var words = _ui.T(said, 13, "LvBarInk2", wrap: true);
        words.TextAlignment = TextAlignment.Center;
        AutomationProperties.SetLiveSetting(words, AutomationLiveSetting.Polite);
        TaskUi.Named(words, said, "taskmgr.page.broken");
        var again = _ui.Pill("Try again", "taskmgr.page.again", () => _root.DispatcherQueue.TryEnqueue(() =>
        {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed || _closing || !_pages.Remove(id)) return;
            _area.Children.Remove(hold.Root);
            if (ReferenceEquals(_here, hold)) _here = null;
            _stateSaid = "";                                                // the new page is shown or held back by the state again
            OnShell(ShellPart.All);
        }));
        again.HorizontalAlignment = HorizontalAlignment.Center;
        hold.Root.Children.Add(TaskUi.At(new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 420, Margin = new Thickness(16), Children = { words, again } }, 1));
    }

    /// What moved, drawn by the page itself. One miss on a page that was drawn before keeps what it shows; a third in a row, or a first, is said on it.
    void DrawView(ShellPart what)
    {
        if (_here is not { View: { } v } hold || _shell is not { } s) return;
        try { v.Draw(what); hold.Drew = true; hold.Missed = 0; }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (hold.Drew && ++hold.Missed < 3) _ctx.Log.Line($"page {s.PageId} could not be drawn ({what}): {Brief(e)}");
            else Broken(hold, s.PageId, "drawn", e);
        }
    }

    void Fill(PageHold hold, TaskPage page)
    {
        var root = hold.Root;
        FrameworkElement? drawn = null;
        foreach (var v in Mantle.Generated.TaskPageViewCatalog.All)
            if (v.Id == page.Id)
            {
                hold.View = v.Make();
                hold.View.Broke = e => Broken(hold, page.Id, "drawn at its new size", e);
                drawn = hold.View.Attach(_ui, _shell!, page);
                break;
            }
        if (page.Table != null)
        {
            hold.Table = new TaskTableView(_ui, _shell!, page, a => _root.DispatcherQueue.TryEnqueue(() => a()), () => _find.Focus(FocusState.Programmatic));
            root.Children.Add(TaskUi.At(hold.Table.Root, 1));
        }
        else if (drawn != null) Grid.SetRowSpan(drawn, 2);
        if (drawn != null) root.Children.Add(drawn);
        else if (page.Table == null) _ctx.Log.Line($"the page {page.Id} has no list and no drawing: it shows nothing");
    }

    void DrawPage()
    {
        if (_shell is not { } s) return;
        _pageTitle.Text = s.Title;
        var next = s.Page is { } p ? Hold(p) : null;
        if (!ReferenceEquals(next, _here))
        {
            bool turned = _here != null;                                        // from one page to another, not the first page of a window that opens
            if (_here != null) { _here.Table?.Show(false); _here.View?.Hidden(); _here.Root.Visibility = Visibility.Collapsed; }
            _here = next;
            var rest = _rest;
            _rest = null;
            if (rest != null && !ReferenceEquals(rest, next)) rest.Root.Visibility = Visibility.Collapsed;
            if (next != null)
            {
                next.Root.Visibility = Visibility.Visible;
                next.Table?.Show(true);
                if (rest != null && next.Table is { } t) _ctx.Log.Line("the kept list: " + t.Whole());
                // The first page comes with its window, which fades in as one picture. With a fade of its own on top, begun a few frames
                // late, the window stood there whole and empty for a moment (seen on a kept window: alpha 238 to 255, not one line of the list).
                if (_shown && turned) LevitateMotion.Play(next.Root, Fade(true), null, 0.5, 0.5);
            }
            if (_shown) _ctx.Log.Line($"page {s.PageId}");
        }
    }

    static Track[] Fade(bool inward) => new[] { new Track("opacity", inward ? 0 : 1, inward ? 1 : 0, 120, 0, Mantle.Core.Look.Levitate.LevitateTokens.Ease) };

    // ---- what the shell says moved ----

    void OnShell(ShellPart what)
    {
        if (_shell is not { } s || _closing) return;
        try
        {
            if (Has(ShellPart.Page)) DrawPage();
            if (Has(ShellPart.Rail) || Has(ShellPart.Page)) DrawRail();
            if (Has(ShellPart.Bar) || Has(ShellPart.Page)) DrawBar();
            if (Has(ShellPart.Notes)) DrawNotes();
            if (Has(ShellPart.State) || Has(ShellPart.Page) || Has(ShellPart.Search)) DrawState();
            if (Has(ShellPart.Search) || Has(ShellPart.Page)) DrawSearch();
            if (Has(ShellPart.Settings)) OnTop();
            if (Has(ShellPart.Numbers) || Has(ShellPart.Search) || Has(ShellPart.Settings) || Has(ShellPart.Page)) DrawFoot();
            DrawAlone();
            if (Has(ShellPart.Numbers)) _here?.Table?.Pictures();
            DrawView(what);
            if (Has(ShellPart.Menu)) DrawMenu();
            if (_shown) RowsSeen();
        }
        catch (Exception e) when (e is not OutOfMemoryException)            // any other kind would end all of Mantle over one window
        {
            // said, never silent: the page keeps what it showed
            _ctx.Log.Line($"page {s.PageId} could not be drawn ({what}): {Brief(e)}");
        }
        bool Has(ShellPart p) => (what & p) != 0;
    }

    void DrawSearch()
    {
        if (_shell is not { } s) return;
        if (_find.Text != s.Search) { _find.Text = s.Search; _find.SelectionStart = s.Search.Length; }
        _find.IsEnabled = s.CanSearch;
        _findPlate.Opacity = s.CanSearch ? 1 : .55;
        ToolTipService.SetToolTip(_findPlate, s.SearchTip);
        AutomationProperties.SetHelpText(_find, s.SearchTip);
        _findClear.Visibility = s.CanSearch && s.Search.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// The command bar, made again only when a command changed; the focus stays on the command that had it.
    void DrawBar()
    {
        if (_shell is not { } s) return;
        bool words = _root == null || _root.ActualWidth is 0 or >= TaskShell.NarrowTable;
        var said = words + "|" + s.More.Count + "|" + string.Join("|", s.Commands.Select(c => $"{c.Do}/{c.Label}/{c.Hint}/{c.Off != null}/{c.Checked}/{c.Menu != null}"));
        if (said == _barSaid) return;
        _barSaid = said;
        string? had = (Focused() as TaskButton) is { } f && _bar.Children.Contains(f) ? AutomationProperties.GetAutomationId(f) : null;
        _bar.Children.Clear();
        var all = s.Commands;
        for (int i = 0; i < all.Count; i++)
        {
            _bar.Children.Add(Command(all[i], words));
            if (i == 0 && all.Count > 1) _bar.Children.Add(_ui.Hair(true));
        }
        if (s.More.Count > 0)
        {
            var more = _ui.Round(TaskUi.GlyphMore, "See more", "taskmgr.more", () => { if (_shell is { } x) x.ShowMenu(TaskShell.MoreOwner, x.More); }, 28);
            Opens(more, TaskShell.MoreOwner);
            _bar.Children.Add(more);
        }
        if (had != null)
            foreach (var c in _bar.Children)
                if (c is TaskButton b && AutomationProperties.GetAutomationId(b) == had) b.Focus(FocusState.Programmatic);
    }

    void Opens(TaskButton b, string owner) { _ui.Anchor(owner, b); b.Opened = () => _shell?.Menu?.Owner == owner; }

    TaskButton Command(PageCommand c, bool words)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (c.Icon.Length > 0) line.Children.Add(_ui.Line(c.Icon, 14));
        if (words || c.Icon.Length == 0) line.Children.Add(_ui.T(c.Label, 12, semi: true));
        string owner = "cmd:" + c.Do;
        if (c.Menu != null) line.Children.Add(_ui.G(TaskUi.GlyphDown, 8, "LvBarInk2"));
        var b = new TaskButton(_ui, 14) { Height = 28, MinWidth = 32, Off = c.Off != null, Checked = c.Checked };
        b.Plate.Padding = new Thickness(10, 0, 10, 0);
        b.Plate.Child = line;
        b.Fills(c.Checked == true ? "LvBarFillStrong" : "", c.Checked == true ? "LvBarFillStrong" : "LvBarFillHover");
        b.Act = () =>
        {
            if (_shell is not { } x) return;
            // the menu's items as they are now, not as they were when the button was made
            var now = x.Commands.FirstOrDefault(k => k.Do == c.Do) ?? c;
            if (now.Menu is { } m) x.ShowMenu(owner, m); else _ = x.PickAsync(c.Do);
        };
        if (c.Menu != null) Opens(b, owner);
        return TaskUi.Named(b, c.Label, "taskmgr.cmd." + c.Do, c.Hint);
    }

    void DrawNotes()
    {
        if (_shell is not { } s) return;
        var said = string.Join("\n", s.Notes.Select(n => $"{n.Id}\t{n.Text}\t{n.Do}"));
        if (said == _noteSaid) return;
        _noteSaid = said;
        var had = _notes.Children.OfType<FrameworkElement>().Select(e => AutomationProperties.GetName(e)).ToHashSet();
        _notes.Children.Clear();
        foreach (var n in s.Notes)
        {
            var line = new Grid { ColumnSpacing = 10, ColumnDefinitions = { new(), new() { Width = GridLength.Auto } } };
            var t = _ui.T(n.Text, 12, n.Quiet ? "LvBarInk2" : "LvBarInk", wrap: true);
            t.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(t);
            if (n.Do is { } todo)
            {
                var b = _ui.Pill(n.DoLabel ?? "OK", "taskmgr.note." + todo, () => { _ = _shell?.PickAsync(todo); }, height: 26);
                if (n.DoTip is { } tip) ToolTipService.SetToolTip(b, tip);
                line.Children.Add(TaskUi.At(b, 0, 1));
            }
            var row = new LauncherGrid(AutomationControlType.Group) { CornerRadius = new CornerRadius(8), Background = _ui.B("LvBarSunk"), Padding = new Thickness(12, 5, 6, 5), MinHeight = 28, Margin = new Thickness(8, 0, 0, 4), Children = { line } };
            AutomationProperties.SetLiveSetting(row, AutomationLiveSetting.Polite);
            TaskUi.Named(row, "", "taskmgr.note." + n.Id);
            _notes.Children.Add(row);
            var words = n.Text;
            if (had.Contains(words)) AutomationProperties.SetName(row, words);     // it was there already: not said twice
            else row.DispatcherQueue.TryEnqueue(() => TaskUi.Live(row, words));
        }
    }

    // ---- states ----

    void DrawState()
    {
        if (_shell is not { } s) return;
        var st = s.State;
        var said = $"{s.PageId}|{st.Kind}|{st.Text}|{st.Do}";
        if (said == _stateSaid) return;
        _stateSaid = said;
        _readingT?.Stop();
        bool ready = st.Kind == StateKind.Ready;
        _state.Children.Clear();
        _state.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        // a list that was read and has nothing to show keeps its headings and the lines above them (taskmgr.js table(): .thead, then .tstate)
        bool read = ready || st.Kind is StateKind.Empty or StateKind.NoResults;
        if (_here != null) { _here.Root.Opacity = read ? 1 : 0; _here.Root.IsHitTestVisible = read; }
        if (_here?.Table is { } t) t.Root.Visibility = read ? Visibility.Visible : Visibility.Collapsed;   // no keys go to a list that is not there
        _state.Padding = new Thickness(0, read ? 64 : 0, 0, 0);               // the words stand clear of those headings in a low window
        if (ready && _keysWait) _root.DispatcherQueue.TryEnqueue(() =>
        {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed || _closing || !_keysWait || _over.Visibility == Visibility.Visible) return;
            FocusPage();
            Crumb("the list is there; the keys are on " + KeysOn());
        });
        if (ready) return;
        if (st.Kind == StateKind.Reading)
        {
            if (_readingT == null)
            {
                _readingT = _ctx.Dispatcher.CreateTimer();
                _readingT.Interval = TimeSpan.FromMilliseconds(TaskMgrLook.LoadingMs);
                _readingT.IsRepeating = false;
                _readingT.Tick += (x, _) => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; x.Stop(); if (_shell?.State.Kind == StateKind.Reading) Placeholders(); };
            }
            _readingT.Start();
            return;
        }
        var box = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 420, Margin = new Thickness(16) };
        var words = _ui.T(st.Text ?? "", 13, "LvBarInk2", wrap: true);
        words.TextAlignment = TextAlignment.Center;
        AutomationProperties.SetLiveSetting(words, AutomationLiveSetting.Polite);
        TaskUi.Named(words, st.Text ?? "", "taskmgr.state");
        box.Children.Add(words);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        if (st.Kind == StateKind.Failed) buttons.Children.Add(_ui.Pill("Try again", "taskmgr.state.again", () => { _ = _shell?.RefreshAsync(); }));
        if (st.Do is { } todo) buttons.Children.Add(_ui.Pill(st.DoLabel ?? "OK", st.Kind == StateKind.NoResults ? "taskmgr.nomatch.clear" : "taskmgr.state." + todo, () => { _ = _shell?.PickAsync(todo); }));
        if (st.Kind == StateKind.Failed && st.Do != TaskShell.WindowsDo) buttons.Children.Add(_ui.Pill(TaskMgrLook.OpenWindows, "taskmgr.state.windows", () => { _ = _shell?.PickAsync(TaskShell.WindowsDo); }));
        if (buttons.Children.Count > 0) box.Children.Add(buttons);
        _state.Children.Add(box);
        box.DispatcherQueue.TryEnqueue(() => FrameworkElementAutomationPeer.FromElement(words)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged));
    }

    /// A first reading later than 300 ms: eight grey lines, one name for a screen reader.
    void Placeholders()
    {
        _state.Children.Clear();
        var list = new LauncherStack(AutomationControlType.ProgressBar) { Spacing = 0, Margin = new Thickness(8, 28, 8, 0) };
        TaskUi.Named(list, "Loading", "taskmgr.loading");
        for (int i = 0; i < TaskMgrLook.Placeholders; i++)
        {
            var row = new Grid { Height = 32, ColumnSpacing = 12, ColumnDefinitions = { new() { Width = new GridLength(20) }, new(), new() { Width = new GridLength(64) } } };
            Border Bar(double w, double h, int col) => TaskUi.At(new Border { Width = w, Height = h, CornerRadius = new CornerRadius(h / 2), Background = _ui.B("LvBarFillOn"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center }, 0, col);
            row.Children.Add(Bar(20, 20, 0)); row.Children.Add(Bar(110 + i * 37 % 90, 10, 1)); row.Children.Add(Bar(56, 10, 2));
            list.Children.Add(row);
        }
        _state.Children.Add(list);
    }

    // ---- the foot ----

    Grid BuildFoot()
    {
        var g = new Grid { Padding = new Thickness(16, 0, 8, 4), ColumnSpacing = 10, ColumnDefinitions = { new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto }, new(), new() { Width = GridLength.Auto } } };
        _memory = _ui.T("", 12, "LvBarInk2");
        TaskUi.Named(_memory, "", "taskmgr.memory");
        _meterFill = new Border { Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        _meter = new Border { Width = 120, Height = 4, CornerRadius = new CornerRadius(2), Background = _ui.B("LvBarFillOn"), Child = _meterFill, VerticalAlignment = VerticalAlignment.Center };
        _updates = _ui.T("", 12, "LvBarInk3");
        TaskUi.Named(_updates, "", "taskmgr.updates");
        _count = _ui.T("", 12, "LvBarInk2");
        AutomationProperties.SetLiveSetting(_count, AutomationLiveSetting.Polite);
        TaskUi.Named(_count, "", "taskmgr.count");
        foreach (var t in new[] { _memory, _updates, _count }) t.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(_memory);
        g.Children.Add(TaskUi.At(_meter, 0, 1));
        g.Children.Add(TaskUi.At(_updates, 0, 2));
        g.Children.Add(TaskUi.At(_count, 0, 3));
        var win = _ui.Pill(TaskMgrLook.OpenWindows, "taskmgr.windows", () => { _ = _shell?.PickAsync(TaskShell.WindowsDo); }, height: 26);
        win.Fills("", "LvBarFillHover");
        g.Children.Add(TaskUi.At(win, 0, 4));
        return g;
    }

    void DrawFoot()
    {
        if (_shell is not { } s) return;
        double w = _root?.ActualWidth ?? 0;
        var mem = s.World.Mem is { } m ? TaskMgrLook.Memory((long)m.Used, (long)m.Total) : null;
        Put(_memory, mem?.Words ?? "");
        _meter.Visibility = mem == null || w is > 0 and < TaskShell.NarrowTable ? Visibility.Collapsed : Visibility.Visible;
        if (mem != null)
        {
            _meterFill.Width = Math.Round(120 * mem.Fill);
            _meterFill.Background = _ui.B(mem.Warn ? "LvBarWarn" : OwnedInk.AccentKey);
            _memory.Foreground = _ui.B(mem.Warn ? "LvBarWarn" : "LvBarInk2");
        }
        Put(_updates, w is > 0 and < TaskShell.NarrowTable ? "" : TaskMgrLook.UpdatesLine(s.TickMs));
        var count = s.Page?.Table is { } t ? TaskMgrLook.CountLine(t.Found, t.Count, s.Search.Trim().Length > 0) : "";
        Put(_count, count);
        if (s.Search != _countFor) { _countFor = s.Search; TaskUi.Live(_count, count); }   // said for a search, never for each sample
        Put(_extra, s.Page?.Extra ?? "");
        static void Put(TextBlock at, string words) { if (at.Text == words) return; at.Text = words; AutomationProperties.SetName(at, words); }
    }

    // ---- keys and focus ----

    FrameworkElement? Focused() => _root?.XamlRoot is { } x ? FocusManager.GetFocusedElement(x) as FrameworkElement : null;

    /// The page's first place for the keys: its list, or what its drawing says. A list still being read gets them when it is there.
    void FocusPage()
    {
        _keysWait = false;
        if (_here?.Table is { } t) { if (t.Root.Visibility == Visibility.Visible && _shell?.State.Kind == StateKind.Ready) t.Focus(); else _keysWait = true; }
        else if (_here?.View is { } v && _here.Table == null) v.Focus();
    }

    void OnKeys(object sender, KeyRoutedEventArgs e)
    {
        _keysWait = false;                                                  // somebody uses the window: the keys stay where they are
        if (_shell is not { } s) return;
        bool ctrl = TaskTableView.Down(VirtualKey.Control), shift = TaskTableView.Down(VirtualKey.Shift), alt = TaskTableView.Down(VirtualKey.Menu);
        if (s.Asks.Now is { } ask) { AskKeys(ask, e, alt); return; }
        _restsAt = FrameNative.GetCursorPos(out var pt) ? pt : null;
        if (s.Menu != null) { _subT?.Stop(); if (MenuKeys(e)) e.Handled = true; return; }
        bool typing = e.OriginalSource is TextBox;
        if (ReferenceEquals(e.OriginalSource, _find) && !ctrl && !alt)
        {
            // the box tells of a change a moment later (TextChanged): a key pressed right after typing is for what is in it
            if (e.Key is VirtualKey.Down or VirtualKey.Enter or VirtualKey.Escape && _find.Text != s.Search) s.SetSearch(_find.Text);
            ShellAsk? did = e.Key switch { VirtualKey.Down or VirtualKey.Enter => s.SearchDown(), VirtualKey.Escape => s.SearchEscape(), _ => null };
            if (did is { } a) { e.Handled = true; Answer(a); return; }
        }
        if (!ctrl && !alt && e.Key is VirtualKey.Up or VirtualKey.Down && RailStep(e.Key == VirtualKey.Down ? 1 : -1)) { e.Handled = true; return; }
        if (KeyName(e.Key) is not { } key) return;
        bool f = key.Length > 1 && key[0] == 'F' && char.IsAsciiDigit(key[1]);
        if (!(ctrl || alt || f || key == "Escape")) return;                 // plain keys are the list's, the box's, the button's
        if (typing && ctrl && !alt && key is "A" or "C" or "V" or "X" or "Z" or "Y") return;
        var ans = s.Press(new KeyPress(key, ctrl, shift, alt));
        if (ans == ShellAsk.None) return;
        e.Handled = true;
        Answer(ans);
    }

    void Answer(ShellAsk a)
    {
        if (a == ShellAsk.FocusSearch) { _find.Focus(FocusState.Programmatic); _find.SelectAll(); }
        else if (a == ShellAsk.FocusTable) FocusPage();
    }

    bool RailStep(int by)
    {
        if (Focused() is not TaskButton b) return false;
        int at = _railRows.FindIndex(r => ReferenceEquals(r.Button, b));
        if (at < 0) return false;
        _railRows[Math.Clamp(at + by, 0, _railRows.Count - 1)].Button.Focus(FocusState.Keyboard);
        return true;
    }

    internal static string? KeyName(VirtualKey k) => k switch
    {
        >= VirtualKey.A and <= VirtualKey.Z => ((char)k).ToString(),
        >= VirtualKey.Number0 and <= VirtualKey.Number9 => ((char)k).ToString(),
        >= VirtualKey.F1 and <= VirtualKey.F12 => "F" + ((int)k - (int)VirtualKey.F1 + 1).ToString(CultureInfo.InvariantCulture),
        VirtualKey.Tab => "Tab", VirtualKey.Escape => "Escape", VirtualKey.Delete => "Delete", VirtualKey.Enter => "Enter",
        VirtualKey.Left => "Left", VirtualKey.Right => "Right", VirtualKey.Up => "Up", VirtualKey.Down => "Down",
        _ => null,
    };

    // ---- life ----

    void LevPlace() { if (_lev != null) PlaceLev(_lev, _root); }

    /// Where a panel stands on its display: its wallpaper is drawn from there.
    void PlaceLev(LevitatePanel lev, FrameworkElement at)
    {
        if (_win == null || at.ActualWidth <= 0) return;
        var a = _win.AppWindow;
        var area = DisplayAreaOf(a);
        if (area == null) return;
        double s = _scale;
        var o = area.OuterBounds;
        var p = ReferenceEquals(at, _root) ? default : at.TransformToVisual(_root).TransformPoint(default);
        lev.Place(o.Width / s, o.Height / s, (a.Position.X - o.X) / s + p.X, (a.Position.Y - o.Y) / s + p.Y, at.ActualWidth, at.ActualHeight, _dark);
    }

    static Microsoft.UI.Windowing.DisplayArea? DisplayAreaOf(Microsoft.UI.Windowing.AppWindow a) =>
        Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(a.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);

    /// The window's own brushes take the theme's colours in place; nothing is made again.
    void ShellTheme()
    {
        _ui.Theme(_dark);
        _railLev?.Theme(_dark);
        foreach (var f in _floats) f.Lev.Theme(_dark);
        var close = _caption.Children[^1] is TaskButton { Plate.Child: TextBlock x } ? x.Foreground : null;
        _ctx.Log.Line("theme " + (_dark ? "dark" : "light") + ": title ink " + Hex(_title.Foreground) + ", Close ink " + Hex(close) + $" ({_ui.Ink.Count} brushes repainted in place)");
        static string Hex(Brush? b) => b is SolidColorBrush c ? OwnedInk.Hex(c.Color) : "none";
    }

    /// The shell is let go: nothing is read or answered any more. What is on screen stays for the way out.
    void ForgetShell()
    {
        _readingT?.Stop(); _readingT = null; _subT?.Stop(); _subT = null;
        if (_shell is not { } s) return;
        _shell = null;
        s.Changed -= OnShell; s.Asks.Changed -= OnAsk;
        if (_here != null) { _here.Table?.Show(false); _here.View?.Hidden(); _here = null; }
        _rest = null;
        s.Close();
        foreach (var f in _floats) f.Lev.Release();
        _floats.Clear(); _menus.Clear(); _ask = null;
        _railLev?.Release(); _railLev = null;
    }

    /// A page's list and drawing are gone for good.
    void LetGo(string id, PageHold hold)
    {
        try { hold.Table?.LetGo(); }
        catch (Exception e) when (e is not OutOfMemoryException) { _ctx.Log.Line($"page {id} did not let go of its list: {Brief(e)}"); }
        hold.Table = null; hold.View = null;
        hold.Root.Children.Clear();
    }

    /// The window is closed: its pages go with it.
    void Emptied()
    {
        foreach (var (id, hold) in _pages) LetGo(id, hold);
        _pages.Clear(); _railRows.Clear(); _back = null; _menu = null;
        WindowTies.Empty(_root, _panel, _panelGrid, _body, _header, _middle, _area, _state, _over, _rail, _railHost, _findPlate, _railCatch, _caption, _bar, _notes);
    }
}
