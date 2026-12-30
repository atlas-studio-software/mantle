using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Mantle.App.Shell.Levitate;
using Mantle.Core.Features.Files.Model;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using VK = Windows.System.VirtualKey;

namespace Mantle.App.Surfaces.Files;

/// The list: only the rows in view (and a little either side) exist, however long the folder is. FilesLayout says where
/// each one goes, FilesSelection what a press or a key means; this file makes, moves, fills and paints the rows.
internal sealed partial class FilesWindow
{
    const double ColsDip = 32, DoubleMs = 500, DoubleDip = 4, HoldMs = 120;

    /// One reused row. Kind = the view it was made for.
    sealed class Row
    {
        public required FilesCell Cell;
        public required Border Bar, Ring;
        public required Image Img;
        /// The picture itself, in large icons only (FilesWindow.Thumbs.cs); what it was asked under.
        public Border? Pic; public string? Key;
        /// Its check box, only while the option is on.
        public Border? Check;
        public required TextBlock Glyph, Name;
        public required TextBlock[] Cols;
        public Grid Box = null!;
        public int At = -1, Gen = -1;
    }
    sealed record Head(Grid Box, TextBlock Label, TextBlock Count);

    Grid _main = null!, _colHead = null!;
    Canvas _canvas = null!, _colCanvas = null!;
    ScrollViewer _scroll = null!;
    FilesCell _list = null!;
    Border _band = null!;
    readonly TranslateTransform _colShift = new();
    readonly List<(string Id, Button Btn, TextBlock Label, TextBlock Arrow, FilesGrip Grip)> _cols = new();
    FilesLayout _lay = new("details", null, 400, 0, null);
    readonly Dictionary<int, Row> _live = new();
    readonly Stack<Row> _free = new();
    readonly Dictionary<int, Head> _headsLive = new();
    readonly Stack<Head> _headsFree = new();
    readonly List<int> _see = new();
    readonly List<(int Group, double Y)> _seeHeads = new();
    int _gen, _made;
    double _y, _x;
    double? _pendScroll;
    int _pendReveal = -1;
    string _shownTab = "", _shownPath = "", _listSig = "", _rowKind = "", _colSig = "";
    bool _forceFill, _scrollBack, _held, _filling, _keyFocus, _spaceAte;
    DispatcherQueueTimer? _holdT, _edgeT;

    Grid BuildMain()
    {
        _main = new Grid();
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star) }) _main.RowDefinitions.Add(new RowDefinition { Height = h });
        _bannerText = T("", 12.5, "LvBarInk"); _bannerText.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(_bannerText, "files-banner");
        _bannerActs = At(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 }, 0, 1);
        var bg = new Grid { ColumnSpacing = 10 };
        bg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bg.Children.Add(_bannerText); bg.Children.Add(_bannerActs);
        _banner = new Border { Child = bg, Visibility = Visibility.Collapsed, Margin = new Thickness(8, 4, 8, 4), Padding = new Thickness(12, 6, 8, 6), CornerRadius = new CornerRadius(8), Background = B("LvBarFillOn") };
        var over = new StackPanel();
        over.Children.Add(BuildFindBar()); over.Children.Add(_banner);      // FilesWindow.Find.cs
        _main.Children.Add(over);

        _colCanvas = new Canvas { Height = ColsDip, RenderTransform = _colShift, HorizontalAlignment = HorizontalAlignment.Left };
        _colHead = At(new Grid { Height = ColsDip, BorderBrush = B("LvBarHair"), BorderThickness = new Thickness(0, 0, 0, 1) }, 1);
        _colHead.Children.Add(_colCanvas);
        _colHead.SizeChanged += (_, e) => _colHead.Clip = new RectangleGeometry { Rect = new global::Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
        Named(_colHead, "Columns", "files-columns");
        _colHead.RightTapped += (_, e) => { e.Handled = true; var p = e.GetPosition(_root); ColsMenu(p.X, p.Y); };
        _main.Children.Add(_colHead);

        _canvas = new Canvas { Background = new SolidColorBrush(default), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        _band = new Border { Background = B(OwnedInk.AccentKey, .14), BorderBrush = B(OwnedInk.AccentKey, .6), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        Canvas.SetZIndex(_band, 10);
        _canvas.Children.Add(_band);
        _scroll = new ScrollViewer
        {
            Content = _canvas, IsTabStop = false, HorizontalScrollMode = ScrollMode.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, ZoomMode = ZoomMode.Disabled,
        };
        _scroll.ViewChanged += (_, _) =>
        {
            if (_closing) return;
            _y = _scroll.VerticalOffset; _x = _scroll.HorizontalOffset;
            _colShift.X = -_x;
            if (!_held) FillRows();
        };
        _scroll.SizeChanged += (_, _) => { if (!_closing && _tabs.Count > 0) { ListRender(); StateRender(Cur); } };
        _list = new FilesCell(AutomationControlType.List, 0) { IsTabStop = true };
        Named(_list, "Items", "files-list");
        _list.Plate.Child = _scroll;
        _list.KeyDown += ListKey;
        _list.CharacterReceived += Typed;
        _list.GotFocus += (_, _) => { _keyFocus |= _list.FocusState == FocusState.Keyboard; PaintRows(); };
        _list.LostFocus += (_, _) => PaintRows();
        _canvas.PointerPressed += Pressed;
        _canvas.PointerMoved += Dragged;
        _canvas.PointerReleased += Released;
        _canvas.PointerCaptureLost += (_, _) => EndBand();
        _canvas.PointerWheelChanged += (_, e) =>
        {
            HeldWith(e);
            if (!_pCtrl) return;
            e.Handled = true;
            Zoom(e.GetCurrentPoint(_canvas).Properties.MouseWheelDelta > 0 ? 1 : -1);
        };
        _main.Children.Add(At(_list, 2));
        _state = At(new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 4, Margin = new Thickness(24, 0, 24, 40), Visibility = Visibility.Collapsed }, 2);
        _main.Children.Add(_state);
        return _main;
    }

    void FocusListSoon() => _ctx.Dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
    {
        if (_closing || _win == null || _addrBox.Visibility == Visibility.Visible || _ask != null || _menu != null || _nameBox != null) return;
        _list.Focus(FocusState.Programmatic);
    });

    /// The window's keys only arrive while something in it has the keyboard; with nothing there, the list takes it.
    void KeepFocus()
    {
        if (_closing || _win == null || _root.XamlRoot == null) return;
        var at = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(_root.XamlRoot) as DependencyObject;
        while (at != null && at != _root) at = VisualTreeHelper.GetParent(at);
        if (at == null) FocusListSoon();
    }

    void KeepScroll()
    {
        if (_held) return;
        var t = Cur;
        t.Scroll = _y;
        t.PickSeen = _lay.Count == t.Arr.Shown.Count && t.Sel.Has(t.Sel.Focus) && _lay.Sees(t.Sel.Focus, _y, _scroll.ActualHeight);
    }
    void Reveal(int i) { _pendReveal = i; ListRender(); }
    void IconsArrived() { _gen++; if (!_held) FillRows(); PaneIcon(); }

    void ForgetRows()
    {
        foreach (var r in _live.Values) r.Img.Source = null;
        foreach (var r in _free) r.Img.Source = null;
        _live.Clear(); _free.Clear(); _headsLive.Clear(); _headsFree.Clear(); _icons.Clear(); _thumbs.Clear(); _thumbWant.Clear(); _places.Clear(); _cols.Clear();
        _tabs.Clear();
    }

    // ---- the list as a whole ----

    void ListRender()
    {
        if (_filling || _closing || _tabs.Count == 0) return;
        double w = _scroll.ActualWidth, h = _scroll.ActualHeight;
        if (w <= 0 || h <= 0) return;
        var t = Cur;
        // A fast folder never flashes blank: the rows of the one before stay up for the first moments of a Go.
        if (t.Loading && t.Arr.Shown.Count == 0 && t.Error == null && t.Id == _shownTab && t.Path != _shownPath && _live.Count > 0)
        {
            long left = (long)HoldMs - (Now() - t.LoadingSince);
            if (left > 0)
            {
                _held = true;
                _holdT ??= Once(HoldMs, Render);
                _holdT.Interval = TimeSpan.FromMilliseconds(left + 5);
                Again(_holdT);
                return;
            }
        }
        _held = false;
        if (t.Id != _shownTab || t.Path != _shownPath) { _pendScroll = null; _pendReveal = -1; if (t.Id != _shownTab) _scrollBack = true; }
        bool fresh = t.Id != _shownTab || t.Path != _shownPath;
        _shownTab = t.Id; _shownPath = t.Path;

        double colsW = 0;
        foreach (var c in t.Cols) colsW += c.Width;
        bool details = t.View == "details";
        string sig = string.Join('|', t.Id, t.Version, t.View, t.Size, w, _compact, _checks, colsW);
        bool relaid = sig != _listSig || _forceFill;
        if (relaid)
        {
            _listSig = sig; _forceFill = false;
            _lay = new FilesLayout(t.View, t.Size, w, t.Arr.Shown.Count, t.Arr.Groups, details ? colsW : 0, _compact);
            string kind = t.View + "|" + t.Size + "|" + _compact + "|" + _checks + "|" + (details ? string.Join(',', t.Cols.Select(c => c.Id)) : "");
            if (kind != _rowKind) { _rowKind = kind; DropRows(); }
            _gen++;
            _canvas.Width = details ? Math.Max(w, _lay.RowW + 2 * FilesLayout.Pad) : w;
            _canvas.Height = Math.Max(_lay.Total + FilesLayout.Pad, h);
            ColsRender(t, details);
        }

        // where to stand: a new place at its top (or where it was left), a chosen row in view, else exactly where it was
        double y = fresh ? 0 : _y;
        if (t.TakeScroll() is { } to) _pendScroll = to;
        bool pick = false;
        if (_scrollBack) { _scrollBack = false; _pendScroll ??= t.Scroll; pick = t.PickSeen; }
        if (_pendScroll is { } p && t.Arr.Shown.Count > 0)
        {
            y = p;
            if (!t.Loading || p + h <= _lay.Total) _pendScroll = null;       // rows still arriving: keep it until they reach that far
        }
        int r = t.TakeReveal();
        if (r < 0) r = _pendReveal;
        if (r < 0 && pick) r = t.Sel.Focus;
        _pendReveal = -1;
        if (r >= 0) y = _lay.Reveal(r, y, h);
        y = Math.Max(0, Math.Min(y, Math.Max(0, _canvas.Height - h)));
        if (relaid || fresh || Math.Abs(y - _y) > .5)
        {
            if (relaid) { _filling = true; try { _scroll.UpdateLayout(); } finally { _filling = false; } }
            if (Math.Abs(y - _scroll.VerticalOffset) > .5) _scroll.ChangeView(null, y, null, true);
            _y = y;
        }
        FillRows();
    }

    void DropRows()
    {
        foreach (var r in _live.Values) { r.Img.Source = null; _canvas.Children.Remove(r.Cell); }
        foreach (var r in _free) { r.Img.Source = null; _canvas.Children.Remove(r.Cell); }
        _live.Clear(); _free.Clear();
        _made = 0;
    }

    /// <summary>Gives every row in view a cell, reusing the ones that left it.</summary>
    void FillRows()
    {
        var t = Cur;
        if (_lay.Count != t.Arr.Shown.Count) return;                        // a newer list is about to be laid out
        _lay.Visible(_y, _scroll.ActualHeight, _see, _seeHeads);
        int first = _see.Count > 0 ? _see[0] : 0, last = _see.Count > 0 ? _see[^1] : -1;
        foreach (int i in _live.Keys.ToArray())
            if (i < first || i > last) { var r = _live[i]; _live.Remove(i); r.At = -1; r.Cell.NotIn(); r.Cell.Visibility = Visibility.Collapsed; _free.Push(r); }
        foreach (int i in _see)
        {
            if (!_live.TryGetValue(i, out var r))
            {
                r = _free.Count > 0 ? _free.Pop() : MakeRow(t);
                _live[i] = r;
                r.At = i; r.Gen = -1;
                r.Cell.Visibility = Visibility.Visible;
            }
            if (r.Gen != _gen) Bind(r, i, t);
            Paint(r, t);
        }
        foreach (int g in _headsLive.Keys.ToArray())
            if (!_seeHeads.Exists(x => x.Group == g)) { var d = _headsLive[g]; _headsLive.Remove(g); d.Box.Visibility = Visibility.Collapsed; _headsFree.Push(d); }
        foreach (var (g, y) in _seeHeads)
        {
            if (!_headsLive.TryGetValue(g, out var d)) { d = _headsFree.Count > 0 ? _headsFree.Pop() : MakeHead(); _headsLive[g] = d; d.Box.Visibility = Visibility.Visible; }
            var grp = t.Arr.Groups![g];
            d.Label.Text = grp.Label; d.Count.Text = FilesModel.FmtCount(grp.Count);
            Named(d.Box, $"{grp.Label}, {FilesModel.Plural(grp.Count, "item")}", "files-group-" + g);
            d.Box.Width = Math.Max(120, _scroll.ActualWidth - 2 * FilesLayout.Pad);
            Canvas.SetLeft(d.Box, FilesLayout.Pad); Canvas.SetTop(d.Box, y);
        }
        if (_ctx.Test) AutomationProperties.SetItemStatus(_list, $"cells {_made} live {_live.Count} of {_lay.Count}");
    }

    Head MakeHead()
    {
        var g = new Grid { Height = FilesLayout.HeadH, ColumnSpacing = 8, Padding = new Thickness(8, 0, 8, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var label = T("", 12, "LvBarInk", true); var count = At(T("", 12, "LvBarInk3"), 0, 1);
        g.Children.Add(label); g.Children.Add(count);
        g.Children.Add(At(new Border { Height = 1, Background = B("LvBarHair"), VerticalAlignment = VerticalAlignment.Center }, 0, 2));
        _canvas.Children.Add(g);
        return new Head(g, label, count);
    }

    // ---- one row ----

    Row MakeRow(FilesTab t)
    {
        bool grid = t.View == "grid", details = t.View == "details";
        var box = new Grid();
        var img = new Image { Stretch = Stretch.Uniform, IsHitTestVisible = false };
        var glyph = G("\uE7C3", 16, "LvBarInk2");
        var name = T("", 13);
        TextBlock[] cols = Array.Empty<TextBlock>();
        if (grid)
        {
            double icon = FilesLayout.Tile(t.Size).Icon;
            foreach (FrameworkElement e in new FrameworkElement[] { img, glyph })
            {
                e.Width = icon; e.Height = icon; e.HorizontalAlignment = HorizontalAlignment.Center; e.VerticalAlignment = VerticalAlignment.Top; e.Margin = new Thickness(0, 6, 0, 0);
            }
            glyph.FontSize = Math.Min(64, icon * .8); glyph.TextAlignment = TextAlignment.Center; glyph.Padding = new Thickness(0, (icon - glyph.FontSize) / 2, 0, 0);
            name.TextAlignment = TextAlignment.Center; name.TextWrapping = TextWrapping.WrapWholeWords; name.MaxLines = 2; name.LineHeight = 16; name.FontSize = 12.5;
            name.VerticalAlignment = VerticalAlignment.Top; name.Margin = new Thickness(6, icon + 10, 6, 0);
        }
        else
        {
            foreach (FrameworkElement e in new FrameworkElement[] { img, glyph }) { e.Width = 16; e.Height = 16; e.HorizontalAlignment = HorizontalAlignment.Left; e.VerticalAlignment = VerticalAlignment.Center; e.Margin = new Thickness(10, 0, 0, 0); }
            glyph.FontSize = 15; glyph.Height = 18;
            foreach (FrameworkElement e in new FrameworkElement[] { img, glyph }) e.Margin = new Thickness(10 + CheckDip, 0, 0, 0);
            name.Margin = new Thickness(34 + CheckDip, 0, 8, 0);
            if (details)
            {
                name.HorizontalAlignment = HorizontalAlignment.Left;
                cols = new TextBlock[t.Cols.Count];
                for (int k = 0; k < cols.Length; k++)
                {
                    if (t.Cols[k].Id == "name") { cols[k] = name; continue; }
                    cols[k] = T("", 12.5, "LvBarInk2");
                    cols[k].HorizontalAlignment = HorizontalAlignment.Left;
                    Typography.SetNumeralAlignment(cols[k], FontNumeralAlignment.Tabular);
                    if (FilesModel.Cols.TryGetValue(t.Cols[k].Id, out var def) && def.Right) cols[k].TextAlignment = TextAlignment.Right;
                    box.Children.Add(cols[k]);
                }
            }
        }
        box.Children.Add(glyph); box.Children.Add(img); box.Children.Add(name);
        Border? thumb = grid ? MakePic() : null;
        if (thumb != null) box.Children.Add(thumb);
        var check = _checks ? MakeCheck(grid) : null;
        if (check != null) box.Children.Add(check);
        var bar = new Border { Width = 3, Height = grid ? 24 : 14, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0), Background = B(OwnedInk.AccentKey), Visibility = Visibility.Collapsed };
        var ring = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), BorderBrush = B(OwnedInk.AccentKey), Visibility = Visibility.Collapsed };
        var plate = new Grid();
        plate.Children.Add(box); plate.Children.Add(bar); plate.Children.Add(ring);
        var cell = new FilesCell(AutomationControlType.ListItem);
        cell.Plate.Child = plate;
        var r = new Row { Cell = cell, Bar = bar, Ring = ring, Img = img, Glyph = glyph, Name = name, Cols = cols, Box = box, Pic = thumb, Check = check };
        name.IsTextTrimmedChanged += (_, _) => FullName(r);
        cell.IsOn = () => Cur.Sel.Has(r.At);
        cell.HasKeys = () => r.At >= 0 && r.At == Cur.Sel.Focus && _list.FocusState != FocusState.Unfocused;
        cell.Act = () => { if (!_held) OpenItem(r.At); };
        cell.Pick = () => { if (_held || r.At < 0) return; Cur.Sel.Only(r.At); Picked(); };
        _canvas.Children.Add(cell);
        _made++;
        return r;
    }

    void Bind(Row r, int i, FilesTab t)
    {
        r.Gen = _gen;
        var it = t.Arr.Shown[i];
        var (x, y) = _lay.At(i);
        Canvas.SetLeft(r.Cell, x); Canvas.SetTop(r.Cell, y);
        r.Cell.Width = _lay.Mode == "details" ? _lay.RowW : _lay.CellW - 2; r.Cell.Height = _lay.CellH - (_lay.Mode == "grid" ? 2 : 0);
        bool place = t.Kind == "place";
        string shown = place ? it.N : FilesModel.DisplayName(it.N, it.D, _showExt);
        r.Name.Text = shown;
        if (r.Pic != null) { r.Key = null; r.Pic.Visibility = Visibility.Collapsed; if (_ctx.Test) AutomationProperties.SetItemStatus(r.Cell, ""); }
        double icon = _lay.Mode == "grid" ? FilesLayout.Tile(t.Size).Icon : 16;
        bool own = !place && !it.D && r.Pic != null && ShowPic(r, it, t, icon);
        var pic = place || own ? null : IconOf(it, IconPx(icon));
        r.Img.Source = pic;
        r.Glyph.Visibility = pic == null && !own ? Visibility.Visible : Visibility.Collapsed;
        r.Glyph.Text = place ? GlyphOf(t.PathOf(it)) : it.D ? "\uE8B7" : "\uE7C3";
        r.Box.Opacity = it.Hidden || it.Missing || (_cut.Count > 0 && _cut.Contains(t.PathOf(it))) ? .55 : 1;
        if (_lay.Mode == "details")
        {
            double at = 0;
            for (int k = 0; k < r.Cols.Length && k < t.Cols.Count; k++)
            {
                var c = t.Cols[k];
                var tb = r.Cols[k];
                double lead = c.Id == "name" ? 34 + CheckDip : 8;
                tb.Margin = new Thickness(at + lead, 0, 0, 0);
                tb.Width = Math.Max(0, c.Width - lead - 8);
                if (c.Id == "name")
                {
                    r.Img.Margin = r.Glyph.Margin = new Thickness(at + 10 + CheckDip, 0, 0, 0);
                    if (r.Check != null) r.Check.Margin = new Thickness(at + 10, 0, 0, 0);
                }
                else tb.Text = Value(c.Id, it, t);
                at += c.Width;
            }
        }
        string extra = place ? it.Loc ?? "" : it.D ? "folder" : "";
        AutomationProperties.SetName(r.Cell, extra.Length > 0 ? shown + ", " + extra : shown);
        AutomationProperties.SetAutomationId(r.Cell, "files-item-" + i.ToString(CultureInfo.InvariantCulture));
        AutomationProperties.SetPositionInSet(r.Cell, i + 1); AutomationProperties.SetSizeOfSet(r.Cell, _lay.Count);
        FullName(r);
    }

    /// A name cut short says all of it on hover, in every view.
    static void FullName(Row r) => ToolTipService.SetToolTip(r.Cell, r.Name.IsTextTrimmed ? r.Name.Text : null);

    string Value(string col, FileItem it, FilesTab t) => col switch
    {
        "date" => FilesModel.FmtDate(it.M),
        "created" => FilesModel.FmtDate(it.C),
        "deleted" => FilesModel.FmtDate(it.Del),
        "type" => FilesModel.TypeOf(it, _types),
        "size" => it.D ? "" : FilesModel.FmtSize(it.S),
        "location" => t.Searching ? FilesModel.PlaceIn(t.Path, t.Title, it.Loc) : it.Loc ?? "",
        "status" => FilesModel.Sync(it)?.Label ?? "",
        "match" => it.Hit == "content" ? it.Snippet ?? "in the text" : it.Hit != null ? "Name" : "",
        _ => "",
    };

    void Paint(Row r, FilesTab t)
    {
        bool on = t.Sel.Has(r.At);
        r.Cell.Fill(on ? B("LvBarFillOn") : null, B(on ? "LvBarFillStrong" : "LvBarFillHover"));
        if (r.Check != null) PaintCheck(r.Check, on);
        r.Bar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        r.Ring.Visibility = _keyFocus && _focused && r.At == t.Sel.Focus && _list.FocusState != FocusState.Unfocused ? Visibility.Visible : Visibility.Collapsed;
    }
    void PaintRows() { if (_held || _closing || _tabs.Count == 0) return; foreach (var r in _live.Values) Paint(r, Cur); }

    /// The selection moved: paint it, count it, and tell a screen reader which row it is on.
    void Picked(int reveal = -1)
    {
        if (reveal >= 0) { _pendReveal = reveal; ListRender(); }
        PaintRows();
        StatusRender(Cur);
        BarRender();
        SideSoon();
        if (_keyFocus && _live.TryGetValue(Cur.Sel.Focus, out var r))
            FrameworkElementAutomationPeer.CreatePeerForElement(r.Cell)?.RaiseAutomationEvent(AutomationEvents.AutomationFocusChanged);
    }

    // ---- column headings ----

    void ColsRender(FilesTab t, bool details)
    {
        _colHead.Visibility = details ? Visibility.Visible : Visibility.Collapsed;
        if (!details) return;
        string sig = string.Join(',', t.Cols.Select(c => c.Id)) + "|" + t.ColKind;
        if (sig != _colSig)
        {
            _colSig = sig;
            _colCanvas.Children.Clear();
            _cols.Clear();
            foreach (var c in t.Cols)
            {
                string id = c.Id;
                bool right = FilesModel.Cols.TryGetValue(id, out var def) && def.Right;
                var label = new TextBlock { Text = FilesModel.ColLabel(id, t.ColKind), FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
                var arrow = G("", 8); arrow.Margin = new Thickness(6, 0, 0, 0);
                var inner = new Grid();
                inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                inner.Children.Add(label); inner.Children.Add(At(arrow, 0, 1));
                var b = Dress(new Button { Height = 26, Padding = new Thickness(8, 0, 8, 0), CornerRadius = new CornerRadius(6), HorizontalContentAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left, Content = inner });
                AutomationProperties.SetAutomationId(b, "files-col-" + id);
                b.Click += (_, _) => { SortBy(FilesModel.Cols.TryGetValue(id, out var d) ? d.Sort : id); FocusListSoon(); };
                var grip = new FilesGrip { Height = ColsDip };
                grip.Children.Add(new Border { Width = 1, Height = 14, Background = B("LvBarHair"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                Drags(grip, id);
                Canvas.SetTop(b, 3); Canvas.SetZIndex(grip, 1);
                _colCanvas.Children.Add(b); _colCanvas.Children.Add(grip);
                _cols.Add((id, b, label, arrow, grip));
            }
        }
        double x = FilesLayout.Pad;
        for (int k = 0; k < _cols.Count && k < t.Cols.Count; k++)
        {
            var (id, b, label, arrow, grip) = _cols[k];
            double w = t.Cols[k].Width;
            bool on = FilesModel.Cols.TryGetValue(id, out var def) && def.Sort == t.Sort;
            b.Width = Math.Max(10, w - 4); label.MaxWidth = Math.Max(10, w - (on ? 36 : 22));
            arrow.Text = on ? t.Desc ? "\uE70D" : "\uE70E" : ""; arrow.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            string name = label.Text + (on ? t.Desc ? ", sorted down" : ", sorted up" : "");
            AutomationProperties.SetName(b, name); ToolTipService.SetToolTip(b, "Sort by " + label.Text.ToLowerInvariant());
            Canvas.SetLeft(b, x); Canvas.SetLeft(grip, x + w - 6);
            x += w;
        }
        _colCanvas.Width = x + FilesLayout.Pad;
    }

    void Drags(FilesGrip grip, string id)
    {
        double from = 0, was = 0;
        bool on = false;
        grip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(_colHead).Properties.IsLeftButtonPressed) return;
            on = grip.CapturePointer(e.Pointer);
            from = e.GetCurrentPoint(_colHead).Position.X; was = Cur.Cols.Find(c => c.Id == id).Width;
            e.Handled = true;
        };
        grip.PointerMoved += (_, e) =>
        {
            if (!on) return;
            double min = FilesModel.Cols.TryGetValue(id, out var d) ? d.Min : 60, w = Math.Round(Math.Clamp(was + e.GetCurrentPoint(_colHead).Position.X - from, min, 1200));
            if (Cur.Cols.Find(c => c.Id == id).Width == w) return;
            Cur.SetCols(Cur.Cols.Select(c => c.Id == id ? c with { Width = w } : c));
            ListRender();
        };
        void End() { if (!on) return; on = false; SaveView(); }
        grip.PointerReleased += (_, e) => { grip.ReleasePointerCapture(e.Pointer); End(); };
        grip.PointerCaptureLost += (_, _) => End();
    }

    // ---- the mouse ----

    long _downAt;
    int _downOn = -1;
    bool _double, _bandLive, _pressed, _menuDue;
    global::Windows.Foundation.Point _downPt, _dragPt;
    /// The keys held when the pointer moved or was pressed, from the event itself: pointer events can arrive after the keys
    /// around them, so asking the keyboard "now" loses the Ctrl of a quick Ctrl+click.
    bool _pCtrl, _pShift;
    void HeldWith(PointerRoutedEventArgs e)
    {
        _pCtrl = e.KeyModifiers.HasFlag(global::Windows.System.VirtualKeyModifiers.Control);
        _pShift = e.KeyModifiers.HasFlag(global::Windows.System.VirtualKeyModifiers.Shift);
    }

    void Pressed(object sender, PointerRoutedEventArgs e)
    {
        _dragLetGo = true;                                                  // a new press: the one that was starting a drag has ended
        HeldWith(e);
        var at = e.GetCurrentPoint(_canvas);
        var p = at.Properties;
        if (p.IsXButton1Pressed || p.IsXButton2Pressed) return;             // Back and Forward: the root's
        _keyFocus = false;
        _list.Focus(FocusState.Pointer);
        e.Handled = true;
        if (_held || _lay.Count != Cur.Arr.Shown.Count) return;
        double x = at.Position.X, y = at.Position.Y;
        int i = _lay.HitTest(x, y);
        var sel = Cur.Sel;
        if (p.IsMiddleButtonPressed)
        {
            if (i >= 0 && Cur.Arr.Shown[i].D) OpenItem(i, newTab: true);
            return;
        }
        if (p.IsRightButtonPressed)
        {
            if (i >= 0) sel.Right(i, _pCtrl); else sel.Clear();
            Picked();
            _menuDue = true;                                                // it opens on release, as everywhere in Windows
            return;
        }
        if (!p.IsLeftButtonPressed) return;
        long now = Now();
        bool box = i >= 0 && OnCheck(i, x, y);
        _double = !box && i >= 0 && i == _downOn && now - _downAt <= DoubleMs && Math.Abs(x - _downPt.X) <= DoubleDip && Math.Abs(y - _downPt.Y) <= DoubleDip && !_pCtrl && !_pShift;
        _downOn = i; _downAt = _double || box ? 0 : now; _downPt = at.Position; _pressed = true;
        if (i >= 0) { if (!_double) sel.Down(i, _pCtrl, _pShift, onCheck: box); }
        else if (_lay.HeadAt(y) is >= 0 and var g) { sel.Group(Cur.Arr.Groups![g], _pCtrl); _pressed = false; }
        else { sel.BandDown(x, y, _pCtrl, _pShift); _bandLive = _canvas.CapturePointer(e.Pointer); }
        Picked();
    }

    void Dragged(object sender, PointerRoutedEventArgs e)
    {
        HeldWith(e);
        if (_dragOutLive) { _dragAt = e.GetCurrentPoint(_canvas); return; }   // still getting ready: FilesWindow.Drag.cs
        if (_pressed && !_bandLive && _downOn >= 0 && !_held)
        {
            var at = e.GetCurrentPoint(_canvas);
            if (!at.Properties.IsLeftButtonPressed || Math.Abs(at.Position.X - _downPt.X) <= DragDip && Math.Abs(at.Position.Y - _downPt.Y) <= DragDip) return;
            _pressed = false; _double = false;
            Cur.Sel.Up(_pCtrl, _pShift, dragged: true);
            DragOut(at);                                                    // FilesWindow.Drag.cs
            return;
        }
        if (!_bandLive) return;
        _dragPt = e.GetCurrentPoint(_canvas).Position;
        Band();
        if (EdgeStep() != 0) { _edgeT ??= Once(16, EdgeScrolls); if (!_edgeT.IsRunning) _edgeT.Start(); }
    }

    double EdgeStep() => FilesSelection.EdgeScroll(_dragPt.Y - _y, 0, _scroll.ActualHeight);

    /// Held past an edge, the list scrolls under the band; one shot at a time, only while the button is down there.
    void EdgeScrolls()
    {
        double d = _bandLive ? EdgeStep() : 0;
        if (d == 0) return;
        double y = Math.Max(0, Math.Min(_y + d, Math.Max(0, _canvas.Height - _scroll.ActualHeight)));
        if (Math.Abs(y - _y) < .5) return;
        _dragPt.Y += y - _y;
        _y = y;
        _scroll.ChangeView(null, y, null, true);
        FillRows();
        Band();
        _edgeT!.Start();
    }

    void Band()
    {
        if (Cur.Sel.BandTo(_dragPt.X, _dragPt.Y, _pCtrl, _lay) is not { } b) return;
        double x0 = Math.Max(0, b.X0), y0 = Math.Max(0, b.Y0);
        Canvas.SetLeft(_band, x0); Canvas.SetTop(_band, y0);
        _band.Width = Math.Max(0, Math.Min(b.X1, _canvas.Width) - x0); _band.Height = Math.Max(0, Math.Min(b.Y1, _canvas.Height) - y0);
        _band.Visibility = Visibility.Visible;
        Picked();
    }

    void EndBand()
    {
        if (!_bandLive) return;
        _bandLive = false;
        _edgeT?.Stop();
        _band.Visibility = Visibility.Collapsed;
        if (_tabs.Count > 0) Cur.Sel.BandUp();
    }

    void Released(object sender, PointerRoutedEventArgs e)
    {
        _dragLetGo = true;
        HeldWith(e);
        if (_bandLive)
        {
            _dragPt = e.GetCurrentPoint(_canvas).Position;                  // moves can be merged: the box ends where the button came up
            if (Math.Abs(_dragPt.X - _downPt.X) > 2 || Math.Abs(_dragPt.Y - _downPt.Y) > 2) Band();
            _canvas.ReleasePointerCapture(e.Pointer); EndBand(); return;
        }
        if (_menuDue)
        {
            _menuDue = false;
            var p = e.GetCurrentPoint(_root).Position;
            if (Cur.Sel.Count > 0) ItemMenu(p.X, p.Y); else PageMenu(p.X, p.Y);   // FilesWindow.Bar.cs
            return;
        }
        if (!_pressed) return;
        _pressed = false;
        if (_held) return;
        if (_double) { _double = false; OpenItem(_downOn); return; }
        Cur.Sel.Up(_pCtrl, _pShift);
        Picked();
    }

    void Zoom(int d)
    {
        var steps = new (string View, string? Size)[] { ("details", null), ("list", null), ("grid", "small"), ("grid", "medium"), ("grid", "large") };
        int at = Array.FindIndex(steps, s => s.View == Cur.View && (s.Size == null || s.Size == Cur.Size));
        int to = Math.Clamp(at + d, 0, steps.Length - 1);
        if (to != at) SetView(steps[to].View, steps[to].Size);
    }

    // ---- the keyboard ----

    void ListKey(object sender, KeyRoutedEventArgs e)
    {
        if (_held || _closing || e.Handled || _nameBox != null) return;
        var t = Cur;
        bool c = Ctrl, s = Shift;
        if (Alt) return;
        if (e.Key == VK.Application || e.Key == VK.F10 && s) { e.Handled = true; KeyMenu(); return; }   // FilesWindow.Bar.cs
        _spaceAte = false;
        switch (e.Key)
        {
            case VK.Enter: e.Handled = true; OpenSelected(c); return;
            case VK.Escape: if (!t.Searching && t.Sel.Count > 0) { e.Handled = true; t.Sel.Clear(); Picked(); } return;
            case VK.A when c: e.Handled = true; t.Sel.All(); Picked(); return;
        }
        var k = e.Key switch
        {
            VK.Up => FilesKey.Up, VK.Down => FilesKey.Down, VK.Left => FilesKey.Left, VK.Right => FilesKey.Right, VK.Home => FilesKey.Home, VK.End => FilesKey.End,
            VK.PageUp => FilesKey.PageUp, VK.PageDown => FilesKey.PageDown, VK.Space when c || !t.Sel.Typing(Now()) => FilesKey.Space, _ => FilesKey.None,
        };
        if (k == FilesKey.None) { if (OpKey(e.Key, c, s)) e.Handled = true; return; }   // FilesWindow.Ops.cs
        if (_lay.Count != t.Arr.Shown.Count) return;
        if (!t.Sel.Key(k, c, s, _lay, _scroll.ActualHeight, out int reveal)) return;
        e.Handled = true;
        _spaceAte = k == FilesKey.Space;
        _keyFocus = true;
        Picked(reveal);
    }

    void Typed(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        char ch = e.Character;
        if (_held || _closing || _nameBox != null || char.IsControl(ch) || Ctrl && !Alt) return;
        if (ch == ' ' && _spaceAte) { _spaceAte = false; return; }
        int i = Cur.Sel.Type(ch.ToString(), Now(), it => FilesModel.DisplayName(it.N, it.D, _showExt));
        e.Handled = true;
        _keyFocus = true;
        Picked(i);
    }
}
