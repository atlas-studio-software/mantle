using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Features.TopBar;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using VirtualKey = Windows.System.VirtualKey;

namespace Mantle.App.Surfaces.TopBar;

// The dropdowns (TOP-026..082) and their keys (TOP-083..088): ui/topbar/topbar.js's openMenu / renderMenus / activate /
// keydown, drawn in the same window as Electron does (the window grows to the menu through topbar.menuState and
// shrinks back when it closes). The rules are Mantle.Core's TopBarMenu; this half only draws its state and does what
// each step says. Closed, it costs nothing: no element, no timer, no event beyond the titles' own.
internal sealed partial class TopBarSurface
{
    TopBarMenu? _open;
    Canvas _menus = null!;
    Border _away = null!;
    int _fitShown = int.MaxValue;
    int _asked = -1;
    double _workBottom = 10000;   // the primary's work-area bottom in the window, DIP (TOP-073)
    bool _overGames, _peeking, _cropped, _focusDirty;
    DispatcherQueueTimer? _waitT, _hoverT;
    TextBox? _editBox;
    string _editHeard = "";   // the name box's text as the menu last had it (TakeBox)
    sealed class Dd { public Border Box = null!; public FrameworkElement? Shadow, Lip; public ScrollViewer Sv = null!; public StackPanel Rows = null!; public MenuLevel Lv = null!; public double Bottom, Grow; public List<Button?> Btns = new(); }
    readonly List<Dd> _dds = new();

    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);

    void BuildMenus()
    {
        // click-away (TOP-078): a clear layer under the dropdowns, below the bar only, shown while a menu is open
        _away = new Border { Background = ClearBrush(), Margin = new Thickness(0, TopBarRules.BarDip, 0, 0), Visibility = Visibility.Collapsed };
        _away.PointerPressed += (_, _) => CloseAll(false, "a click outside the menu");
        _menus = new Canvas { Visibility = Visibility.Collapsed };   // no background: the bar under it keeps its clicks
        _root.Children.Add(_away);
        _root.Children.Add(_menus);
        _root.PreviewKeyDown += OnKey;
    }

    void InstallMenus()
    {
        if (_test) TraceKeys();   // TopBarSurface.KeyTrace.cs: --test only, a diagnosis
        _win.Activated += (_, e) =>
        {
            if (_priming) return;   // TopBarSurface.cs Prime: the making's one Activate is not the user's
            if (e.WindowActivationState == WindowActivationState.Deactivated) CloseAll(false, "the window lost focus");
            else KeysHomeSoon();   // TopBarSurface.Motion.cs: the menu keys need the focus inside the bar
        };
        _subs.Add(_ctx.On<bool>("topbar.peek", on => { _peeking = on; RefreshTitles(); }));
        InstallPingTest();   // TopBarSurface.PingTest.cs
        InstallTimer();      // TopBarSurface.Timer.cs: the last timer.state
        InstallNotes();      // TopBarSurface.Notes.cs: the last notes.state
        InstallLayouts();    // TopBarSurface.Layouts.cs (lane n-layouts): the last layouts.state
        InstallDragEnd();    // TopBarSurface.Motion.cs
        _subs.Add(_ctx.On<JsonElement>("topbar.state", st =>
        {
            if (st.ValueKind == JsonValueKind.Object && st.TryGetProperty("overGames", out var og) && og.ValueKind is JsonValueKind.True or JsonValueKind.False)
            { _overGames = og.ValueKind == JsonValueKind.True; RefreshTitles(); }
        }));
    }

    /// The titles' items follow the check and peek states without redrawing the bar (their labels do not change).
    void RefreshTitles() { if (_titles.Count > 0) _titles = TopBarModel.Titles(_focus, _menu, _overGames, _peeking, _layouts, _glassWhy); }

    JsonObject? MenuSource() => _menu;

    // ------------------------------------------------------------------ open / close
    int BarCount() => _fitShown < _titles.Count ? _fitShown + 1 : _titles.Count;

    double TitleX(int ti)
    {
        var b = _left.Children.OfType<Button>().FirstOrDefault(x => ti == _fitShown && _fitShown < _titles.Count ? (x.Tag as string) == "more" : (x.Tag as string) == (ti < _titles.Count ? _titles[ti].Key : null));
        if (b == null) return Pad;
        try { return Math.Round(b.TransformToVisual(_root).TransformPoint(default).X); } catch (ArgumentException) { return Pad; }
    }

    /// TOP-029: a press on a title opens its menu; on the open title it closes it and gives the app the keyboard back.
    void OnTitlePress(int ti)
    {
        if (TitleEnabled(ti) == false) { OffPress(_titles[ti]); return; }   // TOP-021: a disabled title opens nothing
        if (_open != null && _open.Stat == null && _open.Ti == ti) { CloseAll(true, "the open title pressed again"); _ctx.Log.Line($"title pressed: {KeyOf(ti)} (closed; refocus)"); return; }
        OpenMenu(ti);
        _ctx.Log.Line($"title pressed: {KeyOf(ti)} ({(_open != null ? "open; " + _open.Top.Items.Count + " rows" : "closed; nothing to open")})");
    }
    /// A title's key by its index; "?" for none. A tool's menu has Ti -1 (TopBarMenu.ForTool): before this guard,
    /// _titles[-1] threw ArgumentOutOfRangeException inside the timer's Click (WinRT hands it to UIA as E_BOUNDS
    /// 0x8000000B; a real click reaches App.UnhandledException, which quits Mantle).
    string KeyOf(int ti) => ti < 0 ? "?" : ti == _fitShown && _fitShown < _titles.Count ? "more" : ti < _titles.Count ? _titles[ti].Key : "?";

    void OpenMenu(int ti)
    {
        if (ti == _fitShown && _fitShown < _titles.Count) { OpenMore(); return; }
        if (ti < 0 || ti >= _titles.Count) return;
        var t = _titles[ti];
        if (!TopBarTitleOff.PressOpens(t)) return;   // TOP-021: a disabled title's menu never opens (callers say why)
        if (t.Source == "uia" && t.Lazy)   // TOP-066: the app opens its own menu
        {
            CloseAll(false, "a lazy UI Automation title");
            _ = Run(new MenuCall("topbar.uiaInvoke", new JsonObject { ["hwnd"] = (MenuSource()?["hwnd"])?.DeepClone(), ["path"] = new JsonArray((JsonNode)JsonValue.Create(t.Pos ?? 0)),
                ["names"] = new JsonArray((JsonNode)JsonValue.Create(t.Label)!), ["expand"] = true }, t.Label), "the app did not open its menu");
            return;
        }
        bool was = _open != null;
        _open = TopBarMenu.ForTitle(ti, t, TitleX(ti));
        _openKey = t.Key;
        PaintTitles();
        RenderMenus();
        if (!was) _ctx.Log.Line($"menu opened: {t.Key} ({_open.Top.Items.Count} rows)");
        if (t.Source == "win32") RefreshLevel(0);   // TOP-061: fresh greyed / checked states
    }

    void OpenMore()
    {
        _open = TopBarMenu.ForMore(_titles, _fitShown, TitleX(_fitShown));
        _openKey = "more";
        PaintTitles();
        RenderMenus();
        _ctx.Log.Line($"menu opened: more ({_open.Top.Items.Count} rows: {string.Join(", ", _open.Top.Items.Select(i => i.Label))})");
    }

    async void RefreshLevel(int level)
    {
        var o = _open;
        var src = MenuSource();
        if (o == null || src == null || level >= o.Stack.Count) return;
        var lv = o.Stack[level];
        var args = new JsonObject { ["hwnd"] = src["hwnd"]?.DeepClone(), ["init"] = new JsonArray(lv.Path.Select(p => (JsonNode)JsonValue.Create(p)).ToArray()) };
        var r = await _ctx.CallAsync("topbar.menus", args);
        if (_open != o || level >= o.Stack.Count || o.Stack[level] != lv) return;
        var reply = r.Ok ? (r.Result.ValueKind == JsonValueKind.Object ? JsonNode.Parse(r.Result.GetRawText()) as JsonObject : null) : new JsonObject { ["ok"] = false, ["reason"] = r.Error };
        TopBarMenu.Refreshed(lv, reply);
        RenderMenus();
    }

    void OpenSub(int level, int i, bool selectFirst)
    {
        if (_open == null || level >= _dds.Count) return;
        var dd = _dds[level];
        double l = dd.Lv.X + 220, rr = l, top = 40;
        if (i < dd.Btns.Count && dd.Btns[i] is { } row)
        {
            try
            {
                var p = row.TransformToVisual(_root).TransformPoint(default);
                l = p.X; rr = p.X + row.ActualWidth; top = p.Y;
            }
            catch (ArgumentException) { }
        }
        var (pushed, title, refresh) = _open.PushSub(level, i, l, rr, top, MenuSource()?["source"]?.GetValue<string>());
        if (title is int ti) { OpenMenu(ti); return; }
        if (!pushed) return;
        if (selectFirst) _open.Move(level + 1, 1);
        RenderMenus();
        _ctx.Log.Line($"submenu opened: {_open.Stack[level].Items[i].Label} (level {level + 1}, {_open.Top.Items.Count} rows)");
        if (refresh) RefreshLevel(level + 1);
    }

    /// TOP-077: the dropdowns go first, then the feature is told (the window shrinks back to the 28 DIP bar).
    void CloseAll(bool refocus, string why)
    {
        if (_open == null) return;
        _open = null; _openKey = null;
        _hoverT?.Stop(); _waitT?.Stop(); _renewT?.Stop(); _editBox = null; _statView = null; _ptBox = null; AppsClosed();
        EdgesDown();
        _menus.Children.Clear(); _dds.Clear(); _menuGlass?.Down();   // the see-through look (look.md SEE-012)
        _menus.Visibility = Visibility.Collapsed; _away.Visibility = Visibility.Collapsed;
        _asked = -1;
        PaintTitles();
        _ = _ctx.CallAsync("topbar.menuState", new JsonObject { ["open"] = false, ["refocus"] = refocus });
        _ctx.Log.Line($"menu closed ({why}; refocus {(refocus ? "yes" : "no")})");
        if (_focusDirty) { _focusDirty = false; Render(); } else Fit();
        NoteWholeSoon();   // a note said while the menu was open
    }

    void PaintTitles()
    {
        foreach (var b in _left.Children.OfType<Button>()) b.Background = IsOpen(b) ? Ib(AutomationProperties.GetAutomationId(b), "LgPress") : ClearBrush();
        foreach (var c in _cells.Values) c.B.Background = IsOpen(c.B) ? Ib(AutomationProperties.GetAutomationId(c.B), "LgPress") : ClearBrush();   // TOP-100: the open stat's pressed wash (islands: fill-2)
        if (_timerBtn != null) _timerBtn.Background = IsOpen(_timerBtn) ? Ib("topbar.tool.timer", "LgPress") : ClearBrush();   // TOP-165: the open timer's pressed wash
    }

    // ------------------------------------------------------------------ steps
    long NowMs => Environment.TickCount64;

    void Do(MenuStep s)
    {
        var o = _open;
        if (o == null) return;
        switch (s.Do)
        {
            case MenuDo.Render: RenderMenus(); break;
            case MenuDo.OpenSub: OpenSub(s.Level, s.Index, s.SelectFirst); break;
            case MenuDo.OpenTitle:
            {
                int n = BarCount();
                int next = TopBarMenu.StepTitle(o.Ti, s.Index, n);
                if (next < 0) return;
                if (TitleEnabled(next) == false) { CloseAll(true, "stepped onto a disabled title"); _ctx.Log.Line($"title step: {KeyOf(next)} is disabled; the open menu closed"); return; }   // TOP-021
                OpenMenu(next);
                if (_open != null && s.SelectFirst && _open.Move(0, 1)) RenderMenus();
                break;
            }
            case MenuDo.Armed:
            {
                RenderMenus();
                var it = o.Stack[s.Level].Items[s.Index];
                _ctx.Log.Line(TopBarMenu.LogArmed(it, true));
                var t = _win.DispatcherQueue.CreateTimer();
                t.Interval = TimeSpan.FromMilliseconds(TopBarMenu.ArmMs); t.IsRepeating = false;
                t.Tick += (_, _) => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; if (_open == o && o.Disarm(it)) { RenderMenus(); _ctx.Log.Line(TopBarMenu.LogArmed(it, false)); } };
                t.Start();
                break;
            }
            case MenuDo.Call:
                CloseAll(s.Refocus, "a pick");
                _ = Run(s.Call!, null);
                break;
            case MenuDo.Close:
                bool names = s.Note != null && s.Index >= 0 && TopBarMenu.NamesLayout(o.Stack[s.Level].Items[s.Index]);
                CloseAll(s.Refocus, s.Refocus ? "Escape" : "closed");
                if (s.Note != null)
                {
                    _ctx.Log.Line("menu note: " + TopBarMenu.LogNote(s.Note, _test, names)); SetNote(s.Note, names);
                }
                break;
            case MenuDo.Commit:
                var c = o.Commit();
                if (c == null && o.Edit != null) { RenderMenus(); break; }   // TOP-167: a bad timer length keeps the box with its reason
                CloseAll(true, "the name box's Enter");
                if (c != null) _ = Run(c, null);
                break;
        }
    }

    /// Runs one pick's command; a refusal shows on the strip (TOP-081).
    async System.Threading.Tasks.Task Run(MenuCall c, string? dflt)
    {
        var r = await _ctx.CallAsync(c.Verb, c.Args);
        bool ok = r.Ok; string? reason = r.Error; bool dry = false;
        if (r.Ok && r.Result.ValueKind == JsonValueKind.Object)
        {
            var x = r.Result;
            if (x.TryGetProperty("ok", out var k) && k.ValueKind == JsonValueKind.False) ok = false;
            reason = x.TryGetProperty("reason", out var rv) && rv.ValueKind == JsonValueKind.String ? rv.GetString() : x.TryGetProperty("error", out var ev) && ev.ValueKind == JsonValueKind.String ? ev.GetString() : null;
            dry = x.TryGetProperty("dryRun", out var d) && d.ValueKind == JsonValueKind.True;
            if (c.Verb == "topbar.overGames" && x.TryGetProperty("overGames", out var og)) { _overGames = og.ValueKind == JsonValueKind.True; RefreshTitles(); }
        }
        if (!ok && reason == null && dflt != null) reason = dflt;
        var note = TopBarMenu.ResultNote(c.Label, ok, reason, dry);
        _ctx.Log.Line(TopBarMenu.LogPick(c, ok, note, dry, _test));
        if (note != null) SetNote(note, TopBarMenu.NamesLayout(c));
    }

    // ------------------------------------------------------------------ keys (TOP-082..088)
    static string? KeyName(VirtualKey k) => k switch
    {
        VirtualKey.Escape => "Escape", VirtualKey.Down => "ArrowDown", VirtualKey.Up => "ArrowUp", VirtualKey.Right => "ArrowRight",
        VirtualKey.Left => "ArrowLeft", VirtualKey.Enter => "Enter", VirtualKey.Space => " ",
        >= VirtualKey.A and <= VirtualKey.Z => ((char)('a' + (k - VirtualKey.A))).ToString(),
        >= VirtualKey.Number0 and <= VirtualKey.Number9 => ((char)('0' + (k - VirtualKey.Number0))).ToString(),
        _ => null,
    };

    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (_open == null) return;
        var name = KeyName(e.Key);
        if (AppsKey(e, name)) return;   // TOP-133: App power's rows and panels (TopBarSurface.Apps.cs)
        if (PingKey(e, name)) return;   // TOP-091: the ping test's name box first (TopBarSurface.PingTest.cs)
        if (_open.Edit != null && _editBox != null && e.OriginalSource == _editBox && name is not ("Enter" or "Escape")) return;   // typing into the box
        if (name == null) return;
        TakeBox();
        _ctx.Log.Line($"key: {(name == " " ? "Space" : name)}");
        Do(_open.Key(name, NowMs, _focus, MenuSource()));
        e.Handled = true;
    }

    /// WinUI raises TextChanged some time after the text has changed, so an Enter (or a redraw) that comes straight after the
    /// last letter would still have the text before it: a quick typist's name was saved short, or refused as empty. The
    /// menu takes the box's own text first; not when the menu changed it itself since (Key's digits), which stands.
    void TakeBox()
    {
        if (_editBox is not { } box || _open?.Edit is not { } ed || !ReferenceEquals(box.Tag, ed.Item) || ed.Value != _editHeard) return;
        _editHeard = box.Text;
        _open.Edit = (ed.Item, _editHeard);
    }

    // ------------------------------------------------------------------ drawing
    void RenderMenus()
    {
        TakeBox();
        var o = _open;
        if (o != null) NoteWholeDown();   // the menu needs the room under the strip
        if (o?.Stat != null) { RenderStatMenu(o); return; }   // TopBarSurface.Stats.cs
        _statView = null; AppsClosed();
        foreach (var d in _dds) d.Lv.Scroll = d.Sv.VerticalOffset;   // TOP-079: each level keeps its scroll
        // the name box keeps its caret over a redraw (a theme change, another row's state)
        (int At, int Len)? caret = _editBox is { } eb && o?.Edit is { } oe && eb.Text == oe.Value ? (eb.SelectionStart, eb.SelectionLength) : null;
        _menus.Children.Clear(); _dds.Clear(); _editBox = null;
        if (o == null) return;
        _menus.Visibility = Visibility.Visible; _away.Visibility = Visibility.Visible;
        double vis = _root.ActualWidth > 0 ? _root.ActualWidth : 1280;
        var inf = new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
        for (int level = 0; level < o.Stack.Count; level++)
        {
            var lv = o.Stack[level];
            var dd = MakeDropdown(o, lv, level);
            _menus.Children.Add(dd.Box);
            dd.Box.Measure(inf);
            double w = dd.Box.DesiredSize.Width, h = dd.Box.DesiredSize.Height;
            double left = TopBarMenu.Left(level, lv.X, w, vis, lv.FlipX);
            var (top, maxH) = TopBarMenu.FitDown(level, lv.Y ?? TopBarMenu.DdTop, h, _workBottom);
            if (maxH is double m) dd.Box.MaxHeight = m;
            Canvas.SetLeft(dd.Box, left); Canvas.SetTop(dd.Box, top);
            dd.Bottom = top + Math.Min(h, maxH ?? h);
            _dds.Add(dd);
        }
        _menus.UpdateLayout();
        _menuGlass?.Placed(_dark);   // each level's picture lined up where its box rests
        foreach (var dd in _dds)
        {
            Edges(dd);   // TOP-187/188: the shadow under it, or the lip on it (TopBarSurface.Edges.cs)
            if (dd.Lv.Scroll > 0) dd.Sv.ChangeView(null, dd.Lv.Scroll, null, true);
            KeepSelVisible(dd);
        }
        if (_editBox != null) { _editBox.Focus(FocusState.Programmatic); _editBox.SelectionStart = caret?.At ?? _editBox.Text.Length; _editBox.SelectionLength = caret?.Len ?? 0; }
        NotifyMain();
        Reveal();
    }

    void KeepSelVisible(Dd dd)
    {
        if (dd.Lv.Sel < 0 || dd.Lv.Sel >= dd.Btns.Count || dd.Btns[dd.Lv.Sel] is not { } row) return;
        double rowTop;
        try { rowTop = row.TransformToVisual(dd.Rows).TransformPoint(default).Y; } catch (ArgumentException) { return; }
        if (TopBarMenu.KeepVisible(rowTop, row.ActualHeight, dd.Sv.VerticalOffset, dd.Sv.ViewportHeight, dd.Sv.ExtentHeight) is double y)
            dd.Sv.ChangeView(null, y, null, true);
    }

    Dd MakeDropdown(TopBarMenu o, MenuLevel lv, int level)
    {
        var dd = new Dd { Lv = lv, Rows = new StackPanel() };
        for (int i = 0; i < lv.Items.Count; i++) { var (el, btn) = MakeRow(o, lv, level, i); dd.Rows.Children.Add(el); dd.Btns.Add(btn); }
        if (lv.Info != null) dd.Rows.Children.Add(Info(lv.Info, lv.Bad, $"topbar.menu.{level}.info"));
        if (lv.Items.Count == 0 && lv.Info == null) dd.Rows.Children.Add(Info(TopBarMenu.Empty, false, $"topbar.menu.{level}.info"));
        dd.Sv = new ScrollViewer { Content = dd.Rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled, IsTabStop = false };
        dd.Box = new Border
        {
            // TOP-188: dark is Helm's menu (padding 4, min width 180); light 5 / 220
            Child = dd.Sv, Padding = new Thickness(_dark ? 4 : 5), MinWidth = _dark ? 180 : 220, MaxWidth = 420, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Dbl("LgR", 8)), Background = MenuFace(), BorderBrush = Br("LgEdgeOut"),
        };
        _menuGlass?.Dress(level, dd.Box);   // the desktop still and the tint inside the box (look.md SEE-012)
        AutomationProperties.SetAutomationId(dd.Sv, $"topbar.menu.{level}");   // a Border has no automation peer; the ScrollViewer has
        AutomationProperties.SetName(dd.Sv, level == 0 ? (o.Tool is { } tool ? tool : o.IsMore ? "More menus" : KeyOf(o.Ti)) : "Submenu");   // a tool's menu: its tool ("timer")
        lv.Shown = true;
        return dd;
    }

    /// TOP-187 --hud-face: light dropdowns are three layers of --lg-fill-strong, drawn as one fill of the composite
    /// alpha (1 - (1 - a)^3: #B8 white reads #F9); dark: --lg-fill-pop (no picture under it yet, TOP-184).
    Brush MenuFace()
    {
        if (_dark || Tok("LgFillStrong") is not SolidColorBrush one) return Br("LgFillPop");
        var c = one.Color;
        c.A = (byte)Math.Round(255 * (1 - Math.Pow(1 - c.A / 255.0, 3)));
        return new SolidColorBrush(c);
    }

    TextBlock Info(string text, bool bad, string id)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 380, FontSize = _dark ? 12 : 11.5, FontFamily = TextFont, Padding = _dark ? new Thickness(10, 5, 10, 4) : new Thickness(8, 5, 8, 4), Foreground = Br(bad ? "LgWarn" : "LgInk3") };
        AutomationProperties.SetAutomationId(t, id);
        AutomationProperties.SetName(t, text);
        return t;
    }

    (FrameworkElement El, Button? Btn) MakeRow(TopBarMenu o, MenuLevel lv, int level, int i)
    {
        var it = lv.Items[i];
        if (it.T == "sep") return (new Border { Height = 1, Margin = _dark ? new Thickness(6, 4, 6, 4) : new Thickness(8, 4, 8, 4), Background = Br(_dark ? "LgDivider" : "LgSunk") }, null);
        if (it.T == "info") return (Info(it.Label ?? "", it.Bad, $"topbar.menu.{level}.{i}"), null);
        bool armed = o.Armed is { } a && ReferenceEquals(a.Item, it);
        var (label, check, key, arrow, off) = TopBarMenu.Row(it, armed);
        var b = (Button)XamlReader.Load($"<Button {Ns} Height='24' Padding='6,0,8,0' HorizontalAlignment='Stretch' HorizontalContentAlignment='Stretch' BorderThickness='0' ClickMode='Release' IsTabStop='False' UseSystemFocusVisuals='False'>"
            + "<Button.Template><ControlTemplate TargetType='Button'><Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='6' Padding='{TemplateBinding Padding}'>"
            + "<ContentPresenter Content='{TemplateBinding Content}' Foreground='{TemplateBinding Foreground}' VerticalAlignment='Center' HorizontalAlignment='Stretch'/></Border></ControlTemplate></Button.Template></Button>");
        if (_dark) { b.Height = double.NaN; b.MinHeight = 30; b.Padding = new Thickness(10, 5, 10, 5); }   // TOP-188: rows >= 30 px, 5 / 10 padding
        var g = new Grid { ColumnSpacing = _dark ? 10 : 6 };
        foreach (var wd in new[] { new GridLength(16), new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(12) }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = wd });
        // TOP-188: dark greys a disabled row by its opacity, light by its ink
        if (off && _dark) g.Opacity = Dbl("LgDisabled", 0.45);
        string ink = armed ? "LgWarn" : off && !_dark ? "LgInk3" : "LgInk";
        TextBlock T(string s, int col, string br, double size)
        {
            var t = new TextBlock { Text = s, FontFamily = TextFont, FontSize = size, Foreground = Br(br), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(t, col); g.Children.Add(t); return t;
        }
        bool editing = o.Edit is { } ed && ReferenceEquals(ed.Item, it);
        T(check, 0, off && !_dark ? "LgInk3" : "LgInk2", _dark ? 12 : 11).HorizontalAlignment = HorizontalAlignment.Center;
        if (editing)
        {
            // TOP-042/082: the name box, typed in the menu itself
            var box = new TextBox { Text = o.Edit!.Value.Value, MaxLength = it.MaxLength ?? 40, PlaceholderText = it.Placeholder ?? "Name it, e.g. Work", MinWidth = 150, FontSize = 12, IsSpellCheckEnabled = false };
            NameBoxLook(box);   // TOP-200 (TopBarSurface.Edges.cs)
            AutomationProperties.SetName(box, it.Act == "timerCustom" ? "Timer length" : "Layout name");
            AutomationProperties.SetAutomationId(box, "topbar.menu.namebox");
            NoClearButton(box);
            box.Tag = it;
            box.TextChanged += (_, _) => { if (_editBox == box) TakeBox(); };   // a box of an earlier drawing says nothing any more
            Grid.SetColumn(box, 1); g.Children.Add(box);
            _editBox = box; _editHeard = o.Edit!.Value.Value;
        }
        else T(label, 1, ink, _dark ? 13 : 12.5);
        T(key, 2, "LgInk3", _dark ? 12 : 11.5).Margin = new Thickness(18, 0, 0, 0);
        T(arrow, 3, "LgInk3", _dark ? 11 : 10).HorizontalAlignment = HorizontalAlignment.Right;
        b.Content = g;
        RowFace(b, i == lv.Sel || editing, i == lv.Sel && o.Stack.Count > level + 1);   // TOP-188 (TopBarSurface.Edges.cs)
        b.Foreground = Br(ink);
        AutomationProperties.SetAutomationId(b, $"topbar.menu.{level}.{i}");
        AutomationProperties.SetName(b, label);
        MenuRole(b, it.Items != null ? "Opens a submenu" : null);   // TOP-003
        if (off) b.IsEnabled = false;
        if (it.Checked) AutomationProperties.SetItemStatus(b, it.Radio ? "radio checked" : "checked");
        int li = level, ri = i;
        b.Click += (_, _) => { if (_open == o) Do(o.Activate(li, ri, NowMs, _focus, MenuSource())); };
        if (!off) DragPick(b, () => { if (_open == o) Do(o.Activate(li, ri, NowMs, _focus, MenuSource())); });   // press on a title, release here
        b.PointerEntered += (_, _) => Hover(o, li, ri);
        if (_dark && !off) b.RegisterPropertyChangedCallback(Microsoft.UI.Xaml.Controls.Primitives.ButtonBase.IsPressedProperty, (_, _) => { if (_open == o) RowFace(b, lv.Sel == ri, b.IsPressed || lv.Sel == ri && o.Stack.Count > li + 1); });
        return (b, b);
    }

    /// TOP-071: hovering selects the row and closes deeper levels; a row with a submenu opens it after 110 ms.
    void Hover(TopBarMenu o, int level, int i)
    {
        if (_open != o || level >= o.Stack.Count) return;
        var lv = o.Stack[level];
        if (lv.Sel == i) return;
        lv.Sel = i;
        bool deeper = o.Stack.Count > level + 1;
        if (deeper) o.Stack.RemoveRange(level + 1, o.Stack.Count - level - 1);
        if (deeper || o.Edit != null) RenderMenus();
        else if (level < _dds.Count) for (int k = 0; k < _dds[level].Btns.Count; k++) if (_dds[level].Btns[k] is { } b) b.Background = k == i ? Br("LgHover") : ClearBrush();   // in place: no rebuild per hover
        _hoverT?.Stop();
        if (lv.Items[i].Items == null) return;
        _hoverT ??= _win.DispatcherQueue.CreateTimer();
        _hoverT.Interval = TimeSpan.FromMilliseconds(TopBarMenu.HoverSubMs); _hoverT.IsRepeating = false;
        _hoverT.Tick -= HoverTick; _hoverT.Tick += HoverTick;
        _hoverAt = (o, lv, i);
        _hoverT.Start();
    }
    (TopBarMenu O, MenuLevel Lv, int I)? _hoverAt;
    void HoverTick(DispatcherQueueTimer t, object _)
    {
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
        if (_hoverAt is not { } h || _open != h.O || h.Lv.Sel != h.I) return;
        int level = h.O.Stack.IndexOf(h.Lv);
        if (level >= 0) OpenSub(level, h.I, false);
    }

    // ------------------------------------------------------------------ the window follows the menu (TOP-073..076)
    async void NotifyMain()
    {
        int want = TopBarMenu.WindowHeight(_dds.Select(d => Math.Max(d.Bottom, d.Grow)));   // Grow: the room App power's rows ask for ahead
        if (want == _asked) return;   // hover and re-renders at the same height
        _asked = want;
        var o = _open;
        var r = await _ctx.CallAsync("topbar.menuState", new JsonObject { ["open"] = true, ["height"] = want });
        bool ok = r.Ok && !(r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("ok", out var k) && k.ValueKind == JsonValueKind.False);
        if (!ok && _open == o)
        {
            _asked = -1;
            string? why = r.Ok && r.Result.TryGetProperty("reason", out var rv) ? rv.GetString() : r.Error;
            SetNote(TopBarMenu.CannotShow(why));
        }
    }

    /// TOP-075: a dropdown reaching past the window's bottom waits unseen until the window has grown; after 1.5 s it
    /// shows anyway and the strip says why (TOP-076).
    void Reveal()
    {
        if (_open == null) return;
        AppsRoom();
        int waiting = 0;
        foreach (var d in _dds)
        {
            bool fits = d.Bottom <= _height + 0.5 || _open.GaveUp;
            d.Box.Opacity = fits ? 1 : 0;
            if (d.Shadow != null) d.Shadow.Opacity = d.Box.Opacity;
            if (d.Lip != null) d.Lip.Opacity = d.Box.Opacity;
            d.Box.IsHitTestVisible = fits;
            if (fits) PopIn(d);   // TOP-080 (TopBarSurface.Motion.cs)
            if (!fits) waiting++;
        }
        if (waiting == 0) { _waitT?.Stop(); return; }
        if (_waitT is { IsRunning: true }) return;
        _waitT ??= _win.DispatcherQueue.CreateTimer();
        _waitT.Interval = TimeSpan.FromMilliseconds(TopBarMenu.WaitMs); _waitT.IsRepeating = false;
        _waitT.Tick -= WaitedTooLong; _waitT.Tick += WaitedTooLong;
        _waitT.Start();
    }
    void WaitedTooLong(DispatcherQueueTimer t, object _)
    {
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
        if (_open == null || _dds.All(d => d.Bottom <= _height + 0.5)) return;
        double need = _dds.Max(d => d.Bottom);
        _open.GaveUp = true;
        Reveal();
        SetNote(TopBarMenu.CutOff(need, _height));
    }

    /// The window region from an earlier crop (TOP-218) would clip a grown window: it goes once the window is as tall as asked.
    void Uncrop(int gotH, int wantH)
    {
        if (gotH > wantH) { _cropped = true; return; }
        if (_cropped) { SetWindowRgn(_hwnd, IntPtr.Zero, true); _cropped = false; }
    }
}
