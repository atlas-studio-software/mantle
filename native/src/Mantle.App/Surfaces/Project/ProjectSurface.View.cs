using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Clipboard;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Project;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Mantle.App.Surfaces.Project;

/// <summary>
/// The pop-up's content (ui/project/index.html + project.css in the floating look): the head ("Project", or the question and
/// its seconds), the four choices with one plate that springs to the chosen one, the question (a line that runs out, Revert
/// and Keep changes), one note, and the way to Windows' own Cast panel.
/// Every ink is an LvBar* token through <see cref="OwnedInk"/>, repainted in place. A state draws only what changed.
/// UIA: project.panel (a dialog), project.title, project.count, project.list, project.row.&lt;mode&gt;, project.text,
/// project.revert, project.keep, project.note, project.cast.
/// </summary>
internal sealed partial class ProjectSurface
{
    const double RowH = 44, RowGap = 2;

    Grid _root = null!;
    Border _panel = null!, _plate = null!, _drain = null!;
    LauncherGrid _panelGrid = null!;
    StackPanel _body = null!, _ask = null!;
    Grid _listBox = null!;
    TextBlock _title = null!, _count = null!, _text = null!, _note = null!;
    ClipButton _revert = null!, _keep = null!, _cast = null!;
    OwnedInk _ink = null!;
    SolidColorBrush _clear = null!, _inkBrush = null!, _ink2 = null!, _ink3 = null!, _warn = null!, _accent = null!, _accentOn = null!, _sunk = null!, _press = null!;
    readonly List<ProjectRowView> _rows = new();
    string _phase = "closed", _drained = "";
    string? _sel, _trouble;
    bool _busy, _plateSet;

    void ViewGone()
    {
        _rows.Clear();
        _phase = "closed"; _drained = ""; _sel = _trouble = null; _busy = _plateSet = false;
    }

    static TextBlock Words(string id, double size, Brush ink, bool strong = false)
    {
        var t = new TextBlock { FontSize = size, Foreground = ink, TextWrapping = TextWrapping.Wrap };
        if (strong) t.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        AutomationProperties.SetAutomationId(t, id);
        return t;
    }

    static void Put(TextBlock t, string? text) { if (t.Text != (text ?? "")) t.Text = text ?? ""; }
    static void Seen(UIElement e, bool on) { var v = on ? Visibility.Visible : Visibility.Collapsed; if (e.Visibility != v) e.Visibility = v; }

    void Build()
    {
        ViewGone();
        _ink = new OwnedInk(_dark, _ctx.Log.Line);
        _clear = new SolidColorBrush(default);
        _inkBrush = _ink.Of("LvBarInk"); _ink2 = _ink.Of("LvBarInk2"); _ink3 = _ink.Of("LvBarInk3"); _warn = _ink.Of("LvBarWarn");
        _accent = _ink.Of(OwnedInk.AccentKey); _accentOn = _ink.Of(OwnedInk.AccentOnKey);
        _sunk = _ink.Of("LvBarFillOn"); _press = _ink.Of("LvBarFillPressed");
        var hover = _ink.Of("LvBarFillHover"); var strong = _ink.Of("LvBarFillStrong");

        _title = Words("project.title", 14, _inkBrush, strong: true);
        _count = Words("project.count", 12, _ink3);
        _count.VerticalAlignment = VerticalAlignment.Center;
        var head = new Grid { Padding = new Thickness(4, 2, 4, 8), ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_count, 1);
        head.Children.Add(_title); head.Children.Add(_count);

        // ---- the four choices over the one plate
        _plate = new Border { Height = RowH, VerticalAlignment = VerticalAlignment.Top, CornerRadius = new CornerRadius(8), Background = hover, Opacity = 0, IsHitTestVisible = false };
        ElementCompositionPreview.SetIsTranslationEnabled(_plate, true);
        var list = new LauncherStack(AutomationControlType.List) { Spacing = RowGap };
        AutomationProperties.SetAutomationId(list, "project.list");
        AutomationProperties.SetName(list, "How to use your displays");
        foreach (var m in ProjectCore.Modes) { var r = Row(m); _rows.Add(r); list.Children.Add(r); }
        _listBox = new Grid();
        _listBox.Children.Add(_plate); _listBox.Children.Add(list);

        // ---- the question
        _text = Words("project.text", 13, _ink2);
        _text.Margin = new Thickness(0, 0, 0, 10);
        AutomationProperties.SetLiveSetting(_text, AutomationLiveSetting.Polite);
        _drain = new Border { Height = 2, CornerRadius = new CornerRadius(1), Background = _accent };
        var track = new Border { Height = 2, CornerRadius = new CornerRadius(1), Background = strong, Child = _drain, Margin = new Thickness(0, 0, 0, 12) };
        AutomationProperties.SetAccessibilityView(track, AccessibilityView.Raw);
        _revert = Big("project.revert", ProjectCore.Revert, _inkBrush, () => Finish(false), _sunk, strong, _press);
        _keep = Big("project.keep", ProjectCore.Keep, _accentOn, () => Finish(true), _accent, _ink.Of(OwnedInk.AccentKey, 0.9), _ink.Of(OwnedInk.AccentKey, 0.8), strong: true);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(_revert); buttons.Children.Add(_keep);
        _ask = new StackPanel { Padding = new Thickness(4, 0, 4, 6), Visibility = Visibility.Collapsed };
        _ask.Children.Add(_text); _ask.Children.Add(track); _ask.Children.Add(buttons);

        _note = Words("project.note", 12, _ink3);
        _note.Margin = new Thickness(4, 8, 4, 2);
        _note.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(_note, AutomationLiveSetting.Polite);

        // ---- Windows' own Cast panel
        var castInk = _ink.Of("LvBarInk3");
        var art = new Canvas { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
        foreach (var spec in Mantle.App.Surfaces.Bar.QuickSettings.QsPanel.CastPaths)
        {
            bool fill = spec[0] == 'F';
            var path = (UIElement)XamlReader.Load("<Path xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Data='" + Mantle.App.Surfaces.Bar.QuickSettings.QsPanel.Norm(spec[2..]) + "'"
                + (fill ? "/>" : " StrokeThickness='1.3' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round'/>"));
            path.SetValue(fill ? Shape.FillProperty : Shape.StrokeProperty, castInk);
            art.Children.Add(path);
        }
        var castText = new TextBlock { Text = ProjectCore.Cast, FontSize = 12, Foreground = castInk, VerticalAlignment = VerticalAlignment.Center };
        var castFace = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        castFace.Children.Add(art); castFace.Children.Add(castText);
        _cast = new ClipButton("project.cast", ProjectCore.Cast, castFace, CastNow, _clear, hover, _press)
        { Padding = new Thickness(8, 10, 8, 6), CornerRadius = new CornerRadius(8), IsTabStop = true, UseSystemFocusVisuals = true };
        ToolTipService.SetToolTip(_cast, ProjectCore.CastTip);
        AutomationProperties.SetHelpText(_cast, ProjectCore.CastTip);
        _castBox = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        _castBox.Children.Add(new Border { Height = 1, Margin = new Thickness(4, 0, 4, 2), Background = _ink.Of("LvBarHair") });
        _castBox.Children.Add(_cast);

        _body = new StackPanel { Width = ProjectCore.CardW, Padding = new Thickness(12, 12, 12, 8) };
        foreach (var part in new UIElement[] { head, _listBox, _ask, _note, _castBox }) _body.Children.Add(part);

        // ---- the island: the Levitate layers, then the content
        var cr = new CornerRadius(Radius);
        _lev = new LevitatePanel("project", cr);
        _panelGrid = new LauncherGrid(AutomationControlType.Pane) { CornerRadius = cr, Background = new SolidColorBrush(default) };
        foreach (var l in _lev.Layers) _panelGrid.Children.Add(l);
        _panelGrid.Children.Add(new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, IsTabStop = false });
        _panelGrid.PointerEntered += (_, _) => _lev?.Hover(true);
        _panelGrid.PointerExited += (_, _) => _lev?.Hover(false);
        AutomationProperties.SetAutomationId(_panelGrid, "project.panel");
        AutomationProperties.SetName(_panelGrid, "Project");
        AutomationProperties.SetIsDialog(_panelGrid, true);
        _panel = new Border
        {
            Width = ProjectCore.CardW, CornerRadius = cr, Child = _panelGrid,
            Margin = new Thickness(Room.Left, Room.Top, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        };
        _shadow = new Image { Stretch = Stretch.Fill, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        _root = new Grid { Background = new SolidColorBrush(default) };    // the shadow's room takes a press: a click outside
        _root.Children.Add(_shadow); _root.Children.Add(_panel);
        _root.PointerPressed += (_, e) =>
        {
            if (!_shown) return;
            var at = e.GetCurrentPoint(_panel).Position;
            if (at.X >= 0 && at.Y >= 0 && at.X < _panel.ActualWidth && at.Y < _panel.ActualHeight) return;
            e.Handled = true;
            Close("blur");
        };
        // MEASURE46
        foreach (var (ev, n) in new[] { (UIElement.PointerPressedEvent, "pressed"), (UIElement.PointerReleasedEvent, "released"), (UIElement.PointerCanceledEvent, "cancelled"), (UIElement.PointerCaptureLostEvent, "capture lost") })
            _root.AddHandler(ev, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) => _ctx.Log.Line($"measure46: {n} at {e.GetCurrentPoint(_root).Position} on {(e.OriginalSource as FrameworkElement)?.GetType().Name}")), true);
        _root.AddHandler(UIElement.TappedEvent, new Microsoft.UI.Xaml.Input.TappedEventHandler((_, e) => _ctx.Log.Line($"measure46: tapped at {e.GetPosition(_root)}")), true);
        _root.PreviewKeyDown += OnKey;                                     // ProjectSurface.Keys.cs
    }

    StackPanel _castBox = null!;

    static ClipButton Big(string id, string name, Brush ink, Action run, Brush rest, Brush over, Brush down, bool strong = false)
    {
        var t = new TextBlock { Text = name, FontSize = 13, Foreground = ink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (strong) t.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        return new ClipButton(id, name, t, run, rest, over, down)
        { Height = 30, MinWidth = 84, Padding = new Thickness(14, 0, 14, 0), CornerRadius = new CornerRadius(8), IsTabStop = true, UseSystemFocusVisuals = true };
    }

    // ---- a choice ----

    ProjectRowView Row(ProjectMode m)
    {
        string id = m.Id;
        var r = new ProjectRowView
        {
            Id = id, Select = () => Move("to", id), Pick = () => Pick(id),
            Height = RowH, ColumnSpacing = 10, Padding = new Thickness(6, 0, 10, 0), CornerRadius = new CornerRadius(8), Background = _clear,
            IsTabStop = false, UseSystemFocusVisuals = false, IsDoubleTapEnabled = false,   // the plate is the mark; two quick clicks are two clicks
        };
        r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        r.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        r.Art = new Canvas { Width = 30, Height = 16 };
        r.Plate = new Border { Width = 38, Height = 30, CornerRadius = new CornerRadius(8), Background = _sunk, Child = r.Art, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAccessibilityView(r.Plate, AccessibilityView.Raw);
        r.Label = new TextBlock { Text = m.Label, FontSize = 13, Foreground = _inkBrush };
        r.Why = new TextBlock { FontSize = 11.5, Foreground = _ink3, TextTrimming = TextTrimming.CharacterEllipsis, Visibility = Visibility.Collapsed };
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(r.Label); words.Children.Add(r.Why);
        r.Now = new TextBlock { Text = "Now", FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = _accent, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        Grid.SetColumn(words, 1); Grid.SetColumn(r.Now, 2);
        r.Children.Add(r.Plate); r.Children.Add(words); r.Children.Add(r.Now);
        AutomationProperties.SetAutomationId(r, "project.row." + id);
        AutomationProperties.SetName(r, m.Label);
        r.PointerMoved += (_, _) => { if (_phase == "choose" && !r.Off && _sel != id) Move("to", id); };
        r.PointerPressed += (_, _) => { if (_phase == "choose" && !r.Off) r.Background = _press; };
        r.PointerReleased += (_, _) => r.Background = _clear;
        r.PointerExited += (_, _) => r.Background = _clear;
        r.PointerCanceled += (_, _) => r.Background = _clear;
        r.Tapped += (_, e) => { e.Handled = true; Pick(id); };           // a grey one answers with its reason
        return r;
    }

    /// The four layouts as two little screens (project.js ICONS, 30 x 16), in the ink of the plate they sit on.
    static void Art(Canvas c, string id, Brush ink)
    {
        c.Children.Clear();
        void Box(double x, double w, bool full, double opacity = 1)
        {
            double half = full ? 0 : 0.6;                                  // SVG draws a stroke on the edge, XAML inside it
            var b = new Rectangle { Width = w + 2 * half, Height = 8 + 2 * half, RadiusX = 1.2, RadiusY = 1.2, Opacity = opacity };
            if (full) b.Fill = ink; else { b.Stroke = ink; b.StrokeThickness = 1.2; }
            Canvas.SetLeft(b, x - half); Canvas.SetTop(b, 4 - half);
            c.Children.Add(b);
        }
        Line Stroke(double x1, double y1, double x2, double y2)
        {
            var l = new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = ink, StrokeThickness = 1.2 };
            c.Children.Add(l);
            return l;
        }
        switch (id)
        {
            case "internal": Box(3, 11, true); Box(16, 11, false, 0.45); break;
            case "clone": Box(3, 11, true); Box(16, 11, true); Stroke(14.4, 8, 15.6, 8); break;
            case "extend": Box(3, 24, false); Stroke(15, 4, 15, 12).StrokeDashArray = new DoubleCollection { 1.6 / 1.2, 1.4 / 1.2 }; break;
            default: Box(3, 11, false, 0.45); Box(16, 11, true); break;
        }
    }

    // ---- drawing a state ----

    void Redraw() { if (_win != null) Guarded("could not be drawn", () => { Draw(); Fit(); }); }

    void Draw()
    {
        JsonElement st = _state;
        string was = _phase;
        _phase = Str(st, "phase") ?? "choose";
        string? sel = Str(st, "sel");
        bool asking = _phase == "confirm", choosing = _phase is "choose" or "applying";
        Put(_title, Str(st, "title"));
        Put(_count, asking && Int(st, "left") is { } s ? s + " s" : "");
        Seen(_listBox, !asking); Seen(_castBox, !asking); Seen(_ask, asking);

        if (st.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array)
            foreach (var row in rows.EnumerateArray())
                foreach (var r in _rows)
                    if (r.Id == Str(row, "id")) DrawRow(r, new ProjectRow(r.Id, Str(row, "label") ?? "", Str(row, "help") ?? "", Yes(row, "disabled"), Str(row, "why"), Yes(row, "current"), Yes(row, "sel")));
        MovePlate(sel, choosing);
        bool moved = sel != _sel || _phase != was;
        _sel = sel;

        if (asking)
        {
            string? text = Str(st, "text");
            bool said = _text.Text.Length > 0;
            Put(_text, text);
            Drain(st);
            if (!said || _phase != was) Say(_text);                        // once: a reader is not told every second
        }
        else { Put(_text, ""); _drained = ""; }

        string? note = Str(st, "note"), why = note;
        bool warn = Yes(st, "noteWarn");
        if (_phase != was || note != null && warn) _trouble = null;
        if (_trouble != null) (why, warn) = (_trouble, true);
        else if (_noKeyboard && !warn) (why, warn) = (NoKeyboard, true);
        bool news = !string.IsNullOrEmpty(why) && why != _note.Text;
        Put(_note, why);
        var ink = warn ? _warn : _ink3;
        if (!ReferenceEquals(_note.Foreground, ink)) _note.Foreground = ink;
        Seen(_note, !string.IsNullOrEmpty(why));
        if (news && _shown) Say(_note);

        if (moved && _shown) { if (_phase != was) _root.UpdateLayout(); FocusNow(); }   // a button just shown takes the focus only once it is laid out
    }

    void DrawRow(ProjectRowView r, ProjectRow row)
    {
        r.Selected = row.Sel;
        r.IsTabStop = row.Sel && !row.Disabled;
        var was = r.Drawn;
        if (was == row) return;
        r.Drawn = row;
        r.Off = row.Disabled;
        if (was != null && was with { Sel = row.Sel } == row) return;      // only the plate moved
        r.Label.Foreground = row.Disabled ? _ink3 : _inkBrush;
        Put(r.Why, row.Disabled ? row.Why : "");
        Seen(r.Why, row.Disabled && !string.IsNullOrEmpty(row.Why));
        Seen(r.Now, row.Current);
        r.Plate.Background = row.Current ? _accent : _sunk;
        r.Art.Opacity = row.Disabled ? 0.55 : 1;
        Art(r.Art, row.Id, row.Current ? _accentOn : row.Disabled ? _ink3 : _inkBrush);
        string tip = row.Disabled ? row.Why ?? row.Help : row.Help;
        ToolTipService.SetToolTip(r, tip);
        AutomationProperties.SetHelpText(r, tip);
        AutomationProperties.SetItemStatus(r, row.Current ? "Now" : "");
    }

    /// The one plate goes to the chosen row on a spring that a new choice can turn round; at once the first time and with
    /// reduced motion.
    void MovePlate(string? sel, bool on)
    {
        int at = -1;
        for (int i = 0; i < _rows.Count; i++) if (_rows[i].Id == sel) at = i;
        double op = on && at >= 0 ? 1 : 0;
        if (_plate.Opacity != op) _plate.Opacity = op;
        if (at < 0 || (sel == _sel && _plateSet)) return;
        var v = ElementCompositionPreview.GetElementVisual(_plate);
        float y = (float)(at * (RowH + RowGap));
        if (!_plateSet || !_shown || LevitateMotion.Reduced())
        {
            v.StopAnimation("Translation");
            v.Properties.InsertVector3("Translation", new Vector3(0, y, 0));
        }
        else
        {
            var a = v.Compositor.CreateSpringVector3Animation();
            a.FinalValue = new Vector3(0, y, 0);
            a.DampingRatio = 0.86f;
            a.Period = TimeSpan.FromMilliseconds(70);
            v.StartAnimation("Translation", a);
        }
        _plateSet = true;
    }

    /// The line that runs out with the helper's count: started once for each question, from what is left of the 15 s.
    void Drain(JsonElement st)
    {
        if (!st.TryGetProperty("confirm", out var c) || c.ValueKind != JsonValueKind.Object) return;
        string token = Str(c, "token") ?? "";
        if (_drained == token + "@" + _id) return;
        _drained = token + "@" + _id;
        double left = Math.Clamp(Int(c, "leftMs") ?? 0, 1, ProjectCore.KeepMs);
        var v = ElementCompositionPreview.GetElementVisual(_drain);
        v.CenterPoint = default;                                           // it runs out to the left
        var a = v.Compositor.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(0, (float)(left / ProjectCore.KeepMs));
        a.InsertKeyFrame(1, 0, v.Compositor.CreateLinearEasingFunction());
        a.Duration = TimeSpan.FromMilliseconds(left);
        v.StartAnimation("Scale.X", a);
    }

    static void Say(TextBlock t) =>
        (FrameworkElementAutomationPeer.FromElement(t) ?? FrameworkElementAutomationPeer.CreatePeerForElement(t))?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);

    // ---- what a press does: one command at a time; a refusal is said in the note ----

    /// What a click on this element does, for the clicks of the window's first moments (EarlyClicks): the same as its Tapped.
    static Action? Pressable(DependencyObject e) => e switch { ProjectRowView r => r.Pick, ClipButton b => b.Run, _ => null };

    void Pick(string id) => Ask("project.pick", new JsonObject { ["mode"] = id });
    void Finish(bool keep) => Ask(keep ? "project.keep" : "project.revert", new JsonObject());
    void CastNow() => Ask("project.cast", new JsonObject());

    async void Ask(string cmd, JsonObject args)
    {
        if (_busy || !_shown) return;
        _busy = true;
        int id = _id;
        var r = await _ctx.CallAsync(cmd, args);
        if (id != _id) return;                                             // another open has its own
        _busy = false;
        if (!r.Ok) Trouble(r.Error);
    }

    void Trouble(string? why)
    {
        if (!_shown || _win == null || _phase == "closed") return;
        if (Yes(_state, "noteWarn")) return;                               // the feature already says it
        _trouble = ProjectCore.PlainError(why);
        Redraw();
    }
}
