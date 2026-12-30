using System;
using System.Collections.Generic;
using Mantle.Core.Features.Desktop;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Mantle.App.Surfaces.Desktop;

/// <summary>
/// The desktop layer's panes (ui/desktop/index.html + desktop.css): one top-left column of Clock, System, Mission
/// Control and Needs attention, each the taskbar's island glass (a 1 px hairline over the tint). The see-through look
/// (look.md SEE-013): each pane paints the desktop still sharp, lined up with the screen, under one tint (Shell/Glass
/// GlassBox, inside the pane so its fade carries it); no still: the fill --lg-fill-pop / --lg-fill-fb. Code-built (no XamlReader:
/// AOT), every brush read from Theme/Tokens.xaml on each paint so a theme flip repaints all of it.
/// </summary>
internal sealed partial class DeskPanes
{
    static FontFamily? _textFont;
    static FontFamily TextFont => _textFont ??= new("Segoe UI Variable Text, Segoe UI Variable, Segoe UI");   // a XAML object: made at its first use, on the UI thread
    static FontFamily? _displayFont;
    static FontFamily DisplayFont => _displayFont ??= new("Segoe UI Variable Display, Segoe UI Variable Text, Segoe UI Variable, Segoe UI");   // a XAML object: made at its first use, on the UI thread

    readonly Func<string, Brush> _b;
    public readonly StackPanel Cluster = new() { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    public readonly Border Clock, Stats, Mc, Strip;
    readonly TextBlock _clock = new(), _date = new();
    readonly Run _hm = new() { Text = DeskClock.BootHm }, _colon = new() { Text = ":" }, _ss = new() { Text = DeskClock.BootSs }, _mer = new();
    readonly TextBlock _statsHead, _mcHead, _stripHead, _statsNote, _mcNote;
    readonly Run _mcLive = new(), _stripCount = new();
    readonly Grid _rows = new();
    readonly TextBlock _cpu = new(), _mem = new(), _bat = new();
    readonly TextBlock _cpuL, _memL, _batL;
    readonly Border _div1 = new(), _div2 = new();
    readonly StackPanel _stripList = new() { Spacing = 8 };
    readonly ScrollViewer _stripScroll;
    bool _dark, _short;
    IReadOnlyList<DeskRow> _stripRows = Array.Empty<DeskRow>();
    bool _stripSet, _stripTest;
    bool _batShown;
    readonly List<Mantle.App.Shell.Glass.GlassBox> _glass = new();   // one per pane; empty with MANTLE_TEST_GLASS=electron

    public DeskPanes(Func<string, Brush> brush, Action<string> log)
    {
        _b = brush; _log = log;
        _clock.Inlines.Add(_hm); _clock.Inlines.Add(_colon); _clock.Inlines.Add(_ss); _clock.Inlines.Add(_mer);
        _clock.CharacterSpacing = -20;   // letter-spacing -0.02em
        Typography.SetNumeralAlignment(_clock, FontNumeralAlignment.Tabular);
        AutomationProperties.SetAutomationId(_clock, "desktop.clock");
        AutomationProperties.SetAutomationId(_date, "desktop.date");
        var clockBody = new StackPanel(); clockBody.Children.Add(_clock); clockBody.Children.Add(_date);
        Clock = Pane("clock", "Clock", clockBody);

        _statsHead = Head("System");
        _cpuL = Dt("CPU"); _memL = Dt("Memory"); _batL = Dt("Battery");
        foreach (var (t, id) in new[] { (_cpu, "desktop.cpu"), (_mem, "desktop.mem"), (_bat, "desktop.battery") }) {
            t.FontSize = 13; t.HorizontalAlignment = HorizontalAlignment.Right; t.Text = DeskStats.Dash;
            Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
            AutomationProperties.SetAutomationId(t, id);
        }
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _statsNote = Note("desktop.stats.note");
        var statsBody = new StackPanel(); statsBody.Children.Add(_statsHead); statsBody.Children.Add(_rows); statsBody.Children.Add(_statsNote);
        Stats = Pane("stats", "System", statsBody);

        _mcHead = Head("Mission Control", _mcLive);
        _mcNote = Note("desktop.mc.note"); _mcNote.Text = McProbe.BootNote; _mcNote.Visibility = Visibility.Visible; _mcNote.Margin = new Thickness(0);
        var mcBody = new StackPanel(); mcBody.Children.Add(_mcHead); mcBody.Children.Add(_mcNote);
        Mc = Pane("mc", "Mission Control", mcBody);
        Mc.Visibility = Visibility.Collapsed;   // until Mission Control has answered once on this PC (SetMcShown)

        _stripHead = Head("Needs attention", _stripCount);
        AutomationProperties.SetAutomationId(_stripList, "desktop.strip.list");
        _stripScroll = new ScrollViewer { Content = _stripList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        AutomationProperties.SetAutomationId(_stripScroll, "desktop.strip.scroll");
        var stripBody = new Grid();
        stripBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        stripBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        stripBody.Children.Add(_stripHead);
        Grid.SetRow(_stripScroll, 1); stripBody.Children.Add(_stripScroll);
        Strip = Pane("strip", "Needs attention", stripBody);
        Strip.Visibility = Visibility.Collapsed;

        Cluster.Children.Add(Clock); Cluster.Children.Add(Stats); Cluster.Children.Add(Mc); Cluster.Children.Add(Strip);
        LayoutRows();
        ShadeStart();
    }

    static Border Pane(string key, string name, UIElement body)
    {
        var b = new Border { Child = body, BorderThickness = new Thickness(1), Tag = key };
        AutomationProperties.SetAutomationId(b, "desktop.pane." + key);
        AutomationProperties.SetName(b, name);
        return b;
    }

    TextBlock Head(string text, Run? note = null)
    {
        var t = new TextBlock { FontSize = 11, Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.NoWrap };
        t.Inlines.Add(new Run { Text = text.ToUpperInvariant() });
        if (note != null) { t.Inlines.Add(new Run { Text = "  " }); t.Inlines.Add(note); }
        AutomationProperties.SetName(t, text);
        return t;
    }

    static TextBlock Dt(string text) => new() { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };

    static TextBlock Note(string id)
    {
        var t = new TextBlock { FontSize = 11.5, LineHeight = 17.25, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(t, id);
        return t;
    }

    void LayoutRows()
    {
        _rows.Children.Clear(); _rows.RowDefinitions.Clear();
        var list = new List<(TextBlock L, TextBlock V)> { (_cpuL, _cpu), (_memL, _mem) };
        if (_batShown) list.Add((_batL, _bat));
        for (int i = 0; i < list.Count; i++) {
            _rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var (l, v) = list[i];
            // desktop.css .row: 4 px above and below, a 1 px border-top from the second row on (in the row, above the
            // padding: the divider drawn at the row's top); dt and dd sit on one baseline (12 px dt 1 DIP lower than the
            // 13 px dd); the 13 px line is Chromium's 17, not WinUI's 18 (LineTrim)
            double top = 4 + (i > 0 ? 1 : 0);
            v.Margin = new Thickness(0, top, 0, 4 - DesktopLayer.LineTrim(13));
            l.Margin = new Thickness(0, top + 1, 0, 0);
            l.VerticalAlignment = VerticalAlignment.Top; v.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetRow(l, i); Grid.SetColumn(l, 0); Grid.SetRow(v, i); Grid.SetColumn(v, 1);
            _rows.Children.Add(l); _rows.Children.Add(v);
            if (i > 0) {
                var d = i == 1 ? _div1 : _div2;
                d.Height = 1; d.VerticalAlignment = VerticalAlignment.Top;
                Grid.SetRow(d, i); Grid.SetColumnSpan(d, 2);
                _rows.Children.Add(d);
            }
        }
    }

    // ---- what they show ----

    public void SetClock(DeskClock.Parts p, string date)
    {
        if (_hm.Text != p.Hm) _hm.Text = p.Hm;
        if (_ss.Text != p.Ss) _ss.Text = p.Ss;
        string mer = " " + p.Mer;
        if (_mer.Text != mer) _mer.Text = mer;
        if (_date.Text != date) _date.Text = date;
        if (_clockName != p.Text) { _clockName = p.Text; AutomationProperties.SetName(_clock, p.Text); }
    }
    string? _clockName;

    /// Text and visibility set only when they change: a property set to the same value still costs a layout pass (and,
    /// for a name, a UI Automation event) on a widget that reads the same as before.
    static void Text(TextBlock t, string v) { if (t.Text != v) t.Text = v; }
    static void Shown(UIElement e, bool on) { var v = on ? Visibility.Visible : Visibility.Collapsed; if (e.Visibility != v) e.Visibility = v; }

    public void SetStats(DeskStats.View v)
    {
        Text(_cpu, v.Cpu); Text(_mem, v.Mem);
        bool bat = v.Battery != null;
        if (bat) Text(_bat, v.Battery!);
        if (bat != _batShown) { _batShown = bat; LayoutRows(); Paint(_dark, _short); }
        Text(_statsNote, v.Note ?? "");
        Shown(_statsNote, v.Note != null);
    }

    public void SetMc(bool live, string? note)
    {
        string tag = live ? "· live" : "";
        if (_mcLive.Text != tag) _mcLive.Text = tag;   // a Run, not a TextBlock
        Text(_mcNote, note ?? "");
        Shown(_mcNote, note != null);
        string st = live ? "live" : "offline";
        if (AutomationProperties.GetItemStatus(Mc) != st) AutomationProperties.SetItemStatus(Mc, st);
    }

    /// The Mission Control card is there, or not at all: no room, no picture, no element a reader finds. True when it changed.
    public bool SetMcShown(bool on)
    {
        if (on == (Mc.Visibility == Visibility.Visible)) return false;
        Mc.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on && _glassUp) _mcGlass?.Layer.Up(_dark);
        else if (!on) _mcGlass?.Layer.Down();
        return true;
    }

    /// False when the strip already shows these rows (nothing rebuilt, nothing repainted).
    public bool SetStrip(IReadOnlyList<DeskRow> rows, bool test)
    {
        if (DeskStrip.Same(_stripSet ? _stripRows : null, _stripTest, rows, test)) return false;
        _stripSet = true; _stripTest = test;
        _stripRows = rows;
        _stripList.Children.Clear();
        Strip.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _stripCount.Text = rows.Count == 0 ? "" : DeskStrip.Count(rows.Count, test);
        AutomationProperties.SetItemStatus(Strip, rows.Count + (rows.Count == 1 ? " thing" : " things"));
        int n = 0;
        foreach (var r in rows) {
            var g = new Grid { ColumnSpacing = 9 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var pip = new Ellipse { Width = 6, Height = 6, Margin = new Thickness(0, 6, 0, 0), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left, Tag = "pip" };
            var t = new TextBlock { FontSize = 12, LineHeight = 18, TextWrapping = TextWrapping.Wrap, Tag = "row" };
            t.Inlines.Add(new Run { Text = r.Title, FontWeight = FontWeights.Medium });
            t.Inlines.Add(new Run { Text = " — " + r.Reason });
            AutomationProperties.SetAutomationId(t, "desktop.strip.row." + n++);
            AutomationProperties.SetName(t, r.Title + " — " + r.Reason);
            Grid.SetColumn(t, 1);
            g.Children.Add(pip); g.Children.Add(t);
            _stripList.Children.Add(g);
        }
        Paint(_dark, _short);
        return true;
    }

    // ---- hidden: the widgets switch (at once) and a window over a pane (a fade; DESK-092/093/103) ----

    bool _widgetsOn = true;
    readonly Dictionary<string, bool> _covered = new();
    readonly HashSet<string> _faded = new();
    readonly Dictionary<string, Microsoft.UI.Dispatching.DispatcherQueueTimer> _fadeT = new();

    Border[] Panes => new[] { Clock, Stats, Mc, Strip };
    Border? Pane(string key) => Array.Find(Panes, p => (string)p.Tag == key);

    /// Widgets off: every pane hidden in place at once (visibility:hidden: nothing moves).
    public void SetWidgets(bool on)
    {
        _widgetsOn = on;
        foreach (var p in Panes) Apply(p, false, null);
        AutomationProperties.SetItemStatus(Cluster, on ? "widgets on" : "widgets off");
    }

    /// A window over the pane: it takes no clicks at once and fades out over 260 ms; uncovered, it fades in over 560 ms
    /// (desktop.css .pane[data-cover].covered). Opacity only, so the pane keeps its box and nothing else moves. Reduced
    /// motion: no fade. <paramref name="fadedOut"/> runs once a covered pane's fade-out has finished (DESK-103).
    public void SetCovered(string key, bool covered, bool animate, Action<string> fadedOut)
    {
        if (Pane(key) is not { } p) return;
        if ((_covered.TryGetValue(key, out bool was) && was) == covered) return;
        _covered[key] = covered;
        Apply(p, animate, fadedOut);
    }

    /// The pane's fade-out has finished: it is drawn no more.
    public bool FadedOut(string key) => _faded.Contains(key);

    void Apply(Border p, bool animate, Action<string>? fadedOut)
    {
        string key = (string)p.Tag;
        bool covered = _covered.TryGetValue(key, out bool c) && c;
        bool show = _widgetsOn && !covered;
        p.IsHitTestVisible = show;
        AutomationProperties.SetItemType(p, !_widgetsOn ? "widget hidden" : covered ? "widget covered" : "widget");
        if (_fadeT.Remove(key, out var t)) t.Stop();
        if (show) _faded.Remove(key);
        // WinUI's own opacity transition runs on the compositor and hands off from wherever a fade is when it turns
        p.OpacityTransition = animate ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(show ? WidgetCover.FadeInMs : WidgetCover.FadeOutMs) } : null;
        p.Opacity = show ? 1 : 0;
        ShadeWith(p);
        if (show || !covered || fadedOut == null) return;
        if (!animate) { _faded.Add(key); fadedOut(key); return; }
        var ft = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        ft.Interval = TimeSpan.FromMilliseconds(WidgetCover.FadeOutMs); ft.IsRepeating = false;
        ft.Tick += (_, _) => {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
            ft.Stop();
            if (!_fadeT.TryGetValue(key, out var cur) || cur != ft) return;   // uncovered (or covered again) since
            _fadeT.Remove(key);
            _faded.Add(key);
            fadedOut(key);
        };
        _fadeT[key] = ft;
        ft.Start();
    }

    /// The strip may scroll inside what is left of the window height (the heading stays put).
    public void FitHeight(double windowHeight)
    {
        var c = DesktopLayer.ClusterFor(windowHeight);
        double mc = Mc.Visibility == Visibility.Visible ? Mc.ActualHeight + c.Gap : 0;
        Strip.MaxHeight = Math.Max(60, c.MaxHeight - Clock.ActualHeight - Stats.ActualHeight - mc - 2 * c.Gap);
    }

    // ---- the see-through look (look.md SEE-013) ----

    /// Once the layer's window exists: each pane gets its picture and tint (nothing is shown until GlassUp).
    public void Glass(IntPtr hwnd)
    {
        if (Mantle.App.Shell.Glass.DesktopGlass.ElectronLook || _glass.Count > 0) return;
        foreach (var p in Panes) {
            var g = Mantle.App.Shell.Glass.GlassBox.Make("desktop pane " + (string)p.Tag, hwnd, p);
            _glass.Add(g);
            if (p == Mc) _mcGlass = g;
        }
    }
    Mantle.App.Shell.Glass.GlassBox? _mcGlass;
    bool _glassUp;
    public void GlassUp(bool dark)
    {
        _glassUp = true;
        foreach (var g in _glass) if (g != _mcGlass || Mc.Visibility == Visibility.Visible) g.Layer.Up(dark);   // no picture for a card that is not there
    }
    /// Mantle's own wallpaper plays under the panes, or does not any more.
    public void GlassOver(bool on) { foreach (var g in _glass) g.Layer.Over(on); }
    public void GlassDown() { _glassUp = false; foreach (var g in _glass) g.Layer.Down(); }
    /// The window moved or the panes were laid out again: each picture re-reads its place (said only when it moved).
    public void GlassMoved(string why) { foreach (var g in _glass) g.Layer.Moved(why); }
    public void GlassRelease() { foreach (var g in _glass) g.Layer.Release(); _glass.Clear(); _mcGlass = null; _glassUp = false; _shadeEnd = true; }

    // ---- the look ----

    public void Paint(bool dark, bool shortWindow)
    {
        _dark = dark; _short = shortWindow;
        var c = DesktopLayer.ClusterFor(shortWindow ? 700 : 900);
        Cluster.Margin = new Thickness(c.Left, c.Top, 0, 0);
        Cluster.Width = c.Width;
        Cluster.Spacing = c.Gap;
        foreach (var p in new[] { Clock, Stats, Mc, Strip }) {
            // the hairline is drawn INSIDE the pane in Electron (::after, inset 0): here it is the Border's 1 DIP, so the
            // padding gives that DIP back and every pane is exactly as tall as Electron's
            p.Padding = new Thickness(c.Pad.L - 1, c.Pad.T - 1, c.Pad.R - 1, c.Pad.B - 1);
            p.CornerRadius = new CornerRadius(16);   // light: the tile radius; dark: --lg-r-pop (16 too)
            p.Background = _b(dark ? "LgFillPop" : "LgFillFb");   // the fill with no still (GlassBox keeps it for then)
            p.BorderBrush = _b("LgEdgeOut");
        }
        Strip.BorderBrush = dark ? _b("LgEdgeOut") : _b("LgWarnSoft");
        var body = dark ? new FontFamily("Segoe UI Variable Text, Segoe UI Variable, Segoe UI") : TextFont;
        _clock.FontFamily = DisplayFont;
        _clock.FontSize = c.ClockPx; _clock.LineHeight = c.ClockPx; _clock.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        _clock.FontWeight = FontWeights.Light; _clock.Foreground = _b("LgInk");
        _mer.FontSize = Math.Round(c.ClockPx * 0.30, 1); _mer.FontWeight = FontWeights.Medium; _mer.CharacterSpacing = 60; _mer.Foreground = _b("LgInk2");
        _date.FontFamily = body; _date.FontSize = c.DatePx; _date.Margin = new Thickness(0, c.DateTop, 0, -DesktopLayer.LineTrim(c.DatePx)); _date.Foreground = _b("LgInk2");
        foreach (var h in new[] { _statsHead, _mcHead, _stripHead }) {
            h.FontFamily = body; h.FontWeight = dark ? FontWeights.SemiBold : FontWeights.Medium;
            h.CharacterSpacing = dark ? 40 : 90; h.Foreground = _b("LgInk3");
        }
        _stripHead.Foreground = _b("LgWarn");
        _mcLive.Foreground = _b("LgAcc");
        _stripCount.Foreground = _b("LgInk3");
        foreach (var t in new[] { _cpuL, _memL, _batL }) { t.FontFamily = body; t.Foreground = _b("LgInk2"); }
        foreach (var t in new[] { _cpu, _mem, _bat }) { t.FontFamily = body; t.Foreground = _b("LgInk"); }
        foreach (var d in new[] { _div1, _div2 }) d.Background = _b(dark ? "LgDivider" : "LgEdgeOut");
        foreach (var n in new[] { _statsNote, _mcNote }) { n.FontFamily = body; n.FontSize = dark ? 12 : 11.5; n.LineHeight = n.FontSize * 1.5; n.Foreground = _b("LgInk2"); }
        foreach (var child in _stripList.Children)
            if (child is Grid g) foreach (var e in g.Children) {
                if (e is Ellipse pip) pip.Fill = _b("LgWarn");
                else if (e is TextBlock t) { t.FontFamily = body; t.Foreground = _b("LgInk2"); if (t.Inlines.Count > 0) t.Inlines[0].Foreground = _b("LgInk"); }
            }
        foreach (var g in _glass) { g.Sync(); g.Layer.Theme(dark); }   // the fill, padding and hairline just set: under the picture
        ShadeSync();
    }
}
