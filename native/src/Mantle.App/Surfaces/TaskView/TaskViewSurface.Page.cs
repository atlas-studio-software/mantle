using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Bar.Tasks;
using Mantle.App.Surfaces.Launcher;
using Mantle.App.Surfaces.Switcher;
using Mantle.Core.Features.Switcher;
using Mantle.Core.Features.TaskView;
using Mantle.Core.Lifecycle;
using Microsoft.UI.Dispatching;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using global::Windows.System;
using Path = Microsoft.UI.Xaml.Shapes.Path;
using Point = global::Windows.Foundation.Point;

namespace Mantle.App.Surfaces.TaskView;

// What Task View looks like, and the mouse and the keys on it. Every size is ui/taskview/taskview.css's, the colours are the
// Levitate tokens. Draw() writes the page model into tiles and cards that stay; one that did not change is not touched.
internal sealed partial class TaskViewSurface
{
    internal const string IconUnread = "no icon yet: Mantle is still reading this window's program";
    internal const string IconNone = "no icon: Windows gave none for this program";
    const string Cross = "M4 4l8 8M12 4l-8 8", Plus = "M8 2.5v11M2.5 8h11",
        TwoWindows = "M8 7.5V5.6A2.1 2.1 0 0 1 10.1 3.5h8.3a2.1 2.1 0 0 1 2.1 2.1v7.3a2.1 2.1 0 0 1-2.1 2.1H17"
            + "M5.6 8H14.9A2.1 2.1 0 0 1 17 10.1V17.9A2.1 2.1 0 0 1 14.9 20H5.6A2.1 2.1 0 0 1 3.5 17.9V10.1A2.1 2.1 0 0 1 5.6 8z";

    ContentControl _holder = null!;                 // has the keyboard for the whole page
    Grid _root = null!, _back = null!, _content = null!;
    Border? _shade;
    HingeMotion? _hinge;
    StackPanel _desks = null!, _footCol = null!;
    Canvas _deskRow = null!;
    double _deskLeft; long _deskSeq;
    Grid _stripNote = null!, _stripGlyph = null!;
    TextBlock _stripWords = null!, _query = null!, _count = null!, _empty = null!, _toastWords = null!, _chipTitle = null!;
    Border _caret = null!, _pill = null!, _toast = null!, _chip = null!;
    Grid _toastGlyph = null!;
    Image _chipIcon = null!;
    StackPanel _emptyCol = null!;
    LauncherGrid _list = null!;
    Canvas _tileLayer = null!;
    HitBox _add = null!;
    Border _addOutline = null!, _addDrop = null!;
    readonly List<TileView> _tiles = new();
    readonly List<DeskView> _cards = new();
    TextBox? _rename;

    OwnedInk _ink = null!;
    readonly Dictionary<(string, double), SolidColorBrush> _brushes = new();
    SolidColorBrush _well = null!, _clear = null!;
    readonly SwitcherPictures<ImageSource> _icons = new();
    readonly Dictionary<string, ImageSource> _iconOf = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> _iconWhy = new(StringComparer.Ordinal);
    Thumbs? _thumbs;
    List<Thumbs.Entry> _shownPictures = new();

    DispatcherQueueTimer? _caretTimer, _deskTimer, _toastTimer;
    string? _deskClicked;

    /* ---- the tree --------------------------------------------------------------------------------- */

    /// One brush per token and strength for the whole page, repainted in place when the theme changes.
    SolidColorBrush B(string key, double opacity = 1)
    {
        if (!_brushes.TryGetValue((key, opacity), out var b)) _brushes[(key, opacity)] = b = _ink.Of(key, opacity);
        return b;
    }

    TextBlock Line(double size, string ink, bool semi = false) => new()
    {
        FontSize = size, Foreground = B(ink), FontWeight = semi ? FontWeights.SemiBold : FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center,
    };

    static Viewbox Glyph(string data, Brush ink, double size, double box = 16, double stroke = 1.6) => new()
    {
        Width = size, Height = size,
        Child = new Path
        {
            Data = LauncherGlyphs.PathData(data), Width = box, Height = box, Stroke = ink, StrokeThickness = stroke,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        },
    };

    /// The ring of what the keyboard is on: 2 px, 2 px outside its edge. A panel with round corners cuts off what
    /// lies outside it, so the ring goes beside the Face, never into it.
    Border Outline(double radius) => new()
    {
        Margin = new Thickness(-4), BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(radius), BorderBrush = B(OwnedInk.AccentKey),
        IsHitTestVisible = false, Visibility = Visibility.Collapsed,
    };

    /// Words on it take the main ink, small ones too: the fill eats into the page's ground, and the second ink is then at 4.0 (light)
    /// and 3.4 (dark) where 4.5:1 is asked. On the bare page the second ink is good (4.7 and 5.1).
    Grid Face() => new() { CornerRadius = new CornerRadius(8), Background = B("LvBarFillStrong"), BorderBrush = B("LvBarHair"), BorderThickness = new Thickness(1) };

    Border Drop() => new()
    {
        BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(8), BorderBrush = B(OwnedInk.AccentKey), Background = B(OwnedInk.AccentKey, 0.18),
        IsHitTestVisible = false, Visibility = Visibility.Collapsed,
    };

    Button CrossButton(string id, Action click)
    {
        var b = new Button
        {
            Width = 24, Height = 24, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(0),
            IsTabStop = false, AllowFocusOnInteraction = false, Content = Glyph(Cross, B("LvBarInk"), 10, stroke: 2), Opacity = 0, IsHitTestVisible = false,
        };
        _ink.Dress(b, "", "LvBarInk", keep: true);
        AutomationProperties.SetAutomationId(b, id);
        b.Click += (_, _) => { if (_s != null) Try("a click", click); };
        return b;
    }

    static void Show(UIElement e, bool on)
    {
        var v = on ? Visibility.Visible : Visibility.Collapsed;
        if (e.Visibility != v) e.Visibility = v;
    }

    static void Put(TextBlock t, string words) { if (t.Text != words) t.Text = words; }

    void BuildPage()
    {
        _ink = new OwnedInk(_dark, Say);
        _brushes.Clear(); _tiles.Clear(); _cards.Clear();
        _rename = null;
        _well = _ink.Of("LvBarSunk", _dark ? 0.35 : 1);
        _clear = _ink.Of("");
        _root = new Grid { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Background = _clear, RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light };
        _back = new Grid { IsHitTestVisible = false };
        _lev = new LevitatePanel("taskview", new CornerRadius(0));
        foreach (var l in _lev.Layers) _back.Children.Add(l);
        _content = new Grid();
        _root.Children.Add(_back);
        _root.Children.Add(_content);
        if (Mantle.App.Shell.Glass.DesktopGlass.ElectronLook)
        {
            // Electron's look opens on the hinge, as the launcher does there; every other run lifts in (LevitateMotion)
            _shade = new Border { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Right, Background = LauncherTokens.HingeDim() };
            _hinge = new HingeMotion(Queue, _shade, (_back, 0), (_content, 0));
            _hinge.Rest();
            _root.Children.Add(_shade);
        }

        // the desktops
        _desks = new StackPanel { Orientation = Orientation.Horizontal, Spacing = TaskViewLayout.DeskGap };
        _deskRow = new Canvas { Height = 84 };
        _deskRow.Children.Add(_desks);
        AutomationProperties.SetAutomationId(_desks, "taskview.desktops");
        _add = new HitBox(AutomationControlType.Button, () => Do(_page.Create()), () => false) { Width = TaskViewLayout.AddW, Height = 84 };
        var addFace = Face();
        _addOutline = Outline(12); _addDrop = Drop();
        addFace.Children.Add(_addDrop);
        addFace.Children.Add(Glyph(Plus, B("LvBarInk"), 16));
        _add.Children.Add(addFace);
        _add.Children.Add(_addOutline);
        _add.PointerEntered += (_, _) => addFace.Background = B("LvBarFillPressed");
        _add.PointerExited += (_, _) => addFace.Background = B("LvBarFillStrong");
        AutomationProperties.SetAutomationId(_add, "taskview.add");
        AutomationProperties.SetName(_add, "New desktop");
        ToolTipService.SetToolTip(_add, "New desktop");
        _desks.Children.Add(_add);
        _stripWords = Line(12, "LvBarInk2");
        _stripWords.MaxWidth = 900;
        AutomationProperties.SetAutomationId(_stripWords, "taskview.desktops.words");
        _stripGlyph = new Grid { VerticalAlignment = VerticalAlignment.Center };
        LauncherGlyphs.Warn(_stripGlyph, B("LvBarWarn"));
        _stripNote = new Grid { ColumnSpacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        _stripNote.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _stripNote.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(_stripWords, 1);
        _stripNote.Children.Add(_stripGlyph);
        _stripNote.Children.Add(_stripWords);
        var strip = new StackPanel { Height = TaskViewLayout.StripH, Padding = new Thickness(48, 24, 48, 0), Spacing = 8, VerticalAlignment = VerticalAlignment.Top };
        strip.Children.Add(_deskRow);
        strip.Children.Add(_stripNote);
        _content.Children.Add(strip);

        // the filter
        var glass = new Grid { Width = 16, Height = 16 };
        LauncherGlyphs.Fill(glass, "web", B("LvBarInk2"), _dark);
        _query = Line(13, "LvBarInk");
        AutomationProperties.SetAutomationId(_query, "taskview.filter");
        AutomationProperties.SetLiveSetting(_query, AutomationLiveSetting.Polite);
        _caret = new Border { Width = 1, Height = 14, Background = B("LvBarInk"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0, 0, 0) };
        _count = Line(11.5, "LvBarInk");
        AutomationProperties.SetAutomationId(_count, "taskview.count");
        var row = new Grid { MinWidth = 252, ColumnSpacing = 0 };
        foreach (var w in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        void Cell(FrameworkElement e, int c) { Grid.SetColumn(e, c); row.Children.Add(e); }
        Cell(new Viewbox { Width = 14, Height = 14, Child = glass, Margin = new Thickness(0, 0, 8, 0) }, 0);
        _query.MaxWidth = 400;
        Cell(_query, 1); Cell(_caret, 2);
        _count.Margin = new Thickness(12, 0, 0, 0);
        Cell(_count, 4);
        _pill = new Border
        {
            MinWidth = 280, MaxWidth = 560, Height = 32, Padding = new Thickness(14, 0, 14, 0), CornerRadius = new CornerRadius(16), Background = B("LvBarFillStrong"),
            BorderBrush = B("LvBarHair"), BorderThickness = new Thickness(1), Child = row, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, TaskViewLayout.StripH + 8, 0, 0),
        };
        _content.Children.Add(_pill);

        // the windows
        _tileLayer = new Canvas();
        _list = new LauncherGrid(AutomationControlType.List);
        AutomationProperties.SetAutomationId(_list, "taskview.list");
        AutomationProperties.SetName(_list, "Open windows");
        _list.Children.Add(_tileLayer);
        _content.Children.Add(_list);
        _emptyCol = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(48, 224, 48, 0), IsHitTestVisible = false };
        _emptyCol.Children.Add(new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(12), Background = B("LvBarFillHover"), HorizontalAlignment = HorizontalAlignment.Center, Child = Glyph(TwoWindows, B("LvBarInk"), 20, 24, 1.5) });
        _empty = Line(14, "LvBarInk");
        _empty.TextWrapping = TextWrapping.Wrap; _empty.MaxWidth = 720; _empty.TextAlignment = TextAlignment.Center;
        AutomationProperties.SetAutomationId(_empty, "taskview.empty");
        _emptyCol.Children.Add(_empty);
        _content.Children.Add(_emptyCol);

        _footCol = new StackPanel { Spacing = 3, MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 10), IsHitTestVisible = false };
        _content.Children.Add(_footCol);

        _toastWords = Line(13, "LvBarInk");
        _toastWords.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(_toastWords, "taskview.toast");
        AutomationProperties.SetLiveSetting(_toastWords, AutomationLiveSetting.Assertive);
        _toastGlyph = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        LauncherGlyphs.Warn(_toastGlyph, B("LvBarWarn"));
        _toast = Card(_toastGlyph, _toastWords, new Thickness(16, 10, 16, 10));
        _toast.MaxWidth = 720;
        _toast.HorizontalAlignment = HorizontalAlignment.Center; _toast.VerticalAlignment = VerticalAlignment.Bottom;
        _toast.Margin = new Thickness(0, 0, 0, 44);
        _content.Children.Add(_toast);

        _chipIcon = new Image { Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0) };
        _chipTitle = Line(13, "LvBarInk");
        _chip = Card(_chipIcon, _chipTitle, new Thickness(8, 6, 12, 6));
        _chip.MaxWidth = 280; _chip.IsHitTestVisible = false;
        _chip.HorizontalAlignment = HorizontalAlignment.Left; _chip.VerticalAlignment = VerticalAlignment.Top;
        _content.Children.Add(_chip);

        _holder = new ContentControl
        {
            Content = _root, IsTabStop = true, UseSystemFocusVisuals = false, HorizontalContentAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(_holder, "taskview.page");
        AutomationProperties.SetName(_holder, "Task view");
        _holder.PreviewKeyDown += (_, e) => Try("a key", () => KeyDown(e));
        _holder.CharacterReceived += (_, e) => Try("a letter", () => Letter(e));
        _root.PointerPressed += (_, e) => Try("the mouse", () => Down(e));
        _root.PointerMoved += (_, e) => Try("the mouse", () => Moved(e));
        _root.PointerReleased += (_, e) => Try("the mouse", () => Up(e));
        _root.PointerCaptureLost += (_, _) => Try("the mouse", Lost);
        _root.PointerWheelChanged += (_, e) => Try("the wheel", () => Wheeled(e));
    }

    /// An opaque card over the page (the notice, what is being dragged): the desktop's own frosted fill has no place here, so a solid one.
    Border Card(FrameworkElement icon, TextBlock words, Thickness pad)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(words, 1);
        g.Children.Add(icon); g.Children.Add(words);
        var face = new Border { Background = B("LvBarFillStrong"), Padding = pad, Child = g };
        return new Border { Background = B("LvBarTile"), CornerRadius = new CornerRadius(10), BorderBrush = B("LvBarHair"), BorderThickness = new Thickness(1), Child = face, Visibility = Visibility.Collapsed };
    }

    void ForgetPage()
    {
        _iconOf.Clear(); _iconWhy.Clear();
        _tiles.Clear(); _cards.Clear();
    }

    void Size()
    {
        if (_root.Width == W && _root.Height == H) return;
        _root.Width = W; _root.Height = H;
        if (_shade != null) _shade.Width = W / 2;
        _lev?.Place(W, H, 0, 0, W, H, _dark);
        if (_s == null) _lev?.Down();
    }

    void ApplyTheme()
    {
        _root.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        _lev?.Theme(_dark);
        _ink.Theme(_dark);
        _well.Opacity = _dark ? 0.35 : 1;
    }

    /* ---- drawing the page model ---------------------------------------------------------------------- */

    void Draw()
    {
        if (_win == null) return;
        DrawDesks();
        string q = _page.Query;
        Put(_query, q.Length > 0 ? q : "Type to filter windows");
        int caretAt = q.Length > 0 ? 2 : 1, hintAt = q.Length > 0 ? 1 : 2;       // the caret stands before the hint, after what is typed
        if (Grid.GetColumn(_caret) != caretAt) { Grid.SetColumn(_caret, caretAt); Grid.SetColumn(_query, hintAt); }
        Put(_count, _page.CountWords);
        DrawTiles();
        string none = _page.Seq != 0 ? _page.EmptyWords : "";
        Put(_empty, none);
        Show(_emptyCol, none.Length > 0);
        DrawFoot();
        DrawChip();
    }

    void DrawTiles()
    {
        var tiles = _page.Tiles();
        var g = _page.Grid;
        while (_tiles.Count < tiles.Count)
        {
            var t = new TileView(this, _tiles.Count);
            _tiles.Add(t);
            _tileLayer.Children.Add(t);
        }
        for (int i = 0; i < _tiles.Count; i++) _tiles[i].Set(i < tiles.Count ? tiles[i] : null, g);
    }

    void DrawDesks()
    {
        var desks = _page.Desks();
        while (_cards.Count < desks.Count)
        {
            var c = new DeskView(this, _cards.Count);
            _cards.Add(c);
            _desks.Children.Insert(_cards.Count - 1, c);
        }
        for (int i = 0; i < _cards.Count; i++) _cards[i].Set(i < desks.Count ? desks[i] : null);
        Show(_add, _page.ShowAdd);
        Show(_addOutline, _page.AddFocused);
        Show(_addDrop, _page.AddDropTarget);
        PlaceDesks(desks);
        string words = _page.Seq != 0 ? _page.StripWords : "";
        Put(_stripWords, words);
        Show(_stripNote, words.Length > 0);
        Show(_stripGlyph, _page.StripWarn);
        var ink = B(_page.StripWarn ? "LvBarWarn" : "LvBarInk2");
        if (!ReferenceEquals(_stripWords.Foreground, ink)) _stripWords.Foreground = ink;
        if (_page.Renaming is null && _rename is { } box)                          // the desktop being named is gone
        {
            _rename = null;
            if (box.Parent is Panel p) p.Children.Remove(box);
        }
    }

    /// The row is centred while it fits. Past that it is cut off at both ends (4 DIP out, so a card's outline is whole) and
    /// follows the card the keyboard is on, else the desktop in use: that one is never the one cut off.
    void PlaceDesks(IReadOnlyList<TaskViewDeskCard> desks)
    {
        int want = _page.AddFocused ? desks.Count : -1, now = -1;
        for (int i = 0; i < desks.Count; i++)
        {
            if (desks[i].Focused || desks[i].Renaming) want = i;
            if (desks[i].Current) now = i;
        }
        if (_deskSeq != _page.Seq) { _deskSeq = _page.Seq; _deskLeft = 0; }                // another opening starts at the first desktop
        double room = Math.Max(0, W - 2 * TaskViewLayout.PadX);
        _deskLeft = TaskViewLayout.StripLeft(desks.Count, _page.ShowAdd, room, want >= 0 ? want : now, _deskLeft);
        if (Canvas.GetLeft(_desks) != _deskLeft) Canvas.SetLeft(_desks, _deskLeft);
        if (_deskRow.Clip is not { } c || c.Rect.Width != room + 8) _deskRow.Clip = new RectangleGeometry { Rect = new(-4, -4, room + 8, 92) };
    }

    string _footSaid = "";
    void DrawFoot()
    {
        var warn = _page.Seq != 0 ? _page.FootWarnings() : Array.Empty<string>();
        string scroll = _page.Seq != 0 ? _page.ScrollWords : "", all = string.Join('\n', warn) + "\0" + scroll;
        if (all == _footSaid && _footCol.Children.Count > 0 == (warn.Count > 0 || scroll.Length > 0)) return;
        _footSaid = all;
        _footCol.Children.Clear();
        void Add(string words, bool bad, string id)                                // the id is on the words: a plain panel has no automation peer
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            if (bad) { var m = new Grid { VerticalAlignment = VerticalAlignment.Center }; LauncherGlyphs.Warn(m, B("LvBarWarn")); line.Children.Add(m); }
            var t = Line(12, bad ? "LvBarWarn" : "LvBarInk2");
            t.Text = words; t.MaxWidth = 880;
            AutomationProperties.SetAutomationId(t, id);
            line.Children.Add(t);
            _footCol.Children.Add(line);
        }
        int n = 0;
        foreach (var w in warn) Add(w, true, "taskview.foot.warning." + n++);
        if (scroll.Length > 0) Add(scroll, false, "taskview.foot");
    }

    Point _pointer;
    void DrawChip()
    {
        bool on = _page.Dragging && _page.DragTitle is not null;
        if (on)
        {
            Put(_chipTitle, _page.DragTitle!);
            var pic = _dragHwnd is { } h && _iconOf.TryGetValue(h, out var i) ? i : null;
            if (!ReferenceEquals(_chipIcon.Source, pic)) _chipIcon.Source = pic;
            Show(_chipIcon, pic is not null);
            _chip.Margin = new Thickness(Math.Max(0, Math.Min(_pointer.X + 12, W - 292)), Math.Max(0, Math.Min(_pointer.Y + 12, H - 48)), 0, 0);
        }
        Show(_chip, on);
    }

    void Toast(string words, bool info)
    {
        if (_win == null || _s == null) return;
        Show(_toastGlyph, !info);
        Put(_toastWords, words);
        bool fresh = _toast.Visibility != Visibility.Visible;
        Show(_toast, true);
        if (fresh) LevitateMotion.PopIn(_toast);
        FrameworkElementAutomationPeer.CreatePeerForElement(_toastWords)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        if (_toastTimer is { } old) { old.Stop(); _timers.Remove(old); }
        _toastTimer = After(TaskViewPage.ToastMs, () => Try("the notice", HideToast));
        SyncPictures(false);
    }

    void HideToast()
    {
        if (_win == null || _toast.Visibility != Visibility.Visible) return;
        Show(_toast, false);
        SyncPictures(false);
    }

    void StartCaret()
    {
        _caret.Opacity = 1;
        if (LevitateMotion.Reduced()) return;
        if (_caretTimer == null)
        {
            _caretTimer = Queue.CreateTimer();
            _caretTimer.Interval = TimeSpan.FromMilliseconds(500);
            _caretTimer.Tick += (_, _) =>
            {
                if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
                if (_win != null) _caret.Opacity = _caret.Opacity > 0 ? 0 : 1;
            };
        }
        _caretTimer.Start();
    }

    void StopPageTimers()
    {
        _caretTimer?.Stop();
        _deskTimer = _toastTimer = null;
        _deskClicked = null;
        _downOn = null; _pressed = false; _wheel = 0; _dragHwnd = null;
    }

    /* ---- the live pictures ------------------------------------------------------------------------------ */

    /// <summary>Asks Windows for the live pictures the page shows now. They are drawn over everything on the page, so a tile
    /// under the notice or under what is dragged goes without for that long (its program's icon shows).
    /// <paramref name="again"/>: also when the same ones are up already (a new list, a new place).</summary>
    void SyncPictures(bool again)
    {
        if (_s == null || !_landed || !_up || _win == null || _hwnd == IntPtr.Zero) return;
        var g = _page.Grid;
        var cover = new List<PhysRect>();
        foreach (var b in new[] { _toast, _chip })
            if (b.Visibility == Visibility.Visible)
            {
                b.UpdateLayout();
                double x = ReferenceEquals(b, _chip) ? _chip.Margin.Left : (W - b.ActualWidth) / 2, y = ReferenceEquals(b, _chip) ? _chip.Margin.Top : H - 44 - b.ActualHeight;
                cover.Add(new PhysRect((int)x, (int)y, (int)Math.Ceiling(b.ActualWidth) + 1, (int)Math.Ceiling(b.ActualHeight) + 1));
            }
        var want = new List<Thumbs.Entry>();
        foreach (var t in _page.Tiles())
        {
            double x = t.X + TaskViewLayout.Inset, y = t.Y + TaskViewLayout.Inset;
            if (cover.Any(c => x < c.X + c.W && c.X < x + g.PvW && y < c.Y + c.H && c.Y < y + g.PvH)) continue;
            want.Add(new Thumbs.Entry(t.Window.Hwnd, x * _scale, y * _scale, g.PvW * _scale, g.PvH * _scale));
        }
        if (!again && want.SequenceEqual(_shownPictures)) return;
        bool first = _shownPictures.Count == 0 && want.Count > TaskViewGuards.FirstBatch;
        AskPictures(first ? want.GetRange(0, TaskViewGuards.FirstBatch) : want);
        if (!first) return;
        int round = _round;
        Queue.PostUi("taskview pictures", () => { if (round == _round && _s != null) Try("the pictures", () => SyncPictures(true)); });
    }

    void AskPictures(List<Thumbs.Entry> want)
    {
        _thumbs ??= new Thumbs("taskview", Say);
        _shownPictures = want;
        var got = _thumbs.Sync(_hwnd, want);
        _page.Pictures(got.Select(r => new KeyValuePair<string, TaskViewPicture>(r.Hwnd, new TaskViewPicture(r.Ok, r.Reason, r.Minimized))));
        DrawTiles();
        DrawFoot();
    }

    void ClearPictures(string why)
    {
        _shownPictures = new();
        if (_thumbs is { Count: > 0 } t) t.Clear(why);
    }

    /* ---- the programs' icons ------------------------------------------------------------------------------- */

    internal void Icon(TaskViewOverlay.IconMsg m)
    {
        if (_s?.Seq != m.Seq || _win == null) return;
        if (m.Url == null) { _iconWhy[m.Hwnd] = m.Reason ?? IconNone; PaintIcon(m.Hwnd); return; }
        Go("a program's icon", async () =>
        {
            var (img, bad) = await _icons.Get(m.Url, SwitcherSurface.Decode);
            if (bad != null) Say($"a program's icon could not be read ({bad.GetType().Name}); its letter is shown, and it is tried again at the next Win+Tab");
            if (_win == null || _s?.Seq != m.Seq) return;
            if (img != null) { _iconOf[m.Hwnd] = img; _iconWhy.Remove(m.Hwnd); }
            else _iconWhy[m.Hwnd] = "no icon: the image would not decode";
            PaintIcon(m.Hwnd);
        });
    }

    void PaintIcon(string hwnd) { foreach (var t in _tiles) if (t.Data?.Window.Hwnd == hwnd) t.PaintIcon(); }

    /* ---- the keys --------------------------------------------------------------------------------------------- */

    static bool Held(VirtualKey k) => (InputKeyboardSource.GetKeyStateForCurrentThread(k) & global::Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;

    void KeyDown(KeyRoutedEventArgs e)
    {
        if (_s == null) { e.Handled = true; return; }
        if (_page.Renaming is not null) return;                                    // the name box's own
        string? key = e.Key switch
        {
            VirtualKey.Up => "ArrowUp", VirtualKey.Down => "ArrowDown", VirtualKey.Left => "ArrowLeft", VirtualKey.Right => "ArrowRight",
            VirtualKey.Enter => "Enter", VirtualKey.Escape => "Escape", VirtualKey.Tab => "Tab", VirtualKey.Delete => "Delete", VirtualKey.Back => "Backspace",
            VirtualKey.Home => "Home", VirtualKey.End => "End", VirtualKey.F2 => "F2", _ => null,
        };
        if (key == null) return;
        if (e.KeyStatus.WasKeyDown && (key is "Enter" or "Delete")) { e.Handled = true; return; }   // held down is one press
        e.Handled = Press(key, Held(VirtualKey.Control), Held(VirtualKey.Menu) || Held(VirtualKey.LeftWindows) || Held(VirtualKey.RightWindows));
    }

    void Letter(CharacterReceivedRoutedEventArgs e)
    {
        if (_s == null || _page.Renaming is not null || char.IsControl(e.Character)) return;
        bool ctrl = Held(VirtualKey.Control), alt = Held(VirtualKey.Menu);
        bool graph = ctrl && alt;                                                  // AltGr types
        string c = e.Character.ToString();
        if (char.IsHighSurrogate(e.Character)) { _high = e.Character; e.Handled = true; return; }
        if (char.IsLowSurrogate(e.Character) && _high is { } hi) c = new string(new[] { hi, e.Character });
        _high = null;
        e.Handled = Press(c, ctrl && !graph, alt && !graph);
    }
    char? _high;

    bool Press(string key, bool ctrl, bool altOrWin)
    {
        if (!_page.Key(key, ctrl, altOrWin, out var ask)) return false;
        Draw();
        SyncPictures(false);
        Do(ask);
        return true;
    }

    /* ---- the mouse ---------------------------------------------------------------------------------------------- */

    object? _downOn;                               // what the button went down on; null: the empty page
    bool _pressed;
    int _wheel;
    string? _dragHwnd;
    static readonly object Nothing = new();        // the filter, the notice, the name box: a click there does nothing

    object? Under(Point p)
    {
        if ((_toast.Visibility == Visibility.Visible && Inside(_toast, p)) || Inside(_pill, p)) return Nothing;
        foreach (var t in _tiles) if (t.Data != null && Inside(t, p)) return t;
        if (_rename != null && Inside(_rename, p)) return Nothing;
        foreach (var c in _cards) if (c.Card != null && Inside(c, p)) return c;
        return _add.Visibility == Visibility.Visible && Inside(_add, p) ? _add : null;
    }

    bool Inside(FrameworkElement e, Point p)
    {
        var at = e.TransformToVisual(_root).TransformPoint(new Point(0, 0));
        return p.X >= at.X && p.Y >= at.Y && p.X < at.X + e.ActualWidth && p.Y < at.Y + e.ActualHeight;
    }

    void Down(PointerRoutedEventArgs e)
    {
        var at = e.GetCurrentPoint(_root);
        if (_s == null || !at.Properties.IsLeftButtonPressed) return;
        _downOn = Under(at.Position);
        _pressed = true;
        _pointer = at.Position;
        if (_downOn is TileView { Data: { } d } t) { _dragHwnd = d.Window.Hwnd; _page.Press(d.I, _pointer.X, _pointer.Y); LevitateMotion.Press(t, 0.985); }
        _root.CapturePointer(e.Pointer);
        if (!ReferenceEquals(_downOn, Nothing) && _page.Renaming is null && Takes) _holder.Focus(FocusState.Programmatic);
        else if (_page.Renaming is not null && !ReferenceEquals(_downOn, Nothing)) FinishRename(true);
        e.Handled = true;
    }

    void Moved(PointerRoutedEventArgs e)
    {
        if (_s == null || !_pressed) return;
        _pointer = e.GetCurrentPoint(_root).Position;
        var on = Under(_pointer);
        bool changed = _page.DragTo(_pointer.X, _pointer.Y, (on as DeskView)?.Card?.Id, ReferenceEquals(on, _add));
        if (changed) Draw(); else if (_page.Dragging) DrawChip();
        if (_page.Dragging) SyncPictures(false);
    }

    void Up(PointerRoutedEventArgs e)
    {
        if (!_pressed) return;
        _pressed = false;
        var from = _downOn;
        _downOn = null;
        if (from is TileView pressed) LevitateMotion.Release(pressed, 0.985);
        _root.ReleasePointerCapture(e.Pointer);
        if (_s == null) return;
        _pointer = e.GetCurrentPoint(_root).Position;
        var on = Under(_pointer);
        // the release is the drag's last move: one let go far from its press is no click, even if no move was heard between
        _page.DragTo(_pointer.X, _pointer.Y, (on as DeskView)?.Card?.Id, ReferenceEquals(on, _add));
        bool dragged = _page.Dragging;
        var drop = _page.Release();
        _dragHwnd = null;
        if (dragged)
        {
            _page.ClickEmpty();                                                    // the end of a drag is not a click
            Say("drag ended: " + _page.DragEnd);
            Draw();
            SyncPictures(false);
            if (_page.DragEnd.EndsWith(TaskViewPage.DropBusy, StringComparison.Ordinal)) Toast(TaskViewPage.CouldNot + " " + TaskViewPage.DropBusy, info: false);
            Do(drop);
            return;
        }
        if (from is TileView && _page.DragEnd.Length > 0) Say("drag ended: " + _page.DragEnd);         // before the button came up
        if (!ReferenceEquals(on, from)) return;
        switch (on)
        {
            case TileView { Data: { } d }: Do(_page.ClickTile(d.I)); break;
            case DeskView { Card: { } c }: DeskClicked(c.Id); break;
            case HitBox: Do(_page.Create()); break;
            case null: Do(_page.ClickEmpty()); break;
        }
    }

    void Lost()
    {
        if (!_pressed) return;                                                     // our own release
        _pressed = false; _downOn = null; _dragHwnd = null;
        bool was = _page.Dragging;
        _page.CancelDrag();
        if (was) { Say("drag ended: Windows took the mouse away"); Draw(); SyncPictures(false); }
    }

    void DeskClicked(string id)
    {
        if (_deskTimer is { } waiting)
        {
            waiting.Stop(); _timers.Remove(waiting); _deskTimer = null;
            if (_deskClicked == id) { _page.DoubleClickDesk(id); Draw(); return; }
        }
        if (!_page.ClickDesk(id)) return;
        _deskClicked = id;
        _deskTimer = After(TaskViewPage.DeskClickMs, () => { _deskTimer = null; Try("a click on a desktop", () => Do(_page.DeskClickDue())); });
    }

    void Wheeled(PointerRoutedEventArgs e)
    {
        if (_s == null) return;
        _wheel += e.GetCurrentPoint(_root).Properties.MouseWheelDelta;
        e.Handled = true;
        if (Math.Abs(_wheel) < 120) return;
        bool down = _wheel < 0;
        _wheel = 0;
        if (_page.Wheel(down)) { Draw(); SyncPictures(false); }
    }

    /* ---- naming a desktop ------------------------------------------------------------------------------------------ */

    TextBox RenameBox()
    {
        var (text, hint) = _page.RenameBox ?? ("", "");
        var b = new TextBox
        {
            Text = text, PlaceholderText = hint, MaxLength = 100, FontSize = 12.5, Height = 26, MinHeight = 0, Padding = new Thickness(6, 3, 6, 3),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-7, 28, -7, 0),
        };
        foreach (string s in new[] { "", "PointerOver", "Focused", "Disabled" })
        {
            b.Resources["TextControlBackground" + s] = B("LvBarSunk");
            b.Resources["TextControlBorderBrush" + s] = B(OwnedInk.AccentKey);
            b.Resources["TextControlForeground" + s] = B("LvBarInk");
            b.Resources["TextControlPlaceholderForeground" + s] = B("LvBarInk2");
        }
        b.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(1);
        AutomationProperties.SetAutomationId(b, "taskview.rename");
        AutomationProperties.SetName(b, "New name for " + hint);
        b.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (VirtualKey.Enter or VirtualKey.Escape)) return;
            e.Handled = true;
            Try("naming a desktop", () => FinishRename(e.Key == VirtualKey.Enter));
        };
        b.Loaded += (_, _) => { if (Takes) b.Focus(FocusState.Programmatic); b.SelectAll(); };
        b.LostFocus += (_, _) =>
        {
            if (ReferenceEquals(b, _rename) && Takes && _s != null && Mantle.App.Native.Win32.GetForegroundWindow() == _hwnd) Try("naming a desktop", () => FinishRename(true));
        };
        return b;
    }

    void FinishRename(bool commit)
    {
        if (_rename is not { } b) return;
        _rename = null;
        string text = b.Text;
        if (Takes) _holder.Focus(FocusState.Programmatic);
        if (b.Parent is Panel p) p.Children.Remove(b);
        var ask = _page.FinishRename(commit, text);
        Draw();
        Do(ask);
    }

    /* ---- one thing on the page that can be clicked ------------------------------------------------------------------- */

    partial class HitBox : Grid
    {
        readonly AutomationControlType _type;
        internal readonly Action Do;
        internal readonly Func<bool> On;
        public HitBox(AutomationControlType type, Action invoke, Func<bool> on) { _type = type; Do = invoke; On = on; }
        protected override AutomationPeer OnCreateAutomationPeer() => new HitPeer(this, _type);
    }

    sealed partial class HitPeer : FrameworkElementAutomationPeer, Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider, Microsoft.UI.Xaml.Automation.Provider.ISelectionItemProvider
    {
        readonly HitBox _b;
        readonly AutomationControlType _type;
        public HitPeer(HitBox b, AutomationControlType type) : base(b) { _b = b; _type = type; }
        protected override AutomationControlType GetAutomationControlTypeCore() => _type;
        protected override string GetClassNameCore() => "TaskView" + _type;
        protected override object? GetPatternCore(PatternInterface p) =>
            p == PatternInterface.Invoke || p == PatternInterface.SelectionItem && _type == AutomationControlType.ListItem ? this : base.GetPatternCore(p);
        public void Invoke() => _b.DispatcherQueue.PostUi("taskview invoke", () => _b.Do());
        public bool IsSelected => _b.On();
        public Microsoft.UI.Xaml.Automation.Provider.IRawElementProviderSimple? SelectionContainer => null;
        public void AddToSelection() => Invoke();
        public void RemoveFromSelection() { }
        public void Select() => Invoke();
    }

    /// One window: the well its live picture is drawn over (the program's icon, faint, until then), then its icon and title.
    sealed partial class TileView : HitBox
    {
        readonly TaskViewSurface _v;
        readonly Border _box, _faintLetterBox, _capLetterBox, _ring;
        readonly TextBlock _faintLetter, _capLetter, _title, _words;
        readonly Image _faint, _capIcon;
        readonly StackPanel _wordsRow, _hung;
        readonly Grid _wordsGlyph;
        readonly Button _x;
        TaskViewGrid? _grid;
        bool _over;
        public TaskViewTile? Data;

        public TileView(TaskViewSurface v, int at) : this(v, at, new TileView?[1]) { }
        TileView(TaskViewSurface v, int at, TileView?[] me) : base(AutomationControlType.ListItem,
            () => { if (me[0]?.Data is { } d && v._s != null) v.Do(v._page.Activate(d.I)); }, () => me[0]?.Data?.Selected == true)
        {
            me[0] = this;
            _v = v;
            CornerRadius = new CornerRadius(8);
            Background = v._clear;
            Visibility = Visibility.Collapsed;
            AutomationProperties.SetAutomationId(this, "taskview.tile." + at);
            _faint = new Image { Width = 48, Height = 48, Opacity = 0.5, Visibility = Visibility.Collapsed };
            _faintLetter = v.Line(22, "LvBarInk2", true);
            _faintLetter.HorizontalAlignment = HorizontalAlignment.Center;
            _faintLetterBox = new Border { Width = 48, Height = 48, CornerRadius = new CornerRadius(12), Background = v.B("LvBarTile"), Opacity = 0.7, Child = _faintLetter };
            _wordsGlyph = new Grid { VerticalAlignment = VerticalAlignment.Center };
            LauncherGlyphs.Warn(_wordsGlyph, v.B("LvBarWarn"));
            _words = v.Line(11, "LvBarInk2");
            _wordsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 8, 8), Visibility = Visibility.Collapsed };
            _wordsRow.Children.Add(_wordsGlyph); _wordsRow.Children.Add(_words);
            var inner = new Grid();
            inner.Children.Add(_faint); inner.Children.Add(_faintLetterBox); inner.Children.Add(_wordsRow);
            _box = new Border { CornerRadius = new CornerRadius(4), Background = v._well, Child = inner, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(TaskViewLayout.Inset, TaskViewLayout.Inset, 0, 0) };
            Children.Add(_box);

            var cap = new Grid { Height = TaskViewLayout.CapH, VerticalAlignment = VerticalAlignment.Bottom, Padding = new Thickness(10, 0, 32, 0), ColumnSpacing = 8 };
            cap.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            cap.ColumnDefinitions.Add(new ColumnDefinition());
            cap.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _capIcon = new Image { Width = 18, Height = 18, Visibility = Visibility.Collapsed };
            _capLetter = v.Line(11, "LvBarTileInk", true);
            _capLetter.HorizontalAlignment = HorizontalAlignment.Center;
            _capLetterBox = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(4), Background = v.B("LvBarTile"), Child = _capLetter };
            _title = v.Line(13, "LvBarInk2");
            _hung = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Visibility = Visibility.Collapsed };
            var mark = new Grid { VerticalAlignment = VerticalAlignment.Center };
            LauncherGlyphs.Warn(mark, v.B("LvBarWarn"));
            var not = v.Line(11, "LvBarWarn");
            not.Text = "Not responding";
            _hung.Children.Add(mark); _hung.Children.Add(not);
            Grid.SetColumn(_title, 1); Grid.SetColumn(_hung, 2);
            cap.Children.Add(_capIcon); cap.Children.Add(_capLetterBox); cap.Children.Add(_title); cap.Children.Add(_hung);
            Children.Add(cap);
            _ring = new Border { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(8), BorderBrush = v.B(OwnedInk.AccentKey), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            Children.Add(_ring);
            _x = v.CrossButton("taskview.close." + at, () => { if (Data is { } d) v.Do(v._page.CloseWindow(d.I)); });
            _x.HorizontalAlignment = HorizontalAlignment.Right; _x.VerticalAlignment = VerticalAlignment.Bottom;
            _x.Margin = new Thickness(0, 0, 4, 6);
            Children.Add(_x);
            PointerEntered += (_, _) => { _over = true; Paint(); };
            PointerExited += (_, _) => { _over = false; Paint(); };
        }

        public void Set(TaskViewTile? t, TaskViewGrid g)
        {
            if (t == Data && g == _grid) return;
            var old = Data;
            Data = t;
            if (t is null) { _grid = null; Show(this, false); _over = false; _title.Text = _words.Text = ""; _capIcon.Source = _faint.Source = null; return; }
            if (_grid != g) { Width = g.TileW; Height = g.TileH; _box.Width = g.PvW; _box.Height = g.PvH; _words.MaxWidth = Math.Max(40, g.PvW - 40); _grid = g; }
            if (old is null || old.X != t.X || old.Y != t.Y) { Canvas.SetLeft(this, t.X); Canvas.SetTop(this, t.Y); }
            string title = t.Window.Title.Length > 0 ? t.Window.Title : "Untitled window";
            if (_title.Text != title)
            {
                _title.Text = title;
                AutomationProperties.SetName(this, title);
                AutomationProperties.SetName(_x, "Close " + title);
                ToolTipService.SetToolTip(this, title);
                ToolTipService.SetToolTip(_x, "Close " + title);
            }
            Put(_words, t.Words);
            _wordsRow.Visibility = t.Words.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _wordsGlyph.Visibility = t.Warn ? Visibility.Visible : Visibility.Collapsed;
            _hung.Visibility = t.Window.Hung ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetItemStatus(this, t.Window.Hung ? "Not responding" : t.Words);
            if (old?.Window.Hwnd != t.Window.Hwnd || old.App != t.App) PaintIcon();
            Paint();
            Show(this, true);
        }

        void Paint()
        {
            if (Data is not { } t) return;
            bool lit = _over || t.Selected;
            Background = lit ? _v.B("LvBarFillStrong") : _v._clear;
            _title.Foreground = _v.B(lit ? "LvBarInk" : "LvBarInk2");
            _title.FontWeight = t.Selected ? FontWeights.SemiBold : FontWeights.Normal;
            _ring.Visibility = t.Selected ? Visibility.Visible : Visibility.Collapsed;
            _x.Opacity = lit ? 1 : 0; _x.IsHitTestVisible = lit;
            Opacity = t.Dragging ? 0.55 : 1;
        }

        public void PaintIcon()
        {
            if (Data is not { } t) return;
            _v._iconOf.TryGetValue(t.Window.Hwnd, out var pic);
            _capIcon.Source = _faint.Source = pic;
            _capIcon.Visibility = _faint.Visibility = pic != null ? Visibility.Visible : Visibility.Collapsed;
            _capLetterBox.Visibility = _faintLetterBox.Visibility = pic == null ? Visibility.Visible : Visibility.Collapsed;
            string from = t.App.Length > 0 ? t.App : t.Window.Title;
            string letter = from.Length > 0 ? System.Globalization.StringInfo.GetNextTextElement(from).ToUpperInvariant() : "?";
            Put(_capLetter, letter); Put(_faintLetter, letter);
            string said = pic != null ? "" : _v._iconWhy.TryGetValue(t.Window.Hwnd, out var why) ? why : IconUnread;
            AutomationProperties.SetHelpText(this, said);
            ToolTipService.SetToolTip(_capLetterBox, said.Length > 0 ? said : null);   // TV-067: the letter says why it is not the icon
        }
    }

    /// One desktop: a mark for each of its windows, its name, what is on it, and the X that removes it.
    sealed partial class DeskView : HitBox
    {
        readonly TaskViewSurface _v;
        readonly StackPanel _mini;
        readonly TextBlock _name, _meta;
        readonly Border _tick, _outline, _drop, _sunk;
        readonly Grid _body;
        readonly Button _x;
        bool _over;
        public TaskViewDeskCard? Card;

        public DeskView(TaskViewSurface v, int at) : this(v, at, new DeskView?[1]) { }
        DeskView(TaskViewSurface v, int at, DeskView?[] me) : base(AutomationControlType.ListItem,
            () => { if (me[0]?.Card is { } c && v._s != null && v._page.ClickDesk(c.Id)) v.Do(v._page.DeskClickDue()); }, () => me[0]?.Card?.Current == true)
        {
            me[0] = this;
            _v = v;
            Width = TaskViewLayout.DeskW; Height = 84;
            AutomationProperties.SetAutomationId(this, "taskview.desktop." + at);
            _sunk = new Border { Background = v.B("LvBarFillHover"), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            _drop = Of(v.Drop());
            _mini = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, Height = 30, VerticalAlignment = VerticalAlignment.Top };
            _name = v.Line(12.5, "LvBarInk", true);
            _name.VerticalAlignment = VerticalAlignment.Top; _name.Margin = new Thickness(0, 31, 0, 0);
            _meta = v.Line(11, "LvBarInk");
            _meta.VerticalAlignment = VerticalAlignment.Top; _meta.Margin = new Thickness(0, 48, 0, 0);
            _body = new Grid { Margin = new Thickness(11, 7, 11, 0) };
            _body.Children.Add(_mini); _body.Children.Add(_name); _body.Children.Add(_meta);
            _tick = new Border { Width = 20, Height = 3, CornerRadius = new CornerRadius(2), Background = v.B(OwnedInk.AccentKey), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) };
            _outline = Of(v.Outline(12));
            _x = v.CrossButton("taskview.remove." + at, () => { if (Card is { } c) v.Do(v._page.Remove(c.Id)); });
            _x.HorizontalAlignment = HorizontalAlignment.Right; _x.VerticalAlignment = VerticalAlignment.Top; _x.Margin = new Thickness(0, 5, 5, 0);
            var face = v.Face();
            foreach (var e in new UIElement[] { _sunk, _drop, _body, _tick, _x }) face.Children.Add(e);
            Children.Add(face);
            Children.Add(_outline);
            PointerEntered += (_, _) => { _over = true; Paint(); };
            PointerExited += (_, _) => { _over = false; Paint(); };
        }
        static Border Of(Border b) => b;

        public void Set(TaskViewDeskCard? c)
        {
            if (c == Card) return;
            var old = Card;
            Card = c;
            Show(this, c is not null);
            if (c is null) { _over = false; return; }
            if (_mini.Children.Count != c.Mini)
            {
                while (_mini.Children.Count > c.Mini) _mini.Children.RemoveAt(_mini.Children.Count - 1);
                while (_mini.Children.Count < c.Mini)
                    _mini.Children.Add(new Border { Width = 14, Height = 13, CornerRadius = new CornerRadius(3), Background = _v.B("LvBarFillPressed"), BorderBrush = _v.B("LvBarHair"), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center });
                double w = c.Mini > 5 ? 14 : 22;                                       // eight still fit beside the X
                foreach (var m in _mini.Children) ((Border)m).Width = w;
            }
            Put(_name, c.Name);
            Put(_meta, c.Meta);
            if (old?.Name != c.Name)
            {
                AutomationProperties.SetName(this, c.Name);
                AutomationProperties.SetName(_x, "Remove " + c.Name);
                ToolTipService.SetToolTip(_x, "Remove " + c.Name + " (its windows move next door)");
            }
            if (old?.Tip != c.Tip) ToolTipService.SetToolTip(this, c.Tip.Length > 0 ? c.Tip : null);
            AutomationProperties.SetItemStatus(this, c.Current ? "Current desktop" : "");
            AutomationProperties.SetHelpText(this, c.Meta);
            _tick.Visibility = c.Current ? Visibility.Visible : Visibility.Collapsed;
            _outline.Visibility = c.Focused ? Visibility.Visible : Visibility.Collapsed;
            _drop.Visibility = c.DropTarget ? Visibility.Visible : Visibility.Collapsed;
            _name.Visibility = c.Renaming ? Visibility.Collapsed : Visibility.Visible;
            if (c.Renaming && old?.Renaming != true) _body.Children.Add(_v._rename = _v.RenameBox());
            Paint();
        }

        void Paint()
        {
            if (Card is not { } c) return;
            _sunk.Visibility = _over ? Visibility.Visible : Visibility.Collapsed;
            bool x = c.CanRemove && !c.Renaming && (_over || c.Focused);
            _x.Opacity = x ? 1 : 0; _x.IsHitTestVisible = x;
            double o = _v._page.CanWrite ? 1 : 0.92;
            if (Opacity != o) Opacity = o;
        }
    }
}
