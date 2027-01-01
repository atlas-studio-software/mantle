using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Surfaces.Bar.Notifications;
using Mantle.Core.Features.QuickSettings;
using Mantle.Core.Platform;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace Mantle.App.Surfaces.Bar.QuickSettings;

/// <summary>
/// "Power use" in quick settings, everything between the view's header and its footer: the tabs Now, Today and Last 24 h,
/// the scrolling part and the caption. Words and numbers are <see cref="PowerUseView"/>'s; this class only draws them. Every
/// part is made once and then only filled, so an answer never moves the scroll or the keyboard. Now is read again
/// <see cref="PowerUseView.PollMs"/> after each answer, only while it is on screen and the panel is awake; the other tabs are
/// read once for each opening. A failed read says so, with the reason and "Try again". An app's path is for its icon alone: it
/// stands in no text, no name and no log line.
/// Ids: qs.power.tabs, .tab.now|today|24h, .big|line|sub|chip|shareof, .list, .item.&lt;n&gt;, .chart, .key|totals|totals.why|
/// perapp|caption, .note.&lt;n&gt;, .state, .again, .clear, .clear.ask|keep|yes|said. Log: <c>qs: power use: ...</c>.
/// </summary>
internal sealed class PowerUsePane
{
    const double ChartHigh = 72, BarGap = 2, BarWidest = 24;
    const int IconTries = 3;

    /// One line of the list: made once, filled with whatever row stands at its place.
    sealed class Line
    {
        public required PowerUsePart Root;
        public required Border Rule, NoIcon;
        public required Image Icon;
        public required TextBlock Name, Pct, Amount, Why;
        public required Grid Share;
        public required ColumnDefinition Full, Rest;
        public string? Path;
        public bool IsApp;
    }

    readonly Func<string, Brush> _b;
    readonly FontFamily _font;
    readonly Func<string, JsonObject?, Task<JsonObject?>> _call;
    readonly Action<string> _log;
    readonly DispatcherQueueTimer _wait;

    // what wears which token, so Theme() can put it on again
    readonly Dictionary<TextBlock, string> _inks = [];
    readonly List<(Border El, string Key)> _fills = [];
    readonly List<(Button B, string Key)> _faces = [];

    public readonly Grid Root = new();
    readonly List<(Button B, TextBlock T)> _tabs = [];
    readonly ScrollViewer _scroll;
    readonly StackPanel _now = new() { Spacing = 2 }, _hist = new() { Spacing = 6 }, _lines = new() { Spacing = 8, Margin = new Thickness(0, 6, 0, 0) },
        _notes = new() { Spacing = 2, Margin = new Thickness(0, 8, 0, 0) };
    readonly PowerUsePart _state = new(AutomationControlType.Group), _chart = new(AutomationControlType.Image), _key = new(AutomationControlType.Group),
        _ask = new(AutomationControlType.Group);
    readonly TextBlock _stateTitle, _stateWhy, _againText, _big, _line, _sub, _chip, _shareOf, _totals, _totalsWhy, _perApp, _caption, _said, _yesText;
    readonly Button _again, _clear, _keep, _yes;
    readonly Canvas _bars = new() { Height = ChartHigh }, _hours = new() { Height = 16, Margin = new Thickness(0, 3, 0, 0) };
    readonly StackPanel _keyTotal, _keyPart;
    readonly List<(Grid Col, TextBlock? Hour, bool Sixth)> _cols = [];
    readonly List<Line> _rows = [];
    readonly List<TextBlock> _noteLines = [];

    /// The pictures by path, for the pane's life; null: that app has none. Tries: how often a path was asked for in vain.
    readonly Dictionary<string, ImageSource?> _pics = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, int> _tries = new(StringComparer.OrdinalIgnoreCase);
    bool _asking;

    int _tab, _gen, _visit;
    bool _open, _awake = true, _clearing;
    PowerNowTab? _nowView;
    PowerHistoryTab? _histView;
    PowerUseKind? _told;

    public PowerUsePane(Func<string, Brush> brush, FontFamily font, Func<string, JsonObject?, Task<JsonObject?>> call, Action<string> log, DispatcherQueue ui)
    {
        _b = brush; _font = font; _call = call; _log = log;
        _wait = ui.CreateTimer();
        _wait.Interval = TimeSpan.FromMilliseconds(PowerUseView.PollMs);
        _wait.IsRepeating = false;
        _wait.Tick += (_, _) => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; if (Range == null) Read(); };

        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.Children.Add(MakeTabs());

        // the state of a tab with no numbers: reading, off, nothing recorded, or a failed read with its "Try again"
        _stateTitle = Text("", 13, "LgInk"); _stateWhy = Text("", 12, "LgInk3");
        (_again, _againText) = MakeButton("qs.power.again", "Try again", "LgInk", "LgTile");
        _again.Margin = new Thickness(0, 6, 0, 0);
        _again.Click += (_, _) => { _againText.Text = PowerUseView.Reading; Read(); };
        Raw(_stateTitle, _stateWhy);
        var state = new StackPanel { Spacing = 2, Children = { _stateTitle, _stateWhy, _again } };
        _state.Children.Add(state);
        Id(_state, "qs.power.state");

        _big = Text("", 24, "LgInk", "qs.power.big"); _big.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        _line = Text("", 13, "LgInk", "qs.power.line");
        _sub = Text("", 12, "LgInk3", "qs.power.sub");
        _chip = Text("", 12, "LgInk2", "qs.power.chip"); _chip.Margin = new Thickness(0, 4, 0, 0);
        foreach (var t in new[] { _big, _line, _sub, _chip }) _now.Children.Add(t);

        _chart.Children.Add(new StackPanel { Children = { _bars, _hours } });
        _chart.SizeChanged += (_, _) => PlaceBars();
        Id(_chart, "qs.power.chart");
        var keys = new Desktop.ChipWrap { Gap = 10 };
        keys.Children.Add(KeyOf(PowerUseView.KeyChip, 1));
        keys.Children.Add(_keyTotal = KeyOf(PowerUseView.KeyTotal, .35));
        keys.Children.Add(_keyPart = KeyOf(PowerUseView.KeyPart, .45));
        _key.Children.Add(keys);
        Id(_key, "qs.power.key");
        _totals = Text("", 13, "LgInk", "qs.power.totals");
        _totalsWhy = Text("", 12, "LgInk3", "qs.power.totals.why");
        foreach (var e in new FrameworkElement[] { _chart, _key, _totals, _totalsWhy }) _hist.Children.Add(e);

        _shareOf = Text("", 12, "LgInk3", "qs.power.shareof"); _shareOf.Margin = new Thickness(0, 10, 0, 0);
        _perApp = Text("", 12, "LgInk3", "qs.power.perapp"); _perApp.Margin = new Thickness(0, 6, 0, 0);

        (_clear, _) = MakeButton("qs.power.clear", PowerUseView.Clear, "LgInk2", null);
        _clear.Margin = new Thickness(-7, 8, 0, 0);
        ToolTipService.SetToolTip(_clear, PowerUseView.ClearTip);
        _clear.Click += (_, _) => Ask();
        _said = Text("", 12, "LgInk2", "qs.power.clear.said"); _said.Margin = new Thickness(0, 8, 0, 0);
        var askTitle = Text(PowerUseView.ClearAsk, 13, "LgInk"); var askWhy = Text(PowerUseView.ClearAskWhy, 12, "LgInk3");
        (_keep, _) = MakeButton("qs.power.clear.keep", PowerUseView.ClearKeep, "LgInk", "LgTile");
        (_yes, _yesText) = MakeButton("qs.power.clear.yes", PowerUseView.ClearYes, "LgWarn", "LgTile");
        _keep.Click += (_, _) => { if (!_clearing) Escape(); };
        _yes.Click += (_, _) => { if (!_clearing) _ = ClearAll(); };
        _ask.Children.Add(new StackPanel { Spacing = 2, Children = { askTitle, askWhy,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0), Children = { _keep, _yes } } } });
        _ask.Margin = new Thickness(0, 10, 0, 0);
        Id(_ask, "qs.power.clear.ask", PowerUseView.ClearAsk + " " + PowerUseView.ClearAskWhy);

        var body = new StackPanel();
        foreach (var e in new FrameworkElement[] { _state, _now, _hist, _shareOf, _perApp, _lines, _notes, _said, _clear, _ask }) body.Children.Add(e);
        // a tab stop of its own: Now has nothing else to stand on, and the arrows must be able to scroll it
        _scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsTabStop = true, UseSystemFocusVisuals = true, Margin = new Thickness(0, 10, 0, 0) };
        Id(_scroll, "qs.power.list", PowerUseView.Name);
        Grid.SetRow(_scroll, 1);
        Root.Children.Add(_scroll);

        _caption = Text(PowerUseView.Now(null).Caption, 12, "LgInk3", "qs.power.caption");
        _caption.Margin = new Thickness(0, 8, 0, 0);
        Grid.SetRow(_caption, 2);
        Root.Children.Add(_caption);

        ShowAsk(false);
        Theme();
        Draw();
    }

    // ------------------------------------------------------------------ what the panel calls

    public Control First => _tabs[_tab].B;

    public void Open()
    {
        _visit++;
        _open = true; _clearing = false; _told = null;
        Choose(0);
    }

    public void Close()
    {
        if (!_open) return;
        _open = false; _visit++; _gen++;
        _wait.Stop();
        _clearing = false;
        ShowAsk(false); Put(_said, "");   // the numbers stay while the view goes away; Open starts afresh
    }

    public void Awake(bool on)
    {
        if (_awake == on) return;
        _awake = on;
        if (!on) { _gen++; _wait.Stop(); _againText.Text = "Try again"; }
        else Read();
    }

    public void Theme()
    {
        foreach (var (t, key) in _inks) t.Foreground = _b(key);
        foreach (var (el, key) in _fills) el.Background = _b(key);
        foreach (var (b, key) in _faces) b.Background = _b(key);
        PaintTabs();
        DrawBars();
    }

    public bool Escape()
    {
        if (_ask.Visibility != Visibility.Visible) return false;
        ShowAsk(false);
        Control back = _clear.Visibility == Visibility.Visible ? _clear : First;
        back.Focus(FocusState.Keyboard);
        return true;
    }

    // ------------------------------------------------------------------ the tabs

    string? Range => PowerUseView.Tabs[_tab].Range;

    PowerUsePart MakeTabs()
    {
        var strip = new PowerUsePart(AutomationControlType.Tab) { Padding = new Thickness(2), ColumnSpacing = 2, CornerRadius = new CornerRadius(8) };
        Id(strip, "qs.power.tabs", PowerUseView.Name);
        for (int i = 0; i < PowerUseView.Tabs.Count; i++) {
            int at = i;
            var (b, t) = MakeButton("qs.power.tab." + PowerUseView.Tabs[i].Id, PowerUseView.Tabs[i].Label, "LgInk2", null);
            b.Height = 26; b.Padding = new Thickness(4, 0, 4, 0);
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.Click += (_, _) => { if (_open && at != _tab) Choose(at); };
            b.KeyDown += (_, e) => {
                int to = e.Key switch { VirtualKey.Left => at - 1, VirtualKey.Right => at + 1, VirtualKey.Home => 0, VirtualKey.End => _tabs.Count - 1, _ => -2 };
                if (to == -2) return;
                e.Handled = true;
                to = Math.Clamp(to, 0, _tabs.Count - 1);
                if (to == _tab || !_open) return;
                Choose(to);
                _tabs[to].B.Focus(FocusState.Keyboard);
            };
            strip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(b, i);
            strip.Children.Add(b);
            _tabs.Add((b, t));
        }
        return strip;
    }

    void PaintTabs()
    {
        for (int i = 0; i < _tabs.Count; i++) {
            var (b, t) = _tabs[i];
            bool on = i == _tab;
            b.IsTabStop = on;   // one stop for the strip; Left and Right go through it
            b.Background = on ? _b("LgPress") : new SolidColorBrush();   // LgPress is LvBarFillOn in the islands look (QsLook.cs)
            _inks[t] = on ? "LgInk" : "LgInk2";
            t.Foreground = _b(_inks[t]);
            AutomationProperties.SetItemStatus(b, on ? "selected" : "");
        }
    }

    void Choose(int tab)
    {
        _tab = tab; _gen++;
        _wait.Stop();
        _nowView = null; _histView = null; _told = null;
        ShowAsk(false); Put(_said, "");
        AutomationProperties.SetName(_scroll, PowerUseView.Name + ", " + PowerUseView.Tabs[tab].Label);
        PaintTabs();
        Draw();
        _scroll.ChangeView(null, 0, null, true);
        Read();
    }

    // ------------------------------------------------------------------ reading

    async Task<JsonObject?> Answer(string verb, JsonObject? args)
    {
        try { return await _call(verb, args); }
        catch (Exception e) { return new JsonObject { ["ok"] = false, ["reason"] = PlatformWords.Why(e) }; }
    }

    void Read()
    {
        if (!_open || !_awake) return;
        _wait.Stop();
        _ = ReadTab(++_gen);
    }

    async Task ReadTab(int gen)
    {
        string? range = Range;
        var r = range == null ? await Answer("usage.power.now", null) : await Answer("usage.power.history", new JsonObject { ["range"] = range });
        if (gen != _gen) return;   // another tab, closed, asleep, or a newer reading
        PowerUseKind kind;
        try {
            if (range == null) { _nowView = PowerUseView.Now(r); kind = _nowView.Kind; }
            else { _histView = PowerUseView.History(r); kind = _histView.Kind; }
        } catch (Exception e) {
            var bad = new JsonObject { ["ok"] = false, ["reason"] = PlatformWords.Why(e) };
            if (range == null) _nowView = PowerUseView.Now(bad); else _histView = PowerUseView.History(bad);
            kind = PowerUseKind.Error;
        }
        if (_told != kind) { _told = kind; _log($"qs: power use: {PowerUseView.Tabs[_tab].Id}: {kind switch { PowerUseKind.Ok => "read", PowerUseKind.Empty => "nothing recorded yet", PowerUseKind.Off => "switched off", _ => "could not be read (the view says why)" }}"); }
        Draw();
        if (range == null) _wait.Start();
        _ = Icons(_nowView?.Rows ?? _histView?.Rows ?? []);
    }

    /// The pictures that are not there yet, asked for together. A path that gave none is not asked for again.
    async Task Icons(IReadOnlyList<PowerUseRow> rows)
    {
        if (_asking) return;   // the next reading, or the end of this one, asks for the rest
        string[] want = [.. rows.Select(r => r.Path).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(p => !_pics.ContainsKey(p) && _tries.GetValueOrDefault(p) < IconTries)];
        if (want.Length == 0) return;
        _asking = true;
        try {
            var ask = new JsonArray();
            foreach (string p in want) { ask.Add((JsonNode?)JsonValue.Create(p)); _tries[p] = _tries.GetValueOrDefault(p) + 1; }
            var r = await Answer("usage.icons", new JsonObject { ["paths"] = ask });
            if (r?["icons"] is not JsonObject got) { _log($"qs: power use: no icons came for {want.Length} apps, so a plain square stands for each"); return; }
            foreach (string p in want) _pics[p] = got[p] is JsonValue v && v.TryGetValue(out string? url) ? await BarLook.Pic(url, _log) : null;
            foreach (var l in _rows) PutIcon(l);
        } catch (Exception e) {
            _log($"qs: power use: the icons could not be drawn ({PlatformWords.Kind(e)}), so a plain square stands for each");
        } finally { _asking = false; }
        // a tab chosen meanwhile may hold other apps
        if (_open && (_nowView?.Rows ?? _histView?.Rows) is { } now && !ReferenceEquals(now, rows)) _ = Icons(now);
    }

    // ------------------------------------------------------------------ drawing

    void Draw()
    {
        var n = Range == null ? _nowView : null;
        var h = Range != null ? _histView : null;
        bool ok = (n?.Kind ?? h?.Kind) == PowerUseKind.Ok, error = (n?.Kind ?? h?.Kind) == PowerUseKind.Error;

        bool leaves = !error && _again.FocusState != FocusState.Unfocused;
        _againText.Text = "Try again";
        Put(_stateTitle, ok ? "" : n?.Title ?? h?.Title ?? PowerUseView.Reading);
        Put(_stateWhy, ok ? "" : n?.Why ?? h?.Why ?? "");
        Show(_again, error);
        Show(_state, !ok);
        string said = string.Join(". ", new[] { _stateTitle.Text, _stateWhy.Text }.Where(s => s.Length > 0));
        AutomationProperties.SetName(_state, said);

        Show(_now, ok && n != null);
        if (ok && n != null) {
            Put(_big, n.Big); Put(_line, n.Line); Put(_sub, n.Sub); Put(_chip, n.Chip);
            Ink(_chip, n.ChipIsWhy ? "LgInk3" : "LgInk2");
        }
        Show(_hist, ok && h != null);
        if (ok && h != null) {
            AutomationProperties.SetName(_chart, h.Busiest);
            AutomationProperties.SetHelpText(_chart, h.ChartMore);
            Show(_keyTotal, h.AnyTotal); Show(_keyPart, h.AnyPart);
            AutomationProperties.SetName(_key, string.Join(", ", new[] { PowerUseView.KeyChip, h.AnyTotal ? PowerUseView.KeyTotal : "", h.AnyPart ? PowerUseView.KeyPart : "" }.Where(s => s.Length > 0)));
            Put(_totals, h.Totals); Put(_totalsWhy, h.TotalsWhy);
        }
        DrawBars();

        var rows = n?.Rows ?? h?.Rows ?? [];
        Put(_shareOf, rows.Count > 0 ? n?.ShareOf ?? h?.ShareOf ?? "" : "");
        Put(_perApp, h?.PerAppWhy ?? "");
        Show(_lines, rows.Count > 0);
        while (_rows.Count < rows.Count) { var l = MakeLine(_rows.Count); _rows.Add(l); _lines.Children.Add(l.Root); }
        int firstFixed = rows.TakeWhile(r => r.IsApp).Count();
        for (int i = 0; i < _rows.Count; i++) {
            Show(_rows[i].Root, i < rows.Count);
            if (i < rows.Count) Fill(_rows[i], rows[i], rule: i == firstFixed && i > 0);
            else _rows[i].Path = null;
        }

        var notes = n?.Notes ?? h?.Notes ?? [];
        while (_noteLines.Count < notes.Count) { var t = Text("", 12, "LgInk3", "qs.power.note." + _noteLines.Count); _noteLines.Add(t); _notes.Children.Add(t); }
        for (int i = 0; i < _noteLines.Count; i++) Put(_noteLines[i], i < notes.Count ? notes[i] : "");
        Show(_notes, notes.Count > 0);

        Put(_caption, n?.Caption ?? h?.Caption ?? PowerUseView.Now(null).Caption);
        bool clearLeaves = _clear.FocusState != FocusState.Unfocused && !(ok && h != null);
        PutClear();
        if ((leaves || clearLeaves) && _open) First.Focus(FocusState.Programmatic);   // the button under the keyboard went away
    }

    /// One accent for the whole chart; what stands behind or was partly recorded is softer, as the key shows.
    void DrawBars()
    {
        foreach (var (_, hour, _) in _cols) if (hour != null) _inks.Remove(hour);
        _bars.Children.Clear(); _hours.Children.Clear(); _cols.Clear();
        if (Range == null || _histView is not { Kind: PowerUseKind.Ok } h) return;
        foreach (var bar in h.Bars) {
            var col = new Grid { Height = ChartHigh, Background = new SolidColorBrush(), Opacity = bar.Part && !bar.None ? .45 : 1 };
            if (bar.TotalHigh > 0) col.Children.Add(Column(bar.TotalHigh, "LgAcc", .35));
            if (bar.ChipHigh > 0) col.Children.Add(Column(bar.ChipHigh, "LgAcc", 1));
            if (bar.ChipHigh <= 0 && bar.TotalHigh <= 0) col.Children.Add(Column(0, "LgSunk", 1));   // the hour is there, with nothing in it
            ToolTipService.SetToolTip(col, bar.Tip);
            _bars.Children.Add(col);
            TextBlock? hour = null;
            if (bar.Tick) { hour = Text(bar.Label, 10, "LgInk3"); hour.TextWrapping = TextWrapping.NoWrap; Raw(hour); _hours.Children.Add(hour); }
            _cols.Add((col, hour, bar.Sixth));
        }
        PlaceBars();

        Border Column(double high, string key, double opacity) => new() { Height = Math.Max(2, Math.Round(high * ChartHigh)), VerticalAlignment = VerticalAlignment.Bottom,
            CornerRadius = new CornerRadius(2, 2, 0, 0), Background = _b(key), Opacity = opacity };
    }

    void PlaceBars()
    {
        double wide = _chart.ActualWidth;
        if (_cols.Count == 0 || wide <= 0) return;
        double each = Math.Clamp((wide - BarGap * (_cols.Count - 1)) / _cols.Count, 1, BarWidest);
        List<TextBlock> hours = [];
        List<(double Left, double Width, bool Sixth)> names = [];
        for (int i = 0; i < _cols.Count; i++) {
            double x = i * (each + BarGap);
            _cols[i].Col.Width = each;
            Canvas.SetLeft(_cols[i].Col, x);
            if (_cols[i].Hour is not { } t) continue;
            t.Visibility = Visibility.Visible;   // a hidden one measures as nothing
            t.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            double left = Math.Clamp(x + (each - t.DesiredSize.Width) / 2, 0, Math.Max(0, wide - t.DesiredSize.Width));
            Canvas.SetLeft(t, left);
            hours.Add(t); names.Add((left, t.DesiredSize.Width, _cols[i].Sixth));
        }
        var shown = PowerUseView.NamesShown(names);
        for (int i = 0; i < hours.Count; i++) Show(hours[i], shown[i]);
    }

    Line MakeLine(int i)
    {
        var root = new PowerUsePart(AutomationControlType.ListItem);
        Id(root, "qs.power.item." + i);
        foreach (var w in new[] { new GridLength(26), new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) root.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        for (int r = 0; r < 4; r++) root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var rule = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 8) };
        _fills.Add((rule, "LgDivider")); rule.Background = _b("LgDivider");
        Grid.SetColumnSpan(rule, 4);
        var blank = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(4), Margin = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        _fills.Add((blank, "LgTile")); blank.Background = _b("LgTile");
        var icon = new Image { Width = 18, Height = 18, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        var name = Text("", 12.5, "LgInk"); name.TextWrapping = TextWrapping.NoWrap; name.TextTrimming = TextTrimming.CharacterEllipsis; name.VerticalAlignment = VerticalAlignment.Center;
        var pct = Text("", 12.5, "LgInk"); pct.TextWrapping = TextWrapping.NoWrap; pct.Margin = new Thickness(8, 0, 0, 0); pct.VerticalAlignment = VerticalAlignment.Center;
        var amount = Text("", 12.5, "LgInk3"); amount.TextWrapping = TextWrapping.NoWrap; amount.Margin = new Thickness(8, 0, 0, 0); amount.MinWidth = 46; amount.TextAlignment = TextAlignment.Right; amount.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(name, 1); Grid.SetColumn(pct, 2); Grid.SetColumn(amount, 3);
        foreach (var e in new FrameworkElement[] { blank, icon, name, pct, amount }) Grid.SetRow(e, 1);

        var share = new Grid { Height = 3, Margin = new Thickness(0, 4, 0, 0) };
        var full = new ColumnDefinition(); var rest = new ColumnDefinition();
        share.ColumnDefinitions.Add(full); share.ColumnDefinitions.Add(rest);
        var back = new Border { CornerRadius = new CornerRadius(1.5) }; Grid.SetColumnSpan(back, 2);
        var front = new Border { CornerRadius = new CornerRadius(1.5) };
        _fills.Add((back, "LgSunk")); back.Background = _b("LgSunk");
        _fills.Add((front, "LgAcc")); front.Background = _b("LgAcc");
        share.Children.Add(back); share.Children.Add(front);
        var why = Text("", 12, "LgInk3");
        Grid.SetRow(share, 2); Grid.SetColumn(share, 1); Grid.SetColumnSpan(share, 3);
        Grid.SetRow(why, 3); Grid.SetColumn(why, 1); Grid.SetColumnSpan(why, 3);
        Raw(name, pct, amount, why, icon);
        foreach (var e in new FrameworkElement[] { rule, blank, icon, name, pct, amount, share, why }) root.Children.Add(e);
        return new Line { Root = root, Rule = rule, NoIcon = blank, Icon = icon, Name = name, Pct = pct, Amount = amount, Why = why, Share = share, Full = full, Rest = rest };
    }

    void Fill(Line l, PowerUseRow r, bool rule)
    {
        AutomationProperties.SetName(l.Root, r.Said);
        Show(l.Rule, rule);
        Put(l.Name, r.Name); Put(l.Pct, r.Pct); Put(l.Amount, r.Amount); Put(l.Why, r.Why);
        Show(l.Share, r.Share != null);
        double s = r.Share ?? 0;
        l.Full.Width = new GridLength(s, GridUnitType.Star); l.Rest.Width = new GridLength(1 - s, GridUnitType.Star);
        l.Path = r.Path; l.IsApp = r.IsApp;
        PutIcon(l);
    }

    void PutIcon(Line l)
    {
        var pic = l.Path != null ? _pics.GetValueOrDefault(l.Path) : null;
        if (!ReferenceEquals(l.Icon.Source, pic)) l.Icon.Source = pic;
        Show(l.Icon, pic != null);
        Show(l.NoIcon, pic == null && l.IsApp);   // "Other" and its like are no app: no square that waits for a picture
    }

    // ------------------------------------------------------------------ clearing the history

    bool Asked => _ask.Visibility == Visibility.Visible;

    void PutClear() => Show(_clear, !Asked && Range != null && _histView?.Kind == PowerUseKind.Ok);

    void ShowAsk(bool on)
    {
        Show(_ask, on);
        _yesText.Text = _clearing ? PowerUseView.Clearing : PowerUseView.ClearYes;
        AutomationProperties.SetName(_yes, _yesText.Text);
        _keep.Opacity = _clearing ? .6 : 1;
        PutClear();
    }

    void Ask()
    {
        if (_clearing) return;   // the last answer is still on its way
        Put(_said, "");
        var how = _clear.FocusState == FocusState.Keyboard ? FocusState.Keyboard : FocusState.Programmatic;
        Show(_ask, true);
        _keep.UpdateLayout();
        _keep.Focus(how);   // before the button under the focus goes, so the focus is never nowhere
        ShowAsk(true);
        _ask.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }

    async Task ClearAll()
    {
        int visit = _visit;
        _clearing = true;
        ShowAsk(true);
        var (ok, said) = PowerUseView.Cleared(await Answer("usage.power.clear", null));
        _log(ok ? "qs: power use: the history was cleared" : "qs: power use: the history was not cleared (the view says why)");
        if (visit != _visit) return;   // the view was closed meanwhile
        _clearing = false;
        if (Asked) {
            var how = _yes.FocusState == FocusState.Keyboard || _keep.FocusState == FocusState.Keyboard ? FocusState.Keyboard : FocusState.Programmatic;
            First.Focus(how);
        }
        ShowAsk(false);
        if (Range == null) return;
        Put(_said, said);
        Read();
    }

    // ------------------------------------------------------------------ small parts

    TextBlock Text(string s, double size, string ink, string? id = null)
    {
        var t = new TextBlock { Text = s, FontSize = size, FontFamily = _font, Foreground = _b(ink), TextWrapping = TextWrapping.Wrap };
        _inks[t] = ink;
        if (id != null) AutomationProperties.SetAutomationId(t, id);
        return t;
    }

    void Ink(TextBlock t, string key) { if (_inks[t] == key) return; _inks[t] = key; t.Foreground = _b(key); }

    /// A text that has nothing to say takes no room.
    static void Put(TextBlock t, string s) { if (t.Text != s) t.Text = s; Show(t, s.Length > 0); }
    static void Show(UIElement e, bool on) { var v = on ? Visibility.Visible : Visibility.Collapsed; if (e.Visibility != v) e.Visibility = v; }
    static void Id(FrameworkElement e, string id, string? name = null) { AutomationProperties.SetAutomationId(e, id); if (name != null) AutomationProperties.SetName(e, name); }
    /// Said by the part they stand in, so not a second time by themselves.
    static void Raw(params FrameworkElement[] all) { foreach (var e in all) AutomationProperties.SetAccessibilityView(e, AccessibilityView.Raw); }

    StackPanel KeyOf(string words, double opacity)
    {
        var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(2), Opacity = opacity, VerticalAlignment = VerticalAlignment.Center };
        _fills.Add((dot, "LgAcc"));
        var t = Text(words, 12, "LgInk3");
        Raw(t);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { dot, t } };
    }

    static Style? _style;
    /// A flat face in the button's own Background with the hover and press tokens over it (CornersRow's), and no motion.
    (Button B, TextBlock T) MakeButton(string id, string words, string ink, string? face)
    {
        _style ??= (Style)XamlReader.Load(
            "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>" +
            "<Setter Property='CornerRadius' Value='6'/><Setter Property='UseSystemFocusVisuals' Value='True'/><Setter Property='IsTabStop' Value='True'/>" +
            "<Setter Property='MinWidth' Value='0'/><Setter Property='MinHeight' Value='0'/><Setter Property='Background' Value='Transparent'/>" +
            "<Setter Property='HorizontalContentAlignment' Value='Center'/><Setter Property='VerticalContentAlignment' Value='Center'/>" +
            "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>" +
            "<Grid Background='{TemplateBinding Background}' CornerRadius='{TemplateBinding CornerRadius}'>" +
            "<Border x:Name='Over' CornerRadius='{TemplateBinding CornerRadius}'/>" +
            "<ContentPresenter Padding='{TemplateBinding Padding}' HorizontalContentAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalContentAlignment='{TemplateBinding VerticalContentAlignment}'/>" +
            "<VisualStateManager.VisualStateGroups><VisualStateGroup x:Name='CommonStates'><VisualState x:Name='Normal'/>" +
            "<VisualState x:Name='PointerOver'><VisualState.Setters><Setter Target='Over.Background' Value='{ThemeResource LgHover}'/></VisualState.Setters></VisualState>" +
            "<VisualState x:Name='Pressed'><VisualState.Setters><Setter Target='Over.Background' Value='{ThemeResource LgPress}'/></VisualState.Setters></VisualState>" +
            "<VisualState x:Name='Disabled'/></VisualStateGroup></VisualStateManager.VisualStateGroups>" +
            "</Grid></ControlTemplate></Setter.Value></Setter></Style>");
        var t = Text(words, 12, ink);
        t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis;
        var b = new Button { Style = _style, Content = t, Padding = new Thickness(7, 5, 7, 5), HorizontalAlignment = HorizontalAlignment.Left };
        if (face != null) { _faces.Add((b, face)); b.Background = _b(face); }
        Id(b, id, words);
        return (b, t);
    }
}

/// <summary>A Grid that UI Automation can see: a plain one has no peer, so its id and name would stand nowhere.</summary>
internal sealed partial class PowerUsePart : Grid
{
    readonly AutomationControlType _type;
    public PowerUsePart(AutomationControlType type) { _type = type; }
    protected override AutomationPeer OnCreateAutomationPeer() => new PowerUsePeer(this, _type);
}

internal sealed partial class PowerUsePeer : FrameworkElementAutomationPeer
{
    readonly AutomationControlType _type;
    public PowerUsePeer(PowerUsePart of, AutomationControlType type) : base(of) { _type = type; }
    protected override AutomationControlType GetAutomationControlTypeCore() => _type;
    protected override string GetClassNameCore() => "PowerUsePart";
}
