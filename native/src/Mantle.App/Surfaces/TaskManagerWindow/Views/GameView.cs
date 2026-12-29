using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.App.Surfaces.Launcher;
using Mantle.App.Surfaces.Bar.Notifications;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Features.TaskManager.Pages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.TaskManagerWindow.Views;

/// <summary>Get ready to game: the switch, what happened last, and the apps with their ticks. A row is made once for each app and
/// written into after that. While the pointer or the keyboard is in the list no row changes places: a click must not land on
/// another app because a new sample came.</summary>
[TaskPageView("game")]
internal sealed class GameView : TaskPageView
{
    const double TickWide = 32, FreesWide = 72, ReopenWide = 112;

    sealed class Row
    {
        public required Grid Root;
        public required TaskButton Tick, Reopen;
        public required Border Picture;
        public required TextBlock Letter, Name, Note, Frees;
        public required Image Image;
        public GameRow Now = null!;
        public bool Pictured;
    }

    GamePage P => (GamePage)Page;

    ScrollViewer _scroll = null!;
    TaskButton _auto = null!;
    LauncherStack _lines = null!;
    LauncherStack _list = null!;
    Grid _heads = null!;
    TextBlock _blank = null!;
    readonly Dictionary<string, Row> _rows = new(StringComparer.Ordinal);
    readonly Dictionary<string, ImageSource?> _pics = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _asked = new(StringComparer.OrdinalIgnoreCase);
    IReadOnlyList<GameLine> _said = Array.Empty<GameLine>();
    bool _over, _made;

    protected override FrameworkElement? Make()
    {
        var intro = Ui.T(GamePage.Intro, 13, "LvBarInk2", wrap: true);
        intro.Margin = new Thickness(4, 0, 4, 0);

        var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 8, 0, 8), Children = { Ui.T(GamePage.AutoLabel, 13, wrap: true), Ui.T(GamePage.AutoHelp, 12, "LvBarInk2", wrap: true) } };
        _auto = Ui.Switch(GamePage.AutoLabel, "taskmgr.game.auto", P.AutoOn, _ => Do(GamePage.Auto));
        var auto = Card(new Grid { MinHeight = 48, ColumnSpacing = 16, ColumnDefinitions = { new(), new() { Width = GridLength.Auto } }, Children = { words, TaskUi.At(_auto, 0, 1) } });

        _lines = new LauncherStack(AutomationControlType.Group) { Spacing = 4, Margin = new Thickness(4, 0, 4, 0), Visibility = Visibility.Collapsed };
        AutomationProperties.SetLiveSetting(_lines, AutomationLiveSetting.Polite);
        TaskUi.Named(_lines, "What happened", "taskmgr.game.lines");

        _heads = Columns();
        _heads.Margin = new Thickness(0, 4, 0, 4);
        var frees = Ui.T("Frees", 12, "LvBarInk2");
        frees.HorizontalAlignment = HorizontalAlignment.Right;
        _heads.Children.Add(TaskUi.At(Ui.T("App", 12, "LvBarInk2"), 0, 2));
        _heads.Children.Add(TaskUi.At(frees, 0, 3));
        _heads.Children.Add(TaskUi.At(Ui.T("After the game", 12, "LvBarInk2"), 0, 4));

        _list = new LauncherStack(AutomationControlType.List);
        TaskUi.Named(_list, "Apps to close before games", "taskmgr.game.list");
        _list.PointerEntered += (_, _) => _over = true;
        _list.PointerExited += (_, _) => { _over = false; Order(); };
        _list.Background = Ui.B("LvBarFillHover", 0);                      // takes the pointer between two rows too
        _blank = Ui.T("", 13, "LvBarInk2", wrap: true);
        _blank.Margin = new Thickness(0, 12, 0, 12);
        AutomationProperties.SetAutomationId(_blank, "taskmgr.game.blank");

        _scroll = new ScrollViewer
        {
            Content = TaskUi.Scrolled(new StackPanel
            {
                Spacing = 12, Margin = new Thickness(8, 4, 12, 16), MaxWidth = 760,
                Children = { intro, auto, _lines, Card(new StackPanel { Children = { _heads, _blank, _list } }) },
            }),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled, IsTabStop = false,
        };
        return TaskUi.Named(_scroll, "Get ready to game", "taskmgr.game");
    }

    Border Card(UIElement child) => new() { CornerRadius = new CornerRadius(8), Background = Ui.B("LvBarFillHover"), Padding = new Thickness(12, 4, 12, 4), Child = child };

    static Grid Columns() => new()
    {
        ColumnSpacing = 8,
        ColumnDefinitions = { new() { Width = new GridLength(TickWide) }, new() { Width = new GridLength(20) }, new(), new() { Width = new GridLength(FreesWide) }, new() { Width = new GridLength(ReopenWide) } },
    };

    void Do(string id) => _ = Shell.PickAsync(id);

    public override void Focus() => _auto.Focus(FocusState.Programmatic);

    public override void Draw(ShellPart what)
    {
        if (!Shell.Watching && _made) return;                                // nobody sees it; the next number draws it
        _made = true;
        var p = P;
        _auto.Checked = p.AutoOn;
        Say(p.Lines);
        var rows = p.Rows;
        var keep = rows.Select(r => r.Identity).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in _rows.Keys.Where(k => !keep.Contains(k)).ToArray()) { _list.Children.Remove(_rows[gone].Root); _rows.Remove(gone); }
        foreach (var r in rows)
        {
            if (!_rows.TryGetValue(r.Identity, out var row)) { row = _rows[r.Identity] = New(r); _list.Children.Add(row.Root); }
            Write(row, r);
        }
        Order();
        Show(_heads, rows.Count > 0);
        Set(_blank, p.Blank ?? "");
        Show(_blank, p.Blank is not null);
    }

    void Order()
    {
        if (_over || Keys()) return;
        int at = 0;
        foreach (var r in P.Rows)
        {
            if (!_rows.TryGetValue(r.Identity, out var row)) continue;
            int now = _list.Children.IndexOf(row.Root);
            if (now < at) continue;                                          // not there, or placed already: a move past the end throws
            if (now > at) _list.Children.Move((uint)now, (uint)at);
            at++;
        }
    }

    bool Keys()
    {
        if (_list.XamlRoot is not { } root) return false;
        for (var e = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root) as DependencyObject; e != null; e = VisualTreeHelper.GetParent(e))
            if (ReferenceEquals(e, _list)) return true;
        return false;
    }

    Row New(GameRow r)
    {
        string id = r.Identity, file = r.File.ToLowerInvariant();
        var g = Columns();
        g.MinHeight = 32;
        var tick = Ui.Check("", "taskmgr.game.tick." + file, r.Ticked, _ => Do(GamePage.TickPrefix + id));
        tick.VerticalAlignment = VerticalAlignment.Center;
        var reopen = Ui.Check(GamePage.ReopenLabel, "taskmgr.game.reopen." + file, r.Reopen, _ => Do(GamePage.ReopenPrefix + id));
        reopen.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(reopen, GamePage.ReopenTip);
        var letter = Ui.T("", 11, semi: true);
        letter.HorizontalAlignment = HorizontalAlignment.Center;
        letter.VerticalAlignment = VerticalAlignment.Center;
        var picture = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(4), Background = Ui.B("LvBarFillOn"), Child = letter, VerticalAlignment = VerticalAlignment.Center };
        var name = Ui.T("");
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var note = Ui.T("", 12, "LvBarInk2", wrap: true);
        note.Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(note, "taskmgr.game.why." + file);
        var frees = Ui.T("", 13);
        frees.HorizontalAlignment = HorizontalAlignment.Right;
        frees.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAutomationId(frees, "taskmgr.game.frees." + file);
        g.Children.Add(tick);
        g.Children.Add(TaskUi.At(picture, 0, 1));
        g.Children.Add(TaskUi.At(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 0, 4), Children = { name, note } }, 0, 2));
        g.Children.Add(TaskUi.At(frees, 0, 3));
        g.Children.Add(TaskUi.At(reopen, 0, 4));
        return new Row { Root = g, Tick = tick, Reopen = reopen, Picture = picture, Letter = letter, Image = new Image { Width = 20, Height = 20 }, Name = name, Note = note, Frees = frees };
    }

    void Write(Row w, GameRow r)
    {
        Picture(w, r);
        w.Tick.Checked = r.Ticked;
        w.Reopen.Checked = r.Reopen;
        if (w.Now == r) return;
        w.Now = r;
        Set(w.Name, r.Name);
        AutomationProperties.SetName(w.Tick, $"Close {r.Name} before games");
        AutomationProperties.SetName(w.Reopen, $"Reopen {r.Name} after the game");
        w.Tick.Off = r.Lock is not null;
        ToolTipService.SetToolTip(w.Tick, r.Lock ?? $"Close {r.Name} before games");
        Show(w.Reopen, r.CanReopen);
        Set(w.Frees, r.Frees);
        Set(w.Note, r.Note ?? "");
        w.Note.Foreground = Ui.B(r.Bad ? "LvBarWarn" : "LvBarInk2");
        Show(w.Note, r.Note is not null);
    }

    void Picture(Row w, GameRow r)
    {
        if (w.Pictured) return;
        if (r.Path is { Length: > 0 } path)
        {
            if (_pics.TryGetValue(path, out var pic))
            {
                w.Pictured = true;
                if (pic is not null) { w.Image.Source = pic; w.Picture.Background = null; w.Picture.Child = w.Image; return; }
            }
            else if (Shell.Icons.Of(path).Data is { } data && _asked.Add(path)) _ = LoadAsync(path, data);
        }
        Set(w.Letter, r.Name.Length > 0 ? r.Name[..1].ToUpperInvariant() : "");
    }

    async System.Threading.Tasks.Task LoadAsync(string path, string data)
    {
        try { _pics[path] = await BarLook.Pic(data, Ui.Log); }
        catch (Exception e) { _pics[path] = null; Ui.Log($"a row's picture was not drawn ({e.GetType().Name})"); }
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
        foreach (var w in _rows.Values) if (w.Now?.Path is { } p && string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) Picture(w, w.Now);
    }

    void Say(IReadOnlyList<GameLine> lines)
    {
        if (lines.SequenceEqual(_said)) return;
        _said = lines;
        _lines.Children.Clear();
        foreach (var l in lines)
        {
            var t = Ui.T(l.Text, l.Head ? 13 : 12, l.Bad ? "LvBarWarn" : l.Head ? "LvBarInk" : "LvBarInk2", semi: l.Head, wrap: true);
            if (l.Head && _lines.Children.Count > 0) t.Margin = new Thickness(0, 6, 0, 0);
            _lines.Children.Add(t);
        }
        Show(_lines, lines.Count > 0);
        TaskUi.Live(_lines, lines.Count > 0 ? string.Join(". ", lines.Select(l => l.Text)) : "What happened");
    }

    static void Set(TextBlock t, string words) { if (t.Text != words) t.Text = words; }
    static void Show(UIElement e, bool on) { var v = on ? Visibility.Visible : Visibility.Collapsed; if (e.Visibility != v) e.Visibility = v; }
}
