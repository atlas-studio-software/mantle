using System;
using System.Collections.Generic;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;

namespace Mantle.App.Surfaces.TaskManagerWindow;

/// <summary>
/// The task manager's small drawing parts, one set for the shell, the table and every page: words, glyphs, buttons, ticks and
/// switches. Every colour is a Levitate token through one <see cref="OwnedInk"/>, so a theme change repaints them in place.
/// </summary>
internal sealed class TaskUi
{
    public const string Icons = "Segoe Fluent Icons, Segoe MDL2 Assets";
    public const string GlyphMin = "\uE921", GlyphMax = "\uE922", GlyphBack = "\uE923", GlyphClose = "\uE8BB", GlyphFind = "\uE721",
        GlyphNav = "\uE700", GlyphMore = "\uE712", GlyphDown = "\uE70D", GlyphUp = "\uE70E", GlyphRight = "\uE76C", GlyphTick = "\uE73E", GlyphRun = "\uE710";

    readonly Dictionary<(string Key, double Opacity), SolidColorBrush> _brushes = new();
    readonly Dictionary<string, WeakReference<FrameworkElement>> _anchors = new(StringComparer.Ordinal);
    public OwnedInk Ink { get; }
    public Action<string> Log { get; }

    public TaskUi(bool dark, Action<string> log) { Ink = new OwnedInk(dark, log); Log = log; }

    public bool Dark => Ink.Dark;
    public void Theme(bool dark) => Ink.Theme(dark);

    /// A token's brush, shared and repainted with the theme. "" = clear.
    public SolidColorBrush B(string key, double opacity = 1)
    {
        if (!_brushes.TryGetValue((key, opacity), out var b)) _brushes[(key, opacity)] = b = Ink.Of(key, opacity);
        return b;
    }

    public static FontFamily Display => Font("LvFontDisplay");               // a XAML object: looked up at each use, never kept in a static field
    static FontFamily Font(string key) =>
        Application.Current.Resources.TryGetValue(key, out var v) && v is FontFamily f ? f : new FontFamily("Segoe UI Variable Display, Segoe UI");

    public TextBlock T(string words, double size = 13, string ink = "LvBarInk", bool semi = false, bool wrap = false) => new()
    {
        Text = words, FontSize = size, Foreground = B(ink), FontWeight = semi ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
    };

    /// A glyph of the icon font.
    public TextBlock G(string glyph, double size = 12, string ink = "LvBarInk")
    {
        var t = new TextBlock
        {
            Text = glyph, FontFamily = new FontFamily(Icons), FontSize = size, Foreground = B(ink),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAccessibilityView(t, AccessibilityView.Raw);
        return t;
    }

    /// A page's or a command's picture: SVG path data on a 16 x 16 grid, drawn as a line.
    public FrameworkElement Line(string path, double size = 16, string ink = "LvBarInk")
    {
        var box = new Viewbox { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAccessibilityView(box, AccessibilityView.Raw);
        if (path.Length == 0) return box;
        try
        {
            box.Child = new Grid
            {
                Width = 16, Height = 16,
                Children =
                {
                    new Path
                    {
                        Data = LauncherGlyphs.PathData(path), Stroke = B(ink), StrokeThickness = 1.3,
                        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                    },
                },
            };
        }
        catch (Exception e) when (e is FormatException or IndexOutOfRangeException or ArgumentException) { Log($"a picture's path was not readable ({e.GetType().Name})"); }
        return box;
    }

    /// A round button with one glyph. hoverInk = the glyph's ink while the pointer is on it, "" = the same.
    public TaskButton Round(string glyph, string name, string id, Action act, double size = 32, double font = 12, string ink = "LvBarInk", string hoverInk = "")
    {
        var b = new TaskButton(this, size / 2) { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center, Act = act };
        b.Plate.Child = G(glyph, font, ink);
        if (hoverInk.Length > 0) b.Inks = (ink, hoverInk);
        return Named(b, name, id, name);
    }

    /// A button with words in it. Danger = the "down" ink.
    public TaskButton Pill(string words, string id, Action act, bool danger = false, double height = 28, bool primary = false)
    {
        var b = new TaskButton(this, height / 2) { Height = height, VerticalAlignment = VerticalAlignment.Center, Act = act };
        b.Fills(primary ? "LvBarFillStrong" : "LvBarFillOn", "LvBarFillStrong");
        b.Words = T(words, 12, danger ? "LvBarDown" : "LvBarInk", semi: true);
        b.Words.HorizontalAlignment = HorizontalAlignment.Center;
        b.Plate.Padding = new Thickness(12, 0, 12, 0);
        b.Plate.Child = b.Words;
        return Named(b, words, id);
    }

    /// A tick box with its words: the whole line is the control.
    public TaskButton Check(string words, string id, bool on, Action<bool> set)
    {
        var tick = G(GlyphTick, 11);
        var box = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), BorderBrush = B("LvBarInk3"), Background = B("LvBarSunk"), Child = tick, VerticalAlignment = VerticalAlignment.Center };
        var line = new Grid { ColumnSpacing = 10, ColumnDefinitions = { new() { Width = GridLength.Auto }, new() } };
        var text = T(words, 13, wrap: true);
        Grid.SetColumn(text, 1);
        line.Children.Add(box); line.Children.Add(text);
        var b = new TaskButton(this, 6, AutomationControlType.CheckBox) { MinHeight = 28 };
        b.Plate.Padding = new Thickness(6, 4, 8, 4);
        b.Plate.Child = line;
        b.Checked = on;
        void Draw() => tick.Opacity = b.Checked == true ? 1 : 0;
        b.CheckedMoved = Draw;
        b.Act = () => { b.Checked = b.Checked != true; set(b.Checked == true); };
        Draw();
        return Named(b, words, id);
    }

    /// An on/off switch, named by its label. It shows what <c>Checked</c> says, so a refused change puts it back.
    public TaskButton Switch(string name, string id, bool on, Action<bool> set)
    {
        var knob = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        var track = new Border { Width = 40, Height = 20, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Child = knob, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var b = new TaskButton(this, 14) { Width = 48, Height = 28, VerticalAlignment = VerticalAlignment.Center };
        b.Plate.Child = track;
        void Draw()
        {
            bool y = b.Checked == true;
            knob.Margin = new Thickness(y ? 23 : 3, 0, 0, 0);
            knob.Background = B(y ? OwnedInk.AccentOnKey : "LvBarInk2");
            track.Background = B(y ? OwnedInk.AccentKey : "LvBarSunk");
            track.BorderBrush = B(y ? OwnedInk.AccentKey : "LvBarInk3");
        }
        b.CheckedMoved = Draw;
        b.Checked = on;
        b.Act = () => { b.KeysHere(); set(b.Checked != true); };
        Draw();
        return Named(b, name, id);
    }

    /// A text box that is only its words: no frame, no fill, our inks. Its plate is the caller's.
    public TextBox Bare(string hint)
    {
        var t = new TextBox
        {
            PlaceholderText = hint, BorderThickness = new Thickness(0), Padding = new Thickness(0), MinHeight = 0, FontSize = 13,
            IsSpellCheckEnabled = false, IsTextPredictionEnabled = false, VerticalAlignment = VerticalAlignment.Center, SelectionHighlightColor = B(OwnedInk.AccentKey),
        };
        foreach (string s in new[] { "", "PointerOver", "Focused", "Disabled" })
        {
            t.Resources["TextControlBackground" + s] = B(""); t.Resources["TextControlBorderBrush" + s] = B("");
            t.Resources["TextControlForeground" + s] = B(s == "Disabled" ? "LvBarInk3" : "LvBarInk");
            t.Resources["TextControlPlaceholderForeground" + s] = B(s == "Disabled" ? "LvBarInk3" : "LvBarInk2");
        }
        t.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        // the template's own clear button is there from the first focus on; the caller draws its own
        t.Loaded += (_, _) => HideClear(t);
        t.GotFocus += (_, _) => HideClear(t);
        return t;
    }

    static void HideClear(DependencyObject d, int depth = 0)
    {
        int n = VisualTreeHelper.GetChildrenCount(d);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is Control { Name: "DeleteButton" } b) { b.Width = 0; b.MinWidth = 0; b.Margin = new Thickness(0); b.Opacity = 0; b.IsHitTestVisible = false; b.IsTabStop = false; }
            else if (depth < 16) HideClear(c, depth + 1);
        }
    }

    public Border Hair(bool upright = false) => upright
        ? new Border { Width = 1, Height = 16, Background = B("LvBarHair"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) }
        : new Border { Height = 1, Background = B("LvBarHair"), Margin = new Thickness(8, 4, 8, 4) };

    public static T Named<T>(T e, string name, string id, string? tip = null) where T : FrameworkElement
    {
        AutomationProperties.SetName(e, name); AutomationProperties.SetAutomationId(e, id);
        if (tip != null) ToolTipService.SetToolTip(e, tip);
        return e;
    }

    public static T At<T>(T e, int row, int col = 0) where T : FrameworkElement { Grid.SetRow(e, row); Grid.SetColumn(e, col); return e; }

    /// <summary>What a page scrolls, when it has a <c>MaxWidth</c>. Straight inside a ScrollViewer such an element is moved right by
    /// half the room its own words leave, and its right end (the switches) is cut off; inside a plain Grid it is not.</summary>
    public static Grid Scrolled(FrameworkElement e) => new() { Children = { e } };

    /// Says new words to a screen reader, once it has finished what it is saying.
    public static void Live(FrameworkElement e, string words)
    {
        if (AutomationProperties.GetName(e) == words) return;
        AutomationProperties.SetName(e, words);
        FrameworkElementAutomationPeer.FromElement(e)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    /// <summary>The element a menu opens under, by the menu's owner ("cmd:view", "set:startPage"). A page names its own before
    /// it calls <c>Shell.ShowMenu</c> with the same owner.</summary>
    public void Anchor(string owner, FrameworkElement at) => _anchors[owner] = new WeakReference<FrameworkElement>(at);
    public FrameworkElement? AnchorOf(string owner) => _anchors.TryGetValue(owner, out var w) && w.TryGetTarget(out var e) ? e : null;
}

/// <summary>
/// The task manager's button: a plate that lights up, pressed by a click, a touch, Enter, Space or a screen reader. Unlike the
/// system's Button its fills may change while it is on screen, and one that is off still shows its tooltip, which says why.
/// </summary>
internal sealed partial class TaskButton : ContentControl
{
    readonly TaskUi _ui;
    readonly AutomationControlType _type;
    public readonly Border Plate = new() { BorderThickness = new Thickness(0) };
    public Action? Act;
    /// The words in it, when it is a pill.
    public TextBlock? Words;
    /// The ink of its one glyph at rest and under the pointer, when the two differ.
    public (string Calm, string Over)? Inks;
    /// After <see cref="Checked"/> changed.
    public Action? CheckedMoved;
    /// For a menu line or a rail entry: the keys are on it although the focus is elsewhere.
    public Func<bool>? HasKeys;
    /// For an entry of a list that is one stop for Tab: how it takes the keys when a screen reader puts them on it.
    public Action? TakeKeys;
    /// The pointer is on it.
    public bool Over => _in;
    /// It opens a menu: whether the menu is open.
    public Func<bool>? Opened;
    string _rest = "", _over = "LvBarFillHover";
    bool _in, _down, _off;
    bool? _checked;

    public TaskButton(TaskUi ui, double radius = 6, AutomationControlType type = AutomationControlType.Button)
    {
        _ui = ui; _type = type;
        IsTabStop = true; UseSystemFocusVisuals = true; FocusVisualPrimaryThickness = new Thickness(2); FocusVisualSecondaryThickness = new Thickness(0);
        FocusVisualMargin = new Thickness(-1); FocusVisualPrimaryBrush = ui.B(OwnedInk.AccentKey);
        IsDoubleTapEnabled = false; IsHoldingEnabled = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch; VerticalContentAlignment = VerticalAlignment.Stretch;
        CornerRadius = new CornerRadius(radius);
        Plate.CornerRadius = new CornerRadius(radius);
        Content = Plate;
        PointerEntered += (_, _) => { _in = true; Paint(); };
        PointerExited += (_, _) => { _in = _down = false; Paint(); };
        PointerCanceled += (_, _) => { _in = _down = false; Paint(); };
        PointerPressed += (_, _) => { _down = true; Paint(); };
        PointerReleased += (_, _) => { _down = false; Paint(); };
        Tapped += (_, e) => { e.Handled = true; Press(); };
        KeyDown += (_, e) =>
        {
            if (e.Key is not (VirtualKey.Enter or VirtualKey.Space)) return;
            e.Handled = true;
            if (e.KeyStatus.WasKeyDown) return;   // held down: one press is one press
            Press();
        };
        Paint();
    }

    public bool Off
    {
        get => _off;
        set { if (_off == value) return; _off = value; Plate.Opacity = value ? 0.45 : 1; Paint(); }
    }

    /// Null = it is not one that stays pressed.
    public bool? Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            var was = _checked;
            _checked = value;
            Paint();
            CheckedMoved?.Invoke();
            if (was is { } old && value is { } now)
                FrameworkElementAutomationPeer.FromElement(this)?.RaisePropertyChangedEvent(TogglePatternIdentifiers.ToggleStateProperty, TaskButtonPeer.State(old), TaskButtonPeer.State(now));
        }
    }

    public void Fills(string rest, string over = "LvBarFillHover") { if (_rest == rest && _over == over) return; _rest = rest; _over = over; Paint(); }

    public void Press() { if (!_off) Act?.Invoke(); }

    /// A click on a setting gives it the keys, as Windows' own do: Tab and Space go on from there, and a menu it opened gives them
    /// back to it. A button of a toolbar takes none: the list under it keeps them.
    public void KeysHere() { if (FocusState == FocusState.Unfocused) Focus(FocusState.Pointer); }

    void Paint()
    {
        var on = _checked == true && _type == AutomationControlType.Button && CheckedMoved == null;   // a tick or a switch draws its own
        var b = _ui.B(_off ? _rest : _down ? "LvBarFillPressed" : _in ? _over : on ? "LvBarFillOn" : _rest);
        if (!ReferenceEquals(Plate.Background, b)) Plate.Background = b;
        if (Inks is not { } i || Plate.Child is not TextBlock t) return;
        var ink = _ui.B(_in && !_off ? i.Over : i.Calm);
        if (!ReferenceEquals(t.Foreground, ink)) t.Foreground = ink;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TaskButtonPeer(this, _type);
}

internal sealed partial class TaskButtonPeer : FrameworkElementAutomationPeer, IInvokeProvider, IToggleProvider, IExpandCollapseProvider
{
    readonly TaskButton _b;
    readonly AutomationControlType _type;
    public TaskButtonPeer(TaskButton b, AutomationControlType type) : base(b) { _b = b; _type = type; }
    protected override AutomationControlType GetAutomationControlTypeCore() => _type;
    protected override string GetClassNameCore() => "TaskButton";
    protected override bool IsControlElementCore() => true;
    protected override bool IsContentElementCore() => true;
    protected override bool IsEnabledCore() => !_b.Off;
    protected override bool HasKeyboardFocusCore() => _b.HasKeys?.Invoke() ?? base.HasKeyboardFocusCore();
    // XAML refuses the focus to what is no stop for Tab, and says nothing: the entry makes itself one first
    protected override bool IsKeyboardFocusableCore() => _b.TakeKeys != null || base.IsKeyboardFocusableCore();
    protected override void SetFocusCore() { if (_b.TakeKeys is { } take) take(); else base.SetFocusCore(); }
    protected override object? GetPatternCore(PatternInterface p) => p switch
    {
        PatternInterface.Invoke when _b.Act != null => this,
        PatternInterface.Toggle when _b.Checked != null => this,
        PatternInterface.ExpandCollapse when _b.Opened != null => this,
        _ => base.GetPatternCore(p),
    };
    public void Invoke() => _b.DispatcherQueue.TryEnqueue(_b.Press);
    public static ToggleState State(bool on) => on ? ToggleState.On : ToggleState.Off;
    public ToggleState ToggleState => State(_b.Checked == true);
    public void Toggle() => Invoke();
    public ExpandCollapseState ExpandCollapseState => _b.Opened?.Invoke() == true ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;
    public void Expand() { if (ExpandCollapseState == ExpandCollapseState.Collapsed) Invoke(); }
    public void Collapse() { if (ExpandCollapseState == ExpandCollapseState.Expanded) Invoke(); }
}
