using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Features.TaskManager.Pages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Mantle.App.Surfaces.TaskManagerWindow.Views;

/// <summary>App history: the shared list, and above it since when it counts, whose record it is, and what the last delete did.</summary>
[TaskPageView("apphistory")]
internal sealed class AppHistoryView : TaskPageView
{
    StackPanel _strip = null!;
    TextBlock _since = null!, _source = null!, _deleted = null!;
    TaskButton _setUp = null!;
    (HistoryLine Since, HistoryLine? Source, HistoryLine? Deleted) _said = (new(""), null, null);

    protected override FrameworkElement? Make()
    {
        _since = Ui.T("", 12, "LvBarInk2", wrap: true);
        _source = Ui.T("", 12, "LvBarInk3", wrap: true);
        _deleted = Ui.T("", 12, "LvBarInk2", wrap: true);
        _setUp = Ui.Pill(TaskShell.SetUpWords, "taskmgr.history.setup", () => _ = Shell.PickAsync(TaskShell.SetUpDo));
        TaskUi.Named(_setUp, TaskShell.SetUpWords, "taskmgr.history.setup", TaskShell.SetUpTip);
        _setUp.HorizontalAlignment = HorizontalAlignment.Left;
        TaskUi.Named(_since, "Resource usage", "taskmgr.history.since");
        TaskUi.Named(_source, "Source", "taskmgr.history.source");
        TaskUi.Named(_deleted, "Delete usage history", "taskmgr.history.deleted");
        AutomationProperties.SetLiveSetting(_source, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_deleted, AutomationLiveSetting.Polite);
        _setUp.Visibility = _source.Visibility = _deleted.Visibility = Visibility.Collapsed;
        _strip = new StackPanel { Spacing = 4, Margin = new Thickness(8, 0, 8, 8), Visibility = Visibility.Collapsed, Children = { _since, _source, _setUp, _deleted } };
        return _strip;
    }

    public override void Draw(ShellPart what)
    {
        if (Page is not AppHistoryPage p) return;
        // the lines tell of a list, so they come with it
        var shown = Shell.State.Kind is StateKind.Ready or StateKind.NoResults or StateKind.Empty;
        _strip.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        var now = (p.SinceLine, p.SourceLine, p.DeleteLine);
        if (now == _said) return;
        _said = now;
        Say(_since, now.SinceLine, "LvBarInk2");
        Say(_source, now.SourceLine, "LvBarInk3");
        Say(_deleted, now.DeleteLine, "LvBarInk2");
        _setUp.Visibility = now.SourceLine is { SetUp: true } ? Visibility.Visible : Visibility.Collapsed;
    }

    void Say(TextBlock t, HistoryLine? line, string ink)
    {
        t.Visibility = line is null ? Visibility.Collapsed : Visibility.Visible;
        if (line is null) return;
        t.Text = line.Text;
        t.Foreground = Ui.B(line.Bad ? "LvBarWarn" : ink);
        ToolTipService.SetToolTip(t, line.Tip);
        TaskUi.Live(t, line.Text);
    }
}
