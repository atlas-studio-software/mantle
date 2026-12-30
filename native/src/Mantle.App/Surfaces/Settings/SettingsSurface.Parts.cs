using System;
using System.Collections.Generic;
using System.Numerics;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Settings.Kit;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;
using FontFamily = Microsoft.UI.Xaml.Media.FontFamily;

namespace Mantle.App.Surfaces.SettingsIsland;

/// <summary>The window's small parts: text, buttons, switches, all from the Levitate tokens. Every brush is one the
/// window owns and shares (<see cref="B"/>); a theme change repaints them in place (<see cref="ApplyTheme"/>).</summary>
internal sealed partial class SettingsSurface
{
    OwnedInk _ink = null!;
    readonly Dictionary<(string, double), SolidColorBrush> _brushes = new();
    static FontFamily? _icons;
    static FontFamily Icons => _icons ??= new("Segoe Fluent Icons, Segoe MDL2 Assets");   // a XAML object: made at its first use, on the UI thread
    static readonly string[] ToggleKinds = { "Background", "BorderBrush", "Foreground" };
    static readonly string[] ToggleStates = { "", "PointerOver", "Pressed", "Disabled", "Checked", "CheckedPointerOver", "CheckedPressed", "CheckedDisabled" };

    /// A token's brush ("" = clear, <see cref="OwnedInk.AccentKey"/>), one per window.
    internal SolidColorBrush B(string key, double opacity = 1)
    {
        if (!_brushes.TryGetValue((key, opacity), out var b)) _brushes[(key, opacity)] = b = _ink.Of(key, opacity);
        return b;
    }

    /// <summary>A new button's own colours, written once before it is in a window. As <see cref="OwnedInk.Dress"/>, but from the
    /// window's shared brushes, so rows that come and go add none to what a theme change repaints.</summary>
    internal void Dress(Button b, string fill, string ink, string hover = "LvBarFillHover", string? hoverInk = null, double fillOpacity = 1)
    {
        var r = b.Resources;
        r["ButtonBackground"] = r["ButtonBackgroundDisabled"] = b.Background = B(fill, fillOpacity);
        r["ButtonBackgroundPointerOver"] = B(hover);
        r["ButtonBackgroundPressed"] = B("LvBarFillPressed");
        foreach (var state in new[] { "", "PointerOver", "Pressed", "Disabled" }) r["ButtonBorderBrush" + state] = B("");
        r["ButtonForeground"] = r["ButtonForegroundPressed"] = r["ButtonForegroundDisabled"] = B(ink);
        r["ButtonForegroundPointerOver"] = B(hoverInk ?? ink);
    }

    internal static string ToneInk(Tone t) => t switch { Tone.Ok => "LvBarOk", Tone.Warn => "LvBarWarn", Tone.Bad => "LvBarDown", _ => "LvBarInk2" };

    static FontFamily Font(string key) => Application.Current.Resources.TryGetValue(key, out var f) && f is FontFamily ff ? ff : FontFamily.XamlAutoFontFamily;

    internal TextBlock Words(string? text, double size = 13, string ink = "LvBarInk", bool strong = false) => new()
    {
        Text = text ?? "", FontSize = size, FontWeight = strong ? FontWeights.SemiBold : size >= 13 ? FontWeights.Medium : FontWeights.Normal,
        Foreground = B(ink), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FontFamily = Font("LvFontText"),
    };

    internal TextBlock Glyph(string glyph, double size = 16, string? ink = "LvBarInk2")
    {
        var t = new TextBlock { Text = glyph, FontFamily = Icons, FontSize = size, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        if (ink != null) t.Foreground = B(ink);
        AutomationProperties.SetAccessibilityView(t, AccessibilityView.Raw);
        return t;
    }

    internal TextBlock Head(string text) => new()
    {
        Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = B("LvBarInk2"), Margin = new Thickness(16, 16, 16, 6),
        FontFamily = Font("LvFontText"),
    };

    /// The focus ring: 2 px accent, 2 px off the control.
    internal T Ring<T>(T c) where T : Control
    {
        c.UseSystemFocusVisuals = true;
        c.FocusVisualPrimaryBrush = B(OwnedInk.AccentKey);
        c.FocusVisualPrimaryThickness = new Thickness(2);
        c.FocusVisualSecondaryThickness = new Thickness(0);
        c.FocusVisualMargin = new Thickness(-2);
        return c;
    }

    static T Named<T>(T c, string id, string name) where T : DependencyObject
    {
        AutomationProperties.SetAutomationId(c, id);
        AutomationProperties.SetName(c, name);
        return c;
    }

    internal Button IconButton(string glyph, double size, double icon, string name, string id, string ink = "LvBarInk2", string fill = "")
    {
        var b = Ring(new Button
        {
            Width = size, Height = size, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(size / 2), Content = Glyph(glyph, icon, null), VerticalAlignment = VerticalAlignment.Center,
        });
        Dress(b, fill, ink, hover: fill.Length > 0 ? "LvBarFillStrong" : "LvBarFillHover");
        ToolTipService.SetToolTip(b, name);
        return Named(b, id, name);
    }

    /// Windows' shield: pressing this asks for an administrator.
    const string Shield = "\uEA18";

    /// <summary>A small button of words: 32 tall and radius 8 beside a row, <paramref name="small"/> = 28 and round (a list
    /// item's). Danger is its ink; <paramref name="asking"/> fills it, because the next press does it.</summary>
    internal Button Pill(string text, string id, Tone tone = Tone.None, bool shield = false, bool asking = false, bool small = false, string? glyph = null)
    {
        string ink = tone is Tone.Bad or Tone.Warn || asking ? "LvBarDown" : "LvBarInk";
        var b = Ring(new Button
        {
            Height = small ? 28 : 32, MinWidth = 0, MinHeight = 0, Padding = new Thickness(small ? 12 : 14, 0, small ? 12 : 14, 0), BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(small ? 14 : 8), VerticalAlignment = VerticalAlignment.Center,
        });
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (shield) line.Children.Add(Glyph(Shield, 12, ink));
        line.Children.Add(new TextBlock { Text = text, FontSize = small ? 12 : 13, FontWeight = FontWeights.SemiBold, Foreground = B(ink), FontFamily = Font("LvFontText"), VerticalAlignment = VerticalAlignment.Center });
        if (glyph != null) line.Children.Add(Glyph(glyph, 12, ink));
        b.Content = line;
        if (asking)
        {
            Dress(b, "LvBarDown", ink, fillOpacity: .18, hover: "LvBarFillStrong");
        }
        else Dress(b, "LvBarFillOn", ink, hover: "LvBarFillStrong");
        Pressing(b, .97);
        return Named(b, id, SettingsLook.Called(text, shield));
    }

    /// It gives a little while it is pressed (none under reduced motion: LevitateMotion's own rule).
    internal static void Pressing(ButtonBase b, double scale)
    {
        bool down = false;
        b.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => { down = true; LevitateMotion.Press(b, scale); }), true);
        void up(object o, PointerRoutedEventArgs e) { if (!down) return; down = false; LevitateMotion.Release(b, scale); }
        b.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(up), true);
        b.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(up), true);
    }

    /// <summary>A pressable whose whole area is one control: a row, a tile, a segment. <paramref name="on"/> = its fill while
    /// checked. It never flips by itself: <paramref name="act"/> runs, and what comes back sets IsChecked.</summary>
    internal ToggleButton Pressable(UIElement content, double radius, Action act, string rest = "", string on = "", string onHover = "LvBarFillHover", string onInk = "LvBarInk")
    {
        var b = Ring(new ToggleButton
        {
            Content = content, CornerRadius = new CornerRadius(radius), Padding = new Thickness(0), BorderThickness = new Thickness(0), MinWidth = 0, MinHeight = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
        });
        foreach (var kind in ToggleKinds)
            foreach (var state in ToggleStates)
            {
                bool chk = state.StartsWith("Checked", StringComparison.Ordinal);
                string key = kind == "BorderBrush" ? "" : kind == "Foreground" ? (chk ? onInk : "LvBarInk")
                    : state.EndsWith("PointerOver", StringComparison.Ordinal) ? (chk ? onHover : "LvBarFillHover")
                    : state.EndsWith("Pressed", StringComparison.Ordinal) ? (chk && on.Length > 0 ? on : "LvBarFillPressed")
                    : chk ? on : rest;
                b.Resources["ToggleButton" + kind + state] = B(key);
            }
        b.Click += (_, _) => act();
        b.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;                          // a ToggleButton takes only Space by itself
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown) act();
        };
        return b;
    }

    /// The typed part of a result's name, in the accent and heavier.
    void Mark(TextBlock t, string s, int at, int length)
    {
        t.Text = "";
        if (at > 0) t.Inlines.Add(new Run { Text = s[..at] });
        t.Inlines.Add(new Run { Text = s.Substring(at, length), Foreground = B(OwnedInk.AccentKey), FontWeight = FontWeights.SemiBold });
        if (at + length < s.Length) t.Inlines.Add(new Run { Text = s[(at + length)..] });
    }

    /// A quiet, flat row that goes somewhere: icon, words, a second line, a glyph at the right.
    internal Button LinkRow(string id, string? icon, string title, string? help, string? end, Action act, double height = 56, string? warn = null, (int At, int Length)? mark = null)
    {
        var g = new Grid { ColumnSpacing = 14, Padding = new Thickness(16, 6, 16, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (icon != null) g.Children.Add(Glyph(icon));
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        var name = Words(title);
        if (mark is { } m) Mark(name, title, m.At, m.Length);
        text.Children.Add(name);
        if (!string.IsNullOrEmpty(help)) text.Children.Add(Words(help, 12, "LvBarInk2"));
        if (!string.IsNullOrEmpty(warn)) text.Children.Add(Words(warn, 12, "LvBarWarn"));
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        if (end != null) { var e = Glyph(end, 12); Grid.SetColumn(e, 2); g.Children.Add(e); }
        var b = Ring(new Button
        {
            Content = g, MinHeight = height, MinWidth = 0, Padding = new Thickness(0), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        });
        Dress(b, "", "LvBarInk");
        b.Click += (_, _) => act();
        Pressing(b, .985);
        Named(b, id, title);
        if (!string.IsNullOrEmpty(help)) AutomationProperties.SetHelpText(b, help);
        if (!string.IsNullOrEmpty(warn)) AutomationProperties.SetItemStatus(b, warn);
        return b;
    }

    /// A one-line field: 32 tall on the on-fill, no border of its own.
    internal TextBox Box(string id, string name, string? placeholder)
    {
        var q = Ring(new TextBox
        {
            FontSize = 13, BorderThickness = new Thickness(0), Padding = new Thickness(10, 7, 10, 6), MinHeight = 0, MinWidth = 0, Height = 32, CornerRadius = new CornerRadius(8),
            IsSpellCheckEnabled = false, IsTextPredictionEnabled = false, PlaceholderText = placeholder ?? "", FontFamily = Font("LvFontText"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        FieldKeys(q, "LvBarFillOn");
        q.Loaded += (_, _) => HideTemplateClear(q);
        return Named(q, id, name);
    }

    void FieldKeys(Control q, string fill)
    {
        foreach (var state in new[] { "", "PointerOver", "Focused", "Disabled" })
        {
            q.Resources["TextControlBackground" + state] = B(fill);
            q.Resources["TextControlBorderBrush" + state] = B("");
            q.Resources["TextControlForeground" + state] = B("LvBarInk");
            q.Resources["TextControlPlaceholderForeground" + state] = B("LvBarInk2");
        }
        q.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        q.Foreground = B("LvBarInk");
    }

    static void HideTemplateClear(DependencyObject q)
    {
        if (Inside(q, "DeleteButton", 0) is not FrameworkElement b) return;
        b.Width = 0; b.MinWidth = 0; b.Margin = new Thickness(0); b.Opacity = 0; b.IsHitTestVisible = false;
        if (b is Control c) c.IsTabStop = false;
    }

    static DependencyObject? Inside(DependencyObject d, string name, int depth)
    {
        for (int i = 0, n = VisualTreeHelper.GetChildrenCount(d); i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is FrameworkElement fe && fe.Name == name) return c;
            if (depth < 16 && Inside(c, name, depth + 1) is { } f) return f;
        }
        return null;
    }

    /// The switch: 40 x 22, a 16 thumb that travels 18. <see cref="Set"/> moves it (160 ms; at once under reduced motion).
    internal sealed class Knob
    {
        public readonly Border Track;
        readonly Ellipse _thumb;
        readonly SettingsSurface _s;
        public Knob(SettingsSurface s)
        {
            _s = s;
            _thumb = new Ellipse { Width = 16, Height = 16, Margin = new Thickness(3, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            if (!LevitateMotion.Reduced()) _thumb.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(160) };
            Track = new Border { Width = 40, Height = 22, CornerRadius = new CornerRadius(11), Child = _thumb, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            Set(false);
        }
        public void Set(bool on)
        {
            Track.Background = _s.B(on ? OwnedInk.AccentKey : "LvBarFillStrong");
            _thumb.Fill = _s.B(on ? OwnedInk.AccentOnKey : "LvBarInk2");
            _thumb.Translation = new Vector3(on ? 18 : 0, 0, 0);
        }
    }

    /// A screen reader hears what changed in a line, politely.
    internal static void Announce(FrameworkElement line)
    {
        AutomationProperties.SetLiveSetting(line, AutomationLiveSetting.Polite);
        FrameworkElementAutomationPeer.CreatePeerForElement(line)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
