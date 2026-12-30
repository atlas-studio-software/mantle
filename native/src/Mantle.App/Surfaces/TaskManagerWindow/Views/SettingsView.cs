using System.Collections.Generic;
using System.Linq;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Features.TaskManager.Pages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Mantle.App.Surfaces.TaskManagerWindow.Views;

/// <summary>Settings: cards of rows, each with its words left and its button or switch right. The rows are made once; a change
/// writes only what the row says.</summary>
[TaskPageView("settings")]
internal sealed class SettingsView : TaskPageView
{
    sealed record Drawn(TaskButton Control, TextBlock? Words, TextBlock Note);

    readonly Dictionary<string, Drawn> _rows = new();
    StackPanel _cards = null!;
    string _made = "";

    protected override FrameworkElement? Make()
    {
        _cards = new StackPanel { Spacing = 12, Margin = new Thickness(8, 4, 12, 16), MaxWidth = 760 };
        Build();
        var s = new ScrollViewer { Content = TaskUi.Scrolled(_cards), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled, IsTabStop = false };
        return TaskUi.Named(s, "Settings", "taskmgr.settings");
    }

    public override void Draw(ShellPart what)
    {
        if (Page is not SettingsPage p) return;
        var cards = p.Cards;
        if (Shape(cards) != _made) Build();
        foreach (var r in cards.SelectMany(c => c.Rows))
        {
            var d = _rows[r.Key];
            if (r.On is { } on) d.Control.Checked = on;
            else if (d.Words is { } w && w.Text != r.Words) { w.Text = r.Words; AutomationProperties.SetName(d.Control, $"{r.Label}: {r.Words}"); }
            var note = r.Note ?? "";
            if (d.Note.Text == note) continue;
            d.Note.Text = note;
            d.Note.Visibility = note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (note.Length > 0) TaskUi.Live(d.Note, note);
        }
    }

    public override void Focus() { if (_rows.Count > 0) _rows.First().Value.Control.Focus(FocusState.Programmatic); }

    static string Shape(IReadOnlyList<SettingCard> cards) => string.Join("|", cards.SelectMany(c => c.Rows).Select(r => r.Key));

    void Build()
    {
        var cards = ((SettingsPage)Page).Cards;
        _made = Shape(cards);
        _rows.Clear(); _cards.Children.Clear();
        foreach (var c in cards)
        {
            if (c.Title.Length > 0)
            {
                var t = Ui.T(c.Title, 13, semi: true);
                t.Margin = new Thickness(4, 4, 0, -6);
                AutomationProperties.SetHeadingLevel(t, AutomationHeadingLevel.Level2);
                _cards.Children.Add(t);
            }
            var list = new StackPanel();
            foreach (var r in c.Rows)
            {
                if (list.Children.Count > 0) list.Children.Add(Ui.Hair());
                list.Children.Add(Line(r));
            }
            _cards.Children.Add(new Border { CornerRadius = new CornerRadius(8), Background = Ui.B("LvBarFillHover"), Padding = new Thickness(16, 4, 12, 4), Child = list });
        }
    }

    Grid Line(SettingRow r)
    {
        var g = new Grid { MinHeight = 48, ColumnSpacing = 16, ColumnDefinitions = { new(), new() { Width = GridLength.Auto } } };
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Margin = new Thickness(0, 8, 0, 8) };
        words.Children.Add(Ui.T(r.Label, 13, wrap: true));
        if (r.Sub.Length > 0) words.Children.Add(Ui.T(r.Sub, 12, "LvBarInk2", wrap: true));
        var note = Ui.T("", 12, "LvBarWarn", wrap: true);
        note.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(note, AutomationLiveSetting.Assertive);
        words.Children.Add(TaskUi.Named(note, "", "taskmgr.settings.why." + r.Key));
        g.Children.Add(words);

        TextBlock? value = null;
        TaskButton control;
        if (r.On is { } on)
            control = Ui.Switch(r.Label, "taskmgr.settings." + r.Key, on, to => { _ = Shell.PickAsync(SettingsPage.Set(r.Key, to ? "true" : "false")); });
        else
        {
            string owner = SettingsPage.MenuOf(r.Key), key = r.Key;
            value = Ui.T(r.Words, 13);
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { value, Ui.G(TaskUi.GlyphDown, 8, "LvBarInk2") } };
            control = new TaskButton(Ui, 6) { Height = 32, MinWidth = 132 };
            control.Plate.Padding = new Thickness(12, 0, 10, 0);
            control.Plate.Child = line;
            control.Fills("LvBarFillOn", "LvBarFillPressed");
            control.Act = () => { control.KeysHere(); if (((SettingsPage)Page).Cards.SelectMany(c => c.Rows).FirstOrDefault(x => x.Key == key) is { } now) Shell.ShowMenu(owner, SettingsPage.Menu(now)); };
            control.Opened = () => Shell.Menu?.Owner == owner;
            control.VerticalAlignment = VerticalAlignment.Center;
            Ui.Anchor(owner, control);
            TaskUi.Named(control, $"{r.Label}: {r.Words}", "taskmgr.settings." + r.Key);
        }
        g.Children.Add(TaskUi.At(control, 0, 1));
        _rows[r.Key] = new Drawn(control, value, note);
        return g;
    }
}
