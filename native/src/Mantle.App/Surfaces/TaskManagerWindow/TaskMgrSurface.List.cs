using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.TaskManager;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace Mantle.App.Surfaces.TaskManagerWindow;

// Round 3c, App half: inside the island (TASK-MANAGER.md "Layout", "Row outcomes", "States", "Keyboard"). Everything it shows
// comes from the feature's taskmgr.model (Core TaskMgrLook); Close and Force go to taskmgr.act; nothing is decided here.
internal sealed partial class TaskMgrSurface
{
    const double RowDip = 48, ConfirmDip = 88, ActionsDip = 136, MemoryRight = 152, FootDip = 32, FindDip = 36, HeadsDip = 28;
    const string Icons = "Segoe Fluent Icons, Segoe MDL2 Assets";

    TextBlock _title = null!, _memWords = null!, _updates = null!;
    Border _meterTrack = null!, _meterFill = null!, _field = null!;
    Grid _fieldRow = null!;
    TextBox _q = null!;
    Button _min = null!, _close = null!, _clear = null!, _openWin = null!;
    TextBlock _headApp = null!, _headMem = null!;
    ScrollViewer _scroll = null!;
    LauncherStack _list = null!;
    readonly Dictionary<string, TaskRowUi> _rows = new(StringComparer.Ordinal);
    readonly Dictionary<string, ImageSource?> _iconOf = new(StringComparer.Ordinal);   // kept across windows: asked once per app
    readonly Dictionary<string, SolidColorBrush> _qBrushes = new();
    OwnedInk _ink = null!;   // the window's own brushes, repainted in place on a theme change (Shell/Levitate/OwnedInk.cs)
    List<JsonElement> _model = new();
    string? _error, _chosen, _confirm;
    bool _gotModel, _loadingShown;
    DispatcherQueueTimer? _loadingT;

    sealed class TaskRowUi
    {
        public required TaskRow Box;
        public required Grid Grid;
        public required Border Tile;
        public required Image Icon;
        public required TextBlock Letter, Name, Sub, Mem, Outcome, ConfirmLine;
        public required StackPanel Actions, ConfirmButtons;
        public required Button CloseBtn, ForceBtn, ForceGo, Cancel;
        public string Key = "", Identity = "", Label = "", OutcomeText = "";
        public bool Buttons, Protected, Hover;
    }

    void Build()
    {
        _rows.Clear(); _model = new(); _gotModel = false; _error = null; _chosen = null; _confirm = null; _qBrushes.Clear();
        _ink = new OwnedInk(_dark, _ctx.Log.Line);   // every brush below is made here, before the window has its content

        // ---- header 56: the title, the memory reading and its meter, Minimise and Close
        _title = new TextBlock { Text = TaskMgrLook.Title, FontSize = 16, FontWeight = FontWeights.SemiBold, FontFamily = Font("LvFontDisplay"), VerticalAlignment = VerticalAlignment.Center, Foreground = _ink.Of("LvBarInk") };
        AutomationProperties.SetAutomationId(_title, "taskmgr.title");
        _memWords = new TextBlock { FontSize = 13 };
        Typography.SetNumeralAlignment(_memWords, FontNumeralAlignment.Tabular);
        AutomationProperties.SetAutomationId(_memWords, "taskmgr.memory");
        _meterFill = new Border { Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        _meterTrack = new Border { Width = 120, Height = 4, CornerRadius = new CornerRadius(2), Child = _meterFill, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Background = _ink.Of("LvBarFillOn") };
        var reading = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        reading.Children.Add(_memWords); reading.Children.Add(_meterTrack);
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(_title); left.Children.Add(reading);
        _min = Round("", TaskMgrLook.Minimise, "taskmgr.minimise", 32);     // ChromeMinimize
        _min.Click += (_, _) => { if (_win?.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter p) p.Minimize(); };
        _close = Round("", TaskMgrLook.CloseWindow, "taskmgr.close", 32);  // ChromeClose
        _close.Click += (_, _) => CloseNow("its Close button", told: false);
        _ink.Dress(_min, "", "LvBarInk2", keep: true);
        _ink.Dress(_close, "", "LvBarInk2", keep: true, hoverInk: "LvBarDown");   // Close's hover text LvBarDown
        _header = new Grid { Height = HeaderDip, Padding = new Thickness(16, 0, 8, 0), ColumnSpacing = 4 };
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_min, 1); Grid.SetColumn(_close, 2);
        _header.Children.Add(left); _header.Children.Add(_min); _header.Children.Add(_close);

        // ---- find 36, inset 12, radius 8, LvBarFillOn; its clear (28) while there is text
        _q = new TextBox
        {
            VerticalAlignment = VerticalAlignment.Center, FontSize = 13, BorderThickness = new Thickness(0), Padding = new Thickness(0), MinHeight = 0,
            IsSpellCheckEnabled = false, IsTextPredictionEnabled = false, PlaceholderText = TaskMgrLook.FindPlaceholder,
        };
        foreach (var k in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused",
                     "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused",
                     "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused",
                     "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused" })
        {
            var b = new SolidColorBrush(default); _qBrushes[k] = b; _q.Resources[k] = b;
        }
        try { _q.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0); } catch (Exception) { }
        AutomationProperties.SetAutomationId(_q, "taskmgr.find");
        AutomationProperties.SetName(_q, TaskMgrLook.FindPlaceholder);
        _q.TextChanged += (_, _) => { _clear.Visibility = _q.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; Render(); };
        _q.PreviewKeyDown += OnFieldKey;
        _clear = Round("", TaskMgrLook.Clear, "taskmgr.find.clear", 28);
        _clear.Visibility = Visibility.Collapsed; _clear.IsTabStop = false;
        _clear.Click += (_, _) => { _q.Text = ""; _q.Focus(FocusState.Programmatic); };
        _ink.Dress(_clear, "", "LvBarInk2", keep: true);
        _fieldRow = new Grid { Padding = new Thickness(12, 0, 4, 0) };
        _fieldRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _fieldRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_clear, 1);
        _fieldRow.Children.Add(_q); _fieldRow.Children.Add(_clear);
        _field = new Border { Height = FindDip, Margin = new Thickness(12, 0, 12, 0), CornerRadius = new CornerRadius(8), Child = _fieldRow, Background = _ink.Of("LvBarFillOn") };

        // ---- column heads 28: words, not sort buttons
        _headApp = new TextBlock { Text = TaskMgrLook.AppHead, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = _ink.Of("LvBarInk2") };
        _headMem = new TextBlock { Text = TaskMgrLook.MemoryHead, FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, MemoryRight, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = _ink.Of("LvBarInk2") };
        var heads = new Grid { Height = HeadsDip, Margin = new Thickness(12, 8, 12, 0) };
        heads.Children.Add(_headApp); heads.Children.Add(_headMem);

        // ---- the list
        _list = new LauncherStack(AutomationControlType.List) { Padding = new Thickness(12, 4, 12, 4) };   // top 4: the first row's focus ring is not clipped (PD t_420e84)
        AutomationProperties.SetAutomationId(_list, "taskmgr.list");
        AutomationProperties.SetName(_list, "Running apps");
        _list.KeyDown += OnListKey;
        _scroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, IsTabStop = false };

        // ---- foot 32
        _updates = new TextBlock { Text = TaskMgrLook.UpdatesLine(_focused), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = _ink.Of("LvBarInk2") };   // follows the real rate (View())
        _openWin = TextButton(TaskMgrLook.OpenWindows, "taskmgr.windows");
        _openWin.Click += (_, _) => OpenWindowsTaskManager();
        _ink.Dress(_openWin, "", "LvBarInk", keep: true);
        var foot = new Grid { Height = FootDip, Padding = new Thickness(16, 0, 16, 0) };
        _openWin.HorizontalAlignment = HorizontalAlignment.Right;
        foot.Children.Add(_updates); foot.Children.Add(_openWin);

        var body = new Grid();
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            body.RowDefinitions.Add(new RowDefinition { Height = h });
        Grid.SetRow(_field, 1); Grid.SetRow(heads, 2); Grid.SetRow(_scroll, 3); Grid.SetRow(foot, 4);
        body.Children.Add(_header); body.Children.Add(_field); body.Children.Add(heads); body.Children.Add(_scroll); body.Children.Add(foot);

        var r = new CornerRadius(Radius);
        _lev = new LevitatePanel("taskmgr", r);
        _panelGrid = new LauncherGrid(AutomationControlType.Window) { CornerRadius = r, Background = new SolidColorBrush(default) };
        foreach (var l in _lev.Layers) _panelGrid.Children.Add(l);
        _panelGrid.Children.Add(body);
        _panelGrid.PointerEntered += (_, _) => _lev?.Hover(true);
        _panelGrid.PointerExited += (_, _) => _lev?.Hover(false);
        AutomationProperties.SetAutomationId(_panelGrid, "taskmgr.island");
        AutomationProperties.SetName(_panelGrid, TaskMgrLook.Title);
        _panel = new Border { CornerRadius = r, Child = _panelGrid };
        _root = new Grid { Background = new SolidColorBrush(default) };
        _root.Children.Add(_panel);
        _root.PreviewKeyDown += OnWindowKey;
        _root.SizeChanged += (_, _) => LevPlace();
        // T4: the LAST pointer in the window decides touch (handled events too, so a row's or a button's own press counts)
        _root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnAnyPointer), true);
        _root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnAnyPointer), true);
        _lastTouch = false;
    }

    /// T4 (the Product Designer's fix t_420e84, in place of SM_MAXIMUMTOUCHES): Close and Force show always only while the
    /// last pointer in the window was touch; a mouse or pen brings back hover/focus. Rows repaint only when it flips.
    void OnAnyPointer(object sender, PointerRoutedEventArgs e)
    {
        bool touch = e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch;
        if (touch == _lastTouch) return;
        _lastTouch = touch;
        foreach (var r in _rows.Values) Paint(r);
    }

    /// The Levitate layers lined up with the picture for where the window is now (every panel's rule).
    void LevPlace()
    {
        if (_win == null || _lev == null) return;
        var a = _win.AppWindow;
        var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(a.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);
        if (area == null) return;
        double s = _scale;
        var o = area.OuterBounds;
        _lev.Place(o.Width / s, o.Height / s, (a.Position.X - o.X) / s, (a.Position.Y - o.Y) / s, _root.ActualWidth, _root.ActualHeight, _dark);
    }

    Button Round(string glyph, string name, string id, double size)
    {
        var b = new Button
        {
            Width = size, Height = size, Padding = new Thickness(0), CornerRadius = new CornerRadius(size / 2), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center,
            Content = new TextBlock { Text = glyph, FontFamily = new FontFamily(Icons), FontSize = size >= 32 ? 16 : 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        AutomationProperties.SetName(b, name); AutomationProperties.SetAutomationId(b, id); ToolTipService.SetToolTip(b, name);
        return b;
    }

    static Button TextButton(string words, string id)
    {
        var b = new Button
        {
            Padding = new Thickness(8, 2, 8, 2), MinHeight = 0, BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center,
            Content = new TextBlock { Text = words, FontSize = 12, FontWeight = FontWeights.SemiBold },
        };
        AutomationProperties.SetName(b, words); AutomationProperties.SetAutomationId(b, id);
        return b;
    }

    /// A 28 pill (radius 999, padding 0 12, 12/600): Close, Force, Force close, Cancel, Try again, Clear.
    Button Pill(string words, string id, string fill, string ink, double fillOpacity = 1)
    {
        var b = new Button
        {
            Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center,
            Content = new TextBlock { Text = words, FontSize = 12, FontWeight = FontWeights.SemiBold },
        };
        AutomationProperties.SetName(b, words); AutomationProperties.SetAutomationId(b, id);
        _ink.Dress(b, fill, ink, keep: false, fillOpacity: fillOpacity);   // once, before it is in the window; made again on a theme change
        Ring(b);
        return b;
    }

    void Ring(Control c)
    {
        c.UseSystemFocusVisuals = true;
        c.FocusVisualPrimaryBrush = IslandsInk.AccentBrush(_dark, _ctx.Log.Line);
        c.FocusVisualPrimaryThickness = new Thickness(2);
        c.FocusVisualSecondaryThickness = new Thickness(0);
        c.FocusVisualMargin = new Thickness(-2);
    }

    static FontFamily Font(string key) =>
        Application.Current.Resources.TryGetValue(key, out var v) && v is FontFamily f ? f : new FontFamily("Segoe UI Variable Display, Segoe UI");

    /// <summary>The theme in effect: the window's own brushes take its colours IN PLACE (OwnedInk.Theme; no Resources key is
    /// written after the window has its content: the r3-all COMException 0x800F0902), the find field's too, and the rows
    /// are made again in it. --test says the colours the title and Close draw with now, read back from the live brushes.</summary>
    void ListTheme()
    {
        _ink.Theme(_dark);
        foreach (var (k, b) in _qBrushes)
            b.Color = k.Contains("Placeholder") ? IslandsInk.Color(_dark, "LvBarInk2", _ctx.Log.Line) : k.Contains("Foreground") ? IslandsInk.Color(_dark, "LvBarInk", _ctx.Log.Line) : default;
        _q.SelectionHighlightColor = IslandsInk.AccentBrush(_dark, _ctx.Log.Line);
        foreach (var c in new Control[] { _min, _close, _clear, _openWin }) Ring(c);   // a property, not a resource
        ForgetRows();                                                        // the rows are made again in this theme
        Render();
        if (_ctx.Test)
            _ctx.Log.Line("theme " + (_dark ? "dark" : "light") + ": title ink " + Ink(_title.Foreground) + ", Close ink "
                + Ink(_close.Resources.TryGetValue("ButtonForeground", out var cf) ? cf : null) + " (" + _ink.Count + " brushes repainted in place)");
    }

    /// "#AARRGGBB" of a solid brush, else what it is (a --test line).
    static string Ink(object? b) => b is SolidColorBrush s ? OwnedInk.Hex(s.Color) : b == null ? "(none)" : b.GetType().Name;

    void ForgetRows() { _rows.Clear(); _list?.Children.Clear(); }

    // ---- the model and the icons ----

    void OnModel(JsonElement m)
    {
        if (m.ValueKind != JsonValueKind.Object) return;
        bool ok = m.TryGetProperty("ok", out var okv) && okv.ValueKind == JsonValueKind.True;
        _error = ok ? null : (Str(m, "error") ?? "");
        var rows = m.TryGetProperty("rows", out var rv) && rv.ValueKind == JsonValueKind.Array ? rv.EnumerateArray().Select(x => x.Clone()).ToList() : new List<JsonElement>();
        // the feature's first answer (no sample yet) carries no rows and no reading: still loading
        bool any = rows.Count > 0 || !ok || (m.TryGetProperty("mem", out var mv) && mv.ValueKind == JsonValueKind.Object);
        if (any) { _gotModel = true; _loadingT?.Stop(); _loadingShown = false; }
        _model = rows;
        if (m.TryGetProperty("mem", out var mem) && mem.ValueKind == JsonValueKind.Object && _win != null)
        {
            bool warn = mem.TryGetProperty("warn", out var w) && w.ValueKind == JsonValueKind.True;
            _memWords.Text = Str(mem, "words") ?? "";
            _memWords.Foreground = Lv(warn ? "LvBarWarn" : "LvBarInk2");
            _meterFill.Width = 120 * Math.Clamp(Num(mem, "fill") ?? 0, 0, 1);
            _meterFill.Background = Lv(warn ? "LvBarWarn" : "LvBarInk2");
        }
        if (_win != null) Render();
    }

    async void OnIcons(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return;
        foreach (var p in e.EnumerateObject())
        {
            if (_iconOf.ContainsKey(p.Name) || p.Value.ValueKind != JsonValueKind.String) continue;
            var img = await Mantle.App.Surfaces.Bar.Notifications.BarLook.Pic(p.Value.GetString(), _ctx.Log.Line);   // the bar's own picture road
            _iconOf[p.Name] = img;
            foreach (var r in _rows.Values.Where(r => r.Identity == p.Name)) SetIcon(r);
        }
    }

    void SetIcon(TaskRowUi r)
    {
        var img = _iconOf.TryGetValue(r.Identity, out var i) ? i : null;
        r.Icon.Source = img;
        r.Icon.Visibility = img != null ? Visibility.Visible : Visibility.Collapsed;
        r.Tile.Visibility = img != null ? Visibility.Collapsed : Visibility.Visible;   // the 20 x 20 letter tile instead
    }

    void Loading()
    {
        if (_gotModel) return;
        _loadingT ??= _ctx.Dispatcher.CreateTimer();
        _loadingT.Interval = TimeSpan.FromMilliseconds(TaskMgrLook.LoadingMs);
        _loadingT.IsRepeating = false;
        _loadingT.Tick -= OnLoadingTick; _loadingT.Tick += OnLoadingTick;
        _loadingT.Start();
    }

    void OnLoadingTick(DispatcherQueueTimer t, object o) { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; t.Stop(); if (!_gotModel && _win != null) { _loadingShown = true; Render(); } }

    void StopTimers() { _loadingT?.Stop(); }

    // ---- drawing the list ----

    void Render()
    {
        if (_win == null || _list == null) return;
        if (_error != null) { State(ErrorBox(_error)); return; }
        if (!_gotModel) { if (_loadingShown) State(Placeholders()); return; }
        string q = _q.Text;
        var shown = _model.Where(r => Matches(r, q)).ToList();
        if (shown.Count == 0 && q.Trim().Length > 0) { State(NoMatchBox(q)); return; }
        // keyed rows: the same element for the same row, so focus and the chosen row survive a sample; order = memory only
        var want = new List<UIElement>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in shown)
        {
            string key = Str(m, "key") ?? "";
            keys.Add(key);
            if (!_rows.TryGetValue(key, out var ui)) _rows[key] = ui = MakeRow(key);
            Fill(ui, m);
            want.Add(ui.Box);
        }
        foreach (var gone in _rows.Keys.Where(k => !keys.Contains(k)).ToArray()) _rows.Remove(gone);
        bool same = _list.Children.Count == want.Count && _list.Children.Zip(want).All(p => ReferenceEquals(p.First, p.Second));
        if (!same)
        {
            var focused = _chosen != null && _rows.TryGetValue(_chosen, out var c) && c.Box.FocusState != FocusState.Unfocused;
            _list.Children.Clear();
            foreach (var w in want) _list.Children.Add(w);
            if (focused && _rows.TryGetValue(_chosen!, out var again)) again.Box.Focus(FocusState.Keyboard);
        }
    }

    static bool Matches(JsonElement r, string q)
    {
        string t = q.Trim();
        if (t.Length == 0) return true;
        if (int.TryParse(t, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int pid)
            && r.TryGetProperty("pids", out var ps) && ps.ValueKind == JsonValueKind.Array && ps.EnumerateArray().Any(p => p.TryGetInt32(out int x) && x == pid)) return true;
        return (Str(r, "name") ?? "").Contains(t, StringComparison.OrdinalIgnoreCase) || (Str(r, "sub") ?? "").Contains(t, StringComparison.OrdinalIgnoreCase);
    }

    void State(UIElement box) { _rows.Clear(); _list.Children.Clear(); _list.Children.Add(box); }

    TaskRowUi MakeRow(string key)
    {
        var tile = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(5), Background = Lv("LvBarFillOn"), VerticalAlignment = VerticalAlignment.Center };
        var letter = new TextBlock { FontSize = 10, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = Lv("LvBarInk") };
        tile.Child = letter;
        var icon = new Image { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        var name = new TextBlock { FontSize = 13, FontWeight = FontWeights.Medium, Foreground = Lv("LvBarInk"), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        var sub = new TextBlock { FontSize = 12, Foreground = Lv("LvBarInk2"), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
        words.Children.Add(name); words.Children.Add(sub);
        var mem = new TextBlock { FontSize = 13, Foreground = Lv("LvBarInk"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        Typography.SetNumeralAlignment(mem, FontNumeralAlignment.Tabular);
        // line 2: the outcome stands in place of the sub line, in its own ink, one line with an ellipsis and the whole line as its
        // tooltip; the live region moves with it (PD t_420e84: 5 of the 9 outcome lines measure 151-236 px, wider than the 136 cell)
        var outcome = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, Visibility = Visibility.Collapsed };
        AutomationProperties.SetLiveSetting(outcome, AutomationLiveSetting.Polite);
        words.Children.Add(outcome);
        var closeBtn = Pill(TaskMgrLook.Close, "taskmgr.row.close", "LvBarFillOn", "LvBarInk");
        var forceBtn = Pill(TaskMgrLook.Force, "taskmgr.row.force", "LvBarFillOn", "LvBarDown");
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        actions.Children.Add(closeBtn); actions.Children.Add(forceBtn);
        var actionsCell = new Grid { Width = ActionsDip };                   // only Close and Force now
        actionsCell.Children.Add(actions);

        // the force confirm's third line (the row turns 88 tall)
        var confirmLine = new TextBlock { FontSize = 12, Foreground = Lv("LvBarInk"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var forceGo = Pill(TaskMgrLook.ForceClose, "taskmgr.row.forceclose", "LvBarDown", "LvBarDown", 0.18);
        var cancel = Pill(TaskMgrLook.Cancel, "taskmgr.row.cancel", "LvBarFillOn", "LvBarInk");
        var confirmButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        confirmButtons.Children.Add(forceGo); confirmButtons.Children.Add(cancel);
        var confirm = new Grid { ColumnSpacing = 8, Visibility = Visibility.Collapsed, Margin = new Thickness(32, 0, 0, 8) };
        confirm.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        confirm.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(confirmButtons, 1);
        confirm.Children.Add(confirmLine); confirm.Children.Add(confirmButtons);

        var top = new Grid { Height = RowDip };
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) top.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        var iconCell = new Grid(); iconCell.Children.Add(tile); iconCell.Children.Add(icon);
        Grid.SetColumn(words, 1); Grid.SetColumn(mem, 2); Grid.SetColumn(actionsCell, 3);
        top.Children.Add(iconCell); top.Children.Add(words); top.Children.Add(mem); top.Children.Add(actionsCell);
        var grid = new Grid { Padding = new Thickness(16, 0, 12, 0) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(confirm, 1);
        grid.Children.Add(top); grid.Children.Add(confirm);

        var box = new TaskRow { Content = grid, HorizontalContentAlignment = HorizontalAlignment.Stretch, IsTabStop = true, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(default) };
        Ring(box);
        AutomationProperties.SetAutomationId(box, "taskmgr.row");
        var ui = new TaskRowUi
        {
            Box = box, Grid = confirm, Tile = tile, Icon = icon, Letter = letter, Name = name, Sub = sub, Mem = mem, Outcome = outcome, ConfirmLine = confirmLine,
            Actions = actions, ConfirmButtons = confirmButtons, CloseBtn = closeBtn, ForceBtn = forceBtn, ForceGo = forceGo, Cancel = cancel, Key = key,
        };
        box.PointerEntered += (_, _) => { ui.Hover = true; Paint(ui); };
        box.PointerExited += (_, _) => { ui.Hover = false; Paint(ui); };
        box.GotFocus += (_, _) => { _chosen = ui.Key; foreach (var r in _rows.Values) Paint(r); };
        box.LostFocus += (_, _) => Paint(ui);
        closeBtn.Click += (_, _) => Act(ui, "close", false);
        forceBtn.Click += (_, _) => Confirm(ui);
        forceGo.Click += (_, _) => { _confirm = null; Act(ui, "force", true); };
        cancel.Click += (_, _) => { _confirm = null; Paint(ui); ui.Box.Focus(FocusState.Programmatic); };
        cancel.KeyDown += (_, e) => { if (e.Key == VirtualKey.Escape) { e.Handled = true; _confirm = null; Paint(ui); ui.Box.Focus(FocusState.Programmatic); } };
        forceGo.KeyDown += (_, e) => { if (e.Key == VirtualKey.Escape) { e.Handled = true; _confirm = null; Paint(ui); ui.Box.Focus(FocusState.Programmatic); } };
        return ui;
    }

    void Fill(TaskRowUi r, JsonElement m)
    {
        r.Identity = Str(m, "identity") ?? "";
        string name = Str(m, "name") ?? "";
        r.Name.Text = name;
        string sub = Str(m, "sub") ?? "";
        r.Sub.Text = sub;
        r.Mem.Text = Str(m, "memText") ?? "";
        r.Letter.Text = name.Length > 0 ? char.ToUpperInvariant(name[0]).ToString() : "?";
        r.Label = Str(m, "label") ?? name;
        string outcome = Str(m, "outcome") ?? "";
        string tone = Str(m, "tone") ?? "Quiet";
        r.Buttons = m.TryGetProperty("buttons", out var b) && b.ValueKind == JsonValueKind.True;
        r.Protected = m.TryGetProperty("protected", out var p) && p.ValueKind == JsonValueKind.True;
        r.Outcome.Foreground = Lv(tone == "Ok" ? "LvBarOk" : tone == "Warn" ? "LvBarWarn" : "LvBarInk2");
        r.ConfirmLine.Text = TaskMgrLook.ForceLine(name);
        AutomationProperties.SetName(r.Box, r.Label);
        AutomationProperties.SetItemStatus(r.Box, outcome);
        if (outcome != r.OutcomeText)
        {
            r.OutcomeText = outcome;
            r.Outcome.Text = outcome;
            ToolTipService.SetToolTip(r.Outcome, outcome.Length > 0 ? outcome : null);
            if (outcome.Length > 0)
                (FrameworkElementAutomationPeer.FromElement(r.Outcome) ?? FrameworkElementAutomationPeer.CreatePeerForElement(r.Outcome))
                    ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        bool isOutcome = TaskMgrLook.SecondLine(sub, outcome).IsOutcome;
        r.Outcome.Visibility = isOutcome ? Visibility.Visible : Visibility.Collapsed;   // line 2: the outcome, else the sub line
        r.Sub.Visibility = isOutcome ? Visibility.Collapsed : Visibility.Visible;
        if (!_iconOf.ContainsKey(r.Identity) || r.Icon.Source == null) SetIcon(r);
        Paint(r);
    }

    /// <summary>Hover LvBarFillHover; the focused (chosen) row LvBarFillOn; no accent on rows. Close and Force show on hover or
    /// keyboard focus of the row (or always while the last pointer in the window was touch) when the row offers them. The
    /// outcome is on line 2 now, so it no longer takes the buttons' place.</summary>
    void Paint(TaskRowUi r)
    {
        bool focused = r.Box.FocusState != FocusState.Unfocused || FocusWithin(r.Box);
        r.Box.Background = focused ? Lv("LvBarFillOn") : r.Hover ? Lv("LvBarFillHover") : new SolidColorBrush(default);
        bool confirming = _confirm == r.Key;
        bool actions = r.Buttons && !confirming && (r.Hover || focused || _lastTouch);
        r.Actions.Visibility = actions ? Visibility.Visible : Visibility.Collapsed;
        r.Grid.Visibility = confirming ? Visibility.Visible : Visibility.Collapsed;
        r.Box.Height = confirming ? ConfirmDip : RowDip;
    }

    /// Keyboard focus on one of the row's own buttons (Close, Force, the confirm's) counts as the row's.
    bool FocusWithin(DependencyObject box) =>
        _root.XamlRoot is { } xr && FocusManager.GetFocusedElement(xr) is DependencyObject d && IsInside(d, box);

    static bool IsInside(DependencyObject d, DependencyObject box)
    {
        for (var x = d; x != null; x = VisualTreeHelper.GetParent(x)) if (ReferenceEquals(x, box)) return true;
        return false;
    }

    /// T4: the last pointer in the window was touch (OnAnyPointer); a new window starts as not touch.
    bool _lastTouch;

    void Confirm(TaskRowUi r)
    {
        if (!r.Buttons) return;
        _confirm = r.Key;
        Paint(r);
        r.Cancel.Focus(FocusState.Programmatic);                             // focus goes to Cancel
    }

    /// <summary>Close, or Force after the confirm: taskmgr.act; the outcome comes back on the row with the next model. A force
    /// without the confirm is never sent (the feature refuses one too).</summary>
    async void Act(TaskRowUi r, string action, bool confirmed)
    {
        Paint(r);
        var res = await _ctx.CallAsync("taskmgr.act", new JsonObject { ["key"] = r.Key, ["action"] = action, ["confirmed"] = confirmed });
        _ctx.Log.Line($"{action} asked: {(res.Ok ? "answered" : "refused (" + (res.Error ?? "no reason") + ")")}");   // no name: the row's key only went out
    }

    async void OpenWindowsTaskManager()
    {
        var r = await _ctx.CallAsync("topbar.taskmgr");
        if (!r.Ok) _ctx.Log.Line("Windows' Task Manager did not open: " + (r.Error ?? "no reason"));
    }

    // ---- states ----

    UIElement Placeholders()
    {
        var s = new StackPanel();
        for (int i = 0; i < TaskMgrLook.Placeholders; i++)
        {
            var bars = new StackPanel { Height = RowDip, Padding = new Thickness(16, 12, 16, 12), Spacing = 8 };
            bars.Children.Add(new Border { Width = 180, Height = 10, CornerRadius = new CornerRadius(4), Background = Lv("LvBarFillOn"), HorizontalAlignment = HorizontalAlignment.Left });
            bars.Children.Add(new Border { Width = 100, Height = 8, CornerRadius = new CornerRadius(4), Background = Lv("LvBarFillOn"), HorizontalAlignment = HorizontalAlignment.Left });
            s.Children.Add(bars);
        }
        AutomationProperties.SetName(s, "Loading");
        return s;
    }

    UIElement ErrorBox(string reason)
    {
        var s = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Spacing = 6, Margin = new Thickness(16, 40, 16, 16) };
        s.Children.Add(new TextBlock { Text = TaskMgrLook.ListFailed, FontSize = 13, Foreground = Lv("LvBarInk"), HorizontalAlignment = HorizontalAlignment.Center });
        if (reason.Trim().Length > 0)
            s.Children.Add(new TextBlock { Text = reason, FontSize = 12, Foreground = Lv("LvBarInk2"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        var again = Pill(TaskMgrLook.TryAgain, "taskmgr.retry", "LvBarFillOn", "LvBarInk");
        again.Click += (_, _) => _ = _ctx.CallAsync("taskmgr.sample");
        var win = Pill(TaskMgrLook.OpenWindows, "taskmgr.error.windows", "LvBarFillOn", "LvBarInk");
        win.Click += (_, _) => OpenWindowsTaskManager();
        row.Children.Add(again); row.Children.Add(win);
        s.Children.Add(row);
        return s;
    }

    UIElement NoMatchBox(string text)
    {
        var s = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Spacing = 8, Margin = new Thickness(16, 40, 16, 16) };
        s.Children.Add(new TextBlock { Text = TaskMgrLook.NoMatch(text), FontSize = 13, Foreground = Lv("LvBarInk2"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
        var clear = Pill(TaskMgrLook.Clear, "taskmgr.nomatch.clear", "LvBarFillOn", "LvBarInk");
        clear.Click += (_, _) => { _q.Text = ""; _q.Focus(FocusState.Programmatic); };
        s.Children.Add(clear);
        return s;
    }

    // ---- keys ----

    /// Ctrl+F the field; F5 samples now. Esc does nothing at the window level (it is a window).
    void OnWindowKey(object sender, KeyRoutedEventArgs e)
    {
        bool ctrl = Down(VirtualKey.Control);
        if (ctrl && e.Key == VirtualKey.F) { _q.Focus(FocusState.Keyboard); _q.SelectAll(); e.Handled = true; }
        else if (e.Key == VirtualKey.F5) { _ = _ctx.CallAsync("taskmgr.sample"); e.Handled = true; }
    }

    void OnFieldKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Down) { if (FocusRow(0)) e.Handled = true; }
        else if (e.Key == VirtualKey.Escape) { if (_q.Text.Length > 0) _q.Text = ""; e.Handled = true; }   // Esc clears the field
    }

    /// Up/Down, Home/End, PageUp/PageDown move the chosen row; Delete = Close; Shift+Delete = Force (the confirm).
    void OnListKey(object sender, KeyRoutedEventArgs e)
    {
        var order = _list.Children.OfType<TaskRow>().ToList();
        int i = order.FindIndex(b => b.FocusState != FocusState.Unfocused);
        if (i < 0) { int c = _chosen != null && _rows.TryGetValue(_chosen, out var ch) ? order.IndexOf(ch.Box) : -1; i = c; }
        if (i < 0 || _confirm != null) return;
        int page = Math.Max(1, (int)(_scroll.ViewportHeight / RowDip) - 1);
        int to = e.Key switch
        {
            VirtualKey.Down => i + 1, VirtualKey.Up => i - 1, VirtualKey.Home => 0, VirtualKey.End => order.Count - 1,
            VirtualKey.PageDown => i + page, VirtualKey.PageUp => i - page, _ => int.MinValue,
        };
        if (to != int.MinValue)
        {
            e.Handled = true;
            if (to < 0 && e.Key == VirtualKey.Up) { _q.Focus(FocusState.Keyboard); return; }   // Up from the first row: the field
            FocusRow(Math.Clamp(to, 0, order.Count - 1));
            return;
        }
        if (e.Key == VirtualKey.Delete)
        {
            var r = _rows.Values.FirstOrDefault(x => ReferenceEquals(x.Box, order[i]));
            if (r == null || !r.Buttons) return;
            e.Handled = true;
            if (Down(VirtualKey.Shift)) Confirm(r); else Act(r, "close", false);
        }
    }

    bool FocusRow(int index)
    {
        var order = _list.Children.OfType<TaskRow>().ToList();
        if (index < 0 || index >= order.Count) return false;
        order[index].Focus(FocusState.Keyboard);
        order[index].StartBringIntoView();
        return true;
    }

    static bool Down(VirtualKey k) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);
}

/// A row: focusable, a UIA list item named "<name>, <memory>" with its outcome as ItemStatus.
internal sealed partial class TaskRow : ContentControl
{
    protected override AutomationPeer OnCreateAutomationPeer() => new TaskRowPeer(this);
}

internal sealed partial class TaskRowPeer : FrameworkElementAutomationPeer
{
    public TaskRowPeer(FrameworkElement owner) : base(owner) { }
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;
    protected override string GetClassNameCore() => "TaskRow";
    protected override bool IsControlElementCore() => true;
    protected override bool IsContentElementCore() => true;
}
