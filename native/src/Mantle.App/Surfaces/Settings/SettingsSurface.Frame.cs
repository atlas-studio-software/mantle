using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Settings;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Platform;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace Mantle.App.Surfaces.SettingsIsland;

/// <summary>The window's frame round a page: the sidebar, the header (back, where you are, the find field, Minimise and
/// Close), the scrolling page with its links, cards and foot, and what a search found. <see cref="Draw"/> puts the model's
/// newest view on it and touches only what changed.</summary>
internal sealed partial class SettingsSurface
{
    LauncherStack _side = null!;
    readonly Dictionary<string, (ToggleButton Button, Ellipse Dot)> _sideBtns = new();
    IReadOnlyList<SideItem>? _sideDrawn;
    StackPanel _crumb = null!, _page = null!, _links = null!, _cards = null!, _foot = null!;
    IReadOnlyList<string>? _crumbDrawn;
    IReadOnlyList<PageLink>? _linksDrawn;
    IReadOnlyList<MoreLink>? _moreDrawn;
    Found? _foundDrawn;
    TextBox _q = null!;
    Button _back = null!, _clear = null!, _retry = null!;
    TextBlock _help = null!, _downWords = null!, _saidWords = null!, _notSearched = null!;
    Border _said = null!, _fault = null!;
    TextBlock _faultWords = null!;
    string? _faultPart, _faultWhy, _faultLogged;                           // the first part the newest drawing could not draw, and why
    bool _mended;                                                          // a test's made-up fault ends with "Try again"
    StackPanel _down = null!;
    Blocks _found = null!;
    StackPanel _foundNone = null!;
    ScrollViewer _scroll = null!;
    DispatcherQueueTimer? _slow, _fade;
    string _lastQ = "";
    int _qPending, _turn = -1;
    double? _wantScroll;
    string? _mark, _cardsSig, _sideAt;
    bool _waits;                                                           // a row of the page still waits for its first answer
    bool _late;                                                            // the page's first answers are taking over 300 ms

    static double FindW(double w) => Math.Clamp((w - SideDip) * .34, 180, 280);

    Grid Body()
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SideDip) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderDip) });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ---- the sidebar ----
        var title = Words(SettingsModel.Title, 16, strong: true);
        title.FontFamily = Font("LvFontDisplay");
        title.Margin = new Thickness(16, 0, 8, 0);
        AutomationProperties.SetAutomationId(title, "settings.title");
        g.Children.Add(title);
        _side = new LauncherStack(AutomationControlType.List) { Spacing = 2, Padding = new Thickness(8, 4, 8, 16) };
        Named(_side, "settings.side", "Sections");
        var sideScroll = new ScrollViewer { Content = _side, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, IsTabStop = false };
        Grid.SetRow(sideScroll, 1); Grid.SetRowSpan(sideScroll, 2);
        g.Children.Add(sideScroll);
        var edge = new Border { Width = 1, Background = B("LvBarHair"), HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetRowSpan(edge, 3);
        g.Children.Add(edge);

        // ---- the header ----
        var head = new Grid { ColumnSpacing = 8, Padding = new Thickness(8, 0, Air, 0) };
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto }) head.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        _back = IconButton("\uE72B", 32, 14, "Back", "settings.back");
        _back.Click += (_, _) => SettingsDesk.Do(m => m.Back());
        _crumb = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(_crumb, "settings.crumb");
        Grid.SetColumn(_crumb, 1);
        var field = Field();
        Grid.SetColumn(field, 2);
        var min = IconButton("\uE921", 32, 12, "Minimise", "settings.min");
        min.Click += (_, _) => { if (_win?.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter p) p.Minimize(); };
        Grid.SetColumn(min, 3);
        var close = IconButton("\uE8BB", 32, 12, "Close", "settings.close");
        close.Click += (_, _) => CloseNow("Close", told: false);
        Grid.SetColumn(close, 4);
        foreach (var c in new UIElement[] { _back, _crumb, field, min, close }) head.Children.Add(c);
        Grid.SetColumn(head, 1);
        g.Children.Add(head);

        // ---- one line for what could not be done ----
        _saidWords = Words("", 12, "LvBarWarn");
        AutomationProperties.SetAutomationId(_saidWords, "settings.said");
        var hush = IconButton("\uE8BB", 28, 10, "Dismiss", "settings.said.close");
        hush.Click += (_, _) => SettingsDesk.Do(m => m.Hush());
        var saidGrid = new Grid { ColumnSpacing = 10 };
        saidGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        saidGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        saidGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_saidWords, 1); Grid.SetColumn(hush, 2);
        saidGrid.Children.Add(Glyph("\uE7BA", 14, "LvBarWarn")); saidGrid.Children.Add(_saidWords); saidGrid.Children.Add(hush);
        _said = new Border { Background = B("LvBarFillOn"), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 6, 6, 6), Margin = new Thickness(24, 0, 24, 8), MaxWidth = PageDip, Child = saidGrid, Visibility = Visibility.Collapsed };
        // ---- and one for a part Mantle could not draw ----
        _faultWords = Words("", 12, "LvBarWarn");
        AutomationProperties.SetAutomationId(_faultWords, "settings.broken");
        var again = Pill("Try again", "settings.broken.again");
        again.Click += (_, _) => { _mended = true; Draw(); };                                   // the part was forgotten when it failed, so this makes it anew
        var faultGrid = new Grid { ColumnSpacing = 10 };
        faultGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        faultGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(again, 1);
        faultGrid.Children.Add(_faultWords); faultGrid.Children.Add(again);
        _fault = new Border { Background = B("LvBarFillOn"), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 6, 6, 6), Margin = new Thickness(24, 0, 24, 8), MaxWidth = PageDip, Child = faultGrid, Visibility = Visibility.Collapsed };
        var lines = new StackPanel { Children = { _said, _fault } };
        Grid.SetColumn(lines, 1); Grid.SetRow(lines, 1);
        g.Children.Add(lines);

        // ---- the page ----
        _help = Words("", 12, "LvBarInk2");
        _help.Margin = new Thickness(16, 0, 16, 4);
        AutomationProperties.SetAutomationId(_help, "settings.help");
        _downWords = Words("");
        AutomationProperties.SetAutomationId(_downWords, "settings.down");
        _retry = Pill("Try again", "settings.retry");
        _retry.HorizontalAlignment = HorizontalAlignment.Left;
        _retry.Click += (_, _) => SettingsDesk.Do(m => m.Retry());
        _down = new StackPanel { Spacing = 10, Margin = new Thickness(16, 12, 16, 12), Visibility = Visibility.Collapsed, Children = { _downWords, _retry } };
        _links = new StackPanel { Spacing = 2 };
        _cards = new StackPanel();
        _foot = new StackPanel { Spacing = 2 };
        _notSearched = Words("", 12, "LvBarWarn");
        _notSearched.Margin = new Thickness(16, 8, 16, 4);
        AutomationProperties.SetAutomationId(_notSearched, "settings.notsearched");
        _found = new Blocks { Est = 50 };
        Named(_found, "settings.list", "Results");
        _foundNone = new StackPanel { Spacing = 10, Margin = new Thickness(16, 12, 16, 12), Visibility = Visibility.Collapsed };
        _page = new StackPanel { MaxWidth = PageDip, Padding = new Thickness(0, 4, 0, 32), Children = { _help, _down, _links, _cards, _notSearched, _foundNone, _found, _foot } };
        // the grid between: directly in a ScrollViewer a MaxWidth panel is moved right in a window wider than the page, and its switches are cut off
        _scroll = new ScrollViewer { Content = new Grid { Children = { _page } }, Padding = new Thickness(24, 0, 24, 0), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Disabled, IsTabStop = false };
        AutomationProperties.SetAutomationId(_scroll, "settings.page");
        _found.Watch(_scroll);
        _scroll.ViewChanged += (_, e) =>
        {
            if (e.IsIntermediate || _closing) return;
            double y = _scroll.VerticalOffset;
            if (_wantScroll == null) SettingsDesk.Do(m => m.Scrolled(y));
        };
        // the ScrollViewer uses the wheel up itself, so a plain handler would never hear it
        _scroll.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, _) => _wantScroll = null), true);
        Grid.SetColumn(_scroll, 1); Grid.SetRow(_scroll, 2);
        g.Children.Add(_scroll);
        return g;
    }

    /// The find field in the header: 36 tall, radius 8, the search icon at 12, its own clear button.
    Grid Field()
    {
        _q = new TextBox
        {
            VerticalAlignment = VerticalAlignment.Center, FontSize = 13, BorderThickness = new Thickness(0), Padding = new Thickness(0), MinHeight = 0, MinWidth = 0,
            IsSpellCheckEnabled = false, IsTextPredictionEnabled = false, PlaceholderText = SettingsPage.FindPlaceholder, Text = _lastQ, FontFamily = Font("LvFontText"),
        };
        FieldKeys(_q, "");
        var q = _q;
        q.Loaded += (_, _) => HideTemplateClear(q);
        q.TextChanging += (_, e) => { if (e.IsContentChanging) Typed(q); };
        Named(q, "settings.find", SettingsPage.FindPlaceholder);
        _clear = IconButton("\uE8BB", 28, 10, "Clear", "settings.find.clear");
        _clear.IsTabStop = false;
        _clear.Visibility = Visibility.Collapsed;
        _clear.Click += (_, _) => { _q.Text = ""; _q.Focus(FocusState.Programmatic); };
        var g = new Grid { Height = 36, Width = FindW(WDip), ColumnSpacing = 8, Padding = new Thickness(12, 0, 4, 0), CornerRadius = new CornerRadius(8), Background = B("LvBarFillOn"), VerticalAlignment = VerticalAlignment.Center };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_q, 1); Grid.SetColumn(_clear, 2);
        g.Children.Add(Glyph("\uE721", 14)); g.Children.Add(_q); g.Children.Add(_clear);
        g.Tapped += (_, _) => q.Focus(FocusState.Pointer);
        return g;
    }

    void Typed(TextBox q)
    {
        string t = q.Text;
        _clear.Visibility = t.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!ReferenceEquals(q, _q) || t == _lastQ) return;
        _lastQ = t;
        _qPending++;                                                       // until the model has it, its older query is not put back
        SettingsDesk.Do(m =>
        {
            m.Search(t);
            _ctx.Dispatcher.TryEnqueue(() => { if (--_qPending == 0) DrawSoon(); });
        });
    }

    void Sized()
    {
        if (_q.Parent is Grid g) g.Width = FindW(_root.ActualWidth);
        _found.Look();
        foreach (var c in _rows.Values) c.Sized();
    }

    // ---- drawing ----

    void Draw()
    {
        if (_win == null || SettingsDesk.View is not { } v) return;
        bool turned = v.Turn != _turn;
        bool had = turned && _turn >= 0 && Has(_page);
        if (turned)
        {
            _turn = v.Turn;
            _wantScroll = v.Scroll;
            _mark = v.Mark;
            _late = false;
            _slow?.Stop();
        }
        bool search = v.Found != null;
        _faultPart = _faultWhy = null;
        Part("The sidebar", () => DrawSide(v), () => { _sideDrawn = null; _sideAt = null; });
        Part("The header", () => DrawHead(v), () => _crumbDrawn = null);
        Part("A message", () => { DrawSaid(v.Said); Text(_help, search ? "" : v.Help); DrawDown(v); }, () => { _saidWords.Text = ""; _downWords.Text = ""; });
        Part("What was found", () => { if (search) DrawFound(v); else NoFound(); }, () =>
        {
            _foundDrawn = null;
            _found.Set(Array.Empty<Blocks.Cell>());
            _foundNone.Children.Clear();
            _found.Visibility = _foundNone.Visibility = Visibility.Collapsed;
        });
        Part("The list of pages", () => DrawLinks(search ? Array.Empty<PageLink>() : v.Links), () => _linksDrawn = null);
        Part("The settings of this page", () => DrawCards(search || v.Down != null ? null : v.Page, turned), () => { _slow?.Stop(); _cards.Children.Clear(); ForgetRows(); });
        Part("The links under the page", () => DrawFoot(search ? Array.Empty<MoreLink>() : v.More), () => _moreDrawn = null);
        Part("The place you were at", () =>
        {
            ScrollBack(turned);
            MarkRow();
            if (had && !Has(_page) && _mark == null) (FocusManager.FindFirstFocusableElement(_page) as Control ?? _back).Focus(FocusState.Programmatic);
        }, () => { _wantScroll = null; _mark = null; });
        DrawFault();
        if (_faultPart == null && (search || v.Down != null || (v.Page is { } p ? p.Cards.Count > 0 && !_waits : v.Links.Count > 0))) _timing?.Rows();   // NOTE-907; a section that opens on its list of pages has that list as its rows
    }

    /// <summary>One part of the window. One that throws is logged with its name, says so on screen, and is forgotten so that
    /// the next drawing makes it anew; the other parts are drawn all the same.</summary>
    void Part(string name, Action draw, Action forget)
    {
        try
        {
            if (_ctx.Test && !_mended && Environment.GetEnvironmentVariable("MANTLE_TEST_SETTINGS_DRAWFAIL") == name) throw new SaidException("a made-up fault");
            draw();
            return;
        }
        catch (Exception x) when (x is not OutOfMemoryException)
        {
            string line = $"{name} could not be drawn: {PlatformWords.Kind(x)}";
            if (_faultLogged != line) { _faultLogged = line; _ctx.Log.Line($"{name} could not be drawn: {PlatformWords.Trace(x)}"); }   // not once per drawing
            if (_faultPart == null) (_faultPart, _faultWhy) = (name, PlatformWords.Why(x));
        }
        try { forget(); }
        catch (Exception x) when (x is not OutOfMemoryException) { _ctx.Log.Line($"{name} could not be cleared: {PlatformWords.Kind(x)}"); }
    }

    void DrawFault()
    {
        string words = _faultPart == null ? "" : $"{_faultPart} could not be shown: {_faultWhy}";
        if (_faultWords.Text == words) return;
        _faultWords.Text = words;
        _fault.Visibility = words.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (words.Length > 0) Announce(_faultWords); else { _faultLogged = null; _ctx.Log.Line("everything is drawn again"); }
    }

    static void Text(TextBlock t, string? s)
    {
        if (t.Text != (s ?? "")) t.Text = s ?? "";
        t.Visibility = string.IsNullOrEmpty(s) ? Visibility.Collapsed : Visibility.Visible;
    }

    DependencyObject? Focused() => _root.XamlRoot is { } x ? FocusManager.GetFocusedElement(x) as DependencyObject : null;

    internal bool Has(DependencyObject parent)
    {
        for (var f = Focused(); f != null; f = VisualTreeHelper.GetParent(f)) if (ReferenceEquals(f, parent)) return true;
        return false;
    }

    void DrawSide(WindowView v)
    {
        if (_sideDrawn == null || !_sideDrawn.Select(s => (s.Id, s.Title, s.Icon, s.Group)).SequenceEqual(v.Side.Select(s => (s.Id, s.Title, s.Icon, s.Group))))
        {
            _side.Children.Clear();
            _sideBtns.Clear();
            SectionGroup? group = null;
            foreach (var s in v.Side)
            {
                if (s.Group != group && s.Group != SectionGroup.Home)
                {
                    var h = Head(s.Group == SectionGroup.Windows ? "Windows" : "Mantle");
                    h.Margin = new Thickness(12, 12, 8, 4);
                    _side.Children.Add(h);
                }
                group = s.Group;
                _side.Children.Add(SideButton(s));
            }
            _sideAt = null;
        }
        if (!ReferenceEquals(_sideDrawn, v.Side))
            foreach (var s in v.Side)
            {
                var (b, dot) = _sideBtns[s.Id];
                dot.Visibility = s.Dot != null ? Visibility.Visible : Visibility.Collapsed;
                AutomationProperties.SetItemStatus(b, s.Dot ?? "");
                ToolTipService.SetToolTip(b, s.Dot);
            }
        _sideDrawn = v.Side;
        string at = v.Found != null ? "" : v.At.Section;
        if (at == _sideAt) return;
        _sideAt = at;
        foreach (var (id, (b, _)) in _sideBtns) b.IsChecked = id == at;
        bool on = _sideBtns.TryGetValue(at, out var cur);
        if (on) SideStop(cur.Button, _sideBtns.Values.FirstOrDefault(x => x.Button.FocusState != FocusState.Unfocused).Button?.FocusState);
        else if (_sideBtns.Count > 0) SideStop(_sideBtns[v.Side[0].Id].Button, null);
        if (on) cur.Button.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }

    /// <summary>The sidebar is one stop of Tab. XAML refuses the focus to a button that is not a stop, without a word, so a
    /// button is the stop first, then has the focus, and only then the others are none.</summary>
    void SideStop(ToggleButton to, FocusState? focus)
    {
        to.IsTabStop = true;
        if (focus is { } f && to.FocusState == FocusState.Unfocused) to.Focus(f);
        foreach (var (b, _) in _sideBtns.Values) if (!ReferenceEquals(b, to)) b.IsTabStop = false;
    }

    ToggleButton SideButton(SideItem s)
    {
        var g = new Grid { Height = 36, ColumnSpacing = 12, Padding = new Thickness(12, 0, 12, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var words = Words(s.Title);
        words.TextWrapping = TextWrapping.NoWrap; words.TextTrimming = TextTrimming.CharacterEllipsis;
        var dot = new Ellipse { Width = 6, Height = 6, Fill = B("LvBarWarn"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(words, 1); Grid.SetColumn(dot, 2);
        g.Children.Add(Glyph(SettingsLook.Glyph(s.Icon) ?? "\uE713")); g.Children.Add(words); g.Children.Add(dot);
        ToggleButton b = null!;
        b = Pressable(g, 8, () => { b.IsChecked = _sideAt == s.Id; SettingsDesk.Do(m => m.Go(new Place(s.Id))); }, on: "LvBarFillOn", onHover: "LvBarFillStrong");
        _sideBtns[s.Id] = (b, dot);
        return Named(b, "settings.side." + s.Id, s.Title);
    }

    void DrawHead(WindowView v)
    {
        if (_back.IsEnabled != v.CanBack) { _back.IsEnabled = v.CanBack; _back.Opacity = v.CanBack ? 1 : .45; }
        if (_qPending == 0 && v.Query != _lastQ) { _lastQ = v.Query; _q.Text = v.Query; _q.SelectionStart = v.Query.Length; }
        IReadOnlyList<string> crumb = v.Found != null ? new[] { "Results for \u201C" + v.Query + "\u201D" } : v.Crumb.Count > 0 ? v.Crumb : new[] { v.Title };
        if (_crumbDrawn != null && _crumbDrawn.SequenceEqual(crumb)) return;
        _crumbDrawn = crumb;
        _crumb.Children.Clear();
        for (int i = 0; i < crumb.Count; i++)
        {
            bool last = i == crumb.Count - 1;
            if (last)
            {
                var t = Words(crumb[i], 16, strong: true);
                t.FontFamily = Font("LvFontDisplay"); t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis;
                AutomationProperties.SetAutomationId(t, "settings.heading");
                AutomationProperties.SetHeadingLevel(t, AutomationHeadingLevel.Level1);
                _crumb.Children.Add(t);
                continue;
            }
            string section = v.At.Section;
            var b = Ring(new Button { Content = new TextBlock { Text = crumb[i], FontSize = 16, FontFamily = Font("LvFontDisplay") }, Padding = new Thickness(6, 2, 6, 3), MinWidth = 0, MinHeight = 0, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(6) });
            Dress(b, "", "LvBarInk2", hoverInk: "LvBarInk");
            b.Click += (_, _) => SettingsDesk.Do(m => m.Go(new Place(section)));
            _crumb.Children.Add(Named(b, "settings.crumb." + i, crumb[i]));
            _crumb.Children.Add(Glyph("\uE76C", 10));
        }
        _crumb.UpdateLayout();
        DragRegions();
    }

    void DrawSaid(string? said)
    {
        if (string.IsNullOrEmpty(said)) { _said.Visibility = Visibility.Collapsed; _saidWords.Text = ""; return; }
        if (_saidWords.Text == said) return;
        _saidWords.Text = said;
        _said.Visibility = Visibility.Visible;
        Announce(_saidWords);
    }

    void DrawDown(WindowView v)
    {
        bool failed = v.Found == null && v.Page is { Failed: true }, down = v.Found == null && v.Down != null;
        _down.Visibility = failed || down ? Visibility.Visible : Visibility.Collapsed;
        if (_downWords.Text != (v.Down ?? "")) { _downWords.Text = v.Down ?? ""; if (down) Announce(_downWords); }
        _downWords.Visibility = down ? Visibility.Visible : Visibility.Collapsed;
        bool again = v.Page is { Retrying: true };
        _retry.IsEnabled = !again;
        _retry.Opacity = again ? .6 : 1;
        AutomationProperties.SetItemStatus(_retry, again ? "Working" : "");
    }

    void DrawLinks(IReadOnlyList<PageLink> links)
    {
        if (ReferenceEquals(_linksDrawn, links) || (_linksDrawn != null && _linksDrawn.SequenceEqual(links))) return;
        _linksDrawn = links;
        _links.Children.Clear();
        foreach (var l in links)
            _links.Children.Add(LinkRow($"settings.page.{l.Section}.{l.Page}", SettingsLook.Glyph(l.Icon), l.Title, l.Help, "\uE76C",
                () => SettingsDesk.Do(m => m.Go(new Place(l.Section, l.Page))), warn: l.Down));
    }

    void DrawFoot(IReadOnlyList<MoreLink> more)
    {
        if (ReferenceEquals(_moreDrawn, more) || (_moreDrawn != null && _moreDrawn.SequenceEqual(more))) return;
        _moreDrawn = more;
        _foot.Children.Clear();
        int n = 0;
        foreach (var (head, set, glyph) in new[] { ("Related settings", more.Where(m => m.To != null), "\uE76C"), ("More in Windows Settings", more.Where(m => m.To == null), "\uE8A7") })
        {
            bool first = true;
            foreach (var l in set)
            {
                if (first) { first = false; _foot.Children.Add(Head(head)); }
                _foot.Children.Add(LinkRow("settings.more." + n++, null, l.Label, null, glyph, () => SettingsDesk.Do(m => m.Follow(l.To, l.Uri)), 40));
            }
        }
    }

    /// <summary>The rows, in their cards. A row that is the same object as before is not touched; the order or the rows
    /// themselves changing adds, takes out and moves only what differs. A row that stays is never taken out: for as long as it
    /// is out it has no focus and no place, and an arrow press that comes just then goes nowhere (saving a setting can add its
    /// Reset row, so that is right after a person chose something).</summary>
    void DrawCards(PageView? page, bool turned)
    {
        if (page == null) { _cardsSig = null; if (_cards.Children.Count > 0) { _cards.Children.Clear(); ForgetRows(); } return; }
        string sig = page.Section + "/" + page.Page + "\n" + string.Join("\n", page.Cards.Select(c => c.Title + "\t" + string.Join("\t", c.Rows.Select(r => r.Id + ":" + r.Def.GetType().Name + (r.Segmented ? "s" : "")))));
        bool waiting = _waits = page.Rows.Any(r => r.Waiting);
        if (sig != _cardsSig)
        {
            if (turned || _cardsSig == null || !_cardsSig.StartsWith(page.Section + "/" + page.Page + "\n", StringComparison.Ordinal)) ForgetRows();
            string? at = _rows.FirstOrDefault(p => Has(p.Value.Root)).Key;
            var keys = Keys();
            _cardsSig = sig;
            var used = new HashSet<string>();
            var old = _cards.Children.OfType<StackPanel>().ToList();
            var cards = new List<(StackPanel Stack, List<UIElement> Want)>();
            foreach (var card in page.Cards)
            {
                var want = new List<UIElement>();
                foreach (var r in card.Rows)
                {
                    used.Add(r.Id);
                    want.Add(RowFor(r, _rows).Root);
                }
                // the card it was: the first one that holds one of these rows
                var stack = old.Find(s => want.Any(s.Children.Contains));
                if (stack != null) old.Remove(stack);
                else stack = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 0, 4) };
                if (!string.IsNullOrEmpty(card.Title))
                {
                    var h = stack.Children.OfType<FrameworkElement>().FirstOrDefault(e => e.Tag is CardTitle t && t.Text == card.Title);
                    if (h == null) { h = Head(card.Title); h.Tag = new CardTitle(card.Title); AutomationProperties.SetHeadingLevel(h, AutomationHeadingLevel.Level2); }
                    want.Insert(0, h);
                }
                cards.Add((stack, want));
            }
            // out first, everywhere: a row that goes to another card has to have left the one it was in
            foreach (var s in old) s.Children.Clear();
            foreach (var (stack, want) in cards) Leave(stack, want);
            foreach (var (stack, want) in cards) Place(stack, want);
            Place(_cards, cards.ConvertAll(c => (UIElement)c.Stack));
            foreach (var id in _rows.Keys.Where(k => !used.Contains(k)).ToList()) { _rows[id].Gone(); _rows.Remove(id); }
            if (at != null && _rows.TryGetValue(at, out var keep)) KeysBack(keep, keys);
        }
        foreach (var r in page.Cards.SelectMany(c => c.Rows)) _rows[r.Id].Put(r);
        // placeholder bars only when the first answers take over 300 ms (one timer, running only while something waits)
        if (!waiting) { _slow?.Stop(); return; }
        if (_late || _slow is { IsRunning: true }) return;
        _slow ??= _ctx.Dispatcher.CreateTimer();
        _slow.Interval = TimeSpan.FromMilliseconds(SettingsPage.LoadingMs);
        _slow.IsRepeating = false;
        _slow.Tick -= OnSlow; _slow.Tick += OnSlow;
        _slow.Start();
    }

    sealed record CardTitle(string Text);

    /// What is not wanted leaves the panel; the rest stays as it is.
    static void Leave(Panel p, List<UIElement> want)
    {
        for (int i = p.Children.Count - 1; i >= 0; i--) if (!want.Contains(p.Children[i])) p.Children.RemoveAt(i);
    }

    /// The panel holds exactly these, in this order, and whatever already stands where it belongs is not touched.
    static void Place(Panel p, List<UIElement> want)
    {
        Leave(p, want);
        for (int i = 0; i < want.Count; i++)
        {
            int at = p.Children.IndexOf(want[i]);
            if (at == i) continue;
            if (at >= 0) p.Children.RemoveAt(at);
            p.Children.Insert(i, want[i]);
        }
    }

    /// The control that has the keys, and how it got them: asked before rows are moved, because a row that is moved loses them.
    (Control? On, FocusState How) Keys() => Focused() is Control c ? (c, c.FocusState) : (null, FocusState.Unfocused);

    /// A row that had to be moved gets its keys back, on the very control that had them; one made anew takes them its own way.
    void KeysBack(RowCtl row, (Control? On, FocusState How) was)
    {
        if (Has(row.Root)) return;                                           // it never lost them
        for (DependencyObject? p = was.On; p != null; p = VisualTreeHelper.GetParent(p))
            if (ReferenceEquals(p, row.Root) && was.On!.Focus(was.How == FocusState.Unfocused ? FocusState.Programmatic : was.How)) return;
        row.Focus();
    }

    void OnSlow(DispatcherQueueTimer t, object o)
    {
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
        if (!_shown) return;
        _late = true;
        foreach (var r in _rows.Values) r.Late();
    }

    void ForgetRows()
    {
        foreach (var r in _rows.Values) r.Gone();
        _rows.Clear();
        _cardsSig = null;
    }

    /// Everything drawn is forgotten (the window went); the model still has it all.
    void ForgetFrame()
    {
        StopTimers();
        ForgetRows();
        _brushes.Clear();
        _sideBtns.Clear();
        _sideDrawn = null; _crumbDrawn = null; _linksDrawn = null; _moreDrawn = null; _foundDrawn = null; _sideAt = null;
        _faultLogged = null;
        _turn = -1;
    }

    void StopTimers() { _slow?.Stop(); _fade?.Stop(); }

    void ScrollBack(bool turned)
    {
        if (_wantScroll is not { } y) return;
        if (_mark != null) { if (turned) _scroll.ChangeView(null, 0, null, true); _wantScroll = null; return; }
        _scroll.UpdateLayout();
        _scroll.ChangeView(null, y, null, true);
        if (y <= _scroll.ScrollableHeight || SettingsDesk.View?.Page?.Rows.Any(r => r.Waiting) != true) _wantScroll = null;
    }

    /// The row a search or a link jumped to: brought into view, focused, and lit for a moment.
    void MarkRow()
    {
        if (_mark == null || !_rows.TryGetValue(_mark, out var c) || c.V.Waiting) return;   // a waiting row cannot take the focus yet
        _mark = null;
        _scroll.UpdateLayout();
        c.Root.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = .3, AnimationDesired = !LevitateMotion.Reduced() });
        c.Focus();
        c.Mark.Opacity = 1;
        _fade ??= _ctx.Dispatcher.CreateTimer();
        _fade.Stop();
        _fade.Interval = TimeSpan.FromMilliseconds(1600);
        _fade.IsRepeating = false;
        _fade.Tick -= OnFade; _fade.Tick += OnFade;
        _fade.Start();
    }

    void OnFade(DispatcherQueueTimer t, object o)
    {
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
        if (_shown) foreach (var r in _rows.Values) r.Mark.Opacity = 0;
    }

    // ---- what was found ----

    void NoFound()
    {
        if (_foundDrawn == null && _found.Visibility == Visibility.Collapsed) return;
        _foundDrawn = null;
        _found.Set(Array.Empty<Blocks.Cell>());
        _found.Visibility = Visibility.Collapsed;
        _foundNone.Visibility = Visibility.Collapsed;
        Text(_notSearched, null);
    }

    void DrawFound(WindowView v)
    {
        Text(_notSearched, v.NotSearched);
        var f = v.Found!;
        if (_foundDrawn != null && f.None == _foundDrawn.None && f.All.SequenceEqual(_foundDrawn.All) && _foundNone.Tag as string == v.Query) { _foundDrawn = f; return; }
        _foundDrawn = f;
        var cells = new List<Blocks.Cell>();
        foreach (var (head, finds) in new[] { ("In Mantle Settings", f.Mantle), ("Windows Settings", f.Windows) })
        {
            if (finds.Count == 0) continue;
            cells.Add(new("head " + head, head, () => Head(head)) { Height = 38 });
            foreach (var x in finds)
            {
                var mark = SettingsSearch.Marked(x.Label, v.Query);
                cells.Add(new(x.Id, (x, mark), () => LinkRow("settings.found." + x.Id, FindGlyph(x), x.Label, x.Sub, x.InWindows ? "\uE8A7" : null, () => SettingsDesk.Do(m => m.Follow(x.To, x.Uri)), 50, mark: mark)));
            }
        }
        _found.Set(cells);
        _found.Visibility = cells.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _foundNone.Visibility = f.None ? Visibility.Visible : Visibility.Collapsed;
        _foundNone.Tag = v.Query;
        _foundNone.Children.Clear();
        if (!f.None) return;
        var none = Words($"Nothing in Mantle Settings matches {v.Query}.");
        AutomationProperties.SetAutomationId(none, "settings.nomatch");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var win = Pill("Search Windows Settings", "settings.nomatch.windows", glyph: "\uE8A7");
        win.Click += (_, _) => SettingsDesk.Do(m => m.OpenWindows("ms-settings:"));
        var clear = Pill("Clear", "settings.nomatch.clear");
        clear.Click += (_, _) => { _q.Text = ""; _q.Focus(FocusState.Programmatic); };
        buttons.Children.Add(win); buttons.Children.Add(clear);
        _foundNone.Children.Add(none); _foundNone.Children.Add(buttons);
        Announce(none);
    }

    static string FindGlyph(Find f) => f.Kind switch
    {
        FindKind.Shortcut => "\uE765", FindKind.Feature or FindKind.Option => "\uE71D", FindKind.Windows => "\uE782", FindKind.Section or FindKind.Page => "\uE8FD", _ => "\uE713",
    };

    // ---- the keyboard ----

    static bool Held(VirtualKey k) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);

    /// <summary>Ctrl+F the field; Alt+Left and Alt+Right where you were; Down out of the field into what is under it; the
    /// arrows by row in a page and in the sidebar; Home, End, PageUp, PageDown. Esc empties the field, closes an open
    /// dropdown, and otherwise does nothing (a window is closed by its button or Alt+F4).</summary>
    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        bool ctrl = Held(VirtualKey.Control), alt = e.KeyStatus.IsMenuKeyDown;
        var f = Focused();
        if (ctrl && !alt && e.Key == VirtualKey.F) { _q.Focus(FocusState.Keyboard); _q.SelectAll(); e.Handled = true; return; }
        if (alt && e.Key is VirtualKey.Left or VirtualKey.Right && alt)
        {
            if (e.Key == VirtualKey.Left) SettingsDesk.Do(m => m.Back()); else SettingsDesk.Do(m => m.Forward());
            e.Handled = true;
            return;
        }
        if (e.Key is VirtualKey.GoBack or VirtualKey.GoForward)               // a keyboard's own back and forward keys
        {
            if (e.Key == VirtualKey.GoBack) SettingsDesk.Do(m => m.Back()); else SettingsDesk.Do(m => m.Forward());
            e.Handled = true;
            return;
        }
        if (ctrl || alt) return;
        if (ReferenceEquals(f, _q))
        {
            if (e.Key == VirtualKey.Escape && _q.Text.Length > 0) { _q.Text = ""; e.Handled = true; }
            else if (e.Key == VirtualKey.Down) e.Handled = FocusFirst(_page);
            else if (e.Key == VirtualKey.Enter && (_qPending > 0 || _q.Text != _lastQ) && _q.Text.Trim().Length > 0) { string typed = _q.Text; SettingsDesk.Do(m => m.FollowFirst(typed)); e.Handled = true; }   // what is drawn answers what was typed before
            else if (e.Key == VirtualKey.Enter && _foundDrawn is { None: false } found && found.All.FirstOrDefault() is { } x) { SettingsDesk.Do(m => m.Follow(x.To, x.Uri)); e.Handled = true; }
            return;
        }
        if (Has(_side)) { SideKey(e); return; }
        if (!Has(_page)) return;
        if (e.Key == VirtualKey.Escape) { e.Handled = _rows.Values.Any(r => r.Escape()); return; }
        bool typing = f is TextBox or PasswordBox;
        // Home and End stay inside a gallery or a row of columns that has the focus; anywhere else they are the page's ends
        if (e.Key is VirtualKey.Home or VirtualKey.End && _rows.Values.Any(r => r is TilesCtl or ColumnsCtl && r.Key(e.Key, f))) { e.Handled = true; return; }
        switch (e.Key)
        {
            case VirtualKey.Down or VirtualKey.Up:
                foreach (var r in _rows.Values) if (r.Key(e.Key, f)) { e.Handled = true; return; }
                var next = FocusManager.FindNextElement(e.Key == VirtualKey.Down ? FocusNavigationDirection.Down : FocusNavigationDirection.Up, new FindNextElementOptions { SearchRoot = _page });
                if (next is Control n) n.Focus(FocusState.Keyboard);
                else if (e.Key == VirtualKey.Up) _q.Focus(FocusState.Keyboard);
                e.Handled = true;
                break;
            case VirtualKey.Home when !typing && f is not Slider:
                _scroll.ChangeView(null, 0, null, true); _scroll.UpdateLayout();
                e.Handled = FocusFirst(_page);
                break;
            case VirtualKey.End when !typing && f is not Slider:
                _scroll.ChangeView(null, _scroll.ScrollableHeight, null, true); _scroll.UpdateLayout();
                if (FocusManager.FindLastFocusableElement(_page) is Control last) e.Handled = last.Focus(FocusState.Keyboard);
                break;
            case VirtualKey.PageDown or VirtualKey.PageUp:
                _scroll.ChangeView(null, _scroll.VerticalOffset + (e.Key == VirtualKey.PageDown ? 1 : -1) * _scroll.ViewportHeight * .9, null, LevitateMotion.Reduced());
                e.Handled = true;
                break;
        }
    }

    /// <summary>Just typing finds: a printable key outside any field goes to the search field, letter and all. Space stays
    /// the press of whatever has the focus.</summary>
    void OnTyped(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        char c = e.Character;
        if (e.Handled || c <= ' ' || char.IsControl(c) || Held(VirtualKey.Control) || Held(VirtualKey.Menu)) return;
        if (Focused() is TextBox or PasswordBox) return;
        _q.Focus(FocusState.Keyboard);
        _q.Text += c;
        _q.SelectionStart = _q.Text.Length;
        e.Handled = true;
    }

    static bool FocusFirst(DependencyObject root) => FocusManager.FindFirstFocusableElement(root) is Control c && c.Focus(FocusState.Keyboard);

    void SideKey(KeyRoutedEventArgs e)
    {
        var all = _side.Children.OfType<ToggleButton>().ToList();
        int i = all.FindIndex(b => b.FocusState != FocusState.Unfocused);
        int to = e.Key switch { VirtualKey.Down => i + 1, VirtualKey.Up => i - 1, VirtualKey.Home => 0, VirtualKey.End => all.Count - 1, _ => -2 };
        if (to == -2) { if (e.Key == VirtualKey.Right) e.Handled = FocusFirst(_page); return; }
        e.Handled = true;
        if (to >= 0 && to < all.Count) { SideStop(all[to], FocusState.Keyboard); all[to].StartBringIntoView(); }
    }
}
