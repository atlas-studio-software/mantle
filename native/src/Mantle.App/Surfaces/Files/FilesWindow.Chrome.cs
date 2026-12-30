using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Files.Model;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using VK = Windows.System.VirtualKey;

namespace Mantle.App.Surfaces.Files;

/// Everything round the list: tabs and window buttons, the address, the places at the side, the words when there is
/// nothing to list, the status line. Look: the task manager's (apps-r3 TASK-MANAGER.md); words: Electron's ui/files.
internal sealed partial class FilesWindow
{
    const string Icons = "Segoe Fluent Icons, Segoe MDL2 Assets";
    const double HeaderDip = 44, ControlsDip = 112, SideDip = 212, StatusDip = 30;

    readonly Dictionary<(string, double), SolidColorBrush> _brushes = new();
    Grid _tabGrid = null!, _body = null!, _addr = null!;
    LauncherStack _tabBar = null!;
    StackPanel _crumbs = null!, _nav = null!, _state = null!;
    TextBox _addrBox = null!;
    Button _back = null!, _fwd = null!, _up = null!, _max = null!;
    TextBlock _maxGlyph = null!, _status = null!, _bannerText = null!, _toastText = null!, _toastSub = null!;
    ScrollViewer _toastScroll = null!;
    Border _banner = null!, _toast = null!, _asDetails = null!, _asIcons = null!;
    StackPanel _bannerActs = null!, _toastActs = null!;
    readonly List<(FilesCell Cell, Border Bar, string Path)> _places = new();
    DispatcherQueueTimer? _toastT;
    double _dragFrom = 200;
    string _tabSig = "", _crumbSig = "", _navSig = "", _stateSig = "", _bannerSig = "";
    bool _drivesOpen = true;

    SolidColorBrush B(string key, double o = 1)
    {
        if (!_brushes.TryGetValue((key, o), out var b)) _brushes[(key, o)] = b = _ink.Of(key, o);
        return b;
    }

    // ---- small parts ----

    TextBlock T(string words, double size, string ink = "LvBarInk", bool semi = false) => new()
    {
        Text = words, FontSize = size, Foreground = B(ink), FontWeight = semi ? FontWeights.SemiBold : FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center,
    };

    /// A glyph; with no ink it takes the button's own (so hover and disabled colour it).
    TextBlock G(string glyph, double size, string? ink = null)
    {
        var t = new TextBlock { Text = glyph, FontFamily = new FontFamily(Icons), FontSize = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (ink != null) t.Foreground = B(ink);
        AutomationProperties.SetAccessibilityView(t, AccessibilityView.Raw);
        return t;
    }

    /// A button's colours in every state, from the look's tokens. Before the button is in the tree.
    Button Dress(Button b, string rest = "", string ink = "LvBarInk2", string hover = "LvBarFillHover", string? hoverInk = null)
    {
        var r = b.Resources;
        r["ButtonBackground"] = B(rest); r["ButtonBackgroundPointerOver"] = B(hover); r["ButtonBackgroundPressed"] = B("LvBarFillPressed"); r["ButtonBackgroundDisabled"] = B(rest);
        foreach (string s in new[] { "", "PointerOver", "Pressed", "Disabled" }) r["ButtonBorderBrush" + s] = B("");
        r["ButtonForeground"] = B(ink); r["ButtonForegroundPointerOver"] = r["ButtonForegroundPressed"] = B(hoverInk ?? "LvBarInk"); r["ButtonForegroundDisabled"] = B(ink, .4);
        b.BorderThickness = new Thickness(0); b.MinWidth = 0; b.MinHeight = 0;
        b.FocusVisualPrimaryBrush = B(OwnedInk.AccentKey); b.FocusVisualSecondaryBrush = B("");
        return b;
    }

    Button IconBtn(string glyph, string name, string id, Action act, double size = 32, double font = 16, string? hoverInk = null, string? tip = null)
    {
        var b = Dress(new Button { Width = size, Height = size, Padding = new Thickness(0), CornerRadius = new CornerRadius(size / 2), VerticalAlignment = VerticalAlignment.Center, Content = G(glyph, font) }, hoverInk: hoverInk);
        AutomationProperties.SetName(b, name); AutomationProperties.SetAutomationId(b, id); ToolTipService.SetToolTip(b, tip ?? name);
        b.Click += (_, _) => act();
        b.Tapped += (_, e) => e.Handled = true;                             // a press on it is not also a press on the row or tab it sits in
        return b;
    }

    /// A greyed button hears no pointer, so its tip would be gone just when a person asks what it is: a clear plate round it says it instead.
    Border TipPlate(Button b)
    {
        var plate = new Border { Background = B(""), Child = b, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        _plates[b] = plate;
        b.IsEnabledChanged += (_, _) => PlateTip(b);
        b.Loaded += (_, _) => PlateTip(b);                                  // greyed before the window was up
        PlateTip(b);
        return plate;
    }
    /// The plate of each button that has one. Not asked of Button.Parent: that is null until the window is up, and the first render comes before.
    readonly Dictionary<Button, Border> _plates = new();
    void PlateTip(Button b) { if (_plates.TryGetValue(b, out var plate)) ToolTipService.SetToolTip(plate, b.IsEnabled ? null : ToolTipService.GetToolTip(b)); }
    void SetTip(Button b, string tip)
    {
        if (ToolTipService.GetToolTip(b) as string != tip) ToolTipService.SetToolTip(b, tip);
        PlateTip(b);
    }

    Button PillBtn(string words, string id, Action act)
    {
        var b = Dress(new Button
        {
            Height = 28, Padding = new Thickness(12, 0, 12, 0), CornerRadius = new CornerRadius(14), VerticalAlignment = VerticalAlignment.Center,
            Content = new TextBlock { Text = words, FontSize = 12, FontWeight = FontWeights.SemiBold },
        }, "LvBarFillOn", "LvBarInk", "LvBarFillStrong");
        AutomationProperties.SetName(b, words); AutomationProperties.SetAutomationId(b, id);
        b.Click += (_, _) => act();
        b.Tapped += (_, e) => e.Handled = true;
        return b;
    }

    static void Named(FrameworkElement e, string name, string id) { AutomationProperties.SetName(e, name); AutomationProperties.SetAutomationId(e, id); }
    static T At<T>(T e, int row, int col = 0) where T : FrameworkElement { Grid.SetRow(e, row); Grid.SetColumn(e, col); return e; }
    static bool Held(VK k) => InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);
    static bool Ctrl => Held(VK.Control);
    static bool Shift => Held(VK.Shift);
    static bool Alt => Held(VK.Menu);

    // ---- the window's one page ----

    void Build()
    {
        _ink = new OwnedInk(_dark, Log);
        var all = new Grid();
        foreach (var h in new[] { new GridLength(HeaderDip), new GridLength(44), new GridLength(40), new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(StatusDip) })
            all.RowDefinitions.Add(new RowDefinition { Height = h });
        _rows = all.RowDefinitions;
        all.Children.Add(BuildHeader());
        all.Children.Add(At(BuildNavBar(), 1));
        all.Children.Add(At(BuildCommands(), 2));                           // FilesWindow.Bar.cs
        _body = At(new Grid { Margin = new Thickness(0, 4, 0, 0) }, 3);
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SideDip) });
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        _nav = new LauncherStack(AutomationControlType.List).In(s => { s.Spacing = 2; s.Padding = new Thickness(8, 4, 8, 12); });
        Named(_nav, "Places", "files-places");
        _body.Children.Add(_navScroll = new ScrollViewer { Content = _nav, IsTabStop = false, HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _body.Children.Add(_navHair = At(new Border { Width = 1, HorizontalAlignment = HorizontalAlignment.Right, Background = B("LvBarHair") }, 0));
        _body.Children.Add(At(BuildMain(), 0, 1));
        _body.Children.Add(At(BuildPane(), 0, 2));                          // FilesWindow.Side.cs
        all.Children.Add(_body);
        var news = At(new StackPanel(), 4);
        news.Children.Add(BuildJobs()); news.Children.Add(BuildToast());
        all.Children.Add(news);
        all.Children.Add(At(BuildStatus(), 5));

        var r = new CornerRadius(Radius);
        _lev = new LevitatePanel("files", r);
        _panelGrid = new LauncherGrid(AutomationControlType.Window) { CornerRadius = r, Background = new SolidColorBrush(default) };
        foreach (var l in _lev.Layers) _panelGrid.Children.Add(l);
        _panelGrid.Children.Add(all);
        BuildOver(all);                                                     // FilesWindow.Cards.cs
        _panelGrid.PointerEntered += (_, _) => _lev?.Hover(true);
        _panelGrid.PointerExited += (_, _) => _lev?.Hover(false);
        Named(_panelGrid, "Files", "files-panel");
        _panel = new Border { CornerRadius = r, Child = _panelGrid };
        _root = new Grid { Background = new SolidColorBrush(default) };
        _root.Children.Add(_panel);
        BuildDrops();                                                       // FilesWindow.Drag.cs
        _root.PreviewKeyDown += WindowKey;
        _root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            var p = e.GetCurrentPoint(_root).Properties;
            if ((p.IsXButton1Pressed || p.IsXButton2Pressed) && _ask != null) { e.Handled = true; return; }   // a question is about the rows under it
            if (p.IsXButton1Pressed) { e.Handled = true; Back(); }
            else if (p.IsXButton2Pressed) { e.Handled = true; Forward(); }
        }), true);
        _root.Loaded += (_, _) =>
        {
            if (_root.XamlRoot is not { } x) return;
            x.Changed += (_, _) => { if (_closing || _spare || _root.XamlRoot == null || Math.Abs(_scale - _root.XamlRoot.RasterizationScale) < .001) return; _scale = _root.XamlRoot.RasterizationScale; DragRegions(); LevPlace(); _forceFill = true; Render(); };
        };
    }

    Grid BuildHeader()
    {
        var g = new Grid { Padding = new Thickness(8, 0, 8, 0) };
        _tabGrid = g;
        _tabBar = new LauncherStack(AutomationControlType.Tab) { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        Named(_tabBar, "Tabs", "files-tabs");
        g.Children.Add(_tabBar);
        var c = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        c.Children.Add(IconBtn("\uE921", "Minimize", "files-min", () => Win("min"), font: 12));
        _max = IconBtn("\uE922", "Maximize", "files-max", () => Win("max"), font: 12);
        _maxGlyph = (TextBlock)_max.Content;
        c.Children.Add(_max);
        c.Children.Add(IconBtn("\uE8BB", "Close", "files-close", () => Win("close"), font: 12, hoverInk: "LvBarDown", tip: "Close (Alt+F4)"));
        g.Children.Add(c);
        return g;
    }

    async void Win(string op)
    {
        var r = await Call("win", new JsonObject { ["op"] = op });
        if (r.Ok || _closing) return;
        Log($"Core did not answer '{op}' ({r.Error}); done here");           // the window's own buttons always work
        if (op == "close") CloseNow("its close button", told: false); else WinOp(op);
    }

    void MaxLook(bool max)
    {
        _maxGlyph.Text = max ? "\uE923" : "\uE922";
        AutomationProperties.SetName(_max, max ? "Restore" : "Maximize");
        ToolTipService.SetToolTip(_max, max ? "Restore" : "Maximize");
    }

    double DragFrom() => _dragFrom;

    Grid BuildNavBar()
    {
        var g = new Grid { Padding = new Thickness(8, 0, 12, 0), ColumnSpacing = 2 };
        for (int i = 0; i < 4; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(At(TipPlate(_back = IconBtn("\uE72B", "Back", "files-back", Back, tip: "Back (Alt+Left)")), 0, 0));
        g.Children.Add(At(TipPlate(_fwd = IconBtn("\uE72A", "Forward", "files-forward", Forward, tip: "Forward (Alt+Right)")), 0, 1));
        g.Children.Add(At(TipPlate(_up = IconBtn("\uE74A", "Up", "files-up", Up, tip: "Up (Alt+Up)")), 0, 2));
        g.Children.Add(_refresh = At(IconBtn("\uE72C", "Refresh", "files-refresh", RefreshNow, tip: "Refresh (F5)"), 0, 3));

        _addr = At(new Grid { Height = 32, CornerRadius = new CornerRadius(16), Background = B("LvBarSunk"), Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(6, 0, 6, 0) }, 0, 4);
        _crumbs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Named(_crumbs, "Address", "files-crumbs");
        _addr.Children.Add(_crumbs);
        _addrBox = new TextBox
        {
            Visibility = Visibility.Collapsed, Padding = new Thickness(8, 6, 8, 0), PlaceholderText = "Type a folder's path",
        };
        Bare(_addrBox);                                                     // FilesWindow.Find.cs
        Named(_addrBox, "Address", "files-address");
        _addrBox.KeyDown += (_, e) =>
        {
            if (e.Key == VK.Enter) { e.Handled = true; string s = _addrBox.Text; EndAddress(true); if (s.Trim().Length > 0) GoTyped(s); }
            else if (e.Key == VK.Escape) { e.Handled = true; EndAddress(true); }
        };
        _addrBox.LostFocus += (_, _) => EndAddress(false);
        _addr.Children.Add(_addrBox);
        ToolTipService.SetToolTip(_addr, "Click to type a path (Ctrl+L)");
        _addr.Tapped += (_, e) => { if (_addrBox.Visibility == Visibility.Collapsed) { e.Handled = true; EditAddress(); } };
        _addr.SizeChanged += (_, _) => { if (_tabs.Count > 0) CrumbRender(); };
        g.Children.Add(_addr);
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var find = At(BuildFind(), 0, 5);
        g.Children.Add(find);
        g.SizeChanged += (_, e) => find.Width = e.NewSize.Width < 640 ? 132 : e.NewSize.Width < 820 ? 170 : 220;
        return g;
    }

    void EditAddress()
    {
        _addrBox.Text = FilesModel.VirtualName(Cur.Path) ?? Cur.Path;         // typing a place's name goes there too
        _crumbs.Visibility = Visibility.Collapsed;
        _addrBox.Visibility = Visibility.Visible;
        _addrBox.UpdateLayout();
        _addrBox.Focus(FocusState.Programmatic);
        _addrBox.SelectAll();
    }

    void EndAddress(bool toList)
    {
        if (_addrBox.Visibility == Visibility.Collapsed) return;
        _addrBox.Visibility = Visibility.Collapsed;
        _crumbs.Visibility = Visibility.Visible;
        if (toList) FocusListSoon();
    }

    Border BuildToast()
    {
        var g = new Grid { ColumnSpacing = 10 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _toastText = T("", 13, semi: true); _toastSub = T("", 12.5, "LvBarInk2");
        _toastText.TextWrapping = _toastSub.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(_toastText, "files-toast"); AutomationProperties.SetAutomationId(_toastSub, "files-toast-sub");
        AutomationProperties.SetLiveSetting(_toastText, AutomationLiveSetting.Polite);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(_toastText);
        words.Children.Add(_toastScroll = new ScrollViewer { Content = _toastSub, MaxHeight = 132, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });    // fifty failed files are all named, and the list keeps its room
        _toastActs = At(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 }, 0, 1);
        g.Children.Add(words); g.Children.Add(_toastActs);
        g.Children.Add(At(IconBtn("\uE8BB", "Dismiss", "files-toast-close", NoToast, 24, 10), 0, 2));
        _toast = new Border { Child = g, Visibility = Visibility.Collapsed, Margin = new Thickness(12, 4, 12, 2), Padding = new Thickness(14, 7, 8, 7), CornerRadius = new CornerRadius(12), Background = B("LvBarFillStrong") };
        _toast.PointerEntered += (_, _) => { _toastOver = true; _toastT?.Stop(); };                         // being read: it waits
        _toast.PointerExited += (_, _) => { _toastOver = false; if (!_toastStays && _toastT != null && _toast.Visibility == Visibility.Visible) Again(_toastT); };
        return _toast;
    }

    /// <summary>One line of news at the foot of the window (it takes its own strip, so it never covers a file). It leaves
    /// by itself; one with something to press stays longer.</summary>
    void Toast(string text, string? sub = null, params (string Words, Action Act)[] acts) => Say(text, sub, false, acts);

    /// <summary>Something went wrong: it stays until it is read and closed, or something newer takes its place.</summary>
    void Fail(string text, string? sub = null) => Say(text, sub, true);

    void Say(string text, string? sub, bool stays, params (string Words, Action Act)[] acts)
    {
        if (_closing) return;
        Log(_ctx.Test ? "said: " + text : stays ? "said that something failed" : "said something");      // the words can hold a file's name
        ShowNews(_news.Say(text, sub, stays, acts));
    }

    /// A failure that something newer covered comes back when that is gone (FilesNews).
    readonly FilesNews<(string Words, Action Act)[]> _news = new();

    void ShowNews(FilesNews<(string Words, Action Act)[]>.Line line)
    {
        string text = line.Text, sub = line.Sub;
        bool stays = line.Stays;
        var acts = line.More;
        _toastText.Text = text;
        _toastSub.Text = sub; _toastSub.Visibility = string.IsNullOrEmpty(sub) ? Visibility.Collapsed : Visibility.Visible;
        _toastScroll.ChangeView(null, 0, null, true);
        _toastActs.Children.Clear();
        foreach (var (w, act) in acts) _toastActs.Children.Add(PillBtn(w, "files-toast-" + w.ToLowerInvariant().Replace(' ', '-'), () => { NoToast(); act(); }));
        _toast.Visibility = Visibility.Visible;
        FrameworkElementAutomationPeer.CreatePeerForElement(_toastText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        _toastT ??= Once(6000, NoToast);
        _toastT.Interval = TimeSpan.FromMilliseconds(acts.Length > 0 || sub.Length > 60 ? 10000 : 6000);
        _toastStays = stays;
        if (stays || _toastOver) _toastT.Stop(); else Again(_toastT);
    }
    bool _toastStays, _toastOver;
    void NoToast()
    {
        _toastT?.Stop(); _toastOver = false;
        if (!_closing && _news.Gone() is { } next) ShowNews(next);
        else _toast.Visibility = Visibility.Collapsed;
    }

    Grid BuildStatus()
    {
        var g = new Grid { Padding = new Thickness(14, 0, 8, 0), BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = B("LvBarHair") };
        _status = T("", 12, "LvBarInk2");
        _status.Margin = new Thickness(0, 0, 132, 0);
        AutomationProperties.SetAutomationId(_status, "files-status");
        g.Children.Add(_status);
        var v = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        v.Children.Add(_asPreview = new Border { CornerRadius = new CornerRadius(12), Child = IconBtn("\uE8FF", "Preview", "files-preview", () => TogglePane("preview"), 24, 13, tip: "Preview (Alt+P)") });
        v.Children.Add(_asProps = new Border { CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 10, 0), Child = IconBtn("\uE946", "Properties", "files-properties", () => TogglePane("properties"), 24, 13, tip: "Properties (Alt+Enter)") });
        v.Children.Add(_asDetails = new Border { CornerRadius = new CornerRadius(12), Child = IconBtn("\uE8FD", "Details", "files-view-details", () => { SetView("details"); FocusListSoon(); }, 24, 13, tip: "Details (Ctrl+Shift+6)") });
        v.Children.Add(_asIcons = new Border { CornerRadius = new CornerRadius(12), Child = IconBtn("\uE8A9", "Icons", "files-view-icons", () => { SetView("grid", "medium"); FocusListSoon(); }, 24, 13, tip: "Icons (Ctrl+Shift+3)") });
        g.Children.Add(v);
        return g;
    }

    // ---- drawing what changed ----

    void Render()
    {
        if (_closing || _win == null || _tabs.Count == 0) return;
        var t = Cur;
        _back.IsEnabled = t.CanBack; _fwd.IsEnabled = t.CanForward; _up.IsEnabled = t.CanUp;
        TabRender();
        CrumbRender();
        MarkPlace();
        FindRender(t);                                                      // FilesWindow.Find.cs
        BannerRender(t);
        ListRender();                                                       // FilesWindow.List.cs
        RenamePlace();
        BarRender();
        StateRender(t);
        SideSoon();
        StatusRender(t);
        bool grid = t.View == "grid";
        _asDetails.Background = t.View == "details" ? B("LvBarFillOn") : null;
        _asIcons.Background = grid ? B("LvBarFillOn") : null;
        if (t.TakeNotice() is { Length: > 0 } n) Toast(n);
        WantTypes(t);
    }

    static string GlyphOf(string path, IReadOnlyDictionary<string, string> known, IEnumerable<Drive> drives)
    {
        switch (path) { case FilesModel.Home: return "\uE80F"; case FilesModel.ThisPc: return "\uE977"; case FilesModel.Recycle: return "\uE74D"; case FilesModel.Network: return "\uE968"; }
        foreach (var (key, _, glyph) in Known) if (known.TryGetValue(key, out var p) && FilesModel.SamePath(p, path)) return glyph;
        foreach (var d in drives) if (FilesModel.SamePath(d.Path, path)) return d.Glyph;
        return FilesModel.IsRoot(path) ? "\uEDA2" : "\uE8B7";
    }
    string GlyphOf(string path) => GlyphOf(path, _known, _drives);

    static string TabName(FilesTab t) => t.Searching ? "Search: " + t.SearchText : t.Title;

    void TabRender()
    {
        double w = _root.ActualWidth > 0 ? _root.ActualWidth : WDip;
        double each = Math.Floor(Math.Max(44, Math.Min(200, (w - ControlsDip - 120) / _tabs.Count)));
        var sig = new StringBuilder().Append(_active).Append('|').Append(each).Append('|').Append(_known.Count + _drives.Count);
        foreach (var t in _tabs) sig.Append('|').Append(t.Id).Append(TabName(t)).Append(t.Path);
        if (sig.ToString() == _tabSig) return;
        _tabSig = sig.ToString();
        _tabBar.Children.Clear();
        for (int i = 0; i < _tabs.Count; i++)
        {
            int at = i;
            var t = _tabs[i];
            bool on = i == _active;
            var c = new FilesCell(AutomationControlType.TabItem) { Width = each, Height = 32, IsOn = () => _tabs.IndexOf(t) == _active, Act = () => ToTab(_tabs.IndexOf(t)), Tag = t };
            c.Fill(on ? B("LvBarFillOn") : null, B(on ? "LvBarFillOn" : "LvBarFillHover"));
            c.Stop();
            Named(c, TabName(t), "files-tab-" + at);
            ToolTipService.SetToolTip(c, t.Searching || FilesModel.IsVirtual(t.Path) ? TabName(t) : t.Path);
            var g = new Grid { Padding = new Thickness(10, 0, 4, 0), ColumnSpacing = 8 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(G(GlyphOf(t.Path), 14, on ? "LvBarInk" : "LvBarInk2"));
            g.Children.Add(At(T(TabName(t), 13, on ? "LvBarInk" : "LvBarInk2", on), 0, 1));
            if (each >= 80 || on) g.Children.Add(At(IconBtn("\uE8BB", "Close tab", "files-tab-close-" + at, () => CloseTab(_tabs.IndexOf(t)), 22, 9, tip: "Close tab (Ctrl+W)"), 0, 2));
            c.Plate.Child = g;
            c.Tapped += (_, e) => { if (!e.Handled) ToTab(_tabs.IndexOf(t)); };
            c.PointerPressed += (_, e) => { if (e.GetCurrentPoint(c).Properties.IsMiddleButtonPressed) { e.Handled = true; CloseTab(_tabs.IndexOf(t)); } };
            _tabBar.Children.Add(c);
        }
        _tabBar.Children.Add(IconBtn("\uE710", "New tab", "files-newtab", () => NewTab(FilesModel.Home), 28, 12, tip: "New tab (Ctrl+T)"));
        _dragFrom = 8 + _tabs.Count * (each + 4) + 28 + 6;
        DragRegions();
    }

    void CrumbRender()
    {
        var t = Cur;
        double room = _addr.ActualWidth - 24;
        if (room <= 0) return;
        string sig = t.Path + "|" + Math.Round(room) + "|" + string.Join('|', t.Crumbs.Select(c => c.Label)) + "|" + _known.Count + (t.Searching ? "?" + t.SearchText : "");
        if (sig == _crumbSig) return;
        _crumbSig = sig;
        _crumbs.Children.Clear();
        var all = t.Crumbs;
        double Wide(string s) { var m = T(s, 13, semi: true); m.Measure(new global::Windows.Foundation.Size(4000, 40)); return m.DesiredSize.Width + 18; }
        var wide = all.Select(c => Wide(c.Label)).ToArray();
        string? asked = t.Searching ? $"Search results for \"{t.SearchText}\"" : null;
        double askedW = asked == null ? 0 : Math.Min(Wide(asked), room * .55);
        if (asked != null) room -= askedW + 14;
        double used = 26;
        int from = all.Count;
        while (from > 0 && (from == all.Count || used + wide[from - 1] + 14 <= room - (from > 1 ? 40 : 0))) { from--; used += wide[from] + 14; }
        var icon = G(GlyphOf(t.Path), 14, "LvBarInk2");
        icon.Margin = new Thickness(6, 0, 4, 0);
        _crumbs.Children.Add(icon);
        if (from > 0) Add("\u2026", all[from - 1].Path, false, "files-crumb-more", 34);
        for (int i = from; i < all.Count; i++) Add(all[i].Label, all[i].Path, i == all.Count - 1 && asked == null, "files-crumb-" + i, Math.Min(wide[i], Math.Max(40, room - 40)));
        if (asked != null) Add(asked, t.Path, true, "files-crumb-search", askedW);
        void Add(string label, string path, bool last, string id, double max)
        {
            if (_crumbs.Children.Count > 1) { var chev = G("\uE76C", 8, "LvBarInk3"); chev.Margin = new Thickness(3, 0, 3, 0); _crumbs.Children.Add(chev); }
            var b = Dress(new Button { Height = 26, Padding = new Thickness(8, 0, 8, 0), CornerRadius = new CornerRadius(13), MaxWidth = max + 2, Content = new TextBlock { Text = label, FontSize = 13, FontWeight = last ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis } }, ink: last ? "LvBarInk" : "LvBarInk2");
            Named(b, label == "\u2026" ? "Folders above" : label, id);
            ToolTipService.SetToolTip(b, FilesModel.IsVirtual(path) ? label : path);
            b.Click += (_, _) => { if (last) EditAddress(); else if (t.Searching && FilesModel.SamePath(path, t.Path)) EndFind(true); else GoTo(path); };
            b.Tapped += (_, e) => e.Handled = true;
            b.PointerPressed += (_, e) => { if (e.GetCurrentPoint(b).Properties.IsMiddleButtonPressed) { e.Handled = true; NewTab(path, behind: true); } };
            _crumbs.Children.Add(b);
        }
    }

    // ---- the places at the side ----

    void NavRender()
    {
        if (_closing) return;
        var sig = new StringBuilder().Append(_drivesOpen).Append(_rootsWhy);
        foreach (var p in _pins) sig.Append('|').Append(p);
        foreach (var k in _known) sig.Append('|').Append(k.Value);
        foreach (var d in _drives) sig.Append('|').Append(d);
        foreach (var n in _network) sig.Append('|').Append(n);
        if (sig.ToString() == _navSig) return;
        _navSig = sig.ToString();
        _nav.Children.Clear();
        _places.Clear();
        Place("\uE80F", "Home", FilesModel.Home);
        foreach (var (path, label, missing) in _pins) Place(GlyphOf(path) is "\uE8B7" ? "\uE718" : GlyphOf(path), label, path, missing ? path + " is not there now" : path, dim: missing);
        Line();
        int before = _places.Count;
        foreach (var (key, label, glyph) in Known)
            if (_known.TryGetValue(key, out var p) && !_pins.Exists(x => FilesModel.SamePath(x.Path, p))) Place(glyph, label, p, p);
        if (_places.Count > before) Line();
        Place("\uE977", "This PC", FilesModel.ThisPc, twist: true);
        if (_drivesOpen)
        {
            foreach (var d in _drives) Place(d.Glyph, d.Name, d.Path, d.Tip, indent: 12, drive: d);
            if (_drives.Count == 0) Note(_rootsWhy ?? (_known.Count == 0 ? "Reading drives\u2026" : "No drives were listed."));
        }
        Place("\uE74D", "Recycle Bin", FilesModel.Recycle);
        Place("\uE968", "Network", FilesModel.Network);
        foreach (var (label, path) in _network) Place("\uE8CE", label, path, path, indent: 12);
        _markSig = "";
        MarkPlace();

        void Line() => _nav.Children.Add(new Border { Height = 1, Margin = new Thickness(8, 5, 8, 5), Background = B("LvBarHair") });
        void Note(string words) { var n = T(words, 12, "LvBarInk3"); n.TextWrapping = TextWrapping.Wrap; n.Margin = new Thickness(38, 4, 8, 6); _nav.Children.Add(n); }
    }

    void Place(string glyph, string label, string path, string? tip = null, double indent = 0, bool dim = false, Drive? drive = null, bool twist = false)
    {
        bool gauge = drive is { Ready: true, Total: > 0, Free: not null };
        var c = new FilesCell(AutomationControlType.ListItem) { Height = gauge ? 40 : 30, Act = () => GoTo(path), IsOn = () => FilesModel.SamePath(Cur.Path, path), Tag = path };
        c.Stop();
        Named(c, label, "files-place-" + (FilesModel.IsVirtual(path) ? label.ToLowerInvariant().Replace(' ', '-') : _places.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        if (tip != null) { ToolTipService.SetToolTip(c, tip); AutomationProperties.SetHelpText(c, tip); }
        var g = new Grid { Padding = new Thickness(12 + indent, 0, 6, 0), ColumnSpacing = 10, Opacity = dim ? .55 : 1 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(G(glyph, 15, "LvBarInk2"));
        var name = At(T(label, 13), 0, 1);
        if (gauge)
        {
            double used = Math.Clamp(1 - drive!.Free!.Value / drive.Total!.Value, 0, 1);
            var s = At(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 4 }, 0, 1);
            var track = new Grid { Height = 4, CornerRadius = new CornerRadius(2), Background = B("LvBarFillOn") };
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(used, GridUnitType.Star) });
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - used, GridUnitType.Star) });
            track.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = B(used > .9 ? "LvBarDown" : "LvBarInk3") });
            s.Children.Add(name); s.Children.Add(track);
            g.Children.Add(s);
        }
        else g.Children.Add(name);
        if (twist)
            g.Children.Add(At(IconBtn(_drivesOpen ? "\uE70D" : "\uE76C", _drivesOpen ? "Hide drives" : "Show drives", "files-drives-twist", () => { _drivesOpen = !_drivesOpen; NavRender(); }, 22, 9), 0, 2));
        var bar = new Border { Width = 3, Height = 14, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0), Background = B(OwnedInk.AccentKey), Visibility = Visibility.Collapsed };
        var plate = new Grid();
        plate.Children.Add(g); plate.Children.Add(bar);
        c.Plate.Child = plate;
        c.Fill(null, B("LvBarFillHover"));
        c.Tapped += (_, e) => { if (!e.Handled) GoTo(path); };
        c.PointerPressed += (_, e) => { if (e.GetCurrentPoint(c).Properties.IsMiddleButtonPressed) { e.Handled = true; NewTab(path, behind: true); } };
        c.RightTapped += (_, e) => { e.Handled = true; var p = e.GetPosition(_root); PlaceMenu(p.X, p.Y, path); };
        _nav.Children.Add(c);
        _places.Add((c, bar, path));
    }

    string _markSig = "";
    /// The place the tab is at wears the fill and the accent mark; the first one, when two rows are the same folder.
    void MarkPlace()
    {
        if (_tabs.Count == 0) return;
        string at = Cur.Searching ? "-" : Cur.Path;                          // results come from more than one place: none is marked
        if (_markSig == at) return;
        _markSig = at;
        bool done = false;
        foreach (var (cell, bar, path) in _places)
        {
            bool on = !done && FilesModel.SamePath(path, at);
            done |= on;
            cell.Fill(on ? B("LvBarFillOn") : null, B(on ? "LvBarFillOn" : "LvBarFillHover"));
            bar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // ---- words ----

    void BannerRender(FilesTab t)
    {
        string text = "", act = "";
        bool quiet = false;
        if (t.Error != null && t.Arr.Shown.Count > 0) { text = t.Error; act = "Try again"; }
        else if (t.Searching) { if (t.SearchError == null || t.Arr.Shown.Count > 0) { text = FindWords(t); quiet = t.SearchError == null; } }
        else if (t.Kind == "home" && !string.IsNullOrEmpty(t.RecentWhy)) text = t.RecentWhy!;
        string sig = text + "|" + act + quiet;
        if (sig == _bannerSig) return;
        _bannerSig = sig;
        _banner.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _bannerText.Text = text;
        _bannerFill ??= _banner.Background;
        _banner.Background = quiet ? null : _bannerFill;                    // a count is not a warning
        _bannerText.Foreground = B(quiet ? "LvBarInk2" : "LvBarInk");
        _bannerActs.Children.Clear();
        if (act.Length > 0) _bannerActs.Children.Add(PillBtn(act, "files-banner-act", RefreshNow));
    }

    void StateRender(FilesTab t)
    {
        string glyph = "", title = "", sub = "";
        var acts = new List<(string, string, Action)>();
        if (t.Arr.Shown.Count > 0 || _held) { }
        else if (t.Error != null)
        {
            glyph = "\uE783";
            title = t.Kind == "home" ? "Home could not be shown" : $"{t.Title} could not be opened";
            sub = t.Error;
            acts.Add(("Try again", "files-state-retry", RefreshNow));
            if (t.CanBack) acts.Add(("Go back", "files-state-back", Back)); else if (t.CanUp) acts.Add(("Go up", "files-state-up", Up));
        }
        else if (t.Loading)
        {
            if (t.Searching) { if (t.ShowReading(Now())) { glyph = "\uE721"; title = $"Searching {t.Title}\u2026"; sub = "Results show here as they are found."; } }
            else if (t.ShowReading(Now())) { glyph = "\uE823"; title = $"Reading {t.Title}\u2026"; sub = "Big or network folders can take a moment."; }
        }
        else if (t.Filter is { Active: true } f && t.Items.Count > 0)
        {
            glyph = "\uE71C"; title = "Nothing matches the filter"; sub = FilesModel.FilterWords(f);
            acts.Add(("Clear filters", "files-state-clear", () => { t.Filter = null; t.Arrange(Now()); Changed(); }));        // the tab this page is of: see sig
        }
        else if (t.Searching && t.Items.Count == 0)
        {
            glyph = "\uE721";
            if (t.SearchError != null)
            {
                title = "The search did not finish"; sub = t.SearchError;
                acts.Add(("Try again", "files-state-retry", RefreshNow));
            }
            else
            {
                title = $"No results for \"{t.SearchText}\"";
                sub = $"Nothing in {t.Title} or its subfolders has that in its {(t.SearchContents ? "name or text" : "name")}.";
                if (!t.SearchContents && !Wild(t.SearchText)) acts.Add(("Search file contents too", "files-state-contents", () => _ = SetContents(true)));
            }
            acts.Add(("Clear the search", "files-state-end", () => EndFind(true)));
        }
        else if (t.Items.Count > 0)
        {
            glyph = "\uED1A"; title = "Only hidden items are here"; sub = FilesModel.Plural(t.Items.Count, "hidden item") + ".";
            acts.Add(("Show hidden items", "files-state-hidden", () => SetOpt("showHidden", true)));
        }
        else (glyph, title, sub) = t.Kind switch
        {
            "recycle" => ("\uE74D", "The Recycle Bin is empty", "Deleted files wait here until you empty it."),
            "home" => ("\uE80F", "Nothing here yet", "Right-click a folder and choose Pin to Home to keep it here. Files you open show up here too."),
            "place" when t.Path == FilesModel.Network => ("\uE968", "No network shortcuts yet.", "To open a shared folder, type its address in the address bar, like \\\\server\\share (Ctrl+L)."),
            "place" => ("\uE977", "No drives were listed.", _rootsWhy ?? "Press F5 to look again."),
            _ => ("\uE8B7", "This folder is empty", "Drag files here, paste with Ctrl+V, or make a new folder with Ctrl+Shift+N."),
        };
        string sig = t.Id + "|" + title + "|" + sub + "|" + acts.Count + t.CanBack;
        if (sig == _stateSig) return;
        _stateSig = sig;
        _state.Children.Clear();
        _state.Visibility = title.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (title.Length == 0) return;
        _state.Children.Add(G(glyph, 32, "LvBarInk3"));
        var head = T(title, 16, semi: true);
        head.FontFamily = (FontFamily)Application.Current.Resources["LvFontDisplay"];
        head.HorizontalAlignment = HorizontalAlignment.Center; head.Margin = new Thickness(0, 10, 0, 0);
        AutomationProperties.SetAutomationId(head, "files-state");
        _state.Children.Add(head);
        var line = T(sub, 13, "LvBarInk2");
        line.TextWrapping = TextWrapping.Wrap; line.TextAlignment = TextAlignment.Center; line.MaxWidth = 400; line.HorizontalAlignment = HorizontalAlignment.Center;
        AutomationProperties.SetAutomationId(line, "files-state-sub");
        _state.Children.Add(line);
        if (acts.Count == 0) return;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        foreach (var (w, id, act) in acts) row.Children.Add(PillBtn(w, id, act));
        _state.Children.Add(row);
    }

    async void SetOpt(string key, bool on)
    {
        var r = await Call("setopt", new JsonObject { ["key"] = key, ["value"] = on });
        if (!r.Ok && !_closing) Fail("That setting was not changed", r.Error);
    }

    void StatusRender(FilesTab t)
    {
        int n = t.Arr.Shown.Count, all = t.Items.Count;
        var parts = new List<string>();
        if (t.Sel.Count > 0)
        {
            var (count, files, _, bytes) = FilesModel.Summarize(t.Sel.Items);
            parts.Add(FilesModel.Plural(count, "item") + " selected" + (files > 0 ? " \u00B7 " + FilesModel.FmtSize(bytes) : ""));
        }
        if (t.Loading && n == 0) { if (t.ShowReading(Now())) parts.Add(t.Searching ? "Searching\u2026" : "Loading\u2026"); }
        else if (t.Error == null || n > 0)
        {
            string s = (t.Path == FilesModel.ThisPc && !t.Searching ? FilesModel.Plural(_drives.Count, "drive") : FilesModel.Plural(n, "item")) + (t.Loading && !t.FromCache ? " so far" : "");
            if (!t.Loading && all > n) s += t.Filter is { Active: true } ? $" ({FilesModel.FmtCount(all - n)} filtered out)" : $" ({FilesModel.FmtCount(all - n)} hidden)";
            parts.Add(s);
            if (t.Kind == "recycle" && t.BinBytes is { } bin && bin > 0) parts.Add(FilesModel.FmtSize(bin));
        }
        if (t.Searching && t.Skipped > 0) parts.Add(FilesModel.Plural((int)t.Skipped, "file") + " not read (binary or over 8 MB)");
        if (t.FromCache && t.Loading) parts.Add(FilesModel.CacheNote(t.CacheAt, Now()));
        if (t.Error == null && !string.IsNullOrEmpty(t.WatchWhy)) parts.Add(t.WatchWhy!);
        string line = string.Join("  \u00B7  ", parts);
        if (_status.Text != line) { _status.Text = line; ToolTipService.SetToolTip(_status, line.Length > 60 ? line : null); }
    }

    // ---- the window's keys ----

    void WindowKey(object sender, KeyRoutedEventArgs e)
    {
        if (_closing || _tabs.Count == 0 || OverKey(e)) return;
        bool c = Ctrl, s = Shift, a = Alt, box = e.OriginalSource is TextBox;
        Action? act = e.Key switch
        {
            VK.T when c && !s => () => NewTab(FilesModel.Home),
            VK.W or VK.F4 when c => () => CloseTab(_active),
            VK.Tab when c => () => ToTab((_active + (s ? _tabs.Count - 1 : 1)) % _tabs.Count),
            VK.N when c && !s => () => _ = NewWindow(),
            VK.L when c => EditAddress,
            VK.D when a => EditAddress,
            VK.F4 when !a && !c => EditAddress,
            VK.F or VK.E when c && !s && !a => FocusFind,
            VK.F3 => FocusFind,
            VK.R when c => RefreshNow,
            VK.F5 => RefreshNow,
            VK.Left when a => Back,
            VK.Right when a => Forward,
            VK.Up when a => Up,
            VK.P when a => () => TogglePane(s ? "properties" : "preview"),
            VK.Enter when a => PropsKey,
            VK.Back when !box => Back,
            VK.Number2 when c && s => () => SetView("grid", "large"),
            VK.Number3 when c && s => () => SetView("grid", "medium"),
            VK.Number4 when c && s => () => SetView("grid", "small"),
            VK.Number5 when c && s => () => SetView("list"),
            VK.Number6 when c && s => () => SetView("details"),
            VK.Escape when !box && _toast.Visibility == Visibility.Visible => NoToast,
            VK.Escape when !box && Cur.Searching => () => EndFind(true),
            VK.Escape when !box && Cur.Sel.Count == 0 && _side.Length > 0 => ClosePane,
            _ => null,
        };
        if (act == null)
        {
            if (!box && !a && OpKey(e.Key, c, s, list: false)) e.Handled = true;
            return;
        }
        e.Handled = true;
        act();
    }
}

internal static class FilesUiExt
{
    public static T In<T>(this T e, Action<T> set) { set(e); return e; }
}
