using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Mantle.App.Surfaces.TaskManagerWindow;

// The questions the shell asks (Kit/Ask.cs), one at a time on a card over the dimmed window: words, a body when the question has
// one (Run new task, the columns, or what the page draws), boxes to tick, and the buttons. The model says what is allowed.
internal sealed partial class TaskMgrSurface
{
    sealed class AskCard
    {
        public required OpenAsk Ask; public required Floating Card; public required TextBlock Title, Text; public required StackPanel Buttons;
        public TaskButton? Check; public FrameworkElement? Body; public Action? Moved; public string Said = "";
        /// What Alt+Down and Escape do inside the body; true = done.
        public Func<VirtualKey, bool, bool>? Keys;
    }

    AskCard? _ask;

    void OnAsk()
    {
        if (_closing || _shell is not { } s) return;
        var now = s.Asks.Now;
        if (_ask != null && !ReferenceEquals(_ask.Ask, now))
        {
            var gone = _ask.Card;
            _ask = null;
            if (now == null)
            {
                _body.Opacity = 1; _body.IsHitTestVisible = true;
                GiveFocusBack();                                             // while the card still stands: see KeysAfterAsk
            }
            Unfloat(gone);
            if (now == null) KeysAfterAsk();
        }
        if (now == null) return;
        if (_ask == null)
        {
            s.CloseMenu();
            KeepFocus();
            _ask = MakeAsk(now);
            _body.Opacity = .35; _body.IsHitTestVisible = false;
            LevitateMotion.Play(_ask.Card.Box, LevitateMotion.Reduced() ? Fade(true) : Motion.LiftIn, null, 0.5, 0.5);
            var made = _ask;
            _root.DispatcherQueue.TryEnqueue(() => { if (ReferenceEquals(_ask, made)) FocusAsk(made); });
        }
        DrawAsk(_ask);
    }

    /// A question's boxes and buttons have the focus themselves (a menu's lines don't: the list keeps it), and XAML drops the focus
    /// when the element that has it leaves the window. So once the card is gone the keys are looked for, and a window that has lost
    /// them gives them to its page: the arrows go on where they were.
    void KeysAfterAsk() => _root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
    {
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed || _closing || _shell is not { } s || s.Asks.Now != null || s.Menu != null) return;
        var was = KeysOn();
        if (Focused() is { } on && Holds(_body, on)) { Crumb("the question closed; the keys are on " + was); return; }
        FocusPage();
        _ctx.Log.Line($"the question closed and the keys were on {was}; given to the page: they are on {KeysOn()}");
    });

    /// Which element has the keys, for the log: its id, or what it is.
    string KeysOn() => Focused() is not { } f ? "nothing" : AutomationProperties.GetAutomationId(f) is { Length: > 0 } id ? id : "a " + f.GetType().Name;

    AskCard MakeAsk(OpenAsk ask)
    {
        var q = ask.Question;
        var g = new Grid { Margin = new Thickness(20, 12, 12, 16), RowSpacing = 10, RowDefinitions = { new() { Height = GridLength.Auto }, new(), new() { Height = GridLength.Auto } } };
        var top = new Grid { ColumnDefinitions = { new(), new() { Width = GridLength.Auto } } };
        var title = _ui.T("", 16, semi: true, wrap: true);
        title.FontFamily = TaskUi.Display; title.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        top.Children.Add(title);
        var x = _ui.Round(TaskUi.GlyphClose, "Close", "taskmgr.ask.close", ask.Cancel, 28, 9);
        ToolTipService.SetToolTip(x, "Close (Esc)");
        top.Children.Add(TaskUi.At(x, 0, 1));
        g.Children.Add(top);

        var middle = new StackPanel { Spacing = 12, Margin = new Thickness(0, 0, 8, 0) };
        var text = _ui.T("", 13, "LvBarInk2", wrap: true);
        middle.Children.Add(text);
        var card = new AskCard { Ask = ask, Title = title, Text = text, Buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 8, 0) }, Card = null! };
        FrameworkElement? body = q.Body switch
        {
            null => null,
            RunTaskBody run => RunView(card, run),
            ColumnsBody cols => ColumnsView(cols),
            var other => _here?.View?.Ask(other),
        };
        if (q.Body != null && body == null) _ctx.Log.Line($"a question of the page {_shell?.PageId} has a body and no drawing: its words only");
        if (body != null) { middle.Children.Add(body); card.Body = body; }
        if (q.Check is { } must) middle.Children.Add(card.Check = _ui.Check(must, "taskmgr.ask.check", ask.Ticked, ask.Tick));
        if (q.Option is { } option) middle.Children.Add(_ui.Check(option, "taskmgr.ask.option", ask.OptionOn, ask.SetOption));
        g.Children.Add(TaskUi.At(new ScrollViewer { Content = middle, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled, IsTabStop = false }, 1));
        g.Children.Add(TaskUi.At(card.Buttons, 2));

        card.Card = Float("ask", g, AutomationControlType.Window, ask.Title, "taskmgr.ask");
        AutomationProperties.SetIsDialog(card.Card.Box, true);
        AutomationProperties.SetHelpText(card.Card.Box, ask.Text);
        card.Card.Box.HorizontalAlignment = HorizontalAlignment.Center; card.Card.Box.VerticalAlignment = VerticalAlignment.Center;
        card.Card.Box.Width = q.Width; card.Card.Box.Margin = new Thickness(20);
        FitAsk(card);
        return card;
    }

    void FitAsk(AskCard c)
    {
        if (_root.ActualWidth <= 0) return;
        c.Card.Box.Width = Math.Min(c.Ask.Question.Width, _root.ActualWidth - 40);
        c.Card.Box.MaxHeight = Math.Max(160, _root.ActualHeight - 40);
    }

    void DrawAsk(AskCard c)
    {
        var a = c.Ask;
        if (c.Title.Text != a.Title) { c.Title.Text = a.Title; AutomationProperties.SetName(c.Card.Box, a.Title); }
        if (c.Text.Text != a.Text) { c.Text.Text = a.Text; AutomationProperties.SetHelpText(c.Card.Box, a.Text); }
        c.Text.Visibility = a.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        c.Moved?.Invoke();
        var buttons = a.Buttons;
        var said = string.Join("|", buttons.Select(b => $"{b.Id}/{b.Label}/{b.Primary}/{b.Danger}"));
        if (said != c.Said)
        {
            c.Said = said;
            c.Buttons.Children.Clear();
            foreach (var b in buttons)
            {
                var id = b.Id;
                var p = _ui.Pill(b.Label, "taskmgr.ask." + id, () => { _ = a.PressAsync(id); }, danger: b.Danger, height: 32, primary: b.Primary && !b.Danger);
                p.MinWidth = 84; p.Tag = id;
                c.Buttons.Children.Add(p);
            }
        }
        for (int i = 0; i < buttons.Count; i++)
            if (c.Buttons.Children[i] is TaskButton t) t.Off = buttons[i].Off || a.Busy;
    }

    /// The keys go where the question wants them. Its body stands in a ScrollViewer, whose content is only in the window after
    /// the first layout; until then XAML refuses it the focus, and says nothing. The body's own Loaded is the moment it can have them.
    void FocusAsk(AskCard c)
    {
        string want = c.Ask.Focus;
        if (want == "body" && c.Body != null)
        {
            if (!c.Body.IsLoaded) { c.Body.Loaded += Later; return; }
            if (FocusManager.FindFirstFocusableElement(c.Body) is Control first && first.Focus(FocusState.Programmatic)) return;
            want = "cancel";                                                 // nothing in it to have them (yet)
        }
        void Later(object _, RoutedEventArgs __)
        {
            c.Body!.Loaded -= Later;
            if (ReferenceEquals(_ask, c) && !Holds(c.Card.Box, Focused())) FocusAsk(c);   // already in the question: the person put them there
        }
        foreach (var e in c.Buttons.Children)
            if (e is TaskButton b && (string?)b.Tag == want && b.Focus(FocusState.Programmatic)) return;
        if (c.Buttons.Children.Count > 0 && c.Buttons.Children[^1] is Control last) last.Focus(FocusState.Programmatic);
    }

    /// Is this element the box or somewhere in it?
    internal static bool Holds(DependencyObject box, DependencyObject? at)
    {
        for (; at != null; at = VisualTreeHelper.GetParent(at)) if (ReferenceEquals(at, box)) return true;
        return false;
    }

    void AskKeys(OpenAsk ask, KeyRoutedEventArgs e, bool alt)
    {
        if (_ask?.Keys?.Invoke(e.Key, alt) == true) { e.Handled = true; return; }
        if (e.Key == VirtualKey.Escape) { e.Handled = true; ask.Cancel(); return; }
        if (e.Key == VirtualKey.Enter && !alt)
        {
            var on = Focused() as TaskButton;
            // a box to tick, "Recent" and the X press themselves; one of the question's buttons is itself; anything else is the main button
            if (on != null && on.Tag is not string) return;
            e.Handled = true;
            _ = ask.EnterAsync(on?.Tag as string);
        }
    }

    // ---- bodies ----

    /// "Run new task": the box holds the last command, chosen, so typing replaces it; "Recent" opens the commands before it.
    FrameworkElement RunView(AskCard card, RunTaskBody run)
    {
        var all = new StackPanel { Spacing = 10 };
        var line = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new() { Width = GridLength.Auto }, new(), new() { Width = GridLength.Auto } } };
        var open = _ui.T("Open:", 13);
        open.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(open);
        var box = _ui.Bare("");
        box.Text = run.Line; box.MaxLength = RunTaskBody.MaxLine;
        TaskUi.Named(box, "Open", "taskmgr.run.line");
        box.SelectAll();
        var plate = new Border { Height = 32, CornerRadius = new CornerRadius(6), Background = _ui.B("LvBarFillOn"), Padding = new Thickness(10, 0, 10, 0), Child = box };
        line.Children.Add(TaskUi.At(plate, 0, 1));

        var list = new StackPanel();
        var recent = new Border { CornerRadius = new CornerRadius(6), Background = _ui.B("LvBarSunk"), Padding = new Thickness(4), Visibility = Visibility.Collapsed, Child = new ScrollViewer { MaxHeight = 140, Content = list, IsTabStop = false, HorizontalScrollMode = ScrollMode.Disabled } };
        TaskUi.Named(recent, "Recent", "taskmgr.run.recent.list");
        var lines = new List<TaskButton>();
        TaskButton? toggle = null;
        void Recent(bool on)
        {
            if (on == (recent.Visibility == Visibility.Visible)) return;
            recent.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (on) recent.DispatcherQueue.TryEnqueue(() => { if (lines.Count > 0) lines[0].Focus(FocusState.Programmatic); });
            else box.Focus(FocusState.Programmatic);
        }
        if (run.History.Count > 0)
        {
            toggle = _ui.Round(TaskUi.GlyphDown, "Recent", "taskmgr.run.recent", () => Recent(recent.Visibility != Visibility.Visible), 32, 9);
            toggle.Opened = () => recent.Visibility == Visibility.Visible;
            ToolTipService.SetToolTip(toggle, "Recent (Alt+Down)");
            line.Children.Add(TaskUi.At(toggle, 0, 2));
            foreach (var h in run.History)
            {
                var b = new TaskButton(_ui, 6, AutomationControlType.ListItem) { Height = 28 };
                b.Plate.Padding = new Thickness(8, 0, 8, 0);
                var t = _ui.T(h, 13);
                t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis;
                b.Plate.Child = t;
                b.Act = () => { run.Line = h; box.Text = h; Recent(false); box.SelectAll(); };
                TaskUi.Named(b, h, "taskmgr.run.recent.line");
                lines.Add(b);
                list.Children.Add(b);
            }
        }
        all.Children.Add(line);
        all.Children.Add(recent);
        all.Children.Add(_ui.Check(RunTaskBody.AdminWords, "taskmgr.run.admin", run.AsAdmin, on => run.AsAdmin = on));

        var why = _ui.T("", 12, "LvBarDown", wrap: true);
        AutomationProperties.SetLiveSetting(why, AutomationLiveSetting.Assertive);
        TaskUi.Named(why, "", "taskmgr.run.why");
        why.Visibility = Visibility.Collapsed;
        all.Children.Add(why);
        // refused for want of rights: the way to get them, from the shell's own words
        var setUp = _ui.Pill(TaskShell.SetUpWords, "taskmgr.run.setup", () => { _ = _shell?.PickAsync(TaskShell.SetUpDo); });
        setUp.HorizontalAlignment = HorizontalAlignment.Left; setUp.Visibility = Visibility.Collapsed;
        ToolTipService.SetToolTip(setUp, TaskShell.SetUpTip);
        all.Children.Add(setUp);

        box.TextChanged += (_, _) => { if (run.Line != box.Text) run.Line = box.Text; };
        card.Moved = () =>
        {
            if (box.Text != run.Line) { box.Text = run.Line; box.SelectionStart = box.Text.Length; }        // Browse put a file there
            var words = run.Failed?.Reason ?? (run.Would is { } w ? "Test Mantle: would run " + w : "");
            if (why.Text != words) { why.Text = words; TaskUi.Live(why, words); }
            why.Visibility = words.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            setUp.Visibility = run.Failed is { } f && (f.Setup || f.NeedsAdmin) ? Visibility.Visible : Visibility.Collapsed;
        };
        card.Keys = (key, alt) =>
        {
            // XAML tells of a change of the text a moment late: Enter straight after typing runs what stands in the box, not the text before it
            if (key == VirtualKey.Enter && run.Line != box.Text) run.Line = box.Text;
            bool shown = recent.Visibility == Visibility.Visible;
            if (key == VirtualKey.Down && alt && toggle != null) { Recent(!shown); return true; }
            if (!shown) return false;
            if (key == VirtualKey.Escape) { Recent(false); return true; }                                   // the list first, then the question
            int at = lines.FindIndex(b => ReferenceEquals(b, Focused()));
            if (at < 0 || key is not (VirtualKey.Up or VirtualKey.Down)) return false;
            lines[Math.Clamp(at + (key == VirtualKey.Down ? 1 : -1), 0, lines.Count - 1)].Focus(FocusState.Keyboard);
            return true;
        };
        return all;
    }

    FrameworkElement ColumnsView(ColumnsBody cols)
    {
        var list = new StackPanel();
        foreach (var (id, title, _) in cols.Columns) list.Children.Add(_ui.Check(title, "taskmgr.columns." + id, cols.IsOn(id), on => cols.Set(id, on)));
        return new ScrollViewer { MaxHeight = 320, Content = list, IsTabStop = false, HorizontalScrollMode = ScrollMode.Disabled };
    }
}
