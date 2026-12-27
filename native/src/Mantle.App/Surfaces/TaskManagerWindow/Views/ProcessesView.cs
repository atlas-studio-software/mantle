using System.Linq;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Features.TaskManager.Pages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Mantle.App.Surfaces.TaskManagerWindow.Views;

/// <summary>Processes: the shared list, and above it a strip with what the last closes did.</summary>
[TaskPageView("processes")]
internal sealed class ProcessesView : TaskPageView
{
    Border _strip = null!;
    StackPanel _lines = null!;
    string _said = "";

    protected override FrameworkElement? Make()
    {
        _lines = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        var words = Ui.T("Recent", 12, "LvBarInk3");
        words.VerticalAlignment = VerticalAlignment.Center;
        _strip = new Border
        {
            Height = 28, Margin = new Thickness(8, 0, 0, 4), Visibility = Visibility.Collapsed,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { words, _lines } },
        };
        return TaskUi.Named(_strip, "Recent", "taskmgr.recent");
    }

    public override void Draw(ShellPart what)
    {
        if (Page is not ProcessesPage p) return;
        var said = string.Join("\n", p.Recent.Select(r => r.Text + r.Ok));
        if (said == _said) return;
        _said = said;
        _strip.Visibility = p.Recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _lines.Children.Clear();
        foreach (var (text, ok) in p.Recent)
        {
            var t = Ui.T(text, 12, ok ? "LvBarInk2" : "LvBarWarn");
            t.VerticalAlignment = VerticalAlignment.Center;
            t.TextTrimming = TextTrimming.CharacterEllipsis; t.MaxWidth = 260;
            _lines.Children.Add(TaskUi.Named(t, text, "taskmgr.recent.line", text));
        }
    }
}
