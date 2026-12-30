using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Features.TaskManager.Pages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Mantle.App.Surfaces.TaskManagerWindow.Views;

/// <summary>Details: the shared list is all the page has. What is drawn here is inside two of its questions: the processors a
/// process may run on, and what it waits for.</summary>
[TaskPageView("details")]
internal sealed class DetailsView : TaskPageView
{
    /// Some of them: the dash of a box that is neither on nor off.
    const string GlyphSome = "\uE738";

    protected override FrameworkElement? Make() => null;

    public override FrameworkElement? Ask(AskBody body) => body switch
    {
        AffinityBody a => Affinity(a),
        WaitBody w => Wait(w),
        _ => null,
    };

    TextBlock Words(string ink, string id)
    {
        var t = Ui.T("", 12, ink, wrap: true);
        t.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(t, AutomationLiveSetting.Polite);
        return TaskUi.Named(t, "", id);
    }

    static void Say(TextBlock t, string? words)
    {
        words ??= "";
        if (t.Text == words) return;
        t.Text = words;
        t.Visibility = words.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        TaskUi.Live(t, words);
    }

    FrameworkElement Affinity(AffinityBody body)
    {
        var all = new StackPanel { Spacing = 8 };
        var why = Words("LvBarWarn", "taskmgr.affinity.why");
        var list = new StackPanel();
        var wrong = Words("LvBarDown", "taskmgr.affinity.wrong");
        all.Children.Add(why); all.Children.Add(list); all.Children.Add(wrong);
        var boxes = new Dictionary<int, TaskButton>();
        TaskButton? every = null;

        void Draw()
        {
            Say(why, body.Loaded ? body.Why : AffinityBody.Reading);
            Say(wrong, body.Wrong);
            if (body.Loaded && every == null && body.Cpus.Count > 0)
            {
                every = Ui.Check(AffinityBody.AllWords, "taskmgr.affinity.all", body.All == true, body.SetAll);
                list.Children.Add(every);
                foreach (var cpu in body.Cpus)
                {
                    var b = Ui.Check($"CPU {cpu}", $"taskmgr.affinity.cpu{cpu}", body.IsOn(cpu), on => body.Set(cpu, on));
                    b.Margin = new Thickness(20, 0, 0, 0);
                    boxes[cpu] = b;
                    list.Children.Add(b);
                }
                // the question opened with nothing to tick yet, so Cancel got the keys: they go to the first box now, unless the
                // person has moved them on to something else
                var first = every;
                first.Loaded += (_, _) =>
                {
                    if (first.XamlRoot is { } x && FocusManager.GetFocusedElement(x) is DependencyObject on
                        && AutomationProperties.GetAutomationId(on) is { } id && id.StartsWith("taskmgr.ask", System.StringComparison.Ordinal) && id != "taskmgr.ask.cancel") return;
                    if (!TaskMgrSurface.Holds(all, FocusManager.GetFocusedElement(first.XamlRoot) as DependencyObject)) first.Focus(FocusState.Programmatic);
                };
            }
            if (every == null) return;
            foreach (var (cpu, b) in boxes) b.Checked = body.IsOn(cpu);
            every.Checked = body.All == true;
            var some = body.All == null;
            if ((every.Plate.Child as Grid)?.Children[0] is Border { Child: TextBlock tick })
            {
                tick.Text = some ? GlyphSome : TaskUi.GlyphTick;
                tick.Opacity = body.All == false ? 0 : 1;
            }
            AutomationProperties.SetName(every, some ? AffinityBody.AllWords + ", some chosen" : AffinityBody.AllWords);
        }
        body.Changed += Draw;
        Draw();
        return all;
    }

    FrameworkElement Wait(WaitBody body)
    {
        var all = new StackPanel { Spacing = 8 };
        var tree = new StackPanel();
        all.Children.Add(TaskUi.Named(new Border { Child = tree }, "Wait chain", "taskmgr.wait.tree"));
        var boxes = new List<(int Pid, TaskButton Box)>();
        var made = false;

        void Draw()
        {
            if (body.Loaded && !made)
            {
                made = true;
                foreach (var l in body.Tree)
                {
                    var left = new Thickness(l.Depth * 18, 0, 0, 0);
                    if (l.Pid is { } pid)
                    {
                        var b = Ui.Check(l.Text, "taskmgr.wait.pid", body.IsOn(pid), on => body.Tick(pid, on));
                        b.Margin = left;
                        boxes.Add((pid, b));
                        tree.Children.Add(b);
                        continue;
                    }
                    var t = Ui.T(l.Text, 13, l.Bad ? "LvBarDown" : l.Depth == 0 ? "LvBarInk" : "LvBarInk2", semi: l.Depth == 0, wrap: true);
                    t.Margin = new Thickness(left.Left + 6, 4, 0, 4);
                    tree.Children.Add(TaskUi.Named(t, l.Tip is null ? l.Text : l.Text + ". " + l.Tip, "taskmgr.wait.line", l.Tip));
                }
                foreach (var n in body.Notes) all.Children.Add(TaskUi.Named(Ui.T(n, 12, "LvBarInk3", wrap: true), n, "taskmgr.wait.note"));
            }
            foreach (var (pid, b) in boxes) b.Checked = body.IsOn(pid);
        }
        body.Changed += Draw;
        Draw();
        return all;
    }
}
