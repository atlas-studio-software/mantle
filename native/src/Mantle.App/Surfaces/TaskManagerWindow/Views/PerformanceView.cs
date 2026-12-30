using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Features.TaskManager.Pages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;

namespace Mantle.App.Surfaces.TaskManagerWindow.Views;

/// <summary>Performance: the devices at the left, each with its last minute; at the right the chosen one with its graphs and
/// everything known about it. The parts are made once per device and layout; a sample only writes into them.</summary>
[TaskPageView("performance")]
internal sealed class PerformanceView : TaskPageView
{
    const double Wide = 640;
    const string ListOwner = "perf.list", GraphOwner = "perf.graph", EngineOwner = "perf.engine.";

    sealed record Card(string Key, string Shape, TaskButton Button, TextBlock Title, IReadOnlyList<PerfWordView> Lines, PerfGraphView Spark);
    sealed record Graph(PerfGraphView View, TextBlock? Left, PerfWordView? Right);
    sealed record Heading(TextBlock Left, TextBlock Right);

    PerformancePage P => (PerformancePage)Page;

    Grid _root = null!, _in = null!;
    ColumnDefinition _listCol = null!, _paneCol = null!;
    ScrollViewer _side = null!, _pane = null!;
    LauncherStack _list = null!;
    StackPanel _missing = null!;
    Border _spot = null!;
    TextBlock _title = null!;
    PerfWordView _model = null!;
    Grid _head = null!, _graphs = null!, _below = null!;
    FrameworkElement? _numbers, _facts;

    readonly List<Card> _cards = new();
    readonly List<Graph> _drawn = new();
    readonly List<Heading?> _heads = new();
    readonly List<PerfWordView> _big = new(), _kv = new();
    Grid? _split;
    string _cardsSaid = "", _paneSaid = "", _missingSaid = "", _splitSaid = "", _chosen = "";
    bool _narrow, _graphOnly, _listOnly;

    protected override FrameworkElement? Make()
    {
        _list = new LauncherStack(AutomationControlType.List) { Spacing = 2 };
        TaskUi.Named(_list, "Devices. Up and down to choose, the menu key for options.", "taskmgr.perf.list");
        _missing = new StackPanel { Spacing = 4, Margin = new Thickness(8, 8, 4, 0) };
        _side = new ScrollViewer
        {
            Content = new StackPanel { Children = { _list, _missing }, Margin = new Thickness(2, 2, 8, 8) },
            HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsTabStop = false,
        };
        _side.KeyDown += (_, e) => ListKeys(e);
        _side.RightTapped += (_, e) => { e.Handled = true; Menu(ListOwner, P.ListMenu(), e.GetPosition(_root)); };

        _title = Ui.T("", 24, semi: true);
        _title.FontFamily = TaskUi.Display;
        AutomationProperties.SetHeadingLevel(_title, AutomationHeadingLevel.Level2);
        AutomationProperties.SetAutomationId(_title, "taskmgr.perf.title");
        _model = new PerfWordView(Ui, 15, "LvBarInk2") { Root = { HorizontalAlignment = HorizontalAlignment.Right } };
        AutomationProperties.SetAutomationId(_model.Words, "taskmgr.perf.model");
        _head = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 0, 0, 8), ColumnDefinitions = { new() { Width = GridLength.Auto }, new() }, Children = { _title, TaskUi.At(_model.Root, 0, 1) } };
        _graphs = new Grid { RowSpacing = 8, Background = Ui.B(""), IsDoubleTapEnabled = true };
        _graphs.DoubleTapped += (_, e) => { if (Within<TaskButton>(e.OriginalSource)) return; e.Handled = true; Do("gsv"); };
        _below = new Grid { ColumnSpacing = 32, RowSpacing = 12, Margin = new Thickness(0, 12, 0, 0), ColumnDefinitions = { new() { Width = GridLength.Auto }, new() }, RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = GridLength.Auto } } };
        _in = new Grid
        {
            Margin = new Thickness(8, 2, 12, 8), RowDefinitions = { new() { Height = GridLength.Auto }, new(), new() { Height = GridLength.Auto } },
            Children = { _head, TaskUi.At(_graphs, 1), TaskUi.At(_below, 2) },
        };
        _pane = new ScrollViewer
        {
            Content = _in, HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            IsTabStop = true, UseSystemFocusVisuals = true, FocusVisualPrimaryBrush = Ui.B(OwnedInk.AccentKey), FocusVisualSecondaryThickness = new Thickness(0), FocusVisualMargin = new Thickness(-1), CornerRadius = new CornerRadius(8),
        };
        TaskUi.Named(_pane, "The chosen device. The menu key for options; double-click the graph for the graph summary view.", "taskmgr.perf.pane");
        _pane.SizeChanged += (_, _) => Safely(Fill);
        _pane.KeyDown += (_, e) => { if (MenuKey(e.Key)) { e.Handled = true; Menu(GraphOwner, P.GraphMenu(), At(_graphs, 24, 24)); } };
        _pane.RightTapped += (_, e) => { e.Handled = true; Menu(GraphOwner, P.GraphMenu(), e.GetPosition(_root)); };

        _spot = new Border { Width = 1, Height = 1 };
        _listCol = new ColumnDefinition { Width = new GridLength(232) }; _paneCol = new ColumnDefinition();
        _root = new Grid
        {
            ColumnDefinitions = { _listCol, _paneCol },
            Children = { _side, TaskUi.At(_pane, 0, 1), Over(new Canvas { IsHitTestVisible = false, Children = { _spot } }) },
        };
        _root.SizeChanged += (_, e) => Safely(() => Fold(e.NewSize.Width));
        return _root;
    }

    static T Over<T>(T e) where T : FrameworkElement { Grid.SetColumnSpan(e, 2); return e; }
    void Do(string id) => _ = Shell.PickAsync(id);

    // ---- what is where ----

    void Fold(double width)
    {
        bool narrow = width < Wide;
        if (narrow == _narrow) { Fill(); return; }
        _narrow = narrow;
        _cardsSaid = _paneSaid = "";                                         // other sizes everywhere: made again once
        Draw(ShellPart.Numbers);
    }

    /// The graphs take what the numbers leave of the height, and the whole scrolls when that is too little.
    void Fill()
    {
        double h = _pane.ActualHeight - _in.Margin.Top - _in.Margin.Bottom;
        if (h > 0 && Math.Abs(_in.MinHeight - h) > .5) _in.MinHeight = h;
    }

    public override void Draw(ShellPart what)
    {
        if (!Shell.Watching && _cards.Count > 0) return;                     // nobody sees it; the next number draws it
        var p = P;
        Cards(p);
        Missing(p);
        Modes(p);
        if (p.Pane is { } pane && !p.ListOnly) Pane(pane);
    }

    void Modes(PerformancePage p)
    {
        _listCol.Width = p.ListOnly ? new GridLength(1, GridUnitType.Star) : new GridLength(p.GraphOnly ? 0 : _narrow ? 170 : 232);
        _paneCol.Width = p.ListOnly ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        if (p.GraphOnly == _graphOnly && p.ListOnly == _listOnly) return;
        _graphOnly = p.GraphOnly; _listOnly = p.ListOnly;
        _side.Visibility = _graphOnly ? Visibility.Collapsed : Visibility.Visible;
        _pane.Visibility = _listOnly ? Visibility.Collapsed : Visibility.Visible;
        _head.Visibility = _below.Visibility = _graphOnly ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---- the list ----

    void Cards(PerformancePage p)
    {
        var said = string.Join("\n", p.Cards.Select(c => $"{c.Key}|{c.Lines.Count}|{string.Join(",", c.Spark.Select(t => t.Id))}"));
        if (said != _cardsSaid)
        {
            _cardsSaid = said;
            Arrange(p.Cards);
        }
        for (int i = 0; i < _cards.Count; i++)
        {
            var (c, v) = (p.Cards[i], _cards[i]);
            if (v.Title.Text != c.Title) v.Title.Text = c.Title;
            for (int l = 0; l < c.Lines.Count; l++) v.Lines[l].Set(c.Lines[l]);
            var name = string.Join(", ", c.Lines.Select(x => x.Text ?? x.Why).Prepend(c.Title));
            if (AutomationProperties.GetName(v.Button) != name) AutomationProperties.SetName(v.Button, name);
            var seen = p.HideGraphs ? Visibility.Collapsed : Visibility.Visible;
            if (v.Spark.Root.Visibility != seen) v.Spark.Root.Visibility = seen;
            double low = p.HideGraphs ? 0 : CardLow;                         // without its graph a card is as low as its words
            if (v.Button.MinHeight != low) v.Button.MinHeight = low;
            if (!p.HideGraphs) v.Spark.Show(c.Spark);
        }
        var chosen = p.Here?.Key ?? "";
        if (chosen == _chosen) return;
        _chosen = chosen;
        foreach (var v in _cards)
        {
            bool on = v.Key == chosen;
            v.Button.Fills(on ? "LvBarFillOn" : "", on ? "LvBarFillOn" : "LvBarFillHover");
            v.Button.IsTabStop = on || v.Button.FocusState != FocusState.Unfocused;   // one stop for Tab; the arrows go on from there
            AutomationProperties.SetItemStatus(v.Button, on ? "chosen" : "");
        }
    }

    /// A device or a line of one came or went: only the cards that are different are made or taken away. The others stay the
    /// elements they were, so the keys and what a screen reader reads stay on them.
    void Arrange(IReadOnlyList<PerfCard> now)
    {
        string Shape(PerfCard c) => $"{c.Key}|{c.Lines.Count}|{string.Join(",", c.Spark.Select(t => t.Id))}|{_narrow}";
        var had = _cards.FirstOrDefault(c => c.Button.FocusState != FocusState.Unfocused);
        var how = had?.Button.FocusState ?? FocusState.Unfocused;
        int before = _cards.Count, made = 0;
        bool lost = false;                                                   // the card with the keys left the list, if only to stand elsewhere
        Card Out(int i) { var c = _cards[i]; lost |= ReferenceEquals(c, had); _cards.RemoveAt(i); _list.Children.RemoveAt(i); return c; }
        var wanted = now.Select(Shape).ToHashSet();
        for (int i = _cards.Count - 1; i >= 0; i--) if (!wanted.Contains(_cards[i].Shape)) Out(i);
        int kept = _cards.Count;
        for (int i = 0; i < now.Count; i++)
        {
            var shape = Shape(now[i]);
            int at = _cards.FindIndex(i, c => c.Shape == shape);
            if (at == i) continue;
            Card card;
            if (at > i) card = Out(at);
            else { card = MakeCard(now[i], shape); made++; }
            _cards.Insert(i, card); _list.Children.Insert(i, card.Button);
        }
        while (_cards.Count > now.Count) Out(_cards.Count - 1);
        _chosen = "";                                                        // drawn on all of them once more, the new ones too
        if (before > 0) Ui.Log($"performance: the devices changed: {made} card(s) made, {before - kept} taken away, {kept} kept{(lost ? "; the one with the keys was one of them" : "")}");
        // the same device has the keys again when its new card is in the window; the chosen one has them when the device is gone
        if (lost) _root.DispatcherQueue.TryEnqueue(() => { if (!Mantle.Core.Lifecycle.UiExitGate.App.Closed && !FocusCard(had!.Key, how)) FocusChosen(); });
    }

    double CardLow => _narrow ? 52 : 62;

    Card MakeCard(PerfCard c, string shape)
    {
        var key = c.Key;
        var title = Ui.T(c.Title, 14);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1, Children = { title } };
        var lines = c.Lines.Select(_ => new PerfWordView(Ui, 12, "LvBarInk2")).ToArray();
        foreach (var l in lines) words.Children.Add(l.Root);
        var spark = new PerfGraphView(Ui, 0, 0);
        AutomationProperties.SetAccessibilityView(spark.Root, AccessibilityView.Raw);
        spark.Root.Width = _narrow ? 46 : 66; spark.Root.Height = _narrow ? 34 : 46;
        spark.Root.VerticalAlignment = VerticalAlignment.Center;
        var b = new TaskButton(Ui, 8, AutomationControlType.ListItem) { MinHeight = CardLow, Act = () => { P.Select(key); FocusChosen(); } };
        b.Plate.Child = new Grid
        {
            ColumnSpacing = _narrow ? 8 : 12, Padding = new Thickness(8, 6, 6, 6), ColumnDefinitions = { new() { Width = GridLength.Auto }, new() },
            Children = { spark.Root, TaskUi.At(words, 0, 1) },
        };
        b.TakeKeys = () => { b.IsTabStop = true; b.Focus(FocusState.Programmatic); };
        b.LostFocus += (_, _) => { if (_chosen != key) b.IsTabStop = false; };   // one that had the keys without being chosen
        b.IsDoubleTapEnabled = true;
        b.DoubleTapped += (_, e) => { e.Handled = true; Do("sumv"); };
        b.RightTapped += (_, e) => { e.Handled = true; P.Select(key); Menu(ListOwner, P.ListMenu(), e.GetPosition(_root)); };
        AutomationProperties.SetAutomationId(b, "taskmgr.perf.card." + key);
        return new Card(key, shape, b, title, lines, spark);
    }

    void Missing(PerformancePage p)
    {
        var said = string.Join("\n", p.Missing.Select(m => $"{m.What}: {PerfWord.Dash} {m.Why}"));
        if (said == _missingSaid) return;
        _missingSaid = said;
        _missing.Children.Clear();
        foreach (var line in said.Split('\n', StringSplitOptions.RemoveEmptyEntries)) _missing.Children.Add(TaskUi.Named(Ui.T(line, 12, "LvBarInk2", wrap: true), line, "taskmgr.perf.missing"));
    }

    void ListKeys(KeyRoutedEventArgs e)
    {
        if (MenuKey(e.Key))
        {
            e.Handled = true;
            Menu(ListOwner, P.ListMenu(), _cards.FirstOrDefault(c => c.Key == _chosen) is { } c ? At(c.Button, 24, 24) : new Point(24, 24));
            return;
        }
        if (e.Key is not (VirtualKey.Up or VirtualKey.Down or VirtualKey.Home or VirtualKey.End) || !P.Step(e.Key.ToString())) return;
        e.Handled = true;
        FocusChosen();
    }

    void FocusChosen() => FocusCard(P.Here?.Key, FocusState.Keyboard);

    bool FocusCard(string? key, FocusState how)
    {
        if (_cards.FirstOrDefault(c => c.Key == key) is not { } card) return false;
        card.Button.IsTabStop = true;
        card.Button.Focus(how);
        card.Button.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        return true;
    }

    public override void Focus() { if (P.GraphOnly) _pane.Focus(FocusState.Programmatic); else FocusChosen(); }

    // ---- the menus ----

    static bool MenuKey(VirtualKey k) => k == VirtualKey.Application || (k == VirtualKey.F10 && TaskTableView.Down(VirtualKey.Shift));

    Point At(FrameworkElement e, double x, double y) => e.TransformToVisual(_root).TransformPoint(new Point(x, y));

    void Menu(string owner, IReadOnlyList<MenuItem> items, Point at)
    {
        Canvas.SetLeft(_spot, at.X); Canvas.SetTop(_spot, at.Y);
        _root.UpdateLayout();                                                // the menu goes by where this is
        Ui.Anchor(owner, _spot);
        Shell.CloseMenu();
        Shell.ShowMenu(owner, items);
    }

    static bool Within<T>(object from) where T : DependencyObject
    {
        for (var d = from as DependencyObject; d != null; d = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(d)) if (d is T) return true;
        return false;
    }

    // ---- the chosen device ----

    void Pane(PerfPane p)
    {
        if (_title.Text != p.Title) _title.Text = p.Title;
        _model.Set(p.Model);
        var said = p.Shape;
        if (said != _paneSaid) { _paneSaid = said; MakePane(p); }
        int at = 0;
        for (int i = 0; i < p.Groups.Count; i++)
        {
            var g = p.Groups[i];
            if (_heads[i] is { } h) { Put(h.Left, g.Left); Put(h.Right, g.Right); }
            foreach (var one in g.Graphs)
            {
                var v = _drawn[at++];
                Put(v.Left, one.Left);
                if (one.Right is { } right) v.Right?.Set(right);
                v.View.Show(one.Traces);
            }
        }
        if (P.GraphOnly) return;                                             // the numbers are not on screen
        int n = 0;
        foreach (var s in p.Big.SelectMany(r => r)) _big[n++].Set(s.Value);
        n = 0;
        foreach (var f in p.Facts) _kv[n++].Set(f.Value);
        if (p.Split is { } split) Split(split);
    }

    static void Put(TextBlock? t, string? words) { if (t != null && t.Text != (words ?? "")) t.Text = words ?? ""; }

    void MakePane(PerfPane p)
    {
        _drawn.Clear(); _heads.Clear(); _big.Clear(); _kv.Clear(); _splitSaid = ""; _split = null;
        _title.FontSize = _narrow ? 20 : 24;
        _model.Words.FontSize = _narrow ? 12 : 15;
        _graphs.Children.Clear(); _graphs.RowDefinitions.Clear();
        _below.Children.Clear();

        foreach (var g in p.Groups)
        {
            var (weight, min) = g.Shape switch { PerfShape.One => (3, 130), PerfShape.Mid => (2, 118), PerfShape.Thin => (1, 72), PerfShape.Quad => (4, 210), _ => (3, 150) };
            _graphs.RowDefinitions.Add(new RowDefinition { Height = new GridLength(weight, GridUnitType.Star), MinHeight = min });
            var box = new Grid { RowDefinitions = { new() { Height = GridLength.Auto }, new() } };
            if (g.Left is not null || g.Right is not null)
            {
                var (row, left, right) = Caption(g.Left ?? "", g.Asides, null);
                box.Children.Add(row);
                _heads.Add(new Heading(left, right.Words));
            }
            else _heads.Add(null);
            int cols = Math.Max(1, g.Columns), rows = (g.Graphs.Count + cols - 1) / cols;
            double gap = g.Shape == PerfShape.Cores ? 5 : 10;
            var field = new Grid { ColumnSpacing = gap, RowSpacing = gap };
            for (int c = 0; c < cols; c++) field.ColumnDefinitions.Add(new ColumnDefinition());
            for (int r = 0; r < rows; r++) field.RowDefinitions.Add(new RowDefinition());
            for (int i = 0; i < g.Graphs.Count; i++) field.Children.Add(TaskUi.At(MakeGraph(g.Graphs[i], g.Shape, p.Title), i / cols, i % cols));
            box.Children.Add(TaskUi.At(field, 1));
            _graphs.Children.Add(TaskUi.At(box, _graphs.RowDefinitions.Count - 1));
        }
        MakeNumbers(p);
        Fill();
    }

    /// Words at the left, a few more in brackets that explain themselves, and the top of the graph at the right.
    (Grid Row, TextBlock Left, PerfWordView Right) Caption(string left, IReadOnlyList<PerfAside> asides, TaskButton? pick)
    {
        var words = Ui.T(left, 12, "LvBarInk2");
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        line.Children.Add(pick is null ? words : pick);
        foreach (var a in asides)
        {
            var t = Ui.T($"({a.Words})", 12, "LvBarInk2");
            ToolTipService.SetToolTip(t, a.Tip);
            line.Children.Add(t);
        }
        var right = new PerfWordView(Ui, 12, "LvBarInk2");
        var row = new Grid { ColumnSpacing = 8, MinHeight = 20, Margin = new Thickness(0, 0, 0, 2), ColumnDefinitions = { new(), new() { Width = GridLength.Auto } }, Children = { line, TaskUi.At(right.Root, 0, 1) } };
        return (row, words, right);
    }

    FrameworkElement MakeGraph(PerfGraph g, PerfShape shape, string device)
    {
        var (cols, rows) = shape switch { PerfShape.Cores => (5, 5), PerfShape.Quad => (10, 5), PerfShape.Thin => (20, 4), _ => (20, 10) };
        var view = new PerfGraphView(Ui, cols, rows);
        TaskUi.Named(view.Root, $"{device}, {g.Tip ?? g.Left ?? "use"}, the last 60 seconds", "taskmgr.perf.graph." + g.Id, g.Tip);
        if (g.Left is null) { _drawn.Add(new Graph(view, null, null)); return view.Root; }

        TaskButton? pick = null;
        TextBlock? name = null;
        if (g.Slot is { } slot)
        {
            var owner = EngineOwner + slot;
            name = Ui.T(g.Left, 12, "LvBarInk2");
            pick = new TaskButton(Ui, 4) { Height = 20, Act = () => { if (Shell.Menu?.Owner == owner) Shell.CloseMenu(); else Shell.ShowMenu(owner, P.EngineMenu(slot)); } };
            pick.Plate.Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Padding = new Thickness(4, 0, 4, 0), Children = { name, Ui.Line("M4 6l4 4 4-4", 10, "LvBarInk2") } };
            pick.Opened = () => Shell.Menu?.Owner == owner;
            TaskUi.Named(pick, "Choose the engine this graph shows", "taskmgr.perf.engine." + slot, "Choose the engine this graph shows");
            Ui.Anchor(owner, pick);
        }
        var (row, left, right) = Caption(g.Left, g.Asides, pick);
        var box = new Grid { RowDefinitions = { new() { Height = GridLength.Auto }, new(), new() { Height = GridLength.Auto } }, Children = { row, TaskUi.At(view.Root, 1) } };
        if (g.Foot)
        {
            var zero = Ui.T("0", 11, "LvBarInk3");
            zero.HorizontalAlignment = HorizontalAlignment.Right;
            box.Children.Add(TaskUi.At(new Grid { Children = { Ui.T("60 seconds", 11, "LvBarInk3"), zero } }, 2));
        }
        _drawn.Add(new Graph(view, name ?? left, right));
        return box;
    }

    // ---- the numbers below ----

    void MakeNumbers(PerfPane p)
    {
        if (p.Split is not null)
        {
            _split = new Grid { Height = 34, ColumnSpacing = 0 };
            var words = Ui.T("Memory composition", 12, "LvBarInk2");
            words.Margin = new Thickness(0, 0, 0, 4);
            var frame = new Border { BorderThickness = new Thickness(1), BorderBrush = Ui.B(OwnedInk.AccentKey, .45), CornerRadius = new CornerRadius(3), Child = _split };
            _below.Children.Add(Over(new StackPanel { Children = { words, frame } }));
        }
        var big = new StackPanel { Spacing = 8 };
        foreach (var r in p.Big)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = _narrow ? 14 : 24 };
            foreach (var s in r)
            {
                var v = new PerfWordView(Ui, _narrow ? 16 : 19);
                AutomationProperties.SetAutomationId(v.Words, "taskmgr.perf.big." + s.Label);
                _big.Add(v);
                var cell = new StackPanel { MinWidth = _narrow ? 60 : 78, Children = { Ui.T(s.Label, 12, "LvBarInk2"), v.Root } };
                if (s.Line is not { } ink) { row.Children.Add(cell); continue; }
                var mark = new Line { X1 = 1, X2 = 1, Y1 = 0, Y2 = 38, VerticalAlignment = VerticalAlignment.Center };
                PerfGraphView.Ink(Ui, mark, ink);
                mark.StrokeThickness = 2;
                row.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { mark, cell } });
            }
            big.Children.Add(row);
        }
        var facts = new Grid { ColumnSpacing = 14, RowSpacing = 2, ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Auto), MaxWidth = 170 }, new() } };
        foreach (var f in p.Facts)
        {
            var v = new PerfWordView(Ui, 12, wrap: true);
            AutomationProperties.SetAutomationId(v.Words, "taskmgr.perf.fact." + f.Label.TrimEnd(':'));
            _kv.Add(v);
            int at = facts.RowDefinitions.Count;
            facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            facts.Children.Add(TaskUi.At(Ui.T(f.Label, 12, "LvBarInk2", wrap: true), at));
            facts.Children.Add(TaskUi.At(v.Root, at, 1));
        }
        _numbers = big; _facts = facts;
        _below.RowDefinitions.Clear();
        for (int i = 0; i < 3; i++) _below.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _below.Children.Add(TaskUi.At(_numbers, 1));
        _below.Children.Add(TaskUi.At(_facts, _narrow ? 2 : 1, _narrow ? 0 : 1));   // side by side, or one under the other
        if (_narrow) { Over(big); Over(facts); }
    }

    void Split(PerfSplit s)
    {
        if (_split is null) return;
        var names = s.Parts.Count == 0 ? "-" + s.Why : string.Join("|", s.Parts.Select(x => x.Name));
        if (names != _splitSaid)
        {
            _splitSaid = names;
            _split.Children.Clear(); _split.ColumnDefinitions.Clear();
            if (s.Parts.Count == 0)
            {
                var why = Ui.T(s.Why, 12, "LvBarInk2");
                why.Margin = new Thickness(8, 0, 8, 0);
                _split.Children.Add(TaskUi.Named(why, s.Why, "taskmgr.perf.split.why", s.Why));
                return;
            }
            for (int i = 0; i < s.Parts.Count; i++)
            {
                _split.ColumnDefinitions.Add(new ColumnDefinition());
                var part = new Border { Background = Ui.B(OwnedInk.AccentKey, i switch { 0 => .35, 1 => .22, 2 => .10, _ => .02 }), BorderBrush = Ui.B(OwnedInk.AccentKey, .45), BorderThickness = new Thickness(i == 0 ? 0 : 1, 0, 0, 0) };
                AutomationProperties.SetAutomationId(part, "taskmgr.perf.split." + s.Parts[i].Name);
                _split.Children.Add(TaskUi.At(part, 0, i));
            }
        }
        for (int i = 0; i < s.Parts.Count; i++)
        {
            var share = new GridLength(Math.Max(0, s.Parts[i].Share), GridUnitType.Star);
            if (_split.ColumnDefinitions[i].Width != share) _split.ColumnDefinitions[i].Width = share;
            var part = (FrameworkElement)_split.Children[i];
            if (AutomationProperties.GetName(part) == s.Parts[i].Tip) continue;
            AutomationProperties.SetName(part, s.Parts[i].Tip);
            ToolTipService.SetToolTip(part, s.Parts[i].Tip);
        }
    }
}
