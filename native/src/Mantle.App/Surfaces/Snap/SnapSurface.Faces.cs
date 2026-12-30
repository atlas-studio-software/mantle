using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Bar.Tasks;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Snap;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using VirtualKey = global::Windows.System.VirtualKey;

namespace Mantle.App.Surfaces.Snap;

// What is drawn and what a key or a click does: the picker's five little layouts, Snap Assist's tiles with their live
// pictures, the notice, and the line at the foot. The words, keys and sizes are Core's (SnapPages, SnapFaces).
internal sealed partial class SnapSurface
{
    const double PanelRadius = 20, Pad = 14, HeadH = 22, HeadGap = 10, FootH = 16, FootGap = 10, GroupGap = 8, WellPad = 5, ZoneGap = 3;
    const double RingMs = 320, FadeMs = 160;

    OwnedInk _ink = null!;
    SolidColorBrush _well = null!;
    Grid _root = null!, _panel = null!, _picker = null!, _assist = null!, _notice = null!;
    Image _shadow = null!;

    // the picker
    Head _pickHead = null!;
    Line _pickFoot = null!;
    readonly List<Zone[]> _zones = new();
    int _layout, _zone;

    // Snap Assist
    sealed record Offer(string Hwnd, string Title, string Exe, string? Icon, bool Minimized);
    Head _assistHead = null!;
    Line _assistFoot = null!;
    LauncherGrid _list = null!;
    Canvas _rows = null!;
    Border _ring = null!, _fill = null!;
    TextBlock _none = null!, _more = null!;
    readonly List<Tile> _tiles = new();
    readonly List<Offer> _offers = new();
    SnapTiles _lay;
    int _sel, _first;

    // the notice
    TextBlock _noticeTitle = null!, _noticeText = null!;
    int _noticeMs;

    /* ---- the tree ------------------------------------------------------------------------------ */

    void Build()
    {
        _ink = new OwnedInk(_dark, _ctx.Log.Line);
        _well = _ink.Of("LvBarSunk");
        _zones.Clear();
        _tiles.Clear();
        _offers.Clear();
        _root = new Grid { Background = new SolidColorBrush(default(Windows.UI.Color)) };   // a press beside the panel is ours to see
        _shadow = new Image { Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
        _root.Children.Add(_shadow);
        _panel = new Grid { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, CornerRadius = new CornerRadius(PanelRadius) };
        _lev = new LevitatePanel("snap", new CornerRadius(PanelRadius));
        foreach (var l in _lev.Layers) _panel.Children.Add(l);
        _panel.Children.Add(_picker = PickerFace());
        _panel.Children.Add(_assist = AssistFace());
        _panel.Children.Add(_notice = NoticeFace());
        _picker.Visibility = _assist.Visibility = _notice.Visibility = Visibility.Collapsed;
        _root.Children.Add(_panel);
        _root.PreviewKeyDown += (_, e) => Try("a key", () => Key(e));
        _root.PointerPressed += (_, e) => Try("a press", () =>
        {
            if (!_revealed || _spot is not { } s) return;
            var at = e.GetCurrentPoint(_root).Position;
            if (at.X < s.Side || at.X >= s.Side + s.W || at.Y < s.Top || at.Y >= s.Top + s.H) Dismiss("away");
        });
        _root.SizeChanged += (_, _) => { if (_mode.Length > 0 && !_revealed) Try("the size change", Stand); };
    }

    /// The panel's frame for the two choosing faces: head, body, foot.
    Grid Face(string id, string name, Head head, FrameworkElement body, Line foot)
    {
        var face = new LauncherGrid(AutomationControlType.Group) { Padding = new Thickness(Pad) };
        foreach (var h in new[] { new GridLength(HeadH + HeadGap), new GridLength(1, GridUnitType.Star), new GridLength(FootGap + FootH) })
            face.RowDefinitions.Add(new RowDefinition { Height = h });
        AutomationProperties.SetAutomationId(face, id);
        AutomationProperties.SetName(face, name);
        head.View.VerticalAlignment = VerticalAlignment.Top;
        foot.View.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetRow(body, 1);
        Grid.SetRow(foot.View, 2);
        face.Children.Add(head.View);
        face.Children.Add(body);
        face.Children.Add(foot.View);
        return face;
    }

    Grid PickerFace()
    {
        _pickHead = new Head(_ink, SnapPages.PickerTitle);
        _pickFoot = new Line(_ink);
        var body = new Grid { ColumnSpacing = GroupGap, RowSpacing = GroupGap };
        int cols = SnapFaces.LayoutCols, n = SnapFaces.Layouts.Count;
        for (int c = 0; c < cols; c++) body.ColumnDefinitions.Add(new ColumnDefinition());
        for (int r = 0; r < (n + cols - 1) / cols; r++) body.RowDefinitions.Add(new RowDefinition());
        for (int i = 0; i < n; i++)
        {
            var l = SnapFaces.Layouts[i];
            var group = new LauncherGrid(AutomationControlType.Group) { Background = _well, CornerRadius = new CornerRadius(10), Padding = new Thickness(WellPad), ColumnSpacing = ZoneGap, RowSpacing = ZoneGap };
            AutomationProperties.SetName(group, SnapPages.GroupLabel(i));
            for (int c = 0; c < l.Cols; c++) group.ColumnDefinitions.Add(new ColumnDefinition());
            for (int r = 0; r < l.Rows; r++) group.RowDefinitions.Add(new RowDefinition());
            var zones = new Zone[l.Zones.Count];
            for (int z = 0; z < zones.Length; z++)
            {
                var at = l.Zones[z];
                var zone = zones[z] = new Zone(this, i, z);
                Grid.SetColumn(zone, at[0]); Grid.SetRow(zone, at[1]);
                Grid.SetColumnSpan(zone, at[2]); Grid.SetRowSpan(zone, at[3]);
                group.Children.Add(zone);
            }
            _zones.Add(zones);
            Grid.SetColumn(group, i % cols); Grid.SetRow(group, i / cols);
            body.Children.Add(group);
        }
        return Face("snap.picker", SnapPages.PickerTitle, _pickHead, body, _pickFoot);
    }

    Grid AssistFace()
    {
        _assistHead = new Head(_ink, SnapPages.AssistTitle);
        _assistFoot = new Line(_ink);
        _rows = new Canvas();
        _fill = new Border { CornerRadius = new CornerRadius(8), Background = _ink.Of("LvBarFillOn"), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _ring = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), BorderBrush = _ink.Of(OwnedInk.AccentKey), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        Canvas.SetZIndex(_fill, -1);
        Canvas.SetZIndex(_ring, 1);
        foreach (var b in new[] { _fill, _ring })
        {
            ElementCompositionPreview.SetIsTranslationEnabled(b, true);
            _rows.Children.Add(b);
        }
        _none = new TextBlock { Text = SnapPages.NoOthers, FontSize = 13, Foreground = _ink.Of("LvBarInk2"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        _list = new LauncherGrid(AutomationControlType.List) { IsTabStop = true, UseSystemFocusVisuals = false };
        AutomationProperties.SetAutomationId(_list, "snap.list");
        AutomationProperties.SetName(_list, "Windows");
        _list.Children.Add(_rows);
        _list.Children.Add(_none);
        var face = Face("snap.assist", SnapPages.AssistTitle, _assistHead, _list, _assistFoot);
        _more = new TextBlock { FontSize = 11.5, Foreground = _ink.Of("LvBarInk2"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
        Grid.SetRow(_more, 2);
        face.Children.Add(_more);
        return face;
    }

    Grid NoticeFace()
    {
        var face = new LauncherGrid(AutomationControlType.Group) { Padding = new Thickness(Pad), ColumnSpacing = 10, VerticalAlignment = VerticalAlignment.Top };
        face.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        face.ColumnDefinitions.Add(new ColumnDefinition());
        AutomationProperties.SetAutomationId(face, "snap.notice");
        AutomationProperties.SetLiveSetting(face, AutomationLiveSetting.Assertive);
        var glyph = Warn(_ink, 16);
        glyph.VerticalAlignment = VerticalAlignment.Top;
        glyph.Margin = new Thickness(0, 2, 0, 0);
        face.Children.Add(glyph);
        _noticeTitle = new TextBlock { FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = _ink.Of("LvBarInk"), TextWrapping = TextWrapping.Wrap };
        _noticeText = new TextBlock { FontSize = 13, LineHeight = 18, Foreground = _ink.Of("LvBarInk2"), TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(_noticeText, "snap.notice.text");
        var col = new StackPanel { Spacing = 4 };
        col.Children.Add(_noticeTitle);
        col.Children.Add(_noticeText);
        Grid.SetColumn(col, 1);
        face.Children.Add(col);
        return face;
    }

    /// The warning mark (LauncherGlyphs' own drawing, in the bar's warning colour).
    static Viewbox Warn(OwnedInk ink, double size)
    {
        var both = new GeometryGroup();
        both.Children.Add(LauncherGlyphs.PathData("M8 2.2l6.2 10.9H1.8z"));
        both.Children.Add(LauncherGlyphs.PathData("M8 6.4v3M8 11.2v.01"));
        return new Viewbox
        {
            Width = size, Height = size,
            Child = new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = both, Width = 16, Height = 16, Stroke = ink.Of("LvBarWarn"), StrokeThickness = 1.5,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            },
        };
    }

    /// The head: what this is, and what it is for.
    sealed class Head
    {
        public readonly Grid View = new() { ColumnSpacing = 8, Height = HeadH };
        readonly TextBlock _who;
        public Head(OwnedInk ink, string title)
        {
            View.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            View.ColumnDefinitions.Add(new ColumnDefinition());
            View.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = ink.Of("LvBarInk"), VerticalAlignment = VerticalAlignment.Center });
            _who = new TextBlock { FontSize = 12, Foreground = ink.Of("LvBarInk2"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_who, 1);
            View.Children.Add(_who);
        }
        public void Who(string text) => _who.Text = text;
    }

    /// The line at the foot: the keys, or in the warning colour with its mark what went wrong.
    sealed class Line
    {
        public readonly Grid View = new() { ColumnSpacing = 6, Height = FootH };
        readonly TextBlock _text;
        readonly Viewbox _mark;
        readonly SolidColorBrush _calm, _warn;
        public Line(OwnedInk ink)
        {
            (_calm, _warn) = (ink.Of("LvBarInk2"), ink.Of("LvBarWarn"));
            View.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            View.ColumnDefinitions.Add(new ColumnDefinition());
            _mark = Warn(ink, 12);
            _mark.Visibility = Visibility.Collapsed;
            _text = new TextBlock { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Foreground = _calm };
            Grid.SetColumn(_text, 1);
            AutomationProperties.SetAutomationId(_text, "snap.foot");
            AutomationProperties.SetLiveSetting(_text, AutomationLiveSetting.Polite);
            View.Children.Add(_mark);
            View.Children.Add(_text);
        }

        public void Say(string text, bool warn)
        {
            _text.Text = text;
            _text.Foreground = warn ? _warn : _calm;
            _mark.Visibility = warn ? Visibility.Visible : Visibility.Collapsed;
            ToolTipService.SetToolTip(_text, warn ? text : null);          // a warning too long for the line can still be read
            if (warn) FrameworkElementAutomationPeer.CreatePeerForElement(_text)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    void Foot(string text, bool warn)
    {
        if (_mode == "picker") _pickFoot.Say(text, warn);
        else if (_mode == "assist")
        {
            _assistFoot.Say(text, warn);
            _more.Visibility = warn ? Visibility.Collapsed : Visibility.Visible;   // they share the line; the warning needs it
        }
    }

    void ApplyTheme()
    {
        _root.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        _lev?.Theme(_dark);
        _ink.Theme(_dark);
        _well.Opacity = _dark ? 0.35 : 1;                                  // the design's well: black at .16 (dark)
        foreach (var g in _zones) foreach (var z in g) z.Themed();
        foreach (var t in _tiles) t.Themed();
    }

    /* ---- filling the faces --------------------------------------------------------------------- */

    static string? Str(JsonNode? of, string key) => (of as JsonObject)?[key] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    static int Int(JsonNode? of, string key) => (of as JsonObject)?[key] is JsonValue v && v.TryGetValue(out int n) ? n : 0;

    void FillPicker(JsonObject p)
    {
        _pickHead.Who(SnapPages.PickerFor(Str(p["app"], "exe"), Str(p["app"], "name")));
        var (l, z) = SnapPages.PickerOpensOn;
        ChooseZone(l, z);
    }

    void FillAssist(JsonObject p)
    {
        _offers.Clear();
        if (p["candidates"] is JsonArray all)
            foreach (var c in all)
                if (Str(c, "hwnd") is { Length: > 0 } h)
                    _offers.Add(new Offer(h, Str(c, "title") ?? "", Str(c, "exe") ?? "", Str(c, "icon"), c!["minimized"] is JsonValue m && m.TryGetValue(out bool b) && b));
        _assistHead.Who(SnapPages.AssistZoneLine(Str(p["zone"], "name"), Int(p, "left")));
        _none.Visibility = _offers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Foot(SnapPages.AssistFootFor(_offers.Count), warn: false);
        var s = _spot!;
        _lay = SnapPages.Layout(_offers.Count, s.W - 2 * Pad, s.H - 2 * Pad - HeadH - HeadGap - FootGap - FootH);
        _first = 0;
        while (_tiles.Count < _offers.Count) { var t = new Tile(this); _tiles.Add(t); _rows.Children.Add(t); }
        for (int i = 0; i < _offers.Count; i++) _tiles[i].Set(i, _offers[i], _offers.Count, _lay);
        _ring.Width = _fill.Width = _lay.Tw; _ring.Height = _fill.Height = _lay.Th;
        int sel = SnapPages.StartSel(Int(p, "sel"), _offers.Count);
        var at = SnapPages.SelectTile(sel, sel, _offers.Count, 0, _lay, scroll: true);
        (_sel, _first) = (at.Sel, at.First);
        PlaceTiles();
        ShowTile(slide: false);
    }

    /// The height the words need at that panel width, padding included.
    double FillNotice(SnapNotice n, double width)
    {
        _noticeTitle.Text = SnapPages.NoticeTitle(n.Title);
        _noticeText.Text = n.Text;
        AutomationProperties.SetName(_notice, _noticeTitle.Text + ". " + n.Text);
        _notice.Visibility = Visibility.Visible;
        _notice.Measure(new global::Windows.Foundation.Size(width, double.PositiveInfinity));
        double need = _notice.DesiredSize.Height;
        _notice.InvalidateMeasure();
        return need;
    }

    void Announce() => FrameworkElementAutomationPeer.CreatePeerForElement(_notice)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);

    /// Nothing of a closed face stays: no title, no icon, no name.
    void EmptyFaces()
    {
        _offers.Clear();
        foreach (var t in _tiles) t.Empty();
        _pickHead.Who("");
        _assistHead.Who("");
        _pickFoot.Say("", false);
        _assistFoot.Say("", false);
        _more.Text = "";
        _noticeTitle.Text = _noticeText.Text = "";
        AutomationProperties.SetName(_notice, "");
    }

    /* ---- choosing ------------------------------------------------------------------------------ */

    void ChooseZone(int layout, int zone)
    {
        (_layout, _zone) = (layout, zone);
        for (int l = 0; l < _zones.Count; l++) for (int z = 0; z < _zones[l].Length; z++) _zones[l][z].Select(l == layout && z == zone);
        Foot(SnapPages.PickerFoot(layout, zone), warn: false);
        if (_revealed && _hasKeys) FocusChosen();
    }

    void ChooseTile(int i, bool scroll)
    {
        int was = _sel;
        var to = SnapPages.SelectTile(i, _sel, _offers.Count, _first, _lay, scroll);
        (_sel, _first) = (to.Sel, to.First);
        if (to.Moved) PlaceTiles();
        if (was != _sel || to.Moved) ShowTile(slide: !to.Moved);
        if (to.Moved && _revealed) { _root.UpdateLayout(); Pictures(); }   // other windows are on view now
        if (_revealed && _hasKeys) FocusChosen();
    }

    void PlaceTiles()
    {
        for (int i = 0; i < _tiles.Count; i++)
        {
            var at = i < _offers.Count ? SnapPages.Tile(i, _first, _lay) : null;
            _tiles[i].Visibility = at == null ? Visibility.Collapsed : Visibility.Visible;
            if (at is not { } b) continue;
            Canvas.SetLeft(_tiles[i], b.Left);
            Canvas.SetTop(_tiles[i], b.Top);
        }
        _more.Text = _offers.Count == 0 ? "" : SnapPages.MoreHint(_offers.Count, _first, _lay) ?? "";
    }

    /// The ring and the fill go to the chosen tile: they slide on the compositor, and jump when a face opens, when the rows
    /// paged, and when Windows' animations are off.
    void ShowTile(bool slide)
    {
        for (int i = 0; i < _tiles.Count; i++) _tiles[i].Select(i == _sel && i < _offers.Count);
        var box = _offers.Count > 0 ? SnapPages.Tile(_sel, _first, _lay) : null;
        _ring.Visibility = _fill.Visibility = box == null ? Visibility.Collapsed : Visibility.Visible;
        if (box is not { } b) return;
        var to = new Vector3(b.Left, b.Top, 0);
        foreach (var el in new[] { _fill, _ring })
        {
            var v = ElementCompositionPreview.GetElementVisual(el);
            if (!slide || LevitateMotion.Reduced())
            {
                v.StopAnimation("Translation");
                v.Properties.InsertVector3("Translation", to);
                continue;
            }
            var ease = LevitateTokens.EaseLift;
            var a = v.Compositor.CreateVector3KeyFrameAnimation();         // no first frame: it starts from where it is
            a.InsertKeyFrame(1, to, v.Compositor.CreateCubicBezierEasingFunction(new Vector2((float)ease.X1, (float)ease.Y1), new Vector2((float)ease.X2, (float)ease.Y2)));
            a.Duration = TimeSpan.FromMilliseconds(RingMs);
            v.StartAnimation("Translation", a);
        }
    }

    void FocusChosen()
    {
        UIElement? el = _mode == "picker" ? _zones[_layout][_zone] : _mode == "assist" ? (_offers.Count > 0 ? _tiles[_sel] : _list) : null;
        el?.Focus(FocusState.Programmatic);
    }

    /// The pointer chooses only once it has really moved: a panel that opens under it must not move the choice.
    void Hover(Pickable p)
    {
        if (!_revealed || _picking) return;
        if (!_pointerMoved)
        {
            if (FrameNative.GetCursorPos(out var at) && at.X == _cursorAt.X && at.Y == _cursorAt.Y) return;
            _pointerMoved = true;
        }
        if (p is Zone z) { if (z.Layout != _layout || z.Index != _zone) ChooseZone(z.Layout, z.Index); }
        else if (p is Tile t && t.Index != _sel) ChooseTile(t.Index, scroll: false);
    }

    void Key(KeyRoutedEventArgs e)
    {
        if (!_revealed || _mode is not ("picker" or "assist") || Name(e.Key) is not { } key) return;
        bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);
        var to = _mode == "picker" ? SnapPages.PickerKey(key, shift, _layout, _zone) : SnapPages.AssistKey(key, shift, _sel, _offers.Count, _lay.Cols);
        if (to.Act == SnapKeyAct.None) return;
        e.Handled = true;
        switch (to.Act)
        {
            case SnapKeyAct.Dismiss: Dismiss("esc"); break;
            case SnapKeyAct.Select when !_picking:
                if (_mode == "picker") ChooseZone(to.Layout, to.Zone); else ChooseTile(to.Sel, scroll: true);
                break;
            case SnapKeyAct.Pick when !e.KeyStatus.WasKeyDown:             // a held key picks once
                if (_mode == "picker") PickZone(to.Layout, to.Zone); else PickTile(to.Sel);
                break;
        }
    }

    /// The page's names for the keys it knows; null = not ours.
    static string? Name(VirtualKey k) => k switch
    {
        VirtualKey.Right => "ArrowRight", VirtualKey.Left => "ArrowLeft", VirtualKey.Down => "ArrowDown", VirtualKey.Up => "ArrowUp",
        VirtualKey.Tab => "Tab", VirtualKey.Enter => "Enter", VirtualKey.Space => " ", VirtualKey.Escape => "Escape",
        VirtualKey.Home => "Home", VirtualKey.End => "End",
        >= VirtualKey.Number1 and <= VirtualKey.Number9 => ((char)('1' + (k - VirtualKey.Number1))).ToString(),
        >= VirtualKey.NumberPad1 and <= VirtualKey.NumberPad9 => ((char)('1' + (k - VirtualKey.NumberPad1))).ToString(),
        _ => null,
    };

    void PickZone(int layout, int zone)
    {
        if (_picking || _ending || !_revealed) return;
        ChooseZone(layout, zone);
        Pick(new JsonObject { ["seq"] = _seq, ["layout"] = SnapFaces.Layouts[layout].Id, ["zone"] = zone });
    }

    void PickTile(int i)
    {
        if (_picking || _ending || !_revealed || i < 0 || i >= _offers.Count) return;
        ChooseTile(i, scroll: true);
        Pick(new JsonObject { ["seq"] = _seq, ["hwnd"] = _offers[i].Hwnd });
    }

    /// Core moves the window (SnapSafety on its road), then closes this face or sends the next. A refusal it does not turn
    /// into a notice is said at the foot, and the panel stays.
    void Pick(JsonObject what)
    {
        _picking = true;
        int face = _face;
        Go("the pick", async () =>
        {
            var r = await _ctx.CallAsync("snap.pick", what);
            if (face != _face || _win == null || _mode.Length == 0) return;
            _picking = false;
            if (r.Ok) { Close("the pick was made"); return; }
            Foot(string.IsNullOrEmpty(r.Error) ? SnapPages.NoticeFallback : r.Error, warn: true);
        });
    }

    /* ---- the live pictures ----------------------------------------------------------------------- */

    /// SNAP-086 to 088: the compositor draws each window on view into its tile's preview box; a tile without one says why.
    void Pictures()
    {
        if (_mode != "assist" || _spot is not { } s) return;
        var wanted = new List<Thumbs.Entry>();
        var on = new List<Tile>();
        double x = s.Side + Pad + SnapPages.TilePad, y = s.Top + Pad + HeadH + HeadGap + SnapPages.TilePad;
        double w = _lay.Tw - 2 * SnapPages.TilePad, h = SnapPages.PreviewH(_lay.Tw);
        for (int i = 0; i < _offers.Count; i++)
        {
            if (SnapPages.Tile(i, _first, _lay) is not { } b) continue;
            wanted.Add(new Thumbs.Entry(_offers[i].Hwnd, (x + b.Left) * s.Scale, (y + b.Top) * s.Scale, w * s.Scale, h * s.Scale));
            on.Add(_tiles[i]);
        }
        if (wanted.Count == 0) return;
        var got = _thumbs.Sync(_hwnd, wanted);
        int bad = 0;
        string? first = null;
        foreach (var t in on)
        {
            var r = got.Find(g => g.Hwnd == t.Hwnd);
            bool ok = r is { Ok: true };
            t.Why(SnapPages.TileWhy(ok, r?.Reason));
            if (ok) continue;
            bad++;
            first ??= r?.Reason;
        }
        if (bad == on.Count) Foot(SnapPages.NoPictures(first), warn: true);
        _ctx.Log.Line($"live pictures: {on.Count - bad} of {on.Count} on view, {_offers.Count} offered");
        _drawn.Clear();
        foreach (var r in got) if (r.Ok) _drawn.Add(new IntPtr(long.Parse(r.Hwnd, System.Globalization.CultureInfo.InvariantCulture)));   // Thumbs read it already
        WatchDrawn();
    }

    const int EndedMs = 400;
    readonly List<IntPtr> _drawn = new();                                  // the windows whose pictures are on view
    DispatcherQueueTimer? _ended;

    /// A window can end while its picture is on view: Windows then draws nothing and says nothing. So it is looked at while
    /// Snap Assist is open, and the tile says why it is empty.
    void WatchDrawn()
    {
        if (_drawn.Count == 0) { _ended?.Stop(); return; }
        After(ref _ended, EndedMs, "a window that ended", () =>
        {
            if (_mode != "assist") return;
            if (_drawn.Exists(h => !Win32.IsWindow(h))) Pictures(); else WatchDrawn();
        });
    }

    /// A "data:image/...;base64," icon; the letter stays when it cannot be read.
    static async Task<ImageSource> Decode(string dataUrl)
    {
        byte[] bytes = Convert.FromBase64String(dataUrl[(dataUrl.IndexOf(',') + 1)..]);
        using var ms = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
        using (var w = new global::Windows.Storage.Streams.DataWriter(ms.GetOutputStreamAt(0)))
        {
            w.WriteBytes(bytes);
            await w.StoreAsync();
            await w.FlushAsync();
            w.DetachStream();
        }
        ms.Seek(0);
        var img = Mantle.App.Shell.Diagnostics.MemoryMeter.Own("snap", new BitmapImage());
        await img.SetSourceAsync(ms);
        return img;
    }

    /* ---- what can be chosen ---------------------------------------------------------------------- */

    /// A zone or a tile: the pointer chooses it, a press sinks it a little, letting go on it picks it.
    abstract partial class Pickable : Grid
    {
        protected readonly SnapSurface S;
        protected bool Over, Down;
        public bool Selected { get; private set; }

        protected Pickable(SnapSurface s)
        {
            S = s;
            IsTabStop = true;
            UseSystemFocusVisuals = false;                                  // the choice is drawn, and focus is always on the choice
            BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(FadeMs) };
            PointerEntered += (_, _) => { Over = true; Paint(); };
            PointerMoved += (_, _) => S.Hover(this);
            PointerExited += (_, _) => { Over = false; Lift(); Paint(); };
            PointerCanceled += (_, _) => { Over = false; Lift(); Paint(); };
            PointerCaptureLost += (_, _) => { Lift(); Paint(); };
            PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                Down = true;
                LevitateMotion.Press(this, 0.985);
                Paint();
            };
            PointerReleased += (_, _) =>
            {
                bool hit = Down && Over;
                Lift();
                Paint();
                if (hit) S.Try("a click", Choose);
            };
        }

        void Lift()
        {
            if (!Down) return;
            Down = false;
            LevitateMotion.Release(this, 0.985);
        }

        public void Select(bool on)
        {
            if (Selected == on) return;
            Selected = on;
            Paint();
        }

        public abstract void Choose();
        public abstract void Paint();
        public abstract void Themed();
        protected override AutomationPeer OnCreateAutomationPeer() => new PickPeer(this);
    }

    sealed partial class PickPeer : FrameworkElementAutomationPeer, Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider, Microsoft.UI.Xaml.Automation.Provider.ISelectionItemProvider
    {
        readonly Pickable _p;
        public PickPeer(Pickable p) : base(p) { _p = p; }
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;
        protected override string GetClassNameCore() => _p is Zone ? "SnapZone" : "SnapTile";
        protected override object? GetPatternCore(PatternInterface p) => p is PatternInterface.Invoke or PatternInterface.SelectionItem ? this : base.GetPatternCore(p);
        public void Invoke() => _p.Choose();
        public bool IsSelected => _p.Selected;
        public Microsoft.UI.Xaml.Automation.Provider.IRawElementProviderSimple? SelectionContainer => null;
        public void AddToSelection() => _p.Choose();
        public void RemoveFromSelection() { }
        public void Select() => _p.Choose();
    }

    /// One zone of one little layout.
    sealed partial class Zone : Pickable
    {
        readonly SolidColorBrush _rest, _hover, _on, _accent, _clear = new(default(Windows.UI.Color));
        public readonly int Layout, Index;

        public Zone(SnapSurface s, int layout, int index) : base(s)
        {
            (Layout, Index) = (layout, index);
            (_rest, _hover, _on, _accent) = (s._ink.Of("LvBarFillHover"), s._ink.Of("LvBarFillPressed"), s._ink.Of("LvBarFillOn"), s._ink.Of(OwnedInk.AccentKey));
            CornerRadius = new CornerRadius(5);
            BorderThickness = new Thickness(2);
            BackgroundSizing = BackgroundSizing.OuterBorderEdge;
            AutomationProperties.SetAutomationId(this, FormattableString.Invariant($"snap.zone.{SnapFaces.Layouts[layout].Id}.{index}"));
            AutomationProperties.SetName(this, SnapPages.ZoneLabel(layout, index));
            ToolTipService.SetToolTip(this, SnapFaces.Layouts[layout].Names[index]);
            Paint();
        }

        public override void Choose() => S.PickZone(Layout, Index);
        public override void Themed() => Paint();
        public override void Paint()
        {
            Background = Selected ? _on : Over || Down ? _hover : _rest;
            BorderBrush = Selected ? _accent : _clear;
        }
    }

    /// One window: the preview box (the compositor draws the live picture over it), then its icon and title.
    sealed partial class Tile : Pickable
    {
        readonly SolidColorBrush _hover, _press, _ink, _ink2, _clear = new(default(Windows.UI.Color));
        readonly Border _box, _letterBox;
        readonly TextBlock _why, _title, _tag, _letter;
        readonly Image _pic;
        int _of;                                                            // counts what it shows, for an icon that comes back late
        public int Index;
        public string Hwnd = "";

        public Tile(SnapSurface s) : base(s)
        {
            var ink = s._ink;
            (_hover, _press, _ink, _ink2) = (ink.Of("LvBarFillHover"), ink.Of("LvBarFillPressed"), ink.Of("LvBarInk"), ink.Of("LvBarInk2"));
            CornerRadius = new CornerRadius(8);
            Padding = new Thickness(SnapPages.TilePad);
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(SnapPages.CapH) });
            _why = new TextBlock { FontSize = 11, LineHeight = 14, Foreground = _ink2, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8) };
            _box = new Border { CornerRadius = new CornerRadius(4), Background = s._well, Child = _why };
            Children.Add(_box);
            var cap = new Grid { ColumnSpacing = 6, Padding = new Thickness(2, 0, 2, 0) };
            foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) cap.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            _letter = new TextBlock { FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = ink.Of("LvBarTileInk"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            _letterBox = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(4), Background = ink.Of("LvBarTile"), Child = _letter };
            _pic = new Image { Width = 16, Height = 16, Stretch = Stretch.Uniform };
            _title = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            _tag = new TextBlock { Text = SnapPages.MinimizedTag, FontSize = 11, Foreground = _ink2, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_title, 1);
            Grid.SetColumn(_tag, 2);
            foreach (var el in new UIElement[] { _letterBox, _pic, _title, _tag }) cap.Children.Add(el);
            Grid.SetRow(cap, 1);
            Children.Add(cap);
            Paint();
        }

        public void Set(int index, Offer w, int count, SnapTiles lay)
        {
            (Index, Hwnd) = (index, w.Hwnd);
            (Width, Height) = (lay.Tw, lay.Th);
            _box.Height = SnapPages.PreviewH(lay.Tw);
            string title = SnapPages.Caption(w.Title, w.Exe);
            _title.Text = title;
            _tag.Visibility = w.Minimized ? Visibility.Visible : Visibility.Collapsed;
            _why.Text = "";
            _letter.Text = SnapPages.Letter(w.Exe, w.Title);
            Icon(null);
            ToolTipService.SetToolTip(this, title);
            AutomationProperties.SetAutomationId(this, FormattableString.Invariant($"snap.tile.{index}"));
            AutomationProperties.SetName(this, w.Minimized ? title + ", minimized" : title);
            AutomationProperties.SetPositionInSet(this, index + 1);
            AutomationProperties.SetSizeOfSet(this, count);
            int of = ++_of;
            if (SnapPages.IsIcon(w.Icon)) S.Go("a window's icon", () => Load(w.Icon!, of));
        }

        async Task Load(string icon, int of)
        {
            try
            {
                var pic = await Decode(icon);
                if (of == _of) Icon(pic);
            }
            catch (Exception e) when (e is FormatException or System.Runtime.InteropServices.COMException or ArgumentException)
            {
                S._ctx.Log.Line("a window's icon could not be drawn, its letter stays: " + e.GetType().Name);
            }
        }

        void Icon(ImageSource? pic)
        {
            _pic.Source = pic;
            _pic.Visibility = pic == null ? Visibility.Collapsed : Visibility.Visible;
            _letterBox.Visibility = pic == null ? Visibility.Visible : Visibility.Collapsed;
        }

        public void Why(string text) => _why.Text = text;

        public void Empty()
        {
            _of++;
            Hwnd = "";
            Visibility = Visibility.Collapsed;
            _title.Text = _why.Text = _letter.Text = "";
            Icon(null);
            ToolTipService.SetToolTip(this, null);
            AutomationProperties.SetName(this, "");
        }

        public override void Choose() => S.PickTile(Index);
        public override void Themed() => Paint();
        public override void Paint()
        {
            Background = Down ? _press : Over && !Selected ? _hover : _clear;   // chosen: the sliding fill is under it
            _title.Foreground = Selected ? _ink : _ink2;
        }
    }
}
