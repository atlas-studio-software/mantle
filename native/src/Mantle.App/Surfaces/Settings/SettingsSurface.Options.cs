using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.SettingsIsland;

/// <summary>
/// A feature's own settings, one row each, indented under the feature's row (Electron's Mantle Settings, ui/settings/settings.js
/// optionCtl): a switch is the same row as a feature's; choices are one button each in a group; a folder is its path with Change…
/// and, when it is not the default, Reset. Every press is settings.option (or settings.pickFolder), and the row then shows
/// what the host answered: a refusal's words sit on the row for 6 s and the control goes back. While the feature is off its
/// settings are greyed and take no press.
/// </summary>
internal sealed partial class SettingsSurface
{
    sealed class OptUi : Stop
    {
        public SettingsPage.Opt Data = null!;
        public RowUi? Switch;                                              // a bool is a switch row
        public TextBlock Name = null!, Line = null!;                       // the others: their two lines
        public readonly List<(string Value, ToggleButton Btn, TextBlock Text)> Choices = new();
        public Button? Change, Reset;
        public TextBlock Status => Switch?.Status ?? Line;
    }

    static double OptHeight(SettingsPage.Opt o) => o.Tall ? TallDip : RowDip;

    OptUi MakeOpt(SettingsPage.Opt o)
    {
        var ui = new OptUi { Data = o };
        if (o.Kind == SettingsPage.OptKind.Switch)
        {
            var r = MakeRow(OptLeft);
            Presses(r.Btn, () => _ = SetOpt(ui, JsonValue.Create(r.Btn.IsChecked == true)));
            ui.Switch = r; ui.Root = r.Btn; ui.Parts.Add(r.Btn);
            Join(ui);
            return ui;
        }
        ui.Name = new TextBlock { FontSize = 13, FontWeight = FontWeights.Medium, Foreground = Lv("LvBarInk"), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
        ui.Line = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = o.Tall ? 2 : 1, TextWrapping = o.Tall ? TextWrapping.Wrap : TextWrapping.NoWrap };
        AutomationProperties.SetLiveSetting(ui.Line, AutomationLiveSetting.Assertive);
        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        lines.Children.Add(ui.Name); lines.Children.Add(ui.Line);
        var g = new LauncherGrid(AutomationControlType.Group) { Height = OptHeight(o), Padding = new Thickness(OptLeft, 0, 16, 0), ColumnSpacing = 12 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        FrameworkElement ctl = o.Kind == SettingsPage.OptKind.Choice ? ChoiceCtl(ui) : FolderCtl(ui);
        Grid.SetColumn(ctl, 1);
        g.Children.Add(lines); g.Children.Add(ctl);
        ui.Root = g;
        Join(ui);
        return ui;
    }

    /// One 28-tall button per choice on a fill-2 ground, the chosen one filled: 32 in all, as the other buttons.
    Border ChoiceCtl(OptUi ui)
    {
        var seg = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        foreach (var (value, label) in ui.Data.Choices)
        {
            var text = new TextBlock { Text = label, FontSize = 12 };
            var b = new ToggleButton
            {
                Height = 28, MinWidth = 0, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(0),
                IsThreeState = false, Content = text, TabIndex = 1, UseSystemFocusVisuals = true, FocusVisualPrimaryBrush = IslandsInk.AccentBrush(_dark, _ctx.Log.Line),
                FocusVisualPrimaryThickness = new Thickness(2), FocusVisualSecondaryThickness = new Thickness(0),
            };
            // the template's states, written once before the row is in the window (see MakeRow)
            var clear = new SolidColorBrush(default);
            foreach (var k in new[] { "ToggleButtonBackground", "ToggleButtonBackgroundDisabled", "ToggleButtonBorderBrush", "ToggleButtonBorderBrushPointerOver", "ToggleButtonBorderBrushPressed",
                         "ToggleButtonBorderBrushDisabled", "ToggleButtonBorderBrushChecked", "ToggleButtonBorderBrushCheckedPointerOver", "ToggleButtonBorderBrushCheckedPressed", "ToggleButtonBorderBrushCheckedDisabled" })
                b.Resources[k] = clear;
            var chosen = _ink.Loose("LvBarFillStrong"); var hover = _ink.Loose("LvBarFillHover"); var pressed = _ink.Loose("LvBarFillPressed");
            foreach (var k in new[] { "ToggleButtonBackgroundChecked", "ToggleButtonBackgroundCheckedPointerOver", "ToggleButtonBackgroundCheckedPressed", "ToggleButtonBackgroundCheckedDisabled" }) b.Resources[k] = chosen;
            b.Resources["ToggleButtonBackgroundPointerOver"] = hover;
            b.Resources["ToggleButtonBackgroundPressed"] = pressed;
            b.Background = clear;
            Presses(b, () => _ = SetOpt(ui, JsonValue.Create(value)));
            AutomationProperties.SetAutomationId(b, "settings.opt." + ui.Data.Id + "." + value);
            AutomationProperties.SetName(b, label);
            ui.Choices.Add((value, b, text));
            ui.Parts.Add(b);
            seg.Children.Add(b);
        }
        return new Border { Height = 32, Padding = new Thickness(2), CornerRadius = new CornerRadius(8), Background = Lv("LvBarFillOn"), Child = seg, VerticalAlignment = VerticalAlignment.Center };
    }

    StackPanel FolderCtl(OptUi ui)
    {
        ui.Reset = PillButton(SettingsPage.ResetWords, "settings.opt." + ui.Data.Id + ".reset");
        ui.Change = PillButton(SettingsPage.ChangeWords, "settings.opt." + ui.Data.Id + ".change");
        ui.Reset.Click += (_, _) => _ = SetOpt(ui, null);
        ui.Change.Click += (_, _) => _ = PickFolder(ui);
        var s = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        foreach (var b in new[] { ui.Reset, ui.Change }) { b.TabIndex = 1; ui.Parts.Add(b); s.Children.Add(b); }
        ui.Part = 1;                                                       // Change… is the one the focus comes to
        return s;
    }

    /// The row from its record: its lines, its control's state, greyed while its feature is off.
    void FillOpt(OptUi ui)
    {
        var o = ui.Data;
        ui.Id = o.Id;
        string line = ui.Refusal ?? o.Line;
        TextBlock name = ui.Switch?.Name ?? ui.Name, status = ui.Status;
        if (name.Text != o.Label) name.Text = o.Label;
        if (status.Text != line) status.Text = line;
        status.Visibility = line.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        status.Foreground = Lv(ui.Refusal != null || o.Tone == SettingsPage.Tone.Warn ? "LvBarWarn" : "LvBarInk2");
        ToolTipService.SetToolTip(name, o.Label);
        ToolTipService.SetToolTip(status, o.Kind == SettingsPage.OptKind.Folder && o.Help.Length > 0 && ui.Refusal == null ? line + "\n" + o.Help : line);
        if (ui.Switch is { } sw)
        {
            if (sw.Btn.IsChecked != o.On) sw.Btn.IsChecked = o.On;
            PaintSwitch(sw, o.On);
        }
        PaintChoice(ui, o.Value);
        foreach (var p in ui.Parts) p.IsEnabled = o.Enabled;
        if (ui.Reset is { } reset)
        {
            // Reset goes when it is done: the focus it had goes to Change… beside it
            if (!o.CanReset && reset.FocusState != FocusState.Unfocused) ui.Change!.Focus(reset.FocusState);
            reset.Visibility = o.CanReset ? Visibility.Visible : Visibility.Collapsed;
            ToolTipService.SetToolTip(reset, o.ResetTip);
            AutomationProperties.SetName(reset, SettingsPage.ResetWords + " " + o.Label);
            AutomationProperties.SetName(ui.Change!, SettingsPage.ChangeWords + " " + o.Label);
        }
        ui.Root.Opacity = o.Enabled ? 1 : LockedOpacity;
        AutomationProperties.SetAutomationId(ui.Root, "settings.row." + o.Id);
        AutomationProperties.SetName(ui.Root, o.Label);
        AutomationProperties.SetHelpText(ui.Root, o.Help);
        AutomationProperties.SetItemStatus(ui.Root, line);
    }

    void PaintChoice(OptUi ui, string value)
    {
        foreach (var (v, b, text) in ui.Choices)
        {
            bool on = v == value;
            if (b.IsChecked != on) b.IsChecked = on;                       // the press itself turns a chosen one off: it stays chosen
            text.Foreground = Lv(on ? "LvBarInk" : "LvBarInk2");
        }
    }

    /// <summary>settings.option {feature, key, value} (no value: back to the default). The control moves at once; the answer's
    /// record is what stays.</summary>
    async Task SetOpt(OptUi ui, JsonNode? value)
    {
        var o = ui.Data;
        ClearRefusals();
        if (o.Kind == SettingsPage.OptKind.Choice && value != null) PaintChoice(ui, value.GetValue<string>());
        if (ui.Switch is { } sw) PaintSwitch(sw, sw.Btn.IsChecked == true);
        var args = new JsonObject { ["feature"] = o.Feature, ["key"] = o.Key };
        if (value != null) args["value"] = value;
        Answered(ui, await _ctx.CallAsync("settings.option", args));
    }

    /// Change…: settings.pickFolder, answered when the dialog is; cancelled changes nothing.
    async Task PickFolder(OptUi ui)
    {
        ClearRefusals();
        Answered(ui, await _ctx.CallAsync("settings.pickFolder", new JsonObject { ["feature"] = ui.Data.Feature, ["key"] = ui.Data.Key }));
    }

    void Answered(OptUi ui, Mantle.Core.Commands.CommandResult r)
    {
        if (_opts.TryGetValue(ui.Data.Id, out var current)) ui = current;   // the rows were made again meanwhile (a theme change)
        var (ok, why) = SettingsPage.EnableAnswer(r.Ok, r.Result, r.Error);
        if (r.Ok && r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("option", out var back)
            && SettingsPage.OptOf(ui.Data.Feature, back, ui.Data.Enabled) is { } now)
        {
            ui.Data = now;                                                 // the record as it is now (the read-back wins)
            int at = _data?.FindIndex(x => x.Name == now.Feature) ?? -1;
            if (at >= 0) _data![at] = SettingsPage.With(_data[at], now);
        }
        string id = ui.Data.Id;
        if (ok) _ctx.Log.Line(id + " answered");                           // never the value: it can be a folder of his
        else
        {
            _ctx.Log.Line($"{id}: refused ({why})");
            ui.Refusal = SettingsPage.OptionRefusedLine(why);
        }
        FillOpt(ui);
        TabStops();
        if (!ok) SayRefusal(ui.Status);
    }
}
