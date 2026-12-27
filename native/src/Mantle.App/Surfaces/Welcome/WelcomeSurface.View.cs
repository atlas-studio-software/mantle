using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Clipboard;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Welcome;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Mantle.App.Surfaces.Welcome;

/// <summary>
/// The card (ui/welcome/index.html + welcome.css) in the floating look: a head with the three steps and Skip, one of three
/// panels, and Back, "n of 3" and Next. All three panels are made with the window, so the card is as tall as the tallest and
/// never changes size between steps; a step only swaps which one is seen. Every word is WelcomeCards' or WelcomeFlow's, set as
/// text; every ink is an LvBar* token through <see cref="OwnedInk"/>, repainted in place.
/// UIA: welcome.panel (a dialog), welcome.step.0..2, welcome.chip, welcome.skip, welcome.title, welcome.lead, welcome.item.*,
/// welcome.key.*, welcome.corners, welcome.way.*, welcome.restore, welcome.restore.note, welcome.foot, welcome.error,
/// welcome.back, welcome.count, welcome.next.
/// </summary>
internal sealed partial class WelcomeSurface
{
    const double PadX = 28, PadTop = 18, PadBottom = 20, DragH = 54, Slide = 10;

    WelcomeFlow _flow = new();
    Grid _root = null!, _stage = null!;
    Border _panel = null!;
    LauncherGrid _panelGrid = null!;
    Grid _body = null!;
    ScrollViewer _scroll = null!;
    OwnedInk _ink = null!;
    SolidColorBrush _clear = null!, _ink1 = null!, _ink2 = null!, _ink3 = null!, _warn = null!, _accent = null!, _accentOn = null!, _sunk = null!, _hover = null!, _press = null!, _hair = null!, _strong = null!;
    readonly List<(ClipButton Button, Border Tick)> _steps = new();
    readonly List<StackPanel> _cards = new();
    readonly List<TextBlock> _titles = new();
    Border _chip = null!, _cornersBox = null!;
    TextBlock _count = null!, _error = null!, _restoreNote = null!;
    ClipButton _skip = null!, _back = null!, _next = null!, _restore = null!;
    int _seen = -1;

    void ViewGone()
    {
        _steps.Clear(); _cards.Clear(); _titles.Clear();
        _seen = -1; _ring = false; _drag = null;
    }

    IEnumerable<ClipButton> Buttons()
    {
        foreach (var s in _steps) yield return s.Button;
        yield return _skip; yield return _restore; yield return _back; yield return _next;
    }

    // ---- small parts ----

    static TextBlock Text(string text, double size, Brush ink, bool strong = false, double line = 0)
    {
        var t = new TextBlock { Text = text, FontSize = size, Foreground = ink, TextWrapping = TextWrapping.Wrap };
        if (strong) t.FontWeight = FontWeights.SemiBold;
        if (line > 0) t.LineHeight = line;
        return t;
    }

    static T Id<T>(T e, string id, string? name = null) where T : DependencyObject
    {
        AutomationProperties.SetAutomationId(e, id);
        if (name != null) AutomationProperties.SetName(e, name);
        return e;
    }

    static void Put(TextBlock t, string text) { if (t.Text != text) t.Text = text; }
    static void Seen(UIElement e, bool on) { var v = on ? Visibility.Visible : Visibility.Collapsed; if (e.Visibility != v) e.Visibility = v; }

    Border Cap(string key, double size = 12, double pad = 7) => new()
    {
        MinWidth = 16, Padding = new Thickness(pad, 1, pad, 1), CornerRadius = new CornerRadius(5), Background = _sunk, VerticalAlignment = VerticalAlignment.Center,
        BorderBrush = _hair, BorderThickness = new Thickness(1, 1, 1, 2),
        Child = new TextBlock { Text = key, FontSize = size, Foreground = _ink1, TextAlignment = TextAlignment.Center },
    };

    ClipButton Btn(string id, string text, Action run, Brush ink, Brush rest, Brush over, Brush down, bool strong = false, bool small = false)
    {
        var t = new TextBlock { Text = text, FontSize = small ? 12.5 : 13, Foreground = ink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (strong) t.FontWeight = FontWeights.SemiBold;
        return new ClipButton(id, text, t, run, rest, over, down)
        {
            MinHeight = small ? 28 : 32, Padding = new Thickness(small ? 12 : 14, 0, small ? 12 : 14, 0), CornerRadius = new CornerRadius(8),
            IsTabStop = true, UseSystemFocusVisuals = false,
        };
    }

    static void Word(ClipButton b, string text, string? tip = null)
    {
        if (b.Children[0] is TextBlock t) Put(t, text);
        if (AutomationProperties.GetName(b) != text) AutomationProperties.SetName(b, text);
        if (tip == null || AutomationProperties.GetHelpText(b) == tip) return;
        AutomationProperties.SetHelpText(b, tip);
        ToolTipService.SetToolTip(b, tip);
    }

    /// A failure or a new line is read out even when the keyboard is elsewhere.
    static void Say(TextBlock t) =>
        (FrameworkElementAutomationPeer.FromElement(t) ?? FrameworkElementAutomationPeer.CreatePeerForElement(t))?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);

    // ---- the window's content ----

    void Build()
    {
        ViewGone();
        _ink = new OwnedInk(_dark, _ctx.Log.Line);
        _clear = new SolidColorBrush(default);
        _ink1 = _ink.Of("LvBarInk"); _ink2 = _ink.Of("LvBarInk2"); _ink3 = _ink.Of("LvBarInk3"); _warn = _ink.Of("LvBarWarn");
        _accent = _ink.Of(OwnedInk.AccentKey); _accentOn = _ink.Of(OwnedInk.AccentOnKey);
        _sunk = _ink.Of("LvBarFillOn"); _hover = _ink.Of("LvBarFillHover"); _press = _ink.Of("LvBarFillPressed"); _strong = _ink.Of("LvBarFillStrong");
        _hair = _ink.Of("LvBarHair");

        // ---- the head: the steps, the test chip, Skip
        var steps = new LauncherStack(AutomationControlType.Group) { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(-6, 0, 0, 0) };
        Id(steps, "welcome.steps", "Steps");
        for (int i = 0; i < WelcomeCards.Count; i++)
        {
            int to = i;
            var tick = new Border { Width = 22, Height = 3, CornerRadius = new CornerRadius(2), Background = _strong, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var b = new ClipButton("welcome.step." + i, WelcomeCards.Cards[i].Step, tick, () => Did(_flow.Go(to, "step")), _clear, _hover, _press)
            { Width = 34, Height = 24, CornerRadius = new CornerRadius(6), IsTabStop = true, UseSystemFocusVisuals = false };
            _steps.Add((b, tick));
            steps.Children.Add(b);
        }
        _chip = new Border { Padding = new Thickness(7, 1, 7, 2), CornerRadius = new CornerRadius(6), Background = _sunk, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Child = Id(Text(WelcomeCards.TestChip, 11, _ink1), "welcome.chip") };
        _skip = Btn("welcome.skip", WelcomeCards.Skip, () => Did(_flow.SkipAll()), _ink1, _clear, _hover, _press);
        Word(_skip, WelcomeCards.Skip, WelcomeCards.SkipTitle);
        _skip.Margin = new Thickness(0, 0, -10, 0);
        var head = Columns(steps, _chip, null, _skip);
        head.Margin = new Thickness(0, 0, 0, 14);

        // ---- the three panels
        _stage = new Grid();
        AutomationProperties.SetLiveSetting(_stage, AutomationLiveSetting.Polite);
        _cards.Add(Changed()); _cards.Add(KeysCard()); _cards.Add(BackCard());
        foreach (var c in _cards) { c.Opacity = 0; c.IsHitTestVisible = false; _stage.Children.Add(c); }
        _scroll = new ScrollViewer { Content = _stage, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, IsTabStop = false, Margin = new Thickness(-PadX, 0, -PadX, 0) };
        _stage.Margin = new Thickness(PadX, 0, PadX, 0);

        // ---- the foot
        _error = Id(Text("", 12.5, _warn), "welcome.error");
        _error.Margin = new Thickness(0, 10, 0, 0);
        AutomationProperties.SetLiveSetting(_error, AutomationLiveSetting.Assertive);
        _back = Btn("welcome.back", WelcomeCards.Back, () => Did(_flow.GoBack()), _ink1, _clear, _hover, _press);
        _back.Margin = new Thickness(-14, 0, 0, 0);
        _next = Btn("welcome.next", WelcomeCards.Next, () => Did(_flow.NextOrFinish()), _accentOn, _accent, _ink.Of(OwnedInk.AccentKey, 0.9), _ink.Of(OwnedInk.AccentKey, 0.8), strong: true);
        _next.MinWidth = 92;
        _count = Id(Text("", 12, _ink2), "welcome.count");
        _count.HorizontalAlignment = HorizontalAlignment.Center; _count.VerticalAlignment = VerticalAlignment.Center;
        var foot = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        _back.HorizontalAlignment = HorizontalAlignment.Left; _next.HorizontalAlignment = HorizontalAlignment.Right;
        foot.Children.Add(_back); foot.Children.Add(_count); foot.Children.Add(_next);

        _body = new Grid { Padding = new Thickness(PadX, PadTop, PadX, PadBottom), TabFocusNavigation = Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Cycle };
        foreach (var h in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) _body.RowDefinitions.Add(new RowDefinition { Height = h });
        int row = 0;
        foreach (var part in new FrameworkElement[] { head, _scroll, _error, foot }) { Grid.SetRow(part, row++); _body.Children.Add(part); }

        // ---- the island: the Levitate layers, then the content
        var cr = new CornerRadius(Radius);
        _lev = new LevitatePanel("welcome", cr);
        _panelGrid = new LauncherGrid(AutomationControlType.Pane) { CornerRadius = cr, Background = new SolidColorBrush(default) };
        foreach (var l in _lev.Layers) _panelGrid.Children.Add(l);
        _panelGrid.Children.Add(_body);
        _panelGrid.PointerEntered += (_, _) => _lev?.Hover(true);
        _panelGrid.PointerExited += (_, _) => _lev?.Hover(false);
        _panelGrid.PointerPressed += DragStart; _panelGrid.PointerMoved += DragMove;                          // WelcomeSurface.Keys.cs
        _panelGrid.PointerReleased += DragEnd; _panelGrid.PointerCaptureLost += DragEnd;
        Id(_panelGrid, "welcome.panel");
        AutomationProperties.SetIsDialog(_panelGrid, true);
        _panel = new Border
        {
            Width = WelcomeHost.CardW, CornerRadius = cr, Child = _panelGrid,
            Margin = new Thickness(Room.Left, Room.Top, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        };
        _shadow = new Image { Stretch = Stretch.Fill, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        _root = new Grid { Background = new SolidColorBrush(default) };
        _root.Children.Add(_shadow); _root.Children.Add(_panel);
        _root.PreviewKeyDown += OnKey;
    }

    /// One row: each part takes its own width, null takes what is left.
    static Grid Columns(params FrameworkElement?[] parts)
    {
        var g = new Grid();
        for (int i = 0; i < parts.Length; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = parts[i] == null ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            if (parts[i] is not { } p) continue;
            Grid.SetColumn(p, i);
            g.Children.Add(p);
        }
        return g;
    }

    StackPanel Card(int i)
    {
        var card = WelcomeCards.Cards[i];
        var s = new StackPanel();
        var title = Id(Text(card.Title, 21, _ink1, strong: true), "welcome.title");
        title.FontFamily = (FontFamily)Application.Current.Resources["LvFontDisplay"];
        title.Margin = new Thickness(0, 0, 0, 8);
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        _titles.Add(title);
        s.Children.Add(title);
        if (card.Lead is { } lead) s.Children.Add(Id(Text(lead, 13.5, _ink2, line: 20), "welcome.lead"));
        return s;
    }

    /// Two columns, the second taking what is left.
    static Grid Two(FrameworkElement a, FrameworkElement b, double gap)
    {
        var g = new Grid { ColumnSpacing = gap };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(b, 1);
        g.Children.Add(a); g.Children.Add(b);
        return g;
    }

    // ---- card 1: what changed ----

    StackPanel Changed()
    {
        var s = Card(0);
        var list = new StackPanel { Spacing = 16, Margin = new Thickness(0, 26, 0, 20) };
        foreach (var it in WelcomeCards.Items)
        {
            var words = new StackPanel { Padding = new Thickness(0, 2, 0, 0) };
            words.Children.Add(Id(Text(it.Name, 13, _ink1, strong: true, line: 19), "welcome.item." + it.Icon));
            words.Children.Add(Text(it.Text, 13, _ink2, line: 19));
            var plate = new Border { Width = 56, Height = 44, CornerRadius = new CornerRadius(8), Background = _sunk, VerticalAlignment = VerticalAlignment.Top, Child = Art(it.Icon) };
            AutomationProperties.SetAccessibilityView(plate, AccessibilityView.Raw);
            list.Children.Add(Two(plate, words, 14));
        }
        s.Children.Add(list);
        s.Children.Add(Id(Text(WelcomeCards.NetworkFoot, 12, _ink2, line: 17), "welcome.foot"));
        return s;
    }

    Rectangle Rect(double x, double y, double w, double h, double r, Brush? fill, Brush? line = null, double thick = 0)
    {
        var b = new Rectangle { Width = w + thick, Height = h + thick, RadiusX = r, RadiusY = r, Fill = fill, Stroke = line, StrokeThickness = thick };
        Canvas.SetLeft(b, x - thick / 2); Canvas.SetTop(b, y - thick / 2);
        return b;
    }

    /// A small screen with the part it speaks of in the accent (index.html's art).
    Canvas Art(string which)
    {
        var c = new Canvas { Width = 40, Height = 30, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        c.Children.Add(Rect(1.5, 1.5, 37, 27, 4, null, _ink3, 1.25));
        if (which == "bar") c.Children.Add(Rect(11, 21.5, 18, 4, 2, _accent));
        else if (which == "top") c.Children.Add(Rect(4.5, 4.5, 31, 3, 1.5, _accent));
        else { c.Children.Add(Rect(10.5, 9.5, 19, 11, 3, null, _accent, 1.25)); c.Children.Add(Rect(13, 12, 9, 2, 1, _accent)); }
        return c;
    }

    // ---- card 2: the keys ----

    StackPanel KeysCard()
    {
        var s = Card(1);
        var list = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        for (int i = 0; i < WelcomeCards.Keys.Count; i++)
        {
            var k = WelcomeCards.Keys[i];
            var caps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, MinWidth = 148, VerticalAlignment = VerticalAlignment.Center };
            foreach (var one in k.Keys) caps.Children.Add(Cap(one));
            var what = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Orientation = Orientation.Horizontal, Spacing = 8 };
            what.Children.Add(Text(k.What, 13, _ink1));
            if (k.Note is { } note) { var n = Text(note, 12, _ink2); n.VerticalAlignment = VerticalAlignment.Center; what.Children.Add(n); }
            var row = Two(caps, what, 0);
            row.MinHeight = 34;
            var line = new LauncherGrid(AutomationControlType.Group) { BorderBrush = _hair, BorderThickness = new Thickness(0, 0, 0, i < WelcomeCards.Keys.Count - 1 ? 1 : 0) };
            Id(line, "welcome.key." + i, string.Join("+", k.Keys) + ": " + k.What + (k.Note == null ? "" : ". " + k.Note));
            line.Children.Add(row);
            list.Children.Add(line);
        }
        s.Children.Add(list);
        _cornersBox = Id(new Border { Margin = new Thickness(0, 12, 0, 14), Padding = new Thickness(14, 12, 14, 12), CornerRadius = new CornerRadius(10), Background = _sunk }, "welcome.corners");
        s.Children.Add(_cornersBox);
        s.Children.Add(Text(WelcomeCards.KeysFoot, 12, _ink2, line: 17));
        DrawCorners();
        return s;
    }

    /// The hot corners as they are set now (WEL-032..034): made again only when corners.state says so.
    void DrawCorners()
    {
        var v = _flow.Corners;
        var art = new Canvas { Width = 88, Height = 56, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAccessibilityView(art, AccessibilityView.Raw);
        art.Children.Add(Rect(1.5, 1.5, 85, 53, 6, null, _ink3, 1.25));
        var words = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Text(WelcomeCards.CornersTitle, 13, _ink1, strong: true, line: 19));
        foreach (var l in v.Lines)
        {
            if (l.Key == "off") { words.Children.Add(Id(Text(l.Action, 13, _ink1, line: 19), "welcome.corner.off")); continue; }
            var t = Id(Text("", 13, _ink1, line: 19), "welcome.corner." + l.Key);
            t.Inlines.Add(new Run { Text = l.Name + " " });
            t.Inlines.Add(new Run { Text = l.Action, FontWeight = FontWeights.SemiBold });
            words.Children.Add(t);
            art.Children.Add(Rect((l.Key[1] == 'l' ? 6 : 82) - 3.5, (l.Key[0] == 't' ? 6 : 50) - 3.5, 7, 7, 3.5, _accent));
        }
        if (v.How is { } how) words.Children.Add(Text(how, 12, _ink1, line: 17));
        _cornersBox.Child = Two(art, words, 16);
    }

    // ---- card 3: switching back ----

    StackPanel BackCard()
    {
        var s = Card(2);
        var list = new StackPanel { Spacing = 14, Margin = new Thickness(0, 16, 0, 0) };
        int n = 0;
        foreach (var w in _flow.Ways)
        {
            var circle = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = _sunk, VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = (++n).ToString(System.Globalization.CultureInfo.InvariantCulture), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = _ink1, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            var words = new StackPanel();
            words.Children.Add(Text(w.Name, 13, _ink1, strong: true, line: 19));
            words.Children.Add(Id(Way(w), "welcome.way." + (n - 1)));
            if (w.Action == "restore")
            {
                _restore = Btn("welcome.restore", WelcomeCards.RestoreLabel, () => Did(_flow.RestoreClick()), _ink1, _sunk, _strong, _press, small: true);
                _restore.HorizontalAlignment = HorizontalAlignment.Left; _restore.Margin = new Thickness(0, 6, 0, 0);
                _restoreNote = Id(Text("", 12.5, _ink2, line: 18), "welcome.restore.note");
                _restoreNote.Margin = new Thickness(0, 6, 0, 0);
                AutomationProperties.SetLiveSetting(_restoreNote, AutomationLiveSetting.Assertive);
                words.Children.Add(_restore); words.Children.Add(_restoreNote);
            }
            list.Children.Add(Two(circle, words, 12));
        }
        s.Children.Add(list);
        return s;
    }

    /// One way's sentence, with its keycaps in the line where it has them.
    FrameworkElement Way(WelcomeWay w)
    {
        if (w.Keys == null && w.Code == null) return Text(w.Text + (w.After == null ? "" : " " + w.After), 13, _ink2, line: 19);
        var t = new RichTextBlock { FontSize = 13, Foreground = _ink2, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = false, IsTabStop = false };
        var p = new Paragraph();
        p.Inlines.Add(new Run { Text = w.Text + " " });
        if (w.Keys is { } keys)
        {
            var caps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, Margin = new Thickness(0, 1, 0, -5) };
            foreach (var k in keys) caps.Children.Add(Cap(k, 11.5, 6));
            p.Inlines.Add(new InlineUIContainer { Child = caps });
        }
        if (w.Code is { } code) p.Inlines.Add(new Run { Text = code, Foreground = _ink1 });
        if (w.After is { } after) p.Inlines.Add(new Run { Text = " " + after });
        t.Blocks.Add(p);
        AutomationProperties.SetName(t, w.Text + " " + (w.Keys == null ? w.Code : string.Join("+", w.Keys)) + (w.After == null ? "" : " " + w.After));
        return t;
    }

    // ---- drawing what the flow says ----

    void Draw()
    {
        var steps = _flow.Steps();
        for (int i = 0; i < _steps.Count; i++)
        {
            var (b, tick) = _steps[i];
            var ink = steps[i].Current ? _accent : i < _flow.Index ? _ink3 : _strong;
            if (!ReferenceEquals(tick.Background, ink)) tick.Background = ink;
            if (AutomationProperties.GetName(b) != steps[i].AriaLabel)
            {
                AutomationProperties.SetName(b, steps[i].AriaLabel);
                ToolTipService.SetToolTip(b, steps[i].Title);
            }
            string state = steps[i].Current ? "Current step" : "";
            if (AutomationProperties.GetItemStatus(b) != state) AutomationProperties.SetItemStatus(b, state);
        }
        Seen(_chip, _flow.ChipVisible);
        Seen(_back, _flow.BackVisible);
        Put(_count, _flow.Counter);
        Word(_next, _flow.Primary, _flow.PrimaryTitle);
        Put(_error, _flow.Error); Seen(_error, _flow.Error.Length > 0);
        bool done = _flow.Restore == RestoreState.Done, failed = _flow.Restore == RestoreState.Failed;
        Seen(_restore, !done);
        if (_restore.On != _flow.RestoreEnabled) _restore.On = _flow.RestoreEnabled;
        Word(_restore, done ? WelcomeCards.RestoreLabel : _flow.RestoreText);
        string note = done ? _flow.RestoreText : _flow.RestoreAlert ?? "";
        Put(_restoreNote, note); Seen(_restoreNote, note.Length > 0);
        var noteInk = failed ? _warn : _ink2;
        if (!ReferenceEquals(_restoreNote.Foreground, noteInk)) _restoreNote.Foreground = noteInk;
        if (_seen == _flow.Index) return;
        int was = _seen;
        _seen = _flow.Index;
        for (int i = 0; i < _cards.Count; i++)
        {
            bool on = i == _seen;
            _cards[i].Opacity = on ? 1 : 0; _cards[i].IsHitTestVisible = on;
            Seen(_cards[i], on);
            _titles[i].SetValue(AutomationProperties.AutomationIdProperty, on ? "welcome.title" : "welcome.title.other");
        }
        AutomationProperties.SetName(_panelGrid, _flow.Card.Title);
        AutomationProperties.SetHelpText(_panelGrid, _flow.Card.Lead ?? "");
        _scroll.ChangeView(null, 0, null, true);
        if (was < 0) return;
        double from = _seen > was ? Slide : -Slide;
        var tracks = new Track[] { new("opacity", 0, 1, WelcomeFlow.SlideMaxMs, 0, LevitateTokens.Ease), new("translateX", from, 0, WelcomeFlow.SlideMaxMs, 0, LevitateTokens.Ease) };
        if (LevitateMotion.Reduced()) tracks = Mantle.Core.Look.Levitate.Motion.Reduce(tracks);
        LevitateMotion.Play(_cards[_seen], tracks, null, 0.5, 0.5);
        Say(_titles[_seen]);
    }

    /// The height the tallest card needs, at the text size Windows is set to.
    void Measure()
    {
        double w = WelcomeHost.CardW - 2 * PadX, tallest = 0;
        foreach (var c in _cards)
        {
            var was = c.Visibility;
            c.Visibility = Visibility.Visible;
            c.Measure(new global::Windows.Foundation.Size(w, double.PositiveInfinity));
            tallest = Math.Max(tallest, c.DesiredSize.Height);
            c.Visibility = was;
        }
        double rest = PadTop + PadBottom;
        foreach (FrameworkElement part in _body.Children.Cast<FrameworkElement>())
        {
            if (ReferenceEquals(part, _scroll)) continue;
            part.Measure(new global::Windows.Foundation.Size(w, double.PositiveInfinity));
            rest += part.DesiredSize.Height;
        }
        _need = Math.Ceiling(tallest + rest);
        _stage.InvalidateMeasure(); _body.InvalidateMeasure();
    }

    // ---- what a press asks for ----

    void Did(WelcomeStep step)
    {
        if (_win == null || _closing) return;
        if (!Guarded("could not be drawn", () => { Draw(); FocusOn(step.Focus); })) return;
        if (step.Ask == WelcomeAsk.Done) Answer(step.How!);
        else if (step.Ask == WelcomeAsk.Restore) PutBack();
    }

    /// Only ever from the button: the same command as the bar's own menu.
    async void PutBack()
    {
        int open = _seq;
        var r = await _ctx.CallAsync("shell.restore");
        if (open != _seq || _win == null) return;
        var step = _flow.RestoreAnswer(r.Ok, r.Error);
        Guarded("could not be drawn", () => { Draw(); Fit(); Say(_restoreNote); FocusOn(step.Focus); });
    }

    void FocusOn(string? what)
    {
        if (what == null || !_takeKeys || !_shown || _win == null) return;
        ClipButton? b = what switch
        {
            "next" => _next, "restore" => _restore,
            _ when what.StartsWith("step:", StringComparison.Ordinal) && int.TryParse(what.AsSpan(5), out int i) && i >= 0 && i < _steps.Count => _steps[i].Button,
            _ => null,
        };
        b?.Focus(_ring ? FocusState.Keyboard : FocusState.Programmatic);
    }
}
