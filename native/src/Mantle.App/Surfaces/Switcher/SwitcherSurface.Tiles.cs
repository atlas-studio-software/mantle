using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Shell;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Switcher;
using Mantle.Core.Look;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.Switcher;

// What is drawn: the panel, one tile per window, the ring that slides to the chosen one, the words at the foot, and the
// empty pane; and the report back when a frame of it has really been drawn.
internal sealed partial class SwitcherSurface
{
    /// The panel inside the real window, DIP: Core's margin, plus the overlay's extra room at the side.
    const double PanelX = SwitcherLayout.Margin + SwitcherOverlay.Side, PanelY = SwitcherLayout.Margin, PanelRadius = 20;
    const double RingMs = 320, FadeMs = 160, ArriveMs = 240;
    /// Steps closer together than this are a held key (auto-repeat comes about every 33 ms; the event does not say so).
    const long HeldMs = 80;
    /// The empty pane's two overlapping squares (switcher.js STACK, 24 x 24).
    const string Stack = "M8 7.5V5.6A2.1 2.1 0 0 1 10.1 3.5h8.3a2.1 2.1 0 0 1 2.1 2.1v7.3a2.1 2.1 0 0 1-2.1 2.1H17"
        + "M5.6 8H14.9A2.1 2.1 0 0 1 17 10.1V17.9A2.1 2.1 0 0 1 14.9 20H5.6A2.1 2.1 0 0 1 3.5 17.9V10.1A2.1 2.1 0 0 1 5.6 8z";

    /// ui/switcher/switcher.js WORDS and plainThumb: exactly these.
    static class Words
    {
        public const string Empty = "No open windows", Untitled = "Untitled window", Hung = "Not responding", Minimized = "Minimized",
            NoPreviews = "Previews aren't available right now", Offset = "Previews may sit a little off their tiles",
            ScreenOrder = "Shown in screen order, not most recent first", ClickFailed = "That click didn't switch. Let go of Alt to switch instead.";

        public static string Thumb(string? reason)
        {
            string r = reason ?? "";
            bool Has(params string[] any) => Array.Exists(any, x => r.Contains(x, StringComparison.OrdinalIgnoreCase));
            if (Has("has closed", "window closed")) return "This window has closed";
            if (Has("not allowed", "refused access", "access denied")) return "Windows doesn't let Mantle preview this window";
            if (Has("cloak", "hidden", "another desktop", "suspended")) return "Windows is keeping this window out of sight, so there is no preview";
            if (Has("0 x 0", "no room")) return "This window has no size right now, so there is no preview";
            return "Windows didn't give Mantle a preview of this window";
        }
    }

    OwnedInk _ink = null!;
    Grid _root = null!, _panel = null!, _empty = null!, _view = null!;
    LauncherGrid _list = null!;
    Canvas _rows = null!;
    Image _shadow = null!;
    Border _ring = null!, _fill = null!;                                   // the chosen tile: a ring over it, a fill under it
    TextBlock _foot = null!;
    SolidColorBrush _well = null!;
    readonly List<Tile> _tiles = new();
    readonly Dictionary<string, string> _footParts = new(StringComparer.Ordinal);
    readonly SwitcherPictures<ImageSource> _pictures = new();

    long _seq;
    int _sel = -1, _first;
    long _movedAt;
    IReadOnlyList<SwitcherItem> _items = Array.Empty<SwitcherItem>();
    SwitcherGeometry _lay = null!;
    double _winW, _winH, _left = SwitcherLayout.Margin;   // _left: the panel's own left edge inside Core's window
    SwitcherOverlay.SpotMsg? _spot;

    /* ---- the tree ------------------------------------------------------------------------------ */

    void Build()
    {
        _ink = new OwnedInk(_dark, _ctx.Log.Line);
        _well = _ink.Of("LvBarSunk");
        _tiles.Clear();
        _root = new Grid();
        _shadow = new Image { Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
        _root.Children.Add(_shadow);
        _panel = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(PanelX, PanelY, 0, 0), CornerRadius = new CornerRadius(PanelRadius),
        };
        _lev = new LevitatePanel("switcher", new CornerRadius(PanelRadius));
        foreach (var l in _lev.Layers) _panel.Children.Add(l);

        _rows = new Canvas { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        _ring = new Border { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(8), BorderBrush = _ink.Of(OwnedInk.AccentKey), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _fill = new Border { CornerRadius = new CornerRadius(8), Background = _ink.Of("LvBarFillOn"), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        Canvas.SetZIndex(_ring, 1);
        Canvas.SetZIndex(_fill, -1);
        foreach (var b in new[] { _fill, _ring })
        {
            ElementCompositionPreview.SetIsTranslationEnabled(b, true);
            _rows.Children.Add(b);
        }
        _view = new Grid { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(SwitcherLayout.Pad), CornerRadius = new CornerRadius(8) };
        _view.Children.Add(_rows);
        _list = new LauncherGrid(AutomationControlType.List);
        AutomationProperties.SetAutomationId(_list, "switcher.list");
        AutomationProperties.SetName(_list, "Open windows");
        _list.Children.Add(_view);
        _panel.Children.Add(_list);

        _empty = EmptyPane();
        _panel.Children.Add(_empty);
        _note = NotePane();                                                // SwitcherSurface.Notice.cs
        _panel.Children.Add(_note);

        _foot = new TextBlock
        {
            FontSize = 11, LineHeight = 12, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, Height = 12, Foreground = _ink.Of("LvBarInk2"),
            TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 16, 0), Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetAutomationId(_foot, "switcher.foot");
        AutomationProperties.SetLiveSetting(_foot, AutomationLiveSetting.Polite);
        _panel.Children.Add(_foot);
        _root.Children.Add(_panel);
        _root.SizeChanged += (_, _) => { if (Drawing) Try("the size change", PaintSoon); };
    }

    Grid EmptyPane()
    {
        var pane = new LauncherGrid(AutomationControlType.Group) { Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(pane, "switcher.empty");
        AutomationProperties.SetName(pane, Words.Empty);
        var col = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(12), Background = _ink.Of("LvBarFillHover"), HorizontalAlignment = HorizontalAlignment.Center,
            Child = new Viewbox
            {
                Width = 20, Height = 20,
                Child = new Microsoft.UI.Xaml.Shapes.Path
                {
                    Data = LauncherGlyphs.PathData(Stack), Width = 24, Height = 24, Stroke = _ink.Of("LvBarInk"), StrokeThickness = 1.5,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                },
            },
        });
        col.Children.Add(new TextBlock { Text = Words.Empty, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = _ink.Of("LvBarInk"), HorizontalAlignment = HorizontalAlignment.Center });
        pane.Children.Add(col);
        return pane;
    }

    void ApplyTheme()
    {
        _root.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        _lev?.Theme(_dark);
        _ink.Theme(_dark);
        _well.Opacity = _dark ? 0.35 : 1;                                  // the design's well: black at .16 (dark)
        foreach (var t in _tiles) t.Paint();
    }

    /* ---- one tile ------------------------------------------------------------------------------ */

    /// One window: the preview box (DWM draws the live picture over it), then the app's picture, the title and one chip.
    sealed partial class Tile : Grid
    {
        readonly SwitcherSurface _s;
        readonly SolidColorBrush _hover, _press, _ink, _ink2, _warn, _none;
        readonly Border _box, _chip, _letterBox;
        readonly TextBlock _why, _title, _chipText, _letter;
        readonly Image _pic;
        bool _over, _down;
        public int Index;
        public SwitcherItem? Item;
        public bool Selected { get; private set; }

        public Tile(SwitcherSurface s)
        {
            _s = s;
            var ink = s._ink;
            (_hover, _press, _ink, _ink2, _warn) = (ink.Of("LvBarFillHover"), ink.Of("LvBarFillPressed"), ink.Of("LvBarInk"), ink.Of("LvBarInk2"), ink.Of("LvBarWarn"));
            var clear = _hover.Color;                                         // nothing on show, but the pointer still finds the tile
            clear.A = 0;
            _none = new SolidColorBrush(clear);
            CornerRadius = new CornerRadius(8);
            BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(FadeMs) };
            Padding = new Thickness(SwitcherLayout.Inset, SwitcherLayout.Inset, SwitcherLayout.Inset, 0);
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(SwitcherLayout.CapH) });
            _why = new TextBlock { FontSize = 11, LineHeight = 14, Foreground = _ink, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8) };
            _box = new Border { CornerRadius = new CornerRadius(4), Background = s._well, Child = _why };
            Children.Add(_box);

            var cap = new Grid { ColumnSpacing = 8, Padding = new Thickness(4, 0, 4, 0) };
            cap.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            cap.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 40 });
            cap.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _letter = new TextBlock { FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = ink.Of("LvBarTileInk"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            _letterBox = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(4), Background = ink.Of("LvBarTile"), Child = _letter, Visibility = Visibility.Collapsed };
            _pic = new Image { Width = 16, Height = 16, Stretch = Stretch.Uniform };
            cap.Children.Add(_letterBox);
            cap.Children.Add(_pic);
            _title = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_title, 1);
            cap.Children.Add(_title);
            _chipText = new TextBlock { FontSize = 11, Foreground = _ink, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            _chip = new Border { Height = 18, CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 0, 7, 0), BorderThickness = new Thickness(1), Background = ink.Of("LvBarFillHover"), Child = _chipText, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
            Grid.SetColumn(_chip, 2);
            cap.Children.Add(_chip);
            Grid.SetRow(cap, 1);
            Children.Add(cap);

            PointerEntered += (_, _) => { _over = true; Paint(); };
            PointerExited += (_, _) => { _over = false; Up(); Paint(); };
            PointerCanceled += (_, _) => { _over = false; Up(); Paint(); };
            PointerCaptureLost += (_, _) => { Up(); Paint(); };
            PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                _down = true;
                LevitateMotion.Press(this, 0.985);
                Paint();
            };
            PointerReleased += (_, _) =>
            {
                bool hit = _down && _over;
                Up();
                Paint();
                if (hit) _s.Pick(this);
            };
            Paint();
        }

        void Up()
        {
            if (!_down) return;
            _down = false;
            LevitateMotion.Release(this, 0.985);
        }

        public void Set(int index, SwitcherItem it, SwitcherGeometry lay)
        {
            bool other = Item?.Hwnd != it.Hwnd;
            Index = index;
            Item = it;
            Width = lay.TileW; Height = lay.TileH;
            _box.Width = lay.PreviewW; _box.Height = lay.PreviewH;
            string title = it.Title.Trim().Length > 0 ? it.Title : Words.Untitled;
            _title.Text = title;
            string? chip = it.Hung ? Words.Hung : it.Minimized ? Words.Minimized : null;
            _chip.Visibility = chip == null ? Visibility.Collapsed : Visibility.Visible;
            _chip.MaxWidth = (lay.PreviewW - 8) * 0.6;
            _chipText.Text = chip ?? "";
            // the warn colour is the chip's edge, not its words: on the chosen tile warn ink reads only 3.2:1 (SwitcherInkTests)
            _chip.BorderBrush = it.Hung ? _warn : _none;
            ToolTipService.SetToolTip(this, title);
            AutomationProperties.SetAutomationId(this, FormattableString.Invariant($"switcher.tile.{index}"));
            AutomationProperties.SetName(this, chip == null ? title : title + ", " + chip);
            AutomationProperties.SetPositionInSet(this, index + 1);
            AutomationProperties.SetSizeOfSet(this, lay.N);
            if (!other)
            {
                if (_pic.Source == null) _letter.Text = LetterOf(it.Title);
                return;
            }
            _why.Text = "";
            Picture(null);                                                 // its letter until its picture comes, never an empty place
            _over = _down = false;
        }

        public void Select(bool on)
        {
            if (on == Selected) return;
            Selected = on;
            Paint();
        }

        /// A window that opened while the list is up fades in (nothing else moves); every other tile is simply there.
        public void Arrive(bool fade)
        {
            var v = ElementCompositionPreview.GetElementVisual(this);
            v.StopAnimation("Opacity");
            v.Opacity = 1;
            if (!fade || LevitateMotion.Reduced()) return;
            var a = v.Compositor.CreateScalarKeyFrameAnimation();
            a.InsertKeyFrame(0, 0);
            a.InsertKeyFrame(1, 1);
            a.Duration = TimeSpan.FromMilliseconds(ArriveMs);
            v.StartAnimation("Opacity", a);
        }

        /// The app's picture, or its letter: the letter IS the fallback, and the reason rides along for whoever hovers it.
        public void Picture(ImageSource? src, string? why = null)
        {
            _pic.Source = src;
            _letterBox.Visibility = src == null ? Visibility.Visible : Visibility.Collapsed;
            ToolTipService.SetToolTip(_letterBox, src == null ? why : null);
            _letter.Text = src == null ? LetterOf(Item?.Title) : "";
        }

        /// The first letter or digit of the title, "?" when it has none.
        static string LetterOf(string? title)
        {
            foreach (var r in (title ?? "").EnumerateRunes())
                if (System.Text.Rune.IsLetterOrDigit(r)) return System.Text.Rune.ToUpperInvariant(r).ToString();
            return "?";
        }

        public void NoPreview(string? why) => _why.Text = why ?? "";

        public string Why => _why.Text;

        public void Paint()
        {
            Background = _down ? _press : _over && !Selected ? _hover : _none;   // the chosen one's fill is _s._fill, under it
            // the quiet ink reads 4.5:1 on the bare panel only: any fill under the title takes the full ink (SwitcherInkTests)
            _title.Foreground = Selected || _down || _over ? _ink : _ink2;
            _title.FontWeight = Selected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new TilePeer(this);

        internal void Choose() => _s.Pick(this);
    }

    sealed partial class TilePeer : FrameworkElementAutomationPeer, Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider, Microsoft.UI.Xaml.Automation.Provider.ISelectionItemProvider
    {
        readonly Tile _t;
        public TilePeer(Tile t) : base(t) { _t = t; }
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;
        protected override string GetClassNameCore() => "SwitcherTile";
        protected override object? GetPatternCore(PatternInterface p) => p is PatternInterface.Invoke or PatternInterface.SelectionItem ? this : base.GetPatternCore(p);
        public void Invoke() => _t.Choose();
        public bool IsSelected => _t.Selected;
        public Microsoft.UI.Xaml.Automation.Provider.IRawElementProviderSimple? SelectionContainer => null;
        public void AddToSelection() => _t.Choose();
        public void RemoveFromSelection() { }
        public void Select() => _t.Choose();
    }

    /* ---- what Core sends ------------------------------------------------------------------------ */

    void Got(string name, object payload)
    {
        switch (payload)
        {
            case SwitcherOverlay.SpotMsg m: _spot = m; break;
            case SwitcherOpenMsg m: Open(m); break;
            case SwitcherMoveMsg m when m.Seq == _seq: Move(m.Sel); break;
            case SwitcherListMsg m when m.Seq == _seq: List(m); break;
            case SwitcherThumbsMsg m when m.Seq == _seq: Thumbs(m); break;
            case SwitcherOverlay.IconMsg m when m.Seq == _seq: Go("an app's picture", () => Icon(m)); break;
            case SwitcherEndMsg m when m.Seq == _seq: End(); break;
            case SwitcherNoticeMsg m: Note(m); break;
            case SwitcherNoticeEndMsg m when m.Id == _noteId: NoteEnd(); break;
        }
    }

    void Open(SwitcherOpenMsg m)
    {
        if (_noteId > 0) NoteEnd();
        _seq = m.Seq;
        _first = _nudges = 0;
        _footParts.Clear();
        if (!m.Tracking) _footParts["order"] = Words.ScreenOrder;
        (_items, _lay, _winW, _winH, _sel) = (m.List, m.Lay, m.WinW, m.WinH, m.Sel);
        Lay(slide: false);
    }

    /// The list changed under an open switcher: windows closed or opened. Tiles are matched by window, so their pictures stay.
    void List(SwitcherListMsg m)
    {
        (_items, _lay, _winW, _winH, _sel) = (m.List, m.Lay, m.WinW, m.WinH, m.Sel);
        Lay(slide: false, live: true);
    }

    void Move(int sel)
    {
        if (sel == _sel) return;
        _sel = sel;
        long now = Environment.TickCount64;
        bool held = now - _movedAt < HeldMs;
        _movedAt = now;
        int first = SwitcherLayout.FirstRow(_lay, _sel, _first);
        bool scrolled = first != _first;
        _first = first;
        Select(slide: !held);                                              // a held key never trails the slide
        if (!scrolled) return;
        Scroll();
        PaintSoon();                                                       // the live pictures move with their tiles
    }

    void End()
    {
        _seq = 0;
        StopPaint();
        // Titles and pictures do not stay in a parked window.
        foreach (var t in _tiles) { t.Visibility = Visibility.Collapsed; t.Item = null; ToolTipService.SetToolTip(t, null); AutomationProperties.SetName(t, ""); }
        _ring.Visibility = _fill.Visibility = Visibility.Collapsed;
        _items = Array.Empty<SwitcherItem>();
        _footParts.Clear();
        SetFoot("rows", null);
        _pictures.Trim();
    }

    void Thumbs(SwitcherThumbsMsg m)
    {
        int failed = 0, sent = 0;
        foreach (var it in m.Items ?? Array.Empty<ThumbState>())
        {
            sent++;
            if (!it.Ok) failed++;
            TileOf(it.Hwnd)?.NoPreview(it.Ok ? null : Words.Thumb(it.Reason));
        }
        SetFoot("thumbs", !m.Ok ? Words.NoPreviews : m.Reason != null ? Words.Offset : failed > 0 && failed == sent ? Words.NoPreviews : null);
    }

    Tile? TileOf(string hwnd)
    {
        for (int i = 0; i < _items.Count && i < _tiles.Count; i++) if (_tiles[i].Item?.Hwnd == hwnd) return _tiles[i];
        return null;
    }

    async Task Icon(SwitcherOverlay.IconMsg m)
    {
        if (m.Url == null) { TileOf(m.Hwnd)?.Picture(null, m.Reason); return; }
        var (img, bad) = await _pictures.Get(m.Url, Decode);
        if (bad != null) _ctx.Log.Line($"an app's picture could not be read ({PlatformWords.Kind(bad)}); its letter is shown, and it is tried again at the next Alt+Tab");
        if (_win != null && m.Seq == _seq) TileOf(m.Hwnd)?.Picture(img, img == null ? "the icon image would not decode" : null);
    }

    internal static async Task<ImageSource> Decode(string url)
    {
        int comma = url.IndexOf(',');
        byte[] bytes = Convert.FromBase64String(comma >= 0 ? url[(comma + 1)..] : url);
        using var ms = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
        using (var w = new global::Windows.Storage.Streams.DataWriter(ms.GetOutputStreamAt(0)))
        {
            w.WriteBytes(bytes);
            await w.StoreAsync();
            await w.FlushAsync();
            w.DetachStream();
        }
        ms.Seek(0);
        var bmp = new BitmapImage();
        await bmp.SetSourceAsync(ms);
        return bmp;
    }

    /* ---- drawing -------------------------------------------------------------------------------- */

    void Lay(bool slide, bool live = false)
    {
        bool none = _items.Count == 0;
        _empty.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
        _list.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
        // a list that shrank while open leaves the window wider than its panel: the panel stays centred in it
        _left = Math.Max(SwitcherLayout.Margin, Math.Round((_winW - _lay.PanelW) / 2));
        Panel(_lay.PanelW, _lay.PanelH);
        _foot.MaxWidth = Math.Max(0, _lay.PanelW * 0.7 - 8);
        _view.Width = _lay.GridW; _view.Height = _lay.GridH;
        _view.Clip = new RectangleGeometry { Rect = new global::Windows.Foundation.Rect(0, 0, Math.Max(0, _lay.GridW), Math.Max(0, _lay.GridH)) };

        // a tile keeps its window (and with it its picture and its reason) through a list change
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var it in _items) wanted.Add(it.Hwnd);
        for (int i = 0; i < _items.Count; i++)
        {
            int at = _tiles.FindIndex(i, t => t.Item?.Hwnd == _items[i].Hwnd);
            if (at < 0) at = _tiles.FindIndex(i, t => t.Item is not { } has || !wanted.Contains(has.Hwnd));   // a free one, never one still wanted
            if (at < 0) { var t = new Tile(this); at = _tiles.Count; _tiles.Add(t); _rows.Children.Add(t); }
            if (at != i) (_tiles[i], _tiles[at]) = (_tiles[at], _tiles[i]);
            var tile = _tiles[i];
            bool came = tile.Item?.Hwnd != _items[i].Hwnd;
            tile.Set(i, _items[i], _lay);
            tile.Arrive(live && came);
            tile.Visibility = Visibility.Visible;
            Canvas.SetLeft(tile, i % _lay.Cols * (_lay.TileW + SwitcherLayout.Gap));
            Canvas.SetTop(tile, i / _lay.Cols * (_lay.TileH + SwitcherLayout.Gap));
        }
        for (int i = _items.Count; i < _tiles.Count; i++) { _tiles[i].Visibility = Visibility.Collapsed; _tiles[i].Item = null; }
        _first = none ? 0 : SwitcherLayout.FirstRow(_lay, _sel, _first);
        _ring.Width = _fill.Width = _lay.TileW; _ring.Height = _fill.Height = _lay.TileH;
        Select(slide);
        Scroll();
        PaintSoon();
    }

    /// The panel's place, material and shadow: the same for a list of windows and for a notice.
    void Panel(double w, double h)
    {
        _panel.Margin = new Thickness(SwitcherOverlay.Side + _left, PanelY, 0, 0);
        _shadow.Margin = new Thickness(_left - SwitcherLayout.Margin, 0, 0, 0);
        _panel.Width = w; _panel.Height = h;
        if (_spot is { } at) _lev!.Place(at.MonW, at.MonH, at.X + _left, at.Y + SwitcherLayout.Margin, w, h, _dark);
        Shadow(w, h);
    }

    void Scroll()
    {
        Canvas.SetTop(_rows, 0);
        _rows.Margin = new Thickness(0, -_first * (_lay.TileH + SwitcherLayout.Gap), 0, 0);
        string? more = null;
        if (_lay.Scroll)
        {
            int above = _first * _lay.Cols, below = Math.Max(0, _items.Count - (_first + _lay.VisibleRows) * _lay.Cols);
            more = above > 0 && below > 0 ? Inv($"{above} more above, {below} more below") : above > 0 ? Inv($"{above} more above") : below > 0 ? Inv($"{below} more below") : null;
        }
        SetFoot("rows", more);
    }

    static string Inv(FormattableString s) => FormattableString.Invariant(s);

    void SetFoot(string part, string? words)
    {
        if (words == null) _footParts.Remove(part); else _footParts[part] = words;
        var all = new List<string>();
        foreach (var k in new[] { "click", "thumbs", "order", "rows" }) if (_footParts.TryGetValue(k, out var w)) all.Add(w);
        _foot.Text = string.Join(" · ", all);
        _foot.Visibility = all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(_foot, all.Count > 0 ? _foot.Text : null);   // the whole line, when a narrow panel cuts it
    }

    /// The chosen tile: its fill and its ring slide together, from wherever they are now; on opening, on a list change and
    /// while a key is held they are simply there.
    void Select(bool slide)
    {
        for (int i = 0; i < _tiles.Count; i++) _tiles[i].Select(i == _sel && i < _items.Count);
        bool on = _sel >= 0 && _sel < _items.Count;
        _ring.Visibility = _fill.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) return;
        var to = new Vector3((float)(_sel % _lay.Cols * (_lay.TileW + SwitcherLayout.Gap)), (float)(_sel / _lay.Cols * (_lay.TileH + SwitcherLayout.Gap)), 0);
        bool jump = !slide || LevitateMotion.Reduced();
        foreach (var b in new[] { _fill, _ring })
        {
            var v = ElementCompositionPreview.GetElementVisual(b);
            if (jump)
            {
                v.StopAnimation("Translation");
                v.Properties.InsertVector3("Translation", to);
                continue;
            }
            var c = v.Compositor;
            var ease = LevitateTokens.EaseLift;
            var a = c.CreateVector3KeyFrameAnimation();                    // no first frame: it starts from where it is
            a.InsertKeyFrame(1, to, c.CreateCubicBezierEasingFunction(new Vector2((float)ease.X1, (float)ease.Y1), new Vector2((float)ease.X2, (float)ease.Y2)));
            a.Duration = TimeSpan.FromMilliseconds(RingMs);
            v.StartAnimation("Translation", a);
        }
    }

    /* ---- drawn, and said so ---------------------------------------------------------------------- */

    int _frames;
    bool _hooked;

    /// Reports the drawn list once a frame with it has gone out: the window has Core's size, the tree is laid out, one
    /// frame has started with it and the next one has come round. A second list or scroll in between starts again.
    void PaintSoon()
    {
        if (!Drawing || _win == null) return;
        if (!Fits()) { NudgeSoon(); return; }                              // the size change comes back here
        _nudge?.Stop();
        _root.UpdateLayout();
        _frames = 0;
        if (_hooked) return;
        _hooked = true;
        CompositionTarget.Rendering += OnFrame;
    }

    double VW => _root.ActualWidth - 2 * SwitcherOverlay.Side;
    double VH => _root.ActualHeight - SwitcherOverlay.Below;

    /// The window has the size this list was laid out for (Core's own check allows the same 1.5).
    bool Fits() => Math.Abs(VW - _winW) <= 1.5 && Math.Abs(VH - _winH) <= 1.5;

    DispatcherQueueTimer? _nudge;
    int _nudges;

    /// The window did not become the size Core asked for (WinUI resizes a window by itself when it crosses to a screen with
    /// another scale): asked again, a few times. Core gives Alt+Tab back to Windows if it still cannot draw.
    void NudgeSoon()
    {
        if (_nudge == null)
        {
            _nudge = _ctx.Dispatcher.CreateTimer();
            _nudge.Interval = TimeSpan.FromMilliseconds(90);
            _nudge.IsRepeating = false;
            _nudge.Tick += (_, _) =>
            {
                if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
                if (!Drawing || _win == null || Fits() || _nudges >= 3) return;
                _nudges++;
                var (w, h) = SwitcherOverlay.Instance.Asked;
                _ctx.Log.Line(Inv($"the window is {VW:0.#}x{VH:0.#}, not the {_winW:0.#}x{_winH:0.#} it was asked for; asked again ({_nudges} of 3)"));
                if (w > 0 && h > 0) Try("the size", () => _win?.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(w, h)));
                NudgeSoon();
            };
        }
        _nudge.Start();
    }

    void StopPaint()
    {
        _nudge?.Stop();
        if (!_hooked) return;
        _hooked = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    void OnFrame(object? sender, object e)
    {
        if (++_frames < 2) return;
        StopPaint();
        Go("the drawn report", () => _noteId > 0 ? NotePainted(_noteId) : Painted(_seq));
    }

    async Task Painted(long seq)
    {
        if (seq <= 0) return;
        if (_win == null) return;
        double dpr = _root.XamlRoot?.RasterizationScale ?? 1;
        var boxes = new JsonArray();
        int from = _first * _lay.Cols, to = Math.Min(_items.Count, (_first + _lay.VisibleRows) * _lay.Cols);
        for (int i = from; i < to; i++)
        {
            boxes.Add((JsonNode)new JsonObject
            {
                ["hwnd"] = _items[i].Hwnd,
                ["x"] = _left + SwitcherLayout.Pad + i % _lay.Cols * (_lay.TileW + SwitcherLayout.Gap) + SwitcherLayout.Inset,
                ["y"] = SwitcherLayout.Margin + SwitcherLayout.Pad + (i / _lay.Cols - _first) * (_lay.TileH + SwitcherLayout.Gap) + SwitcherLayout.Inset,
                ["w"] = _lay.PreviewW, ["h"] = _lay.PreviewH,
            });
        }
        var r = await _ctx.CallAsync("switcher.painted", new JsonObject { ["seq"] = seq, ["vw"] = VW, ["vh"] = VH, ["dpr"] = dpr, ["boxes"] = boxes });
        if (!r.Ok)
        {
            _ctx.Log.Line("switcher.painted did not go through: " + r.Error);
            if (seq == _seq && _win != null) SetFoot("thumbs", Words.NoPreviews);
        }
        else if (r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("waiting", out var w)) _ctx.Log.Line("drawn, but Core waits: " + w.ToString());
        else if (_win != null && !(r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("stale", out _))) _remakes.Drew(Environment.TickCount64);
    }

    /* ---- a click --------------------------------------------------------------------------------- */

    void Pick(Tile t) => Go("a click", () => Picked(t));

    async Task Picked(Tile t)
    {
        long seq = _seq;
        if (seq <= 0 || t.Item is not { } it) return;
        var r = await _ctx.CallAsync("switcher.pick", new JsonObject { ["seq"] = seq, ["index"] = t.Index, ["hwnd"] = it.Hwnd });
        bool ok = r.Ok && !(r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.False);
        if (ok || seq != _seq || _win == null) return;
        _ctx.Log.Line("a click did not switch: " + (r.Error ?? (r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("reason", out var why) ? why.ToString() : "no reason")));
        SetFoot("click", Words.ClickFailed);
    }
}
