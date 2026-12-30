using System;
using System.Collections.Generic;
using Mantle.App.Shell.Levitate;
using Mantle.Core.Features.Screenshot;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Mantle.App.Surfaces.Screenshot;

/// <summary>What the bar and the hint show, the same on every monitor (the surface owns the one copy).</summary>
internal sealed record ShotHudState(string Mode, bool Record, bool RecordAvailable, string? RecordWhy, bool TextAvailable, string? TextWhy, string? Warning);

/// <summary>The words of the overlay (ui/screenshot/overlay.js), so the tests and the surface say the same.</summary>
internal static class ShotHudWords
{
    public const string FailedTitle = "Screenshot unavailable", FailedEsc = "Esc closes this";
    public const string TextNoRecord = "Copy text is for screenshots: turn Record off (V) to use it";
    public const string OcrUnknown = "Mantle has not said yet whether Windows' OCR is available";

    static string Why(string? why) => string.IsNullOrWhiteSpace(why) ? "no reason was given" : why;
    public static string NoText(string? why) => "Copy text is unavailable: " + Why(why);
    public static string NoRecord(string? why) => "Recording is unavailable: " + Why(why);

    public static string Hint(string mode, bool record) => (mode, record) switch
    {
        (Shot.Window, false) => "Click a window to capture it \u00B7 Esc to cancel",
        (Shot.Window, true) => "Click a window to record it \u00B7 Esc to cancel",
        (Shot.Full, false) => "Click to capture this screen \u00B7 Esc to cancel",
        (Shot.Full, true) => "Click to record this screen \u00B7 Esc to cancel",
        (Shot.Text, _) => "Drag over text to copy it \u00B7 Esc to cancel",
        (_, true) => "Drag an area to record \u00B7 Esc to cancel",
        _ => "Drag to capture an area \u00B7 Esc to cancel",
    };
}

/// <summary>
/// The islands over one monitor's frozen picture: the mode bar (top centre, 16 px down), the hint under it (72 px down) and the
/// panel shown instead of both when this monitor has no picture. Draws a <see cref="ShotHudState"/> and raises what was pressed;
/// it decides nothing.
/// </summary>
internal sealed partial class ShotHud : Grid
{
    sealed class Item
    {
        public required ButtonBase B; public required Shape[] Lines; public Shape? Dot; public TextBlock? Label;
        public bool Over, Down, On, Dead;
    }

    static SolidColorBrush? _clear;
    static SolidColorBrush Clear => _clear ??= new(default(global::Windows.UI.Color));   // a XAML object: made at its first use, on the UI thread

    readonly OwnedInk _ink;
    readonly ShotIsland _bar, _hint, _failed;
    readonly TextBlock _hintText, _hintGlyph, _failedText;
    readonly Dictionary<string, Item> _items = new();
    readonly List<Item> _all = new();
    bool _quiet;

    public event Action<string>? ModePressed;
    /// The pointer went onto the bar: there is no pick under it.
    public event Action? RecordPressed, ClosePressed, OnIsland;

    public ShotHud(OwnedInk ink, int number, Action<string> log)
    {
        _ink = ink;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Padding = new Thickness(4) };
        row.Children.Add(Mode(Shot.Rect, "shot.mode.rect", "Rectangle", "R", RectIcon));
        row.Children.Add(Mode(Shot.Window, "shot.mode.window", "Window", "W", WindowIcon));
        row.Children.Add(Mode(Shot.Full, "shot.mode.full", "Full screen", "F", FullIcon));
        row.Children.Add(Mode(Shot.Text, "shot.mode.text", "Copy text", "T", TextIcon));
        row.Children.Add(Sep());
        var rec = Make(new ToggleButton(), "shot.record", "Record", RecordIcon, "Record");
        rec.B.Click += (_, _) => RecordPressed?.Invoke();
        _items["record"] = rec;
        row.Children.Add(rec.B);
        row.Children.Add(Sep());
        var x = Make(new Button(), "shot.close", "Cancel", CloseIcon, null);
        x.B.Click += (_, _) => ClosePressed?.Invoke();
        Tip(x.B, "Cancel (Esc)");
        row.Children.Add(x.B);

        _bar = new ShotIsland($"screenshot bar {number}", 20, AutomationControlType.ToolBar, row, log)
        { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 16, 0, 0) };
        AutomationProperties.SetAutomationId(_bar, "shot.bar");
        AutomationProperties.SetName(_bar, "Screenshot mode");
        _bar.TabFocusNavigation = KeyboardNavigationMode.Local;
        // A press that starts on the bar is the bar's: it never starts a pick under it.
        _bar.PointerPressed += (_, e) => e.Handled = true;
        _bar.PointerMoved += (_, e) => e.Handled = true;
        _bar.PointerEntered += (_, _) => OnIsland?.Invoke();

        _hintGlyph = Glyph(12);
        _hintText = new TextBlock { FontSize = 12, FontWeight = FontWeights.Medium, TextWrapping = TextWrapping.Wrap, MaxWidth = 536, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center };
        AutomationProperties.SetAutomationId(_hintText, "shot.hint");
        AutomationProperties.SetLiveSetting(_hintText, AutomationLiveSetting.Polite);
        var hint = new StackPanel { Orientation = Orientation.Horizontal, Padding = new Thickness(12, 5, 12, 6), MinHeight = 28, Spacing = 6 };
        hint.Children.Add(_hintGlyph); hint.Children.Add(_hintText);
        _hint = new ShotIsland($"screenshot hint {number}", 14, AutomationControlType.Group, hint, log)
        { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 72, 0, 0), IsHitTestVisible = false };

        var failed = new StackPanel { Padding = new Thickness(20, 16, 20, 16), Spacing = 6, MaxWidth = 520 };
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        title.Children.Add(Glyph(15));
        title.Children.Add(new TextBlock { Text = ShotHudWords.FailedTitle, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = ink.Of("LvBarInk"), VerticalAlignment = VerticalAlignment.Center });
        _failedText = new TextBlock { FontSize = 13, Foreground = ink.Of("LvBarInk2"), TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(_failedText, "shot.failed.why");
        failed.Children.Add(title); failed.Children.Add(_failedText);
        failed.Children.Add(new TextBlock { Text = ShotHudWords.FailedEsc, FontSize = 12, Foreground = ink.Of("LvBarInk2") });
        _failed = new ShotIsland($"screenshot failed {number}", 14, AutomationControlType.Group, failed, log)
        { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(_failed, "shot.failed");
        AutomationProperties.SetName(_failed, ShotHudWords.FailedTitle);

        Children.Add(_hint); Children.Add(_bar); Children.Add(_failed);
        foreach (var i in _all) Paint(i);
    }

    /// Is this place of the page on the bar?
    public bool OnBar(UIElement page, double x, double y)
    {
        if (_bar.ActualWidth <= 0) return false;
        var p = _bar.TransformToVisual(page).TransformPoint(default);
        return x >= p.X && x < p.X + _bar.ActualWidth && y >= p.Y && y < p.Y + _bar.ActualHeight;
    }

    TextBlock Glyph(double size) => new()
    {
        Text = "\uE7BA", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = size,
        Foreground = _ink.Of("LvBarWarn"), VerticalAlignment = VerticalAlignment.Center,
    };

    // ---- what it shows ----

    public void Show(ShotHudState s)
    {
        foreach (var (mode, i) in _items)
        {
            bool record = mode == "record";
            i.On = record ? s.Record : s.Mode == mode;
            i.Dead = record ? !s.RecordAvailable : mode == Shot.Text && !s.TextAvailable;
            if (i.B is ToggleButton t) t.IsChecked = i.On;                              // the picture of the state, never the click's own flip
            if (record) Tip(i.B, i.Dead ? ShotHudWords.NoRecord(s.RecordWhy) : "Record instead of a screenshot (V)");
            else if (mode == Shot.Text) Tip(i.B, i.Dead ? ShotHudWords.NoText(s.TextWhy) : "Copy text (T)");
            Paint(i);
        }
        string words = s.Warning ?? ShotHudWords.Hint(s.Mode, s.Record);
        if (_hintText.Text != words) _hintText.Text = words;
        _hintText.Foreground = _ink.Of(s.Warning != null ? "LvBarWarn" : "LvBarInk2");
        _hintGlyph.Visibility = s.Warning != null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// Fade the bar and the hint away while a pick is being dragged (120 ms), and back after it.
    public void Quiet(bool on)
    {
        if (on == _quiet) return;
        _quiet = on;
        var fade = LevitateMotion.Reduced() ? null : new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) };
        foreach (var i in new[] { _bar, _hint }) { i.OpacityTransition = fade; i.Opacity = on ? 0 : 1; }
        _bar.IsHitTestVisible = !on;
    }

    /// This monitor has no picture: why, instead of the bar and the hint.
    public void Fail(string? why, double pageHeight)
    {
        bool f = why != null;
        _bar.Visibility = _hint.Visibility = f ? Visibility.Collapsed : Visibility.Visible;
        _failed.Visibility = f ? Visibility.Visible : Visibility.Collapsed;
        if (!f) return;
        _failedText.Text = why!;
        _failed.Measure(new global::Windows.Foundation.Size(560, double.PositiveInfinity));
        _failed.Margin = new Thickness(0, Math.Round(Math.Max(16, pageHeight * .4 - _failed.DesiredSize.Height / 2)), 0, 0);
    }

    public void Fit(double vw) => _hintText.MaxWidth = Math.Max(160, Math.Min(560, vw * .8) - 24);

    public void Settle(UIElement page, double vw, double vh, double scale, bool dark)
    {
        _bar.Settle(page, vw, vh, scale, dark); _hint.Settle(page, vw, vh, scale, dark); _failed.Settle(page, vw, vh, scale, dark);
    }

    public void Theme(bool dark) { _bar.Theme(dark); _hint.Theme(dark); _failed.Theme(dark); }
    public void Down() { _bar.Down(); _hint.Down(); _failed.Down(); foreach (var i in _all) { i.Over = i.Down = false; Paint(i); } }
    public void Release() { _bar.Release(); _hint.Release(); _failed.Release(); }

    // ---- the buttons ----

    ButtonBase Mode(string mode, string id, string name, string key, string icon)
    {
        var i = Make(new ToggleButton(), id, name, icon, name);

        Tip(i.B, $"{name} ({key})");
        i.B.Click += (_, _) => ModePressed?.Invoke(mode);
        _items[mode] = i;
        return i.B;
    }

    /// Enter on a mode button or Record that has the keyboard: WinUI's toggle button leaves Enter alone (a plain button, the X, takes it itself).
    public void Enter(object? focused)
    {
        foreach (var (mode, i) in _items)
            if (ReferenceEquals(i.B, focused)) { if (mode == "record") RecordPressed?.Invoke(); else ModePressed?.Invoke(mode); return; }
    }

    /// The tooltip, which a screen reader says too.
    static void Tip(DependencyObject b, string words) { ToolTipService.SetToolTip(b, words); AutomationProperties.SetHelpText(b, words); }

    Item Make(ButtonBase b, string id, string name, string icon, string? label)
    {
        var art = (Canvas)XamlReader.Load(icon);
        var lines = new List<Shape>();
        foreach (var c in art.Children) if (c is Shape s) { s.StrokeStartLineCap = s.StrokeEndLineCap = PenLineCap.Round; lines.Add(s); }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        row.Children.Add(new Viewbox { Width = 18, Height = 18, Child = art });
        TextBlock? words = null;
        if (label != null)
        {
            words = new TextBlock { Text = label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 1) };
            row.Children.Add(words);
        }
        b.Style = b is ToggleButton ? ToggleStyle : ButtonStyle;
        b.Content = row;
        b.Height = 32;
        if (label == null) b.Width = 32; else b.Padding = new Thickness(12, 0, 12, 0);
        b.AllowFocusOnInteraction = false;                     // a click leaves the keyboard on the page, so Enter still takes the pick
        b.FocusVisualPrimaryBrush = _ink.Of(OwnedInk.AccentKey);
        b.FocusVisualPrimaryThickness = new Thickness(2);
        b.FocusVisualSecondaryThickness = new Thickness(0);
        b.FocusVisualMargin = new Thickness(0);
        AutomationProperties.SetAutomationId(b, id);
        AutomationProperties.SetName(b, name);
        var i = new Item { B = b, Lines = lines.ToArray(), Label = words, Dot = lines.Find(s => s is Ellipse { Tag: "dot" }) };
        b.PointerEntered += (_, _) => { i.Over = true; Paint(i); };
        b.PointerExited += (_, _) => { i.Over = i.Down = false; Paint(i); };
        b.PointerCaptureLost += (_, _) => { i.Down = false; Paint(i); };
        b.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => { i.Down = true; Paint(i); }), true);
        b.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => { i.Down = false; Paint(i); }), true);
        _all.Add(i);
        return i;
    }

    void Paint(Item i)
    {
        string fill = i.Down ? "LvBarFillPressed" : i.On ? "LvBarFillOn" : i.Over ? "LvBarFillHover" : "";
        i.B.Background = fill.Length == 0 ? Clear : _ink.Of(fill);
        var ink = _ink.Of(i.Dead ? "LvBarInk3" : i.On || i.Over ? "LvBarInk" : "LvBarInk2");
        foreach (var s in i.Lines) s.Stroke = ReferenceEquals(s, i.Dot) ? null : ink;
        if (i.Label != null) i.Label.Foreground = ink;
        if (i.Dot is { } d)
        {
            d.Fill = i.On && !i.Dead ? _ink.Of("LgDanger") : ink;
            d.Opacity = i.Dead ? .4 : 1;
            if (d.RenderTransform is not ScaleTransform z) d.RenderTransform = z = new ScaleTransform { CenterX = 3.4, CenterY = 3.4 };
            Grow(z, i.On && !i.Dead ? 1 : .55);
        }
    }

    /// The record dot grows to full with a little spring when it is turned on.
    static void Grow(ScaleTransform z, double to)
    {
        if (Math.Abs(z.ScaleX - to) < .001) return;
        if (LevitateMotion.Reduced() || double.IsNaN(z.ScaleX) || z.ScaleX == 1 && to < 1) { z.ScaleX = z.ScaleY = to; return; }
        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        foreach (var axis in new[] { "ScaleX", "ScaleY" })
        {
            var a = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
            {
                To = to, Duration = TimeSpan.FromMilliseconds(420),
                EasingFunction = new Microsoft.UI.Xaml.Media.Animation.BackEase { Amplitude = .5, EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut },
            };
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(a, z);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(a, axis);
            sb.Children.Add(a);
        }
        sb.Completed += (_, _) => { sb.Stop(); z.ScaleX = z.ScaleY = to; };
        sb.Begin();
    }

    Rectangle Sep() => new() { Width = 1, Height = 20, Fill = _ink.Of("LvBarHair"), Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };

    const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";

    static Style StyleOf(string type) => (Style)XamlReader.Load(
        $"<Style {Ns} TargetType='{type}'><Setter Property='BorderThickness' Value='0'/><Setter Property='Padding' Value='0'/>" +
        "<Setter Property='MinWidth' Value='0'/><Setter Property='MinHeight' Value='0'/><Setter Property='Background' Value='Transparent'/>" +
        "<Setter Property='CornerRadius' Value='16'/><Setter Property='UseSystemFocusVisuals' Value='True'/>" +
        $"<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='{type}'>" +
        "<ContentPresenter Background='{TemplateBinding Background}' CornerRadius='{TemplateBinding CornerRadius}' Padding='{TemplateBinding Padding}' " +
        "HorizontalContentAlignment='Center' VerticalContentAlignment='Center'/></ControlTemplate></Setter.Value></Setter></Style>");

    static Style? _toggle, _button;
    static Style ToggleStyle => _toggle ??= StyleOf("ToggleButton");
    static Style ButtonStyle => _button ??= StyleOf("Button");

    // The icons of ui/screenshot/overlay.html, 20 x 20, 1.4 lines.
    static string Icon(string body) => $"<Canvas {Ns} Width='20' Height='20'>{body}</Canvas>";
    static readonly string RectIcon = Icon("<Rectangle Canvas.Left='2.8' Canvas.Top='4.8' Width='14.4' Height='10.4' RadiusX='1.7' RadiusY='1.7' StrokeThickness='1.4' StrokeDashArray='1.7 1.15'/>");
    static readonly string WindowIcon = Icon("<Rectangle Canvas.Left='2.3' Canvas.Top='3.8' Width='15.4' Height='12.4' RadiusX='2.2' RadiusY='2.2' StrokeThickness='1.4'/><Path StrokeThickness='1.4' Data='M3 7.5H17'/>");
    static readonly string FullIcon = Icon("<Rectangle Canvas.Left='1.8' Canvas.Top='3.3' Width='16.4' Height='11.4' RadiusX='1.9' RadiusY='1.9' StrokeThickness='1.4'/><Path StrokeThickness='1.4' Data='M7.5 16.5H12.5M10 14V16.5'/>");
    static readonly string TextIcon = Icon("<Rectangle Canvas.Left='1.8' Canvas.Top='2.8' Width='16.4' Height='14.4' RadiusX='1.9' RadiusY='1.9' StrokeThickness='1.4' StrokeDashArray='1.7 1.15'/><Path StrokeThickness='1.5' Data='M6.5 7H13.5M10 7V13.5'/>");
    static readonly string RecordIcon = Icon("<Ellipse Canvas.Left='3.05' Canvas.Top='3.05' Width='13.9' Height='13.9' StrokeThickness='1.4'/><Ellipse Tag='dot' Canvas.Left='6.6' Canvas.Top='6.6' Width='6.8' Height='6.8'/>");
    static readonly string CloseIcon = Icon("<Path StrokeThickness='1.5' Data='M6 6L14 14M14 6L6 14'/>");
}
