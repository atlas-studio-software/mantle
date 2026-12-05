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
using Windows.System;

namespace Mantle.App.Surfaces.Clipboard;

/// <summary>
/// The island's content (clipboard.css): the head (40, "Clipboard" 14/600 and the count), the filter (40, no fill and no
/// ring, a hair under it that turns accent while it has the keyboard), the list (padding 8, rows 8 8 8 12, radius 6, 4 apart,
/// no fill at rest, fill-1 under the pointer, fill-2 and a 3 px accent tick on the keyboard's row), the empty state (a 40
/// tile with a 20 glyph, a 14/600 title, one 12 line, padding 32/16) and the foot (40, a hair on top, the keys that work).
/// Every ink and fill is an LvBar* token through <see cref="OwnedInk"/> (repainted in place on a theme change).
/// UIA: clip.head, clip.q, clip.row.&lt;n&gt; (Name = the item's first preview line), clip.empty.t, clip.empty.x.
/// </summary>
internal sealed partial class ClipboardSurface
{
    const string Icons = "Segoe Fluent Icons, Segoe MDL2 Assets";
    const double RowRadius = 6, HeadDip = 40, FootDip = 40;

    Grid _root = null!;
    Border _panel = null!, _qLine = null!;
    LauncherGrid _panelGrid = null!;
    TextBlock _count = null!, _emptyT = null!, _emptyX = null!;
    TextBox _q = null!;
    ScrollViewer _scroll = null!;
    LauncherStack _list = null!;
    StackPanel _empty = null!;
    OwnedInk _ink = null!;
    SolidColorBrush _clear = null!, _fill1 = null!, _fill2 = null!, _inkBrush = null!, _ink2 = null!, _accent = null!;
    readonly Dictionary<string, SolidColorBrush> _boxBrushes = new();

    List<ClipItem> _items = new();
    IReadOnlyList<ClipItem> _visible = Array.Empty<ClipItem>();
    readonly List<LauncherGrid> _rows = new();
    string? _error;
    int _sel;

    void Build()
    {
        _boxBrushes.Clear(); _rows.Clear();
        _ink = new OwnedInk(_dark, _ctx.Log.Line);   // every kept brush is made here, before the window has its content
        _clear = new SolidColorBrush(default);
        _fill1 = _ink.Of("LvBarFillHover"); _fill2 = _ink.Of("LvBarFillOn");
        _inkBrush = _ink.Of("LvBarInk"); _ink2 = _ink.Of("LvBarInk2"); _accent = _ink.Of(OwnedInk.AccentKey);

        // ---- the head: "Clipboard" and the count
        var title = new TextBlock { Text = "Clipboard", FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Foreground = _inkBrush };
        AutomationProperties.SetAutomationId(title, "clip.head");
        _count = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = _ink2 };
        AutomationProperties.SetAutomationId(_count, "clip.count");
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Height = HeadDip, Padding = new Thickness(16, 0, 8, 0) };
        head.Children.Add(title); head.Children.Add(_count);

        // ---- the filter: a search glyph and the box; a hair under it, the accent line over the hair while focused
        var glass = new TextBlock { Text = "", FontFamily = new FontFamily(Icons), FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Foreground = _ink2 };
        _q = new TextBox
        {
            FontSize = 13, MinHeight = 0, BorderThickness = new Thickness(0), Padding = new Thickness(0, 10, 0, 0), PlaceholderText = "Type to filter",
            IsSpellCheckEnabled = false, IsTextPredictionEnabled = false, VerticalAlignment = VerticalAlignment.Stretch,
        };
        AutomationProperties.SetName(_q, "Filter the clipboard history");
        AutomationProperties.SetAutomationId(_q, "clip.q");
        Brushes(_q);
        _q.TextChanged += (_, _) => { _sel = 0; Render(); };
        _q.GotFocus += (_, _) => _qLine.Opacity = 1;
        _q.LostFocus += (_, _) => _qLine.Opacity = 0;
        var filter = new Grid { Height = 40, Padding = new Thickness(16, 0, 16, 0), ColumnSpacing = 12 };
        filter.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filter.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_q, 1);
        var hair = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(-16, 0, -16, 0), Background = _ink.Of("LvBarHair") };
        _qLine = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Background = _accent, Opacity = 0, IsHitTestVisible = false };
        Grid.SetColumnSpan(hair, 2); Grid.SetColumnSpan(_qLine, 2);
        filter.Children.Add(glass); filter.Children.Add(_q); filter.Children.Add(hair); filter.Children.Add(_qLine);

        // ---- the list (its padding 8 lives on the scroller's content, so the scrollbar keeps to the island's edge)
        _list = new LauncherStack(AutomationControlType.List) { Spacing = 4, Padding = new Thickness(8) };
        AutomationProperties.SetName(_list, "Clipboard items");
        AutomationProperties.SetAutomationId(_list, "clip.list");
        _scroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, IsTabStop = false };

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

        // ---- the foot: a hair on top, the keys that work in slice 1 (choose, close), Esc at the far end
        var foot = new Grid { Height = FootDip, Padding = new Thickness(16, 0, 8, 0) };
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var choose = Hint("↑↓", "Choose"); var close = Hint("Esc", "Close");
        close.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(close, 1);
        var footHair = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-16, 0, -8, 0), Background = _ink.Of("LvBarHair") };
        Grid.SetColumnSpan(footHair, 2);
        foot.Children.Add(footHair); foot.Children.Add(choose); foot.Children.Add(close);

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(filter, 1); Grid.SetRow(_scroll, 2); Grid.SetRow(_empty, 2); Grid.SetRow(foot, 3);
        body.Children.Add(head); body.Children.Add(filter); body.Children.Add(_scroll); body.Children.Add(_empty); body.Children.Add(foot);

        // ---- the island: the Levitate layers, then the content
        var r = new CornerRadius(Radius);
        _lev = new LevitatePanel("clipboard", r);
        _panelGrid = new LauncherGrid(AutomationControlType.Pane) { CornerRadius = r, Background = new SolidColorBrush(default) };
        foreach (var l in _lev.Layers) _panelGrid.Children.Add(l);
        _panelGrid.Children.Add(body);
        _panelGrid.PointerEntered += (_, _) => _lev?.Hover(true);
        _panelGrid.PointerExited += (_, _) => _lev?.Hover(false);
        AutomationProperties.SetAutomationId(_panelGrid, "clip.panel");
        AutomationProperties.SetName(_panelGrid, "Clipboard");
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
        s.Children.Add(new TextBlock { Text = key, FontSize = 11, Margin = new Thickness(4, 0, 4, 0), Foreground = _ink2 });
        s.Children.Add(new TextBlock { Text = verb, FontSize = 11, Foreground = _ink2 });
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
        catch (Exception e) { _ctx.Log.Line("the filter's focus border could not be turned off (" + e.Message + ")"); }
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

    /// clipboard.show / changed / warm {list: {items: [...]}, error?}: keep the items; the selection follows the same item on
    /// a redraw in place (<see cref="ClipModel.Reselect"/>), else the top.
    void SetList(JsonElement p, bool keepSel)
    {
        string? prevId = keepSel && _sel >= 0 && _sel < _visible.Count ? _visible[_sel].Id : null;
        _items = new List<ClipItem>();
        _error = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("error", out var er) && er.ValueKind == JsonValueKind.String ? er.GetString() : null;
        if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty("list", out var list) && list.ValueKind == JsonValueKind.Object
            && list.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            foreach (var it in items.EnumerateArray()) if (Item(it) is { } c) _items.Add(c);
        if (keepSel)
        {
            var shown = ClipModel.Filter(_items, _q.Text);
            _sel = ClipModel.Reselect(prevId, _sel, shown.Select(x => x.Id).ToList());
        }
        else _sel = 0;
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
            Chars = I("chars"), Lines = I("lines"), Rich = B("rich"), Pinned = B("pinned"), W = I("w"), H = I("h"), FileCount = I("fileCount"), Files = files, Ts = ts,
        };
    }

    void ClearFilter()
    {
        if (_q.Text.Length == 0) return;
        _q.Text = "";                                                      // TextChanged renders
    }

    void FocusFilter() => _q.Focus(FocusState.Programmatic);

    /// The rows in the history's order (newest first, as the sidecar keeps it), filtered by the box; or the empty state.
    void Render()
    {
        string query = _q.Text;
        _visible = ClipModel.Filter(_items, query);
        int n = _items.Count, pins = _items.Count(x => x.Pinned);
        _count.Text = n == 0 ? "" : n + (n == 1 ? " item" : " items") + (pins > 0 ? ", " + pins + " pinned" : "");
        _list.Children.Clear(); _rows.Clear();
        double now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        for (int i = 0; i < _visible.Count; i++)
        {
            var row = Row(_visible[i], i, now);
            _rows.Add(row);
            _list.Children.Add(row);
        }
        bool none = _visible.Count == 0;
        _scroll.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
        _empty.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
        if (none)
        {
            bool q = query.Trim().Length > 0;
            _emptyT.Text = _error != null && n == 0 ? "The history could not be read" : q ? "Nothing matches “" + query + "”" : "Nothing copied yet";
            _emptyX.Text = _error != null && n == 0 ? _error : q ? "Backspace edits the filter." : "Copy text, a picture or files and it shows up here.";
        }
        _sel = none ? 0 : Math.Max(0, Math.Min(_sel, _visible.Count - 1));
        Mark(scroll: true);
    }

    /// One row: the preview (3 lines at most) or the files' names or a picture tile, then the quiet line (what and when).
    LauncherGrid Row(ClipItem it, int i, double now)
    {
        var row = new LauncherGrid(AutomationControlType.ListItem) { Padding = new Thickness(12, 8, 8, 8), CornerRadius = new CornerRadius(RowRadius), Background = _clear };
        AutomationProperties.SetAutomationId(row, "clip.row." + i);
        AutomationProperties.SetName(row, RowName(it));
        var tick = new Border { Width = 3, Height = 16, CornerRadius = new CornerRadius(1.5), Background = _accent, Opacity = 0, Margin = new Thickness(-12, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        var body = new StackPanel { Spacing = 4 };
        if (it.Kind == "image")
            body.Children.Add(new Border { Width = 128, Height = 72, CornerRadius = new CornerRadius(4), Background = _fill2, HorizontalAlignment = HorizontalAlignment.Left });   // no thumbnail in slice 1
        else if (it.Kind == "files")
            foreach (var f in it.Files.Take(3))
                body.Children.Add(new TextBlock { Text = f.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = _inkBrush });
        else
            body.Children.Add(new TextBlock
            {
                Text = string.Join("\n", ClipModel.PreviewLines(it.Text).Lines), FontSize = 13, LineHeight = 19, MaxLines = 3, TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis, Foreground = _inkBrush,
            });
        body.Children.Add(new TextBlock { Text = (it.Pinned ? "Pinned · " : "") + ClipModel.Meta(it, now), FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = _ink2 });
        row.Children.Add(body);
        row.Children.Add(tick);
        row.PointerEntered += (_, _) => { if (_rows.IndexOf(row) != _sel) row.Background = _fill1; };
        row.PointerExited += (_, _) => { if (_rows.IndexOf(row) != _sel) row.Background = _clear; };
        row.Tapped += (_, _) => { int k = _rows.IndexOf(row); if (k >= 0) { _sel = k; Mark(scroll: false); } };   // paste is slice 2
        return row;
    }

    /// The row's UIA name: the first preview line (text), the first file's name, or what the picture is.
    static string RowName(ClipItem it)
    {
        if (it.Kind == "image") return it.W > 0 && it.H > 0 ? "Picture, " + it.W + " by " + it.H : "Picture";
        if (it.Kind == "files")
        {
            int n = it.FileCount > 0 ? it.FileCount : it.Files.Count;
            string first = it.Files.Count > 0 ? it.Files[0].Name : "Files";
            return n > 1 ? first + " and " + (n - 1) + " more" : first;
        }
        var p = ClipModel.PreviewLines(it.Text);
        return p.Blank || p.Lines.Count == 0 ? "Blank text" : p.Lines[0].Trim();
    }

    /// The keyboard's row: fill-2 and the accent tick; the others clear.
    void Mark(bool scroll)
    {
        for (int k = 0; k < _rows.Count; k++)
        {
            bool on = k == _sel;
            _rows[k].Background = on ? _fill2 : _clear;
            if (_rows[k].Children.Count > 1) _rows[k].Children[1].Opacity = on ? 1 : 0;
            if (on) AutomationProperties.SetItemStatus(_rows[k], "selected");
            else AutomationProperties.SetItemStatus(_rows[k], "");
        }
        if (scroll && _sel >= 0 && _sel < _rows.Count) _rows[_sel].StartBringIntoView();
    }

    // ---- keys (ClipModel.KeyAction): Esc closes through the feature; the arrows, Page Up/Down, Home and End choose ----

    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        string? name = e.Key switch
        {
            VirtualKey.Escape => "Escape", VirtualKey.Down => "ArrowDown", VirtualKey.Up => "ArrowUp", VirtualKey.PageDown => "PageDown",
            VirtualKey.PageUp => "PageUp", VirtualKey.Home => "Home", VirtualKey.End => "End", _ => null,
        };
        if (name == null) return;
        string? a = ClipModel.KeyAction(new ClipKey(name), new ClipKeyState(_q.Text, false));
        if (a == null) return;
        e.Handled = true;
        if (a == "close") { _ = _ctx.CallAsync("clipboard.close"); return; }
        if (_visible.Count == 0) return;
        _sel = ClipModel.MoveSel(_sel, a, _visible.Count);
        Mark(scroll: true);
    }
}
