using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Settings;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace Mantle.App.Surfaces.SettingsIsland;

/// <summary>
/// The island's list (SETTINGS.md "Layout", "Status line", "States", "Keyboard"): group heads, then one flat 56-DIP row per
/// feature (no card), the whole row a ToggleButton (UIA: a toggle named by the feature, ItemStatus = the status line; Space
/// or Enter toggles), the switch at right. The switch is drawn here to the spec's sizes: quick settings has no switch
/// control (its tiles are buttons), so there was none to reuse; its "on" colours are the ones quick settings uses for an on
/// tile (IslandsInk.Accent: the accent, and its ink on the thumb). Roving focus: one row is the tab stop; Up/Down/Home/End/
/// PageUp/PageDown move it, group heads are skipped.
/// </summary>
internal sealed partial class SettingsSurface
{
    const double RowDip = 56, ListTopDip = 8, ListBottomDip = 4, HeadDip = 16 + 16 + 6, TrackW = 40, TrackH = 22, Thumb = 16, ThumbInset = 3, Travel = 18;
    const double LockedOpacity = 0.45, PressScale = 0.985;             // LvDisabled .45 (the spec), LvPressScaleTile

    sealed class RowUi
    {
        public required ToggleButton Btn;
        public required TextBlock Name, Status;
        public required Border Track, Knob;
        public required Grid Switch;
        public SettingsPage.Row Data = null!;
        public string? Refusal;
    }

    ScrollViewer _scroll = null!;
    StackPanel _list = null!;
    readonly Dictionary<string, RowUi> _rows = new(StringComparer.Ordinal);
    readonly Dictionary<string, TextBlock> _heads = new(StringComparer.Ordinal);
    readonly List<RowUi> _order = new();
    readonly List<UIElement> _want = new();
    List<SettingsPage.Row>? _data;
    string? _listError, _wantRow;
    bool _loading;
    int _loadSeq, _cur;
    DispatcherQueueTimer? _refusedTimer, _loadingTimer;
    UIElement? _stateBox;

    void BuildList()
    {
        // bottom 4: the last row's focus ring (2 thick at offset 2) sits 4 DIP below the row; the ScrollViewer would clip it
        _list = new LauncherStack(AutomationControlType.List) { Padding = new Thickness(12, 0, 12, ListBottomDip) };
        AutomationProperties.SetAutomationId(_list, "settings.list");
        AutomationProperties.SetName(_list, "Mantle features");
        _list.KeyDown += OnListKey;
        _scroll = new ScrollViewer
        {
            Margin = new Thickness(0, ListTopDip, 0, 12), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _list, IsTabStop = false,
        };
    }

    /// A new theme: the pooled rows and heads carry the old one's brushes, so they are made again at the next render.
    void ListTheme()
    {
        _rows.Clear(); _heads.Clear(); _order.Clear(); _stateBox = null;
        _list.Children.Clear();
    }

    /// The list's height for the island's size: every row and head of the WHOLE list (the find filter does not resize the
    /// island), or the state shown instead of it.
    double ListHeight() => ListBottomDip + ListBody();   // _list's bottom padding is under every state, so it is in every height

    double ListBody()
    {
        if (_listError != null) return 160;
        if (_data == null) return HeadDip + SettingsPage.Placeholders * RowDip;
        var groups = SettingsPage.Build(_data, null);
        if (groups.Count == 0) return 120;
        return groups.Count * HeadDip + groups.Sum(g => g.Rows.Count) * RowDip;
    }

    // ---- features.list ----

    async Task Load(bool keepFocus)
    {
        int seq = ++_loadSeq;
        _loading = true;
        _loadingTimer?.Stop();
        if (_data == null)
        {
            // features.list answers at once; only past 300 ms the placeholder rows show
            _loadingTimer = Timer(SettingsPage.LoadingMs, () => { if (_loading && seq == _loadSeq && _shown) Render(); });
            _loadingTimer.Start();
        }
        var r = await _ctx.CallAsync("features.list");
        if (seq != _loadSeq) return;                                       // a newer load is on its way
        _loading = false;
        _loadingTimer?.Stop();
        if (!r.Ok) { _listError = r.Error ?? "Mantle did not answer"; _ctx.Log.Line("features.list failed: " + _listError); }
        else { _listError = null; _data = SettingsPage.Rows(r.Result).ToList(); }
        double before = _paneH;
        Render();
        if (_shown && Math.Abs(Math.Max(MinDip, Math.Min(ContentHeight(), _maxH)) - before) > 0.5) Lay();   // the island takes its content's height
        if (_wantRow is { } want)
        {
            _wantRow = null;
            string? name = SettingsPage.FeatureOfRow(want, _order.Select(x => x.Data.Name));
            int at = name == null ? -1 : _order.FindIndex(x => x.Data.Name == name);
            if (at >= 0) { FocusRow(at); _order[at].Btn.StartBringIntoView(); }
            else _ctx.Log.Line("a link asked for the row \"" + want + "\", which this list does not have");
        }
        else if (!keepFocus && !_ctx.Test && _q.FocusState == FocusState.Unfocused && _shown) _q.Focus(FocusState.Programmatic);
    }

    // ---- the list's children ----

    /// <summary>The list for what is known and typed: placeholders while loading (past 300 ms), the error with Try again,
    /// the empty-find line with Clear, else the groups. Pooled elements are refilled; only the tail that changed is swapped,
    /// so a focused row keeps the focus across a redraw.</summary>
    void Render()
    {
        if (_list == null) return;
        _want.Clear();
        _order.Clear();
        if (_listError != null) _want.Add(ErrorBox(_listError));
        else if (_data == null) { if (_loading && _loadingTimer is { IsRunning: false }) _want.Add(Placeholders()); }
        else
        {
            var groups = SettingsPage.Build(_data, _q.Text);
            if (groups.Count == 0) _want.Add(NoMatchBox(_q.Text));
            foreach (var g in groups)
            {
                _want.Add(Head(g.Name, first: _want.Count == 0));
                foreach (var d in g.Rows)
                {
                    var ui = _rows.TryGetValue(d.Name, out var have) ? have : (_rows[d.Name] = MakeRow());
                    ui.Data = d;
                    Fill(ui);
                    _order.Add(ui);
                    _want.Add(ui.Btn);
                }
            }
        }
        var ch = _list.Children;
        int k = 0;
        while (k < ch.Count && k < _want.Count && ReferenceEquals(ch[k], _want[k])) k++;
        while (ch.Count > k) ch.RemoveAt(ch.Count - 1);
        for (int j = k; j < _want.Count; j++) ch.Add(_want[j]);
        _cur = Math.Clamp(_cur, 0, Math.Max(0, _order.Count - 1));
        TabStops();
    }

    TextBlock Head(string name, bool first)
    {
        if (!_heads.TryGetValue(name, out var t))
        {
            t = new TextBlock { Text = name, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Lv("LvBarInk2"), IsHitTestVisible = false };
            AutomationProperties.SetAccessibilityView(t, AccessibilityView.Raw);   // the rows carry the names; heads are skipped
            _heads[name] = t;
        }
        t.Margin = new Thickness(16, 16, 16, 6);
        return t;
    }

    RowUi MakeRow()
    {
        var name = new TextBlock { FontSize = 13, FontWeight = FontWeights.Medium, Foreground = Lv("LvBarInk"), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
        var status = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, TextWrapping = TextWrapping.NoWrap };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Assertive);   // a refusal is said
        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        lines.Children.Add(name); lines.Children.Add(status);

        var track = new Border { Width = TrackW, Height = TrackH, CornerRadius = new CornerRadius(TrackH / 2) };
        var knob = new Border
        {
            Width = Thumb, Height = Thumb, CornerRadius = new CornerRadius(Thumb / 2), HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(ThumbInset, 0, 0, 0),
        };
        if (!LevitateMotion.Reduced()) knob.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(160) };   // reduced: no slide, the colours swap
        var sw = new Grid { Width = TrackW, Height = TrackH, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Margin = new Thickness(12, 0, 0, 0) };
        sw.Children.Add(track); sw.Children.Add(knob);
        AutomationProperties.SetAccessibilityView(sw, AccessibilityView.Raw);   // the row is the toggle

        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(sw, 1);
        g.Children.Add(lines); g.Children.Add(sw);

        var btn = new ToggleButton
        {
            Height = RowDip, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(16, 10, 16, 10), CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(0), IsThreeState = false, Content = g, TabIndex = 1,
            UseSystemFocusVisuals = true, FocusVisualPrimaryBrush = IslandsInk.AccentBrush(_dark, _ctx.Log.Line),
            FocusVisualPrimaryThickness = new Thickness(2), FocusVisualSecondaryThickness = new Thickness(0), FocusVisualMargin = new Thickness(-2),
        };
        // lightweight styling: the template's own states draw the spec's fills (rest clear, hover fill-1, pressed), never its accent
        var clear = new SolidColorBrush(default);
        foreach (var k in new[] { "ToggleButtonBackground", "ToggleButtonBackgroundChecked", "ToggleButtonBackgroundDisabled", "ToggleButtonBackgroundCheckedDisabled",
                     "ToggleButtonBorderBrush", "ToggleButtonBorderBrushPointerOver", "ToggleButtonBorderBrushPressed", "ToggleButtonBorderBrushDisabled",
                     "ToggleButtonBorderBrushChecked", "ToggleButtonBorderBrushCheckedPointerOver", "ToggleButtonBorderBrushCheckedPressed", "ToggleButtonBorderBrushCheckedDisabled" })
            btn.Resources[k] = clear;
        foreach (var k in new[] { "ToggleButtonBackgroundPointerOver", "ToggleButtonBackgroundCheckedPointerOver" }) btn.Resources[k] = Lv("LvBarFillHover");
        foreach (var k in new[] { "ToggleButtonBackgroundPressed", "ToggleButtonBackgroundCheckedPressed" }) btn.Resources[k] = Lv("LvBarFillPressed");
        foreach (var k in new[] { "ToggleButtonForeground", "ToggleButtonForegroundPointerOver", "ToggleButtonForegroundPressed", "ToggleButtonForegroundChecked",
                     "ToggleButtonForegroundCheckedPointerOver", "ToggleButtonForegroundCheckedPressed" })
            btn.Resources[k] = Lv("LvBarInk");
        btn.Background = clear;
        var ui = new RowUi { Btn = btn, Name = name, Status = status, Track = track, Knob = knob, Switch = sw };
        btn.Click += (_, _) => _ = Flip(ui);
        btn.GotFocus += (_, _) => { int at = _order.IndexOf(ui); if (at >= 0 && at != _cur) { _cur = at; TabStops(); } };
        // press: scale .985 about the centre (the ToggleButton handles the press itself, so listen to handled ones too)
        btn.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => LevitateMotion.Press(btn, PressScale)), true);
        btn.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => LevitateMotion.Release(btn, PressScale)), true);
        btn.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => LevitateMotion.Release(btn, PressScale)), true);
        return ui;
    }

    /// The row from its record: name, the status line (or a refusal, for 6 s), the switch, the UIA name and status.
    void Fill(RowUi ui)
    {
        var d = ui.Data;
        if (ui.Name.Text != d.Label) ui.Name.Text = d.Label;
        string status = ui.Refusal ?? d.Status;
        if (ui.Status.Text != status) ui.Status.Text = status;
        ui.Status.Foreground = Lv(ui.Refusal != null ? "LvBarWarn" : d.Tone switch
        {
            SettingsPage.Tone.Warn => "LvBarWarn", SettingsPage.Tone.Down => "LvBarDown", _ => "LvBarInk2",
        });
        ToolTipService.SetToolTip(ui.Status, status);                     // the whole text as its tooltip
        bool on = d.On && !d.Locked;
        if (ui.Btn.IsChecked != on) ui.Btn.IsChecked = on;
        PaintSwitch(ui, on);
        ui.Switch.Opacity = d.Locked ? LockedOpacity : 1;
        AutomationProperties.SetAutomationId(ui.Btn, "settings.row." + d.Name);
        AutomationProperties.SetName(ui.Btn, d.Label);
        AutomationProperties.SetItemStatus(ui.Btn, status);
    }

    /// Off: track fill-strong, thumb text-2. On: track = quick settings' on-tile accent, thumb = that accent's ink.
    void PaintSwitch(RowUi ui, bool on)
    {
        if (on)
        {
            var a = IslandsInk.Accent(_dark, _ctx.Log.Line);
            ui.Track.Background = new SolidColorBrush(a.Acc);
            ui.Knob.Background = new SolidColorBrush(a.On);
        }
        else
        {
            ui.Track.Background = Lv("LvBarFillStrong");
            ui.Knob.Background = Lv("LvBarInk2");
        }
        ui.Knob.Translation = new Vector3(on ? (float)Travel : 0f, 0f, 0f);
    }

    /// <summary>The whole row toggles the switch: settings.enable {feature, on}. A refusal springs the thumb back (160 ms)
    /// and the status line says "Couldn't switch it: &lt;words&gt;" in the warn ink for 6 s or until the next change; the
    /// row's live region says it. A locked row (did not load, stopped at put-back) does not move.</summary>
    async Task Flip(RowUi ui)
    {
        var d = ui.Data;
        if (d.Locked)
        {
            ui.Btn.IsChecked = false;
            PaintSwitch(ui, false);
            _ctx.Log.Line($"{d.Name}: the switch does not move ({d.Status})");
            return;
        }
        bool want = ui.Btn.IsChecked == true;
        ClearRefusals();
        PaintSwitch(ui, want);
        var r = await _ctx.CallAsync("settings.enable", new JsonObject { ["feature"] = d.Name, ["on"] = want });
        var (ok, why) = SettingsPage.EnableAnswer(r.Ok, r.Result, r.Error);
        if (ok)
        {
            if (r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("feature", out var f) && f.ValueKind == JsonValueKind.Object)
                Replace(SettingsPage.RowOf(f));
            else Fill(ui);
            _ctx.Log.Line($"{d.Name} switched {(want ? "on" : "off")}");
            return;
        }
        _ctx.Log.Line($"{d.Name}: the switch was refused ({why})");
        if (r.Ok && r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("feature", out var back) && back.ValueKind == JsonValueKind.Object)
            ui.Data = SettingsPage.RowOf(back);                            // the record as it is now (the read-back wins)
        ui.Refusal = SettingsPage.RefusedLine(why);
        Fill(ui);                                                          // the thumb goes back, the words show
        if (FrameworkElementAutomationPeer.CreatePeerForElement(ui.Status) is { } peer) peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        _refusedTimer?.Stop();
        _refusedTimer = Timer(SettingsPage.RefusedMs, () => { ClearRefusals(); });
        _refusedTimer.Start();
    }

    /// The refusal words go (6 s passed, or the next change).
    void ClearRefusals()
    {
        _refusedTimer?.Stop();
        foreach (var ui in _rows.Values) if (ui.Refusal != null) { ui.Refusal = null; Fill(ui); }
    }

    /// One record came back: it replaces its row's.
    void Replace(SettingsPage.Row row)
    {
        if (_data == null) return;
        int i = _data.FindIndex(x => x.Name == row.Name);
        if (i >= 0) _data[i] = row;
        if (_rows.TryGetValue(row.Name, out var ui)) { ui.Data = row; Fill(ui); }
    }

    // ---- states ----

    UIElement Placeholders()
    {
        var s = new StackPanel();
        for (int i = 0; i < SettingsPage.Placeholders; i++)
        {
            var bars = new StackPanel { Height = RowDip, Padding = new Thickness(16, 14, 16, 14), Spacing = 8 };
            bars.Children.Add(new Border { Width = 160, Height = 10, CornerRadius = new CornerRadius(4), Background = Lv("LvBarFillOn"), HorizontalAlignment = HorizontalAlignment.Left });
            bars.Children.Add(new Border { Width = 240, Height = 8, CornerRadius = new CornerRadius(4), Background = Lv("LvBarFillOn"), HorizontalAlignment = HorizontalAlignment.Left });
            s.Children.Add(bars);
        }
        AutomationProperties.SetName(s, "Loading");
        _stateBox = s;
        return s;
    }

    UIElement ErrorBox(string reason)
    {
        var s = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 6, Margin = new Thickness(16, 32, 16, 16) };
        s.Children.Add(new TextBlock { Text = SettingsPage.ListFailed, FontSize = 13, Foreground = Lv("LvBarInk"), HorizontalAlignment = HorizontalAlignment.Center });
        s.Children.Add(new TextBlock { Text = reason, FontSize = 12, Foreground = Lv("LvBarInk2"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center });
        var again = PillButton("Try again", "settings.retry");
        again.Click += (_, _) => { _listError = null; Render(); _ = Load(keepFocus: false); };
        s.Children.Add(again);
        _stateBox = s;
        return s;
    }

    UIElement NoMatchBox(string text)
    {
        var s = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Spacing = 8, Margin = new Thickness(16, 32, 16, 16) };
        s.Children.Add(new TextBlock { Text = SettingsPage.NoMatch(text), FontSize = 13, Foreground = Lv("LvBarInk2"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
        var clear = PillButton("Clear", "settings.nomatch.clear");
        clear.Click += (_, _) => { _q.Text = ""; _q.Focus(FocusState.Programmatic); };
        s.Children.Add(clear);
        _stateBox = s;
        return s;
    }

    /// A 32-tall button, radius 8, on fill-2 (Try again, Clear).
    Button PillButton(string text, string id)
    {
        var b = new Button
        {
            Height = 32, Padding = new Thickness(14, 0, 14, 0), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center, Content = new TextBlock { Text = text, FontSize = 13, Foreground = Lv("LvBarInk") },
        };
        b.Resources["ButtonBackground"] = Lv("LvBarFillOn");
        b.Resources["ButtonBackgroundPointerOver"] = Lv("LvBarFillStrong");
        b.Resources["ButtonBackgroundPressed"] = Lv("LvBarFillPressed");
        foreach (var k in new[] { "ButtonBorderBrush", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed" }) b.Resources[k] = new SolidColorBrush(default);
        foreach (var k in new[] { "ButtonForeground", "ButtonForegroundPointerOver", "ButtonForegroundPressed" }) b.Resources[k] = Lv("LvBarInk");
        b.Background = Lv("LvBarFillOn");
        AutomationProperties.SetAutomationId(b, id);
        return b;
    }

    // ---- roving focus ----

    /// One row is the list's tab stop (Tab goes field, list, Close).
    void TabStops()
    {
        for (int i = 0; i < _order.Count; i++) _order[i].Btn.IsTabStop = i == _cur;
    }

    bool FocusRow(int at)
    {
        if (_order.Count == 0) return false;
        _cur = Math.Clamp(at, 0, _order.Count - 1);
        TabStops();
        var b = _order[_cur].Btn;
        b.Focus(FocusState.Keyboard);
        b.StartBringIntoView();
        return true;
    }

    void OnListKey(object sender, KeyRoutedEventArgs e)
    {
        int n = _order.Count;
        if (n == 0) return;
        int page = Math.Max(1, (int)(_scroll.ViewportHeight / RowDip) - 1);
        switch (e.Key)
        {
            case VirtualKey.Down: FocusRow(Math.Min(n - 1, _cur + 1)); break;
            case VirtualKey.Up: if (_cur == 0) _q.Focus(FocusState.Keyboard); else FocusRow(_cur - 1); break;   // Up from the first row: the field
            case VirtualKey.Home: FocusRow(0); break;
            case VirtualKey.End: FocusRow(n - 1); break;
            case VirtualKey.PageDown: FocusRow(Math.Min(n - 1, _cur + page)); break;
            case VirtualKey.PageUp: FocusRow(Math.Max(0, _cur - page)); break;
            default: return;
        }
        e.Handled = true;
    }

    DispatcherQueueTimer Timer(int ms, Action tick)
    {
        var t = _ctx.Dispatcher.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(ms); t.IsRepeating = false;
        t.Tick += (_, _) => { t.Stop(); tick(); };
        return t;
    }
}
