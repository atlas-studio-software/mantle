using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Clipboard;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.Clipboard;

/// <summary>
/// The island's content (clipboard.css): the head (40, "Clipboard" 14/600, the count, Clear all), the filter (40, no fill
/// and no ring, a hair under it that turns accent while it has the keyboard, 2 px while "/" armed it), the banner, the list
/// (padding 8, rows 8 8 8 12, radius 6, 4 apart, no fill at rest, fill-1 under the pointer, fill-2 and a 3 px accent tick on
/// the chosen row), the empty state (a 40 tile with a 20 glyph, a 14/600 title, one 12 line, padding 32/16), the notice and
/// the foot (40, a hair on top, the keys that work).
/// Every ink and fill is an LvBar* token through <see cref="OwnedInk"/> (repainted in place on a theme change).
/// UIA: clip.panel (a dialog, "Clipboard history"), clip.head, clip.count, clip.clear, clip.q, clip.banner, clip.list,
/// clip.row.&lt;n&gt; (Name = the item's first preview line; selected; invoke = paste), clip.pin.&lt;n&gt; (pressed),
/// clip.del.&lt;n&gt;, clip.pic.&lt;n&gt;, clip.empty.t, clip.empty.x, clip.note.t, clip.note.x, clip.foot.&lt;verb&gt;.
/// </summary>
internal sealed partial class ClipboardSurface
{
    const string Icons = "Segoe Fluent Icons, Segoe MDL2 Assets";
    const double SliceMs = 4, RowRadius = 6, HeadDip = 40, FilterDip = 40, FootDip = 40;

    Grid _root = null!;
    Border _panel = null!, _qLine = null!;
    LauncherGrid _panelGrid = null!;
    TextBlock _count = null!, _emptyT = null!, _emptyX = null!;
    TextBlock _glass = null!, _footPin = null!;
    ClipButton _clearAll = null!;
    TextBox _q = null!;
    ScrollViewer _scroll = null!;
    LauncherStack _list = null!;
    StackPanel _empty = null!;
    OwnedInk _ink = null!;
    SolidColorBrush _clear = null!, _fill1 = null!, _fill2 = null!, _inkBrush = null!, _ink2 = null!, _accent = null!, _hair = null!, _warn = null!, _strong = null!, _press = null!;
    readonly Dictionary<string, SolidColorBrush> _boxBrushes = new();

    List<ClipItem> _items = new();
    IReadOnlyList<ClipItem> _visible = Array.Empty<ClipItem>();
    readonly List<ClipRow> _rows = new();
    /// The pictures' previews by item, kept while the item is in the list; null = being drawn, or it could not be (then in <see cref="_picFailed"/>).
    readonly Dictionary<string, BitmapImage?> _pics = new();
    readonly HashSet<string> _picFailed = new();
    JsonElement? _arm;
    string? _error;
    bool _pinsSaved;                                                       // from each open; what the panel says about pins
    int _sel;
    bool _armed, _composing;
    (int X, int Y) _pointer;                                               // where the pointer rested: only a move chooses a row

    void Build()
    {
        _boxBrushes.Clear(); _rows.Clear(); _pics.Clear(); _picFailed.Clear();
        _ink = new OwnedInk(_dark, _ctx.Log.Line);   // every kept brush is made here, before the window has its content
        _clear = new SolidColorBrush(default);
        _fill1 = _ink.Of("LvBarFillHover"); _fill2 = _ink.Of("LvBarFillOn");
        _inkBrush = _ink.Of("LvBarInk"); _ink2 = _ink.Of("LvBarInk2"); _accent = _ink.Of(OwnedInk.AccentKey);
        _hair = _ink.Of("LvBarHair"); _warn = _ink.Of("LvBarWarn"); _strong = _ink.Of("LvBarFillStrong"); _press = _ink.Of("LvBarFillPressed");

        // ---- the head: "Clipboard", the count, and Clear all at the end
        var title = new TextBlock { Text = "Clipboard", FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Foreground = _inkBrush };
        AutomationProperties.SetAutomationId(title, "clip.head");
        _count = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = _ink2 };
        AutomationProperties.SetAutomationId(_count, "clip.count");
        _clearAll = new ClipButton("clip.clear", "Clear all", new TextBlock { Text = "Clear all", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = _inkBrush }, ClearAll, _clear, _fill2, _press)
        { Height = 28, Padding = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, IsTabStop = true, UseSystemFocusVisuals = true };
        var head = new Grid { ColumnSpacing = 8, Height = HeadDip, Padding = new Thickness(16, 0, 8, 0) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_count, 1); Grid.SetColumn(_clearAll, 2);
        head.Children.Add(title); head.Children.Add(_count); head.Children.Add(_clearAll);

        // ---- the filter: a search glyph and the box; a hair under it, the accent line over the hair while focused
        _glass = new TextBlock { Text = "", FontFamily = new FontFamily(Icons), FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Foreground = _ink2 };
        _q = new TextBox
        {
            FontSize = 13, MinHeight = 0, BorderThickness = new Thickness(0), Padding = new Thickness(0, 10, 0, 0), PlaceholderText = "Type to filter",
            IsSpellCheckEnabled = false, IsTextPredictionEnabled = false, VerticalAlignment = VerticalAlignment.Stretch,
        };
        AutomationProperties.SetName(_q, ClipWords.FilterName);
        AutomationProperties.SetAutomationId(_q, "clip.q");
        Brushes(_q);
        _q.TextChanged += (_, _) => { if (_q.Text == _query && !_armed) return; _sel = 0; if (_q.Text.Length == 0) _armed = false; Render(); };
        _q.TextCompositionStarted += (_, _) => _composing = true;          // an input method is writing: its keys are its own
        _q.TextCompositionEnded += (_, _) => _composing = false;
        _q.BeforeTextChanging += (_, e) =>
        {
            // "/" into an empty filter arms it, so a filter can start with p (here, not in OnKey: where "/" sits is the keyboard layout's)
            if (_composing || e.NewText != "/" || ClipModel.KeyAction(new ClipKey("/"), new ClipKeyState(_q.Text, _armed)) != "arm-filter") return;
            e.Cancel = true;
            _armed = true;
            Armed();
        };
        _q.GotFocus += (_, _) => _qLine.Opacity = 1;
        _q.LostFocus += (_, _) => _qLine.Opacity = 0;
        var filter = new Grid { Height = FilterDip, Padding = new Thickness(16, 0, 16, 0), ColumnSpacing = 12 };
        filter.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filter.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_q, 1);
        var hair = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(-16, 0, -16, 0), Background = _hair };
        _qLine = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Background = _accent, Opacity = 0, IsHitTestVisible = false };
        Grid.SetColumnSpan(hair, 2); Grid.SetColumnSpan(_qLine, 2);
        filter.Children.Add(_glass); filter.Children.Add(_q); filter.Children.Add(hair); filter.Children.Add(_qLine);

        // ---- the list (its padding 8 lives on the scroller's content, so the scrollbar keeps to the island's edge)
        _list = new LauncherStack(AutomationControlType.List) { Spacing = ClipModel.RowGap, Padding = new Thickness(ClipModel.ListPad), Background = _clear };   // a fill, so a wheel between two rows is heard too
        AutomationProperties.SetName(_list, ClipWords.ListName);
        AutomationProperties.SetAutomationId(_list, "clip.list");
        _list.PointerWheelChanged += (_, _) => { if (RestNow("the wheel")) _list.UpdateLayout(); };   // heard here first: the scroller then has the whole list to scroll
        _scroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, IsTabStop = false };
        AutomationProperties.GetControlledPeers(_q).Add(_list);            // the box drives the list (role=combobox)

        // ---- the empty state
        var tile = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 0, 8), Background = _fill1, HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock { Text = "", FontFamily = new FontFamily(Icons), FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = _ink2 },
        };
        AutomationProperties.SetAccessibilityView(tile, AccessibilityView.Raw);
        _emptyT = new TextBlock { FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Foreground = _inkBrush };
        AutomationProperties.SetAutomationId(_emptyT, "clip.empty.t");
        _emptyX = new TextBlock { FontSize = 12, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Foreground = _ink2 };
        AutomationProperties.SetAutomationId(_emptyX, "clip.empty.x");
        _empty = new StackPanel { Spacing = 4, Padding = new Thickness(16, 32, 16, 32), Visibility = Visibility.Collapsed };
        _empty.Children.Add(tile); _empty.Children.Add(_emptyT); _empty.Children.Add(_emptyX);

        // ---- the foot: a hair on top, the keys that work (clipboard.js drawFoot), Esc at the far end
        var foot = new Grid { Height = FootDip, Padding = new Thickness(12, 0, 12, 0) };
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var hints = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var (key, verb) in ClipWords.Foot("", false))
        {
            var h = Hint(key, verb);
            if (verb == "Pin") _footPin = (TextBlock)h.Children[0];
            if (verb != "Close") { hints.Children.Add(h); continue; }
            h.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(h, 1);
            foot.Children.Add(h);
        }
        foot.Children.Add(hints);
        var footHair = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-12, 0, -12, 0), Background = _hair };
        Grid.SetColumnSpan(footHair, 2);
        foot.Children.Add(footHair);
        BuildNotes();                                                      // ClipboardSurface.Notice.cs

        var body = new Grid();
        foreach (var star in new[] { false, false, false, true, false, false })   // head, filter, banner, list or empty, notice, foot
            body.RowDefinitions.Add(new RowDefinition { Height = star ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        Grid.SetRow(filter, 1); Grid.SetRow(_banner, 2); Grid.SetRow(_scroll, 3); Grid.SetRow(_empty, 3); Grid.SetRow(_note, 4); Grid.SetRow(foot, 5);
        foreach (var part in new UIElement[] { head, filter, _banner, _scroll, _empty, _note, foot }) body.Children.Add(part);

        // ---- the island: the Levitate layers, then the content
        var r = new CornerRadius(Radius);
        _lev = new LevitatePanel("clipboard", r);
        _panelGrid = new LauncherGrid(AutomationControlType.Pane) { CornerRadius = r, Background = new SolidColorBrush(default) };
        foreach (var l in _lev.Layers) _panelGrid.Children.Add(l);
        _panelGrid.Children.Add(body);
        _panelGrid.PointerEntered += (_, _) => _lev?.Hover(true);
        _panelGrid.PointerExited += (_, _) => _lev?.Hover(false);
        AutomationProperties.SetAutomationId(_panelGrid, "clip.panel");
        AutomationProperties.SetName(_panelGrid, ClipWords.PanelName);
        AutomationProperties.SetIsDialog(_panelGrid, true);
        _panel = new Border
        {
            Width = ClipModel.PanelW, Height = ClipModel.PanelH, CornerRadius = r, Child = _panelGrid,
            Margin = new Thickness(Room.Left, Room.Top, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        };
        _shadow = new Image { Stretch = Stretch.Fill, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        _root = new Grid { Background = new SolidColorBrush(default) };   // the shadow's room takes a press: a click outside
        _root.Children.Add(_shadow);
        _root.Children.Add(_panel);
        _root.PointerPressed += (_, e) =>
        {
            if (!_shown) return;
            var at = e.GetCurrentPoint(_panel).Position;
            if (at.X >= 0 && at.Y >= 0 && at.X < _panel.ActualWidth && at.Y < _panel.ActualHeight) return;
            e.Handled = true;
            _ = _ctx.CallAsync("clipboard.close");                         // a click outside the island
        };
        _root.PreviewKeyDown += OnKey;
    }

    StackPanel Hint(string key, string verb)
    {
        var s = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var k = new TextBlock { Text = key, FontSize = 11, Margin = new Thickness(4, 0, 0, 0), Foreground = _inkBrush };
        AutomationProperties.SetAutomationId(k, "clip.foot." + verb.ToLowerInvariant());
        s.Children.Add(k);
        s.Children.Add(new TextBlock { Text = verb, FontSize = 11, Margin = new Thickness(0, 0, 4, 0), Foreground = _ink2 });
        return s;
    }

    /// The filter box's own brushes (no fill, no border; text in LvBarInk, the placeholder in LvBarInk2), set once here and
    /// repainted in place (<see cref="ListTheme"/>): no Resources key is written after the window has its content.
    void Brushes(TextBox box)
    {
        foreach (var k in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBackgroundDisabled",
                     "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused", "TextControlBorderBrushDisabled",
                     "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused", "TextControlForegroundDisabled",
                     "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused" })
        {
            var b = new SolidColorBrush(default);
            _boxBrushes[k] = b;
            box.Resources[k] = b;
        }
        try { box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0); }
        catch (Exception e) { _ctx.Log.Line("the filter's focus border could not be turned off (" + PlatformWords.Kind(e) + ")"); }
    }

    void ListTheme()
    {
        _ink.Theme(_dark);
        foreach (var (k, b) in _boxBrushes)
            b.Color = k.Contains("Placeholder") ? IslandsInk.Color(_dark, "LvBarInk2", _ctx.Log.Line)
                : k.Contains("Foreground") ? IslandsInk.Color(_dark, "LvBarInk", _ctx.Log.Line)
                : default;
        _q.SelectionHighlightColor = IslandsInk.AccentBrush(_dark, _ctx.Log.Line);
    }

    // ---- the list comes in ----

    /// clipboard.show / changed {list: {items: [...], status...}, arm?, error?}: keep the items; the selection follows the
    /// same item on a redraw in place (<see cref="ClipModel.Reselect"/>), else the top.
    void SetList(JsonElement p, bool keepSel)
    {
        bool has = p.ValueKind == JsonValueKind.Object;
        if (!keepSel) _arm = has && p.TryGetProperty("arm", out var arm) && arm.ValueKind == JsonValueKind.Object ? arm.Clone() : null;
        if (!keepSel) _pinsSaved = has && p.TryGetProperty("pinsSaved", out var ps) && ps.ValueKind == JsonValueKind.True;
        JsonElement? list = has && p.TryGetProperty("list", out var l) && l.ValueKind == JsonValueKind.Object ? l : null;
        Apply(list, Str(p, "error"), Current, keepSel);
    }

    void Apply(JsonElement? list, string? error, string? prevId, bool keepSel)
    {
        _items = new List<ClipItem>();
        _error = error;
        if (list is { } lo && lo.ValueKind == JsonValueKind.Object && lo.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            foreach (var it in items.EnumerateArray()) if (Item(it) is { } c) _items.Add(c);
        var ids = _items.Select(x => x.Id).ToHashSet();                    // a picture goes with its item
        foreach (var gone in _pics.Keys.Where(k => !ids.Contains(k)).ToList()) { _pics.Remove(gone); _picFailed.Remove(gone); }
        _sel = keepSel ? ClipModel.Reselect(prevId, _sel, ClipModel.Filter(_items, _q.Text).Select(x => x.Id).ToList()) : 0;
        Banner(list);
        if (!keepSel) Phase("items");
        Render();
    }

    static ClipItem? Item(JsonElement o)
    {
        if (o.ValueKind != JsonValueKind.Object) return null;
        string S(string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        int I(string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 0;
        bool B(string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
        double ts = o.TryGetProperty("ts", out var t) && t.ValueKind == JsonValueKind.Number && t.TryGetDouble(out double d) ? d : 0;
        var files = new List<ClipFile>();
        if (o.TryGetProperty("files", out var fs) && fs.ValueKind == JsonValueKind.Array)
            foreach (var f in fs.EnumerateArray())
                if (f.ValueKind == JsonValueKind.Object && f.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                    files.Add(new ClipFile(n.GetString() ?? "", f.TryGetProperty("path", out var pa) && pa.ValueKind == JsonValueKind.String ? pa.GetString() : null,
                        f.TryGetProperty("dir", out var di) && di.ValueKind == JsonValueKind.True));
        string id = S("id");
        if (id.Length == 0) return null;
        string kind = S("kind");
        return new ClipItem
        {
            Id = id, Kind = kind.Length > 0 ? kind : "text", Text = o.TryGetProperty("text", out var tx) && tx.ValueKind == JsonValueKind.String ? tx.GetString() : null,
            Chars = I("chars"), Lines = I("lines"), Rich = B("rich"), Pinned = B("pinned"), W = I("w"), H = I("h"), FileCount = I("fileCount"), Files = files, Ts = ts, Thumb = S("thumb") is { Length: > 0 } th ? th : null,
        };
    }

    void ClearFilter()
    {
        _armed = _composing = false;
        if (_q.Text.Length == 0) return;
        _q.Text = "";                                                      // TextChanged renders
    }

    void FocusFilter() => _q.Focus(FocusState.Programmatic);

    /// The rows in the history's order (newest first, as the sidecar keeps it), filtered by the box; or the empty state.
    void Render()
    {
        if (_q.Text != _query) _sel = 0;                                   // drawn for a filter the box has not told of yet (a pin's answer came first): its first match all the same
        string query = _query = _q.Text;
        _visible = ClipModel.Filter(_items, query);
        int n = _items.Count, pins = _items.Count(x => x.Pinned);
        _count.Text = ClipWords.Count(n, pins);
        _clearAll.On = n > pins;
        Tip(_clearAll, n > pins ? ClipWords.ClearTip : ClipWords.ClearNone);
        Armed();
        RestOff();
        _list.Children.Clear(); _rows.Clear();
        if (_opening) Phase("old rows out");
        _drawnAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        More(_opening ? ClipModel.RowsToFill(_visible, ClipModel.PanelH - HeadDip - FilterDip - FootDip) : _visible.Count);
        bool none = _visible.Count == 0;
        _scroll.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
        _empty.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
        if (none)
        {
            (_emptyT.Text, _emptyX.Text) = ClipWords.Empty(query, n == 0 ? _error : null, _pinsSaved);
        }
        _sel = none ? 0 : Math.Max(0, Math.Min(_sel, _visible.Count - 1));
        Mark(scroll: true);
    }

    // ---- the rows below the edge. An open draws what the panel can show, comes up, and draws the rest after its first
    // frame, a few at a time and after any waiting input. Whatever needs a row that is not there yet draws them all first.

    string _query = "";                                                    // the filter the rows were drawn for: the box tells of a change late, and an open has drawn it by then
    double _drawnAt;                                                       // "4 min ago" is told from here, on every row of one drawing
    bool _restQueued;                                                      // waiting for the first frame
    int _restSeq;                                                          // a newer drawing, or a close, ends the older one's rest

    /// The next rows of the drawing, up to <paramref name="upTo"/> of them all, or until <paramref name="ms"/> is used up.
    void More(int upTo, double ms = double.PositiveInfinity)
    {
        var t = System.Diagnostics.Stopwatch.StartNew();
        while (_rows.Count < upTo && _rows.Count < _visible.Count && t.Elapsed.TotalMilliseconds < ms)
        {
            int i = _rows.Count;
            var row = Row(_visible[i], i, _drawnAt);
            _rows.Add(row);
            _list.Children.Add(row);
            if (_visible[i].Pinned) Paint(row, i);
        }
    }

    void RestOff()
    {
        ++_restSeq;
        if (!_restQueued) return;
        _restQueued = false;
        CompositionTarget.Rendering -= FirstFrame;
    }

    void RestSoon()
    {
        if (_rows.Count >= _visible.Count || _restQueued || _holdRest) return;
        _restQueued = true;
        CompositionTarget.Rendering += FirstFrame;
    }

    void FirstFrame(object? sender, object e)
    {
        RestOff();
        RestSlice(_restSeq, _visible.Count - _rows.Count, 0);
    }

    /// Low: input, layout and the drawing of a frame all go before the next few rows.
    void RestSlice(int seq, int rows, double used)
    {
        _ctx.Dispatcher.PostUi("the clipboard's last rows", Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (seq != _restSeq) return;
            var t = System.Diagnostics.Stopwatch.StartNew();
            More(_visible.Count, SliceMs);
            used += t.Elapsed.TotalMilliseconds;
            if (_rows.Count < _visible.Count) RestSlice(seq, rows, used);
            else _ctx.Log.Line(FormattableString.Invariant($"{rows} more rows after the first frame in {used:0.0} ms, all there at {_openWatch.ElapsedMilliseconds} ms"));
        });
    }

    /// All of them now, because <paramref name="why"/> cannot wait. True when some were missing.
    bool RestNow(string why)
    {
        RestOff();
        int rows = _visible.Count - _rows.Count;
        if (rows <= 0) return false;
        More(_visible.Count);
        _ctx.Log.Line($"{rows} more rows at once for {why}");
        return true;
    }

    /// The filter's own state: the line under it (accent with the keyboard, 2 px and the glass in accent while "/" armed it) and the pin key's name.
    void Armed()
    {
        _qLine.Height = _armed ? 2 : 1;
        if (_armed) _qLine.Opacity = 1;
        _glass.Foreground = _armed ? _accent : _ink2;
        _footPin.Text = ClipWords.Foot(_q.Text, _armed).First(f => f.Verb == "Pin").Key;
    }

    /// The tooltip, and the same words for a screen reader.
    static void Tip(DependencyObject o, string words) { ToolTipService.SetToolTip(o, words); AutomationProperties.SetHelpText(o, words); }

    /// One row: the preview (3 lines at most), the files' names or the picture, then the quiet line (what and when); at its
    /// end the pin and the X. A click pastes; a MOVE of the pointer chooses (a resting pointer never takes it from the keys).
    ClipRow Row(ClipItem it, int i, double now)
    {
        var tick = new Border { Width = 3, Height = 16, CornerRadius = new CornerRadius(1.5), Background = _accent, Opacity = 0, Margin = new Thickness(-12, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        var acts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Top };
        var row = new ClipRow
        {
            Padding = new Thickness(12, 8, 8, 8), ColumnSpacing = 8, CornerRadius = new CornerRadius(RowRadius), Background = _clear, IsDoubleTapEnabled = false,
            Parts = new ClipRowParts { Tick = tick, Acts = acts }, Select = () => Choose(i), Paste = () => { Choose(i); PasteAt(i); },
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });   // two 28 px buttons: the text never moves when they come
        string meta = ClipModel.Meta(it, now);
        AutomationProperties.SetAutomationId(row, "clip.row." + i);
        AutomationProperties.SetName(row, RowName(it));
        AutomationProperties.SetHelpText(row, it.Pinned ? "Pinned, " + meta : meta);
        var body = new StackPanel { Spacing = 4 };
        if (it.Kind == "image") body.Children.Add(Picture(it, i));
        else if (it.Kind == "files") Files(body, it);
        else
        {
            var p = ClipModel.PreviewLines(it.Text);
            body.Children.Add(new TextBlock
            {
                Text = p.Blank ? ClipWords.Blank : string.Join("\n", p.Lines), FontSize = 13, LineHeight = 19, MaxLines = 3, TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis, Foreground = p.Blank ? _ink2 : _inkBrush,
            });
        }
        var quiet = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        if (it.Pinned) quiet.Children.Add(Glyph("\uE840", 12, _accent));
        quiet.Children.Add(new TextBlock { Text = meta, FontSize = 11, Foreground = _ink2 });
        body.Children.Add(quiet);
        Grid.SetColumn(acts, 1); Grid.SetColumnSpan(tick, 2);
        row.Children.Add(body); row.Children.Add(acts); row.Children.Add(tick);
        row.PointerEntered += (_, _) => { row.Hover = true; Paint(row, i); };
        row.PointerExited += (_, _) => { row.Hover = false; Paint(row, i); };
        row.PointerMoved += (_, _) =>
        {
            Mantle.App.Surfaces.Bar.Frame.FrameNative.GetCursorPos(out var at);
            if ((at.X, at.Y) == _pointer) return;                          // the list moved under it, not the pointer
            _pointer = (at.X, at.Y);
            if (i != _sel) Choose(i, scroll: false);
        };
        row.Tapped += (_, e) => { e.Handled = true; row.Paste(); };
        return row;
    }

    static TextBlock Glyph(string glyph, double size, Brush ink)
    {
        var g = new TextBlock { Text = glyph, FontFamily = new FontFamily(Icons), FontSize = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = ink };
        AutomationProperties.SetAccessibilityView(g, AccessibilityView.Raw);
        return g;
    }

    /// The first files' names, each with its kind's glyph and its whole path as the tip; "+ N more" for the rest.
    void Files(StackPanel body, ClipItem it)
    {
        foreach (var f in it.Files.Take(ClipWords.FilesShown))
        {
            var line = new Grid { ColumnSpacing = 8 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var name = new TextBlock { Text = f.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = _inkBrush };
            Grid.SetColumn(name, 1);
            line.Children.Add(Glyph(ClipWords.LooksLikeFolder(f) ? "\uE8B7" : "\uE8A5", 14, _ink2));
            line.Children.Add(name);
            if (!string.IsNullOrEmpty(f.Path)) { Tip(line, f.Path); AutomationProperties.SetHelpText(name, f.Path); }
            body.Children.Add(line);
        }
        if (ClipWords.MoreFiles(it) is { } more) body.Children.Add(new TextBlock { Text = more, FontSize = 12, Margin = new Thickness(22, 0, 0, 0), Foreground = _ink2 });
    }

    /// The picture's preview (128 x 72, whole picture inside it); one that cannot be drawn says so in its place.
    Border Picture(ClipItem it, int i)
    {
        var box = new Border { Width = 128, Height = 72, CornerRadius = new CornerRadius(4), Background = _fill1, BorderBrush = _hair, BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left };
        if (_pics.TryGetValue(it.Id, out var have) && have != null)
        {
            var img = new Image { Source = have, Stretch = Stretch.Uniform };
            AutomationProperties.SetAutomationId(img, "clip.pic." + i);
            AutomationProperties.SetName(img, RowName(it));
            box.Child = img;
        }
        else if (_picFailed.Contains(it.Id))
        {
            var why = new TextBlock { Text = ClipWords.NoThumb, FontSize = 11, Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = _ink2 };
            AutomationProperties.SetAutomationId(why, "clip.pic." + i);
            box.Child = why;
        }
        else if (!_pics.ContainsKey(it.Id)) Draw(it);
        return box;
    }

    /// The preview's bytes into a bitmap, once per item; its row is redrawn when it is in, or has failed.
    async void Draw(ClipItem it)
    {
        _pics[it.Id] = null;
        await System.Threading.Tasks.Task.Yield();                         // the row that asked is not in the list yet, and a bad picture can fail at once
        BitmapImage? img = null;
        string why = "it carries no preview";
        if (ClipWords.Thumb(it.Thumb) is { } bytes)
            try
            {
                using var ms = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
                using (var w = new global::Windows.Storage.Streams.DataWriter(ms.GetOutputStreamAt(0))) { w.WriteBytes(bytes); await w.StoreAsync(); await w.FlushAsync(); w.DetachStream(); }
                ms.Seek(0);
                var b = Mantle.App.Shell.Diagnostics.MemoryMeter.Own("clipboard", new BitmapImage());
                await b.SetSourceAsync(ms);
                img = b;
            }
            catch (Exception e) { why = PlatformWords.Why(e); }
        if (!_pics.ContainsKey(it.Id)) return;                             // the item went meanwhile
        _pics[it.Id] = img;
        if (img == null) { _picFailed.Add(it.Id); _ctx.Log.Line("a picture's preview could not be drawn: " + why); }
        for (int k = 0; k < _visible.Count && k < _rows.Count; k++)
            if (_visible[k].Id == it.Id && _rows[k].Children[0] is StackPanel body && body.Children.Count > 0) body.Children[0] = Picture(it, k);
    }

    /// The row's UIA name: the first preview line (text), the first file's name, or what the picture is.
    static string RowName(ClipItem it)
    {
        if (it.Kind == "image") return it.W > 0 && it.H > 0 ? ClipWords.Picture(it) : "Picture";
        if (it.Kind == "files")
        {
            int n = it.FileCount > 0 ? it.FileCount : it.Files.Count;
            string first = it.Files.Count > 0 ? it.Files[0].Name : "Files";
            return n > 1 ? first + " and " + (n - 1) + " more" : first;
        }
        var p = ClipModel.PreviewLines(it.Text);
        return p.Blank || p.Lines.Count == 0 ? ClipWords.Blank : p.Lines[0].Trim();
    }

    /// The chosen row: fill-2, the accent tick, its two buttons; a reader is told which.
    void Mark(bool scroll)
    {
        for (int k = 0; k < _rows.Count; k++)
        {
            bool on = k == _sel, was = _rows[k].Selected;
            _rows[k].Selected = on;
            AutomationProperties.SetItemStatus(_rows[k], on ? "selected" : "");
            Paint(_rows[k], k);
            if (on && !was && _shown && AutomationPeer.ListenerExists(AutomationEvents.SelectionItemPatternOnElementSelected))
                FrameworkElementAutomationPeer.CreatePeerForElement(_rows[k])?.RaiseAutomationEvent(AutomationEvents.SelectionItemPatternOnElementSelected);
        }
        if (!scroll || _sel < 0 || _sel >= _rows.Count) return;
        if (_sel > 0 && _rows[_sel].ActualHeight == 0) _list.UpdateLayout();   // a row made this moment has no place yet, and the list would not scroll to it
        _rows[_sel].StartBringIntoView();
    }

    void Choose(int i, bool scroll = true)
    {
        if (i >= _rows.Count && i < _visible.Count) RestNow("a key");
        if (i < 0 || i >= _rows.Count) return;
        _sel = i;
        Mark(scroll);
    }

    /// The buttons show on the chosen row, under the pointer and on a pinned row (its X only on the first two). They are made
    /// the first time they show: most rows of an open never need them.
    void Paint(ClipRow row, int i)
    {
        if (i >= _visible.Count) return;
        var it = _visible[i];
        bool near = row.Selected || row.Hover;
        row.Background = row.Selected ? _fill2 : row.Hover ? _fill1 : _clear;
        row.Parts.Tick.Opacity = row.Selected ? 1 : 0;
        if ((near || it.Pinned) && row.Parts.Pin == null)
        {
            row.Parts.Pin = new ClipButton("clip.pin." + i, it.Pinned ? "Unpin" : "Pin", Glyph(it.Pinned ? "\uE840" : "\uE718", 14, it.Pinned ? _accent : _ink2), () => PinAt(i), _clear, _strong, _press) { Width = 28, Height = 28, Pressed = it.Pinned };
            Tip(row.Parts.Pin, it.Pinned ? ClipWords.UnpinTip : ClipWords.PinTip(_pinsSaved));
            row.Parts.Acts.Children.Insert(0, row.Parts.Pin);
        }
        if (near && row.Parts.Delete == null)
        {
            row.Parts.Delete = new ClipButton("clip.del." + i, "Delete", Glyph("\uE711", 12, _ink2), () => DeleteAt(i), _clear, _strong, _press) { Width = 28, Height = 28 };
            Tip(row.Parts.Delete, ClipWords.DeleteTip);
            row.Parts.Acts.Children.Add(row.Parts.Delete);
        }
        if (row.Parts.Pin != null) row.Parts.Pin.Visibility = near || it.Pinned ? Visibility.Visible : Visibility.Collapsed;
        if (row.Parts.Delete != null) row.Parts.Delete.Visibility = near ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- keys (ClipModel.KeyAction), read before the filter box; an input method's own keys are left to it ----

    static bool Held(VirtualKey k) =>
        (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k) & global::Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;

    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (_composing) return;
        string? name = e.Key switch
        {
            VirtualKey.Escape => "Escape", VirtualKey.Down => "ArrowDown", VirtualKey.Up => "ArrowUp", VirtualKey.PageDown => "PageDown",
            VirtualKey.PageUp => "PageUp", VirtualKey.Home => "Home", VirtualKey.End => "End", VirtualKey.Enter => "Enter",
            VirtualKey.Delete => "Delete", VirtualKey.P => "p", VirtualKey.Space => " ", _ => null,
        };
        if (name == null) return;
        if (name is "Enter" or " " && ReferenceEquals(FocusManager.GetFocusedElement(_root.XamlRoot), _clearAll)) { e.Handled = true; _clearAll.Run(); return; }
        string? a = ClipModel.KeyAction(new ClipKey(name, Held(VirtualKey.Control), Held(VirtualKey.Menu), Held(VirtualKey.LeftWindows) || Held(VirtualKey.RightWindows)),
            new ClipKeyState(_q.Text, _armed, _q.SelectionStart, _q.SelectionStart + _q.SelectionLength));
        if (a == null) return;
        e.Handled = true;
        if (a == "close") { _ = _ctx.CallAsync("clipboard.close"); return; }
        if (!_noKeyboard) NoticeOff();                                     // any key for the list puts the notice away
        if (_q.Text != _query) Render();                                   // the box tells of a change late: a key acts on the rows for what is typed, never on the ones before it
        if (_visible.Count == 0) return;
        switch (a)
        {
            case "paste": if (!e.KeyStatus.WasKeyDown) PasteAt(_sel); return;   // a held key is one press
            case "pin": if (!e.KeyStatus.WasKeyDown) PinAt(_sel); return;
            case "delete": DeleteAt(_sel); return;
        }
        Choose(ClipModel.MoveSel(_sel, a, _visible.Count));
    }
}
