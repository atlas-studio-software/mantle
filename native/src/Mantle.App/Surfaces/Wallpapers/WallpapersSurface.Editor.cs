// WallpapersSurface.Editor.cs - "Customise": one control for each setting the picked wallpaper has. Built once for each
// WallpaperEditor; after that a control moves only when he moves it, and an answer writes its words and its error.
using System;
using System.Globalization;
using System.Linq;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.SettingsIsland;
using Mantle.App.Surfaces.TaskManagerWindow;
using Mantle.Core.Features.Wallpapers.Window;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Color = Windows.UI.Color;

namespace Mantle.App.Surfaces.WallpapersIsland;

internal sealed partial class WallpapersSurface
{
    WallpaperEditor? _built;
    TaskButton? _reset;
    Action? _undress;                                                       // lets go of the fields' events

    void ForgetEditor()
    {
        _undress?.Invoke();
        _undress = null;
        _built = null; _reset = null;
    }

    void BuildEditor(WallpaperEditor? ed)
    {
        // A list or a colour of the last wallpaper closes. The menu of the card this editor is about stays: a right click picks
        // the card first, and its editor is read from the disk and comes a moment after the menu.
        if (_menu?.About is not { } about || about != _model?.Focused) CloseMenu(false);
        ForgetEditor();
        _editor.Children.Clear();
        _built = ed;
        bool any = ed != null && (ed.Fields.Count > 0 || ed.Trouble != "");
        Seen(_editor, any);
        if (ed == null || !any) return;
        var head = new Grid { Children = { _ui.T(WallpaperEditor.Title, 13, semi: true) } };
        if (ed.Fields.Count > 0)
        {
            _reset = LinkButton("walls.reset");
            Link(_reset, WallpaperEditor.ResetText);
            Tip(_reset, WallpaperEditor.ResetTip);
            _reset.HorizontalAlignment = HorizontalAlignment.Right;
            _reset.Act = ed.Reset;
            head.Children.Add(_reset);
        }
        _editor.Children.Add(head);
        if (ed.Trouble != "") _editor.Children.Add(WarnLine(ed.Trouble, id: "walls.editor.trouble"));
        for (int i = 0; i < ed.Fields.Count; i++) _editor.Children.Add(Field(ed.Fields[i], "walls.field." + i));
        DrawEditor();
    }

    void DrawEditor() { if (_reset != null && _built is { } ed) _reset.Off = ed.Resetting; }

    /// The label, its control, its help, and why the last change did not work.
    StackPanel Field(WallpaperField f, string id)
    {
        var all = new StackPanel { Spacing = 4 };
        var error = _ui.T("", 12, "LvBarWarn", wrap: true);
        error.Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(error, id + ".error");
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);
        TextBlock? shown = null;
        switch (f.Kind)
        {
            case WallpaperFieldKind.Slider:
                shown = _ui.T(f.Shown, 12, "LvBarInk2");
                AutomationProperties.SetAutomationId(shown, id + ".value");
                all.Children.Add(Beside(f.Label, shown));
                all.Children.Add(SliderOf(f, id));
                break;
            case WallpaperFieldKind.Check:
                TaskButton sw = null!;
                sw = _ui.Switch(f.Label, id, f.On, on => { sw.Checked = on; f.Check(on); });
                sw.Margin = new Thickness(0, 0, -4, 0);
                all.Children.Add(Beside(f.Label, sw));
                break;
            case WallpaperFieldKind.List:
                all.Children.Add(_ui.T(f.Label, 13, wrap: true));
                all.Children.Add(ListOf(f, id));
                break;
            case WallpaperFieldKind.Colour:
                all.Children.Add(Beside(f.Label, ColourOf(f, id)));
                break;
            case WallpaperFieldKind.Text:
                all.Children.Add(_ui.T(f.Label, 13, wrap: true));
                all.Children.Add(Plate(TextOf(f, id, f.Text, "", f.Type)));
                break;
            case WallpaperFieldKind.Button:
                var b = _ui.Pill(f.Text, id, f.Press);
                AutomationProperties.SetName(b, f.Label + ", " + f.Text);
                all.Children.Add(Beside(f.Label, b));
                break;
            case WallpaperFieldKind.Label:
                all.Children.Add(TaskUi.Named(_ui.T(f.Text, 13, "LvBarInk2", wrap: true), f.Text, id));
                break;
            default:
                all.Children.Add(Beside(f.Label, TaskUi.Named(_ui.T(f.Text, 12, "LvBarInk3"), f.Text, id)));
                break;
        }
        if (f.Help != "") all.Children.Add(_ui.T(f.Help, 12, "LvBarInk2", wrap: true));
        all.Children.Add(error);
        void Words()
        {
            if (shown != null && shown.Text != f.Shown) shown.Text = f.Shown;
            if (error.Text == f.Error) return;
            Say(error, f.Error);
            if (f.Error != "") TaskUi.Live(error, f.Error);
        }
        f.Changed += Words;
        _undress += () => f.Changed -= Words;
        Words();
        return all;
    }

    Grid Beside(string label, FrameworkElement control)
    {
        var g = new Grid { MinHeight = 28, ColumnSpacing = 12, ColumnDefinitions = { new(), new() { Width = GridLength.Auto } } };
        g.Children.Add(_ui.T(label, 13, wrap: true));
        g.Children.Add(TaskUi.At(control, 0, 1));
        return g;
    }

    Slider SliderOf(WallpaperField f, string id)
    {
        bool setting = true, held = false, key = false, moved = false;
        var s = new Slider
        {
            Style = SettingsSurface.SliderStyle(), Minimum = f.Min, Maximum = f.Max, StepFrequency = f.Step, SmallChange = f.Step, LargeChange = Math.Max(f.Step, (f.Max - f.Min) / 10),
            Height = 32, MinHeight = 0, IsThumbToolTipEnabled = false, Foreground = _ui.B(OwnedInk.AccentKey), Background = _ui.B("LvBarFillStrong"),
            UseSystemFocusVisuals = true, FocusVisualPrimaryBrush = _ui.B(OwnedInk.AccentKey), FocusVisualPrimaryThickness = new Thickness(2), FocusVisualSecondaryThickness = new Thickness(0), FocusVisualMargin = new Thickness(-2),
        };
        s.Value = f.Number;
        setting = false;
        void Done() { if (moved) { moved = false; f.Slide(s.Value, done: true); } }
        void LetGo() { if (held) { held = false; Done(); } }
        void KeyUp() { if (key) { key = false; Done(); } }
        s.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => held = true), true);
        s.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => LetGo()), true);
        s.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => LetGo()), true);
        s.PreviewKeyDown += (_, e) => { if (e.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down or VirtualKey.Home or VirtualKey.End or VirtualKey.PageUp or VirtualKey.PageDown) key = true; };
        s.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, _) => KeyUp()), true);
        s.LostFocus += (_, _) => KeyUp();
        s.ValueChanged += (_, e) =>
        {
            if (setting) return;
            moved = true;
            if (held || key) f.Slide(e.NewValue, done: false);
            else Done();                                                    // a screen reader set it
        };
        return TaskUi.Named(s, f.Label, id);
    }

    /// The choice it has now; pressed, it opens the others.
    TaskButton ListOf(WallpaperField f, string id)
    {
        string Now() => f.Items.Count == 0 ? f.Nothing : f.Index >= 0 && f.Index < f.Items.Count ? f.Items[f.Index] : "Choose";
        var b = new TaskButton(_ui, 6, AutomationControlType.ComboBox) { Height = 32 };
        b.Words = _ui.T(Now(), 13);
        b.Fills("LvBarFillOn", "LvBarFillStrong");
        b.Plate.Padding = new Thickness(10, 0, 10, 0);
        b.Plate.Child = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new(), new() { Width = GridLength.Auto } }, Children = { b.Words, TaskUi.At(_ui.G("\uE70D", 9, "LvBarInk2"), 0, 1) } };
        b.Off = !f.Enabled;
        b.Opened = () => _menu != null && ReferenceEquals(_menu.By, b);
        void Name() => AutomationProperties.SetName(b, f.Label + ", " + Now());
        b.Act = () => OpenMenu("walls.list", f.Label, b, null, f.Items.Select((x, i) => new MenuLine(x, "", i == f.Index, true, () =>
        {
            f.Choose(i);
            b.Words!.Text = Now();
            Name();
        })).ToArray());
        AutomationProperties.SetAutomationId(b, id);
        Name();
        return b;
    }

    StackPanel ColourOf(WallpaperField f, string id)
    {
        var ink = new SolidColorBrush(Parse(f.Text) ?? default);            // his colour, not one of ours
        var b = new TaskButton(_ui, 6) { Width = 40, Height = 28 };
        b.Plate.Padding = new Thickness(3);
        b.Plate.Child = new Border { CornerRadius = new CornerRadius(4), Background = ink, BorderThickness = new Thickness(1), BorderBrush = _ui.B("LvBarHair") };
        TaskUi.Named(b, f.Label + ", " + f.Text, id, "Pick a colour");
        TextBox hex = null!;
        void Show(string to)
        {
            if (Parse(to) is { } c) ink.Color = c;
            if (hex.Text != to) hex.Text = to;
            AutomationProperties.SetName(b, f.Label + ", " + to);
        }
        hex = TextOf(f, id + ".hex", f.Text, "#rrggbb", said =>
        {
            string to = said.Trim();
            if (to.Length == 6) to = "#" + to;
            if (Parse(to) == null || to.Length != 7) { hex.Text = f.Text; return; }   // not a colour: back to the one it has
            to = to.ToLowerInvariant();
            if (to != f.Text) f.Colour(to, done: true);
            Show(to);
        });
        AutomationProperties.SetName(hex, f.Label + ", as a colour code");
        b.Opened = () => _menu != null && ReferenceEquals(_menu.By, b);
        b.Act = () =>
        {
            if (b.Opened()) { CloseMenu(true); return; }
            bool moved = false;
            var pick = new ColorPicker
            {
                Color = ink.Color, IsAlphaEnabled = false, IsColorPreviewVisible = false, IsColorChannelTextInputVisible = false, IsHexInputVisible = false, IsMoreButtonVisible = false,
                IsColorSpectrumVisible = true, IsColorSliderVisible = true, Margin = new Thickness(12),
            };
            TaskUi.Named(pick, f.Label, "walls.colour.picker");
            pick.ColorChanged += (_, e) =>
            {
                string to = Hex(e.NewColor);
                if (to == f.Text) return;
                moved = true;
                f.Colour(to, done: false);
                Show(to);
            };
            OpenCard("walls.colour", f.Label, b, pick, () => { if (moved) f.Colour(f.Text, done: true); });
        };
        var plate = Plate(hex);
        plate.Width = 92;
        plate.Height = 28;
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { plate, b } };
    }

    static string Hex(Color c) => string.Create(CultureInfo.InvariantCulture, $"#{c.R:x2}{c.G:x2}{c.B:x2}");
    static Color? Parse(string s) => s.Length == 7 && s[0] == '#' && uint.TryParse(s.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint n)
        ? Color.FromArgb(255, (byte)(n >> 16), (byte)(n >> 8), (byte)n) : null;

    /// Enter or leaving the box keeps what is in it; Esc puts back what was there.
    TextBox TextOf(WallpaperField f, string id, string now, string hint, Action<string> keep)
    {
        var t = _ui.Bare(hint);
        t.Text = now;
        t.IsEnabled = f.Enabled;
        string was = now;
        t.GotFocus += (_, _) => was = t.Text;
        void Keep() { if (t.Text != was) { was = t.Text; keep(was); was = t.Text; } }
        t.LostFocus += (_, _) => Keep();
        t.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter && !e.KeyStatus.WasKeyDown) { e.Handled = true; Keep(); }
            else if (e.Key == VirtualKey.Escape) { e.Handled = true; t.Text = was; t.SelectAll(); }
        };
        return TaskUi.Named(t, f.Label, id);
    }

    /// The sunk plate a text box sits in, with the accent round it while it has the keyboard.
    Border Plate(TextBox t)
    {
        var p = new Border { Height = 32, CornerRadius = new CornerRadius(6), Background = _ui.B("LvBarSunk"), BorderThickness = new Thickness(1), BorderBrush = _ui.B("LvBarHair"), Padding = new Thickness(9, 0, 9, 0), Child = t };
        t.GotFocus += (_, _) => p.BorderBrush = _ui.B(OwnedInk.AccentKey);
        t.LostFocus += (_, _) => p.BorderBrush = _ui.B("LvBarHair");
        return p;
    }
}
