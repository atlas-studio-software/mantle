using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Files.Model;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using VK = Windows.System.VirtualKey;

namespace Mantle.App.Surfaces.Files;

/// The row of commands under the address, and every menu. Both offer the same commands: what can't be done now is dimmed
/// and says why.
internal sealed partial class FilesWindow
{
    // ---- the command row ----

    StackPanel _cmdLeft = null!, _cmdRight = null!;
    Button _new = null!, _cutBtn = null!, _copyBtn = null!, _pasteBtn = null!, _renameBtn = null!, _deleteBtn = null!, _undoBtn = null!, _redoBtn = null!, _sortBtn = null!, _viewBtn = null!, _moreBtn = null!;
    Button _emptyBtn = null!, _restoreBtn = null!, _restoreAllBtn = null!, _purgeBtn = null!;
    TextBlock _cmdNote = null!;

    Grid BuildCommands()
    {
        var g = new Grid { Padding = new Thickness(12, 0, 12, 0) };
        _cmdLeft = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Left };
        _cmdRight = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right };
        void L(Button b) => _cmdLeft.Children.Add(b);
        L(_new = Drops("New", "files-new", NewItems));
        L(_cutBtn = IconBtn("\uE8C6", "Cut", "files-cut", () => Clip(cut: true), tip: "Cut (Ctrl+X)"));
        L(_copyBtn = IconBtn("\uE8C8", "Copy", "files-copy", () => Clip(cut: false), tip: "Copy (Ctrl+C)"));
        L(_pasteBtn = IconBtn("\uE77F", "Paste", "files-paste", Paste, tip: "Paste (Ctrl+V)"));
        L(_renameBtn = IconBtn("\uE8AC", "Rename", "files-rename-btn", Rename, tip: "Rename (F2)"));
        L(_deleteBtn = IconBtn("\uE74D", "Delete", "files-delete", Delete, hoverInk: "LvBarDown", tip: "Delete (Del)"));
        L(_restoreBtn = PillBtn("Restore", "files-restore", () => Restore(all: false)));
        L(_restoreAllBtn = PillBtn("Restore all items", "files-restore-all", () => Restore(all: true)));
        L(_purgeBtn = IconBtn("\uE74D", "Delete for good", "files-purge", Delete, hoverInk: "LvBarDown", tip: "Delete for good (Del)"));
        L(_emptyBtn = PillBtn("Empty Recycle Bin", "files-empty", () => _ = EmptyBin()));
        Dress(_emptyBtn, "LvBarFillOn", "LvBarDown", "LvBarFillStrong", "LvBarDown");
        _cmdNote = T("", 12.5, "LvBarInk2");
        _cmdNote.Margin = new Thickness(4, 0, 8, 0);
        _cmdLeft.Children.Add(_cmdNote);
        L(_sortBtn = Drops("Sort", "files-sort", SortItems));
        L(_viewBtn = Drops("View", "files-view", ViewItems));
        L(_filterBtn = Drops("Filter", "files-filter", FilterItems));     // FilesWindow.Find.cs
        L(_moreBtn = IconBtn("\uE712", "More commands", "files-more", () => Under(_moreBtn, "More commands", MoreItems())));
        _cmdRight.Children.Add(_undoBtn = IconBtn("\uE7A7", "Undo", "files-undo", Undo));
        _cmdRight.Children.Add(_redoBtn = IconBtn("\uE7A6", "Redo", "files-redo", Redo));
        g.Children.Add(_cmdLeft); g.Children.Add(_cmdRight);
        return g;
    }

    /// A pill with a small arrow that opens a menu under itself.
    Button Drops(string words, string id, Func<List<FilesMenuItem?>> items)
    {
        Button b = null!;
        b = PillBtn(words, id, () => Under(b, words, items()));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(new TextBlock { Text = words, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var arrow = G("\uE70D", 9);
        arrow.Margin = new Thickness(0, 2, 0, 0);
        row.Children.Add(arrow);
        b.Content = row;
        return b;
    }

    /// Only what changed is touched: it runs on every selection change.
    void BarRender()
    {
        if (_closing || _tabs.Count == 0) return;
        bool bin = InBin, here = CanMakeHere, files = Cur.Kind is "folder" or "home", touch = CanTouch;
        foreach (var b in new[] { _new, _cutBtn, _copyBtn, _pasteBtn, _renameBtn, _deleteBtn }) Show(b, files);
        foreach (var b in new[] { _emptyBtn, _restoreBtn, _restoreAllBtn, _purgeBtn }) Show(b, bin);
        Show(_sortBtn, (files || bin) && !_slim); Show(_viewBtn, (files || bin) && !_slim); Show(_filterBtn, files || bin);
        _new.IsEnabled = here; _pasteBtn.IsEnabled = here;
        _cutBtn.IsEnabled = _copyBtn.IsEnabled = _renameBtn.IsEnabled = _deleteBtn.IsEnabled = touch;
        _restoreBtn.IsEnabled = _purgeBtn.IsEnabled = Cur.Sel.Count > 0;
        _restoreAllBtn.IsEnabled = _emptyBtn.IsEnabled = Cur.Items.Count > 0;
        string note = files || bin ? "" : Cur.Path == FilesModel.Network ? "Network locations" : "Drives and folders on this PC";
        if (_cmdNote.Text != note) _cmdNote.Text = note;
        Show(_cmdNote, note.Length > 0);
        _undoBtn.IsEnabled = _undoLabel != null;
        ToolTipService.SetToolTip(_undoBtn, _undoLabel != null ? $"Undo: {_undoLabel} (Ctrl+Z)" : "Undo (Ctrl+Z): nothing to undo");
        Show(_redoBtn, _redoLabel != null);
        ToolTipService.SetToolTip(_redoBtn, $"Redo: {_redoLabel} (Ctrl+Y)");

        static void Show(UIElement e, bool on) { var v = on ? Visibility.Visible : Visibility.Collapsed; if (e.Visibility != v) e.Visibility = v; }
    }

    // ---- what the menus hold ----

    /// <summary>One row of a menu; null in a list is a line. <see cref="Sub"/>: it opens another list in the same place; <see cref="Stay"/>: this list again, changed.</summary>
    sealed record FilesMenuItem(string Words, Action? Act = null, string? Keys = null, bool On = true, bool Checked = false, bool Warn = false, string? Why = null, Func<Task<List<FilesMenuItem?>>>? Sub = null, bool Stay = false);

    static FilesMenuItem Into(string words, Func<List<FilesMenuItem?>> items, bool on = true, string? why = null) => new(words, On: on, Why: why, Sub: () => Task.FromResult(items()));

    List<FilesMenuItem?> NewItems() => new()
    {
        new("Folder", MakeFolder, "Ctrl+Shift+N"),
        new("Text document", MakeText),
    };

    List<FilesMenuItem?> SortItems()
    {
        var t = Cur;
        var o = new List<FilesMenuItem?>();
        foreach (var c in t.Cols)
            if (FilesModel.Cols.TryGetValue(c.Id, out var def)) { string by = def.Sort; o.Add(new(FilesModel.ColLabel(c.Id, t.Kind), () => Sorted(by, t.Desc), Checked: t.Sort == by)); }
        o.Add(null);
        o.Add(new("Ascending", () => Sorted(t.Sort, false), Checked: !t.Desc));
        o.Add(new("Descending", () => Sorted(t.Sort, true), Checked: t.Desc));
        o.Add(null);
        o.Add(Into("Group by", GroupItems));
        return o;
        void Sorted(string by, bool desc) { t.SetSort(by, desc, Now()); SaveView(); Changed(); }
    }

    List<FilesMenuItem?> GroupItems() => FilesModel.Groups.Select(g => (FilesMenuItem?)new FilesMenuItem(g switch
    {
        "none" => "None", "type" => "Type", "size" => "Size", "letter" => "First letter", _ => Cur.Kind == "recycle" ? "Date deleted" : "Date modified",
    }, () => { Cur.SetGroup(g, Now()); SaveView(); Changed(); }, Checked: Cur.Group == g)).ToList();

    List<FilesMenuItem?> ViewItems()
    {
        var t = Cur;
        bool grid = t.View == "grid";
        return new()
        {
            new("Large icons", () => SetView("grid", "large"), "Ctrl+Shift+2", Checked: grid && t.Size == "large"),
            new("Medium icons", () => SetView("grid", "medium"), "Ctrl+Shift+3", Checked: grid && t.Size == "medium"),
            new("Small icons", () => SetView("grid", "small"), "Ctrl+Shift+4", Checked: grid && t.Size == "small"),
            new("List", () => SetView("list"), "Ctrl+Shift+5", Checked: t.View == "list"),
            new("Details", () => SetView("details"), "Ctrl+Shift+6", Checked: t.View == "details"),
            null,
            new("Compact view", () => SetOpt("compact", !_compact), Checked: _compact),
            new("Item check boxes", () => SetOpt("checkboxes", !_checks), Checked: _checks),
            HiddenItem(), ExtItem(),
        };
    }
    FilesMenuItem HiddenItem() => new("Show hidden items", () => SetOpt("showHidden", !_showHidden), Checked: _showHidden);
    FilesMenuItem ExtItem() => new("Show file name extensions", () => SetOpt("showExtensions", !_showExt), Checked: _showExt);

    FilesMenuItem UndoItem() => new(_undoLabel != null ? $"Undo: {_undoLabel}" : "Undo", Undo, "Ctrl+Z", On: _undoLabel != null, Why: "Nothing to undo");
    void AddRedo(List<FilesMenuItem?> o) { if (_redoLabel != null) o.Add(new($"Redo: {_redoLabel}", Redo, "Ctrl+Y")); }

    List<FilesMenuItem?> MoreItems()
    {
        var o = new List<FilesMenuItem?>();
        if (_slim && Cur.Kind != "place") { o.Add(Into("View", ViewItems)); o.Add(Into("Sort by", SortItems)); o.Add(null); }
        o.Add(UndoItem());
        AddRedo(o);
        o.Add(null);
        bool any = Cur.Arr.Shown.Count > 0;
        o.Add(new("Select all", () => { Cur.Sel.All(); Picked(); }, "Ctrl+A", On: any));
        o.Add(new("Invert selection", () => { Cur.Sel.Invert(); Picked(); }, On: any));
        o.Add(new("Select none", () => { Cur.Sel.Clear(); Picked(); }, "Esc", On: Cur.Sel.Count > 0));
        o.Add(null);
        if (CanTouch) { o.Add(new("Copy path", () => CopyPath(ChosenPaths()), "Ctrl+Shift+C")); o.Add(ZipItem()); }
        if (CanMakeHere) o.Add(TerminalItem(Cur.Path));
        o.Add(new("Refresh", RefreshNow, "F5"));
        o.Add(null);
        o.Add(new("Preview pane", () => TogglePane("preview"), "Alt+P", Checked: _side == "preview"));
        o.Add(new("Properties pane", () => TogglePane("properties"), "Alt+Enter", Checked: _side == "properties"));
        return o;
    }

    FilesMenuItem ZipItem() => new("Compress to ZIP file", Zip);
    FilesMenuItem TerminalItem(string path) => new("Open in Terminal", () => _ = Shell("terminal", new JsonObject { ["path"] = path }, "The terminal did not open"));
    FilesMenuItem PinItem(string path, bool on = true)
    {
        bool pinned = _pins.Exists(p => FilesModel.SamePath(p.Path, path));
        return new(pinned ? "Unpin from Home" : "Pin to Home", () => Pin(path, !pinned), On: on, Why: "Only a folder can be pinned");
    }

    void ItemMenu(double x, double y)
    {
        var t = Cur;
        var rows = Chosen();
        if (rows.Count == 0) return;
        var o = new List<FilesMenuItem?>();
        if (InBin)
        {
            o.Add(new("Restore", () => Restore(all: false)));
            o.Add(new("Delete for good", Delete, "Del", Warn: true));
            o.Add(null);
            o.Add(PropsItem());
            ShowMenu("Commands", x, y, o);
            return;
        }
        var it = rows[0];
        string path = t.PathOf(it);
        bool one = rows.Count == 1, place = t.Kind == "place";
        o.Add(new("Open", () => OpenSelected(false), "Enter"));
        if (one && it.D)
        {
            o.Add(new("Open in new tab", () => NewTab(path, behind: true), "Ctrl+Enter"));
            o.Add(new("Open in new window", () => _ = Shell("newwindow", new JsonObject { ["path"] = path }, "No new window")));
            if (!FilesModel.IsVirtual(path)) o.Add(TerminalItem(path));
        }
        if (one && !it.D) o.Add(new("Open with", Sub: () => OpenWith(path)));
        if (one && (t.Searching || t.Kind == "home") && FilesModel.ParentOf(path) is { } up) o.Add(new("Open file location", () => GoTo(up, FilesModel.BaseName(path))));
        if (place)
        {
            if (one && !FilesModel.IsVirtual(path)) { o.Add(null); o.Add(PinItem(path)); o.Add(new("Copy path", () => CopyPath(new() { path }))); }
            if (one && !FilesModel.IsVirtual(path)) o.Add(PropsItem());
            ShowMenu("Commands", x, y, o);
            return;
        }
        o.Add(null);
        o.Add(new("Cut", () => Clip(cut: true), "Ctrl+X"));
        o.Add(new("Copy", () => Clip(cut: false), "Ctrl+C"));
        if (one && it.D) o.Add(new("Paste into this folder", () => PasteInto(path)));
        o.Add(new("Copy path", () => CopyPath(ChosenPaths()), "Ctrl+Shift+C"));
        o.Add(null);
        o.Add(new("Rename", Rename, "F2"));
        o.Add(new("Delete", Delete, "Del", Warn: true));
        o.Add(null);
        o.Add(ZipItem());
        if (one && FilesModel.ExtOf(it.N, it.D) == ".zip") o.Add(new("Extract all", () => Unzip(path)));
        if (one && it.D) o.Add(PinItem(path));
        o.Add(null);
        o.Add(PropsItem());
        ShowMenu("Commands", x, y, o);
    }

    void PageMenu(double x, double y)
    {
        var t = Cur;
        var o = new List<FilesMenuItem?>();
        if (t.Kind != "place") { o.Add(Into("View", ViewItems)); o.Add(Into("Sort by", SortItems)); o.Add(Into("Group by", GroupItems)); o.Add(null); }
        if (InBin)
        {
            o.Add(new("Empty Recycle Bin", () => _ = EmptyBin(), On: t.Items.Count > 0, Warn: true, Why: "It is already empty"));
            o.Add(new("Restore all items", () => Restore(all: true), On: t.Items.Count > 0, Why: "It is empty"));
            o.Add(null);
            o.Add(new("Refresh", RefreshNow, "F5"));
        }
        else
        {
            if (t.Kind != "place")
            {
                o.Add(Into("New", NewItems, CanMakeHere, "Open a folder first"));
                o.Add(new("Paste", Paste, "Ctrl+V", On: CanMakeHere, Why: "Open a folder first"));
            }
            o.Add(UndoItem());
            AddRedo(o);
            o.Add(new("Refresh", RefreshNow, "F5"));
            if (CanMakeHere) { o.Add(null); o.Add(TerminalItem(t.Path)); o.Add(PinItem(t.Path)); o.Add(new("Copy path", () => CopyPath(new() { t.Path }))); o.Add(PropsItem(t.Path)); }
        }
        ShowMenu("Commands", x, y, o);
    }

    void PlaceMenu(double x, double y, string path)
    {
        bool real = !FilesModel.IsVirtual(path);
        ShowMenu("Place", x, y, new()
        {
            new("Open", () => GoTo(path)),
            new("Open in new tab", () => NewTab(path, behind: true)),
            new("Open in new window", () => _ = Shell("newwindow", new JsonObject { ["path"] = path }, "No new window")),
            null,
            PinItem(path, real),
            new("Copy path", () => CopyPath(new() { path }), On: real, Why: "It has no path"),
            new("Properties", () => OpenPane("properties", path), On: real, Why: "It has none"),
        });
    }

    /// Of what is selected, or of `of` (the folder on show).
    FilesMenuItem PropsItem(string? of = null) => new("Properties", () => OpenPane("properties", of), of == null ? "Alt+Enter" : null);

    // ---- what only a menu does ----

    /// A command with nothing to show but its failure (or, under test, what it would have done).
    async Task Shell(string cmd, JsonObject args, string failed)
    {
        var r = await Call(cmd, args);
        if (_closing) return;
        if (!r.Ok) Toast(failed, FilesModel.PlainReason(r.Error));
        else if (Flag(r.Result, "dryRun")) Toast(Str(r.Result, "reason") ?? "test mode: nothing was done");
    }

    async Task<List<FilesMenuItem?>> OpenWith(string path)
    {
        var o = new List<FilesMenuItem?>();
        var r = await Call("handlers", new JsonObject { ["path"] = path });
        if (!r.Ok) o.Add(new("The apps could not be read", On: false, Why: FilesModel.PlainReason(r.Error)));
        else
            foreach (var h in Each(r.Result, "handlers"))
                if (Str(h, "handler") is { } id && Str(h, "name") is { } name)
                    o.Add(new(name, () => _ = Shell("openwith", new JsonObject { ["path"] = path, ["handler"] = id }, $"It did not open in {name}")));
        if (o.Count == 0) o.Add(new("Windows lists no apps for this kind of file", On: false));
        o.Add(null);
        o.Add(new("Choose another app", () => _ = Shell("openwithdialog", new JsonObject { ["path"] = path }, "The app list did not open")));
        return o;
    }

    void Zip()
    {
        if (!CanTouch) return;
        var paths = ChosenPaths();
        string? dir = FilesModel.ParentOf(paths[0]);
        _ = Run("zip", new JsonObject { ["items"] = Words(paths) }, new Job { Label = $"Compressing {ItemsOf(paths.Count)}", Op = "zip", After = dir == null ? null : PickNew(dir) });
    }

    void Unzip(string path)
    {
        string? dir = FilesModel.ParentOf(path);
        _ = Run("unzip", new JsonObject { ["path"] = path }, new Job { Label = $"Extracting \"{FilesModel.BaseName(path)}\"", Op = "unzip", After = dir == null ? null : PickNew(dir) });
    }

    // ---- the menu itself ----

    sealed class MenuUp { public required Floating Card; public required Border Catch; public required List<FilesCell> Rows; }
    MenuUp? _menu;
    int _menuGen;

    void Under(FrameworkElement el, string name, List<FilesMenuItem?> items)
    {
        var p = el.TransformToVisual(_root).TransformPoint(new Point(0, el.ActualHeight + 4));
        ShowMenu(name, p.X, p.Y, items);
    }

    void ShowMenu(string name, double x, double y, List<FilesMenuItem?> items, int at = -1)
    {
        CloseMenus();
        EndRename(true, left: true);
        if (_closing || _ask != null || items.Count == 0) return;
        bool marks = items.Exists(i => i is { Checked: true });
        var s = new StackPanel { Padding = new Thickness(6) };
        var rows = new List<FilesCell>();
        foreach (var i in items)
        {
            if (i == null) { s.Children.Add(new Border { Height = 1, Margin = new Thickness(8, 5, 8, 5), Background = B("LvBarHair") }); continue; }
            var c = MenuRow(i, marks, () => Take(i));
            if (i.Sub != null) _menuSubs.Add(c);
            rows.Add(c); s.Children.Add(c);
        }
        var catcher = new Border { Background = new SolidColorBrush(default) };
        catcher.PointerPressed += (_, e) => { e.Handled = true; CloseMenus(); FocusListSoon(); };
        _over.Children.Add(catcher);
        var f = Float("menu", 14, new ScrollViewer { Content = s, IsTabStop = false, HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, AutomationControlType.Menu, name, "files-menu");
        f.Box.MinWidth = 200; f.Box.MaxWidth = 380; f.Box.MaxHeight = Math.Max(120, _root.ActualHeight - 16);
        f.Box.HorizontalAlignment = HorizontalAlignment.Left; f.Box.VerticalAlignment = VerticalAlignment.Top;
        _menu = new MenuUp { Card = f, Catch = catcher, Rows = rows };
        f.Box.Measure(new Size(380, f.Box.MaxHeight));
        double w = f.Box.DesiredSize.Width, h = f.Box.DesiredSize.Height;
        x = Math.Clamp(x, 8, Math.Max(8, _root.ActualWidth - w - 8));
        y = Math.Clamp(y, 8, Math.Max(8, _root.ActualHeight - h - 8));       // whole, inside the window
        f.Box.Margin = new Thickness(x, y, 0, 0);
        f.Box.Loaded += (_, _) => (at >= 0 && at < rows.Count ? rows[at] : rows.Find(r => r.IsEnabled))?.Focus(FocusState.Programmatic);
        if (at < 0) LevitateMotion.PopIn(f.Box);

        async void Take(FilesMenuItem i)
        {
            if (!i.On) return;
            if (i.Sub == null) { CloseMenus(); FocusListSoon(); i.Act?.Invoke(); return; }
            int gen = _menuGen;
            var sub = await i.Sub();
            if (gen == _menuGen && !_closing) ShowMenu(i.Stay ? name : i.Words, x, y, sub, i.Stay ? items.IndexOf(i) : -1);  // still the same menu up
        }
    }

    FilesCell MenuRow(FilesMenuItem i, bool marks, Action act)
    {
        var c = new FilesCell(AutomationControlType.MenuItem) { Height = 32, IsEnabled = i.On, Act = act, Opacity = i.On ? 1 : .45 };
        var g = new Grid { Padding = new Thickness(10, 0, 10, 0), ColumnSpacing = 10 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = marks ? new GridLength(14) : new GridLength(0) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (!marks) g.ColumnSpacing = 0;
        if (i.Checked) g.Children.Add(G("\uE73E", 12, OwnedInk.AccentKey));
        g.Children.Add(At(T(i.Words, 13, i.Warn ? "LvBarDown" : "LvBarInk"), 0, 1));
        if (i.Sub != null && !i.Stay) g.Children.Add(At(G("\uE76C", 10, "LvBarInk2"), 0, 2));
        else if (i.Keys != null) { var k = At(T(i.Keys, 12, "LvBarInk3"), 0, 2); k.Margin = new Thickness(24, 0, 0, 0); g.Children.Add(k); }
        c.Plate.Child = g;
        c.Fill(null, B("LvBarFillOn"));
        c.Stop();
        c.Tapped += (_, e) => { e.Handled = true; act(); };
        Named(c, i.Words, "files-menu-" + Slug(i.Words));
        if (!i.On && i.Why != null) AutomationProperties.SetHelpText(c, i.Why);
        if (i.Checked) AutomationProperties.SetItemStatus(c, "on");
        return c;
    }

    static string Slug(string words)
    {
        int colon = words.IndexOf(':');
        return new string((colon > 0 ? words[..colon] : words).ToLowerInvariant().Select(ch => char.IsAsciiLetterOrDigit(ch) ? ch : '-').ToArray());
    }

    void CloseMenus()
    {
        _menuGen++;
        if (_menu is not { } m) return;
        _menu = null;
        _menuSubs.Clear();
        _over.Children.Remove(m.Catch);
        Unfloat(m.Card);
    }

    bool MenuKey(KeyRoutedEventArgs e)
    {
        if (_menu is not { } m) return false;
        int step = e.Key switch { VK.Down => 1, VK.Up => -1, VK.Tab => Shift ? -1 : 1, _ => 0 };
        if (e.Key is VK.Escape or VK.Left) { e.Handled = true; CloseMenus(); FocusListSoon(); }
        else if (e.Key is VK.Home or VK.End) { e.Handled = true; (e.Key == VK.Home ? m.Rows.Find(r => r.IsEnabled) : m.Rows.FindLast(r => r.IsEnabled))?.Focus(FocusState.Keyboard); }
        else if (step != 0)
        {
            e.Handled = true;
            var live = m.Rows.Where(r => r.IsEnabled).ToList();
            if (live.Count == 0) return true;
            int at = live.FindIndex(r => r.FocusState != FocusState.Unfocused);
            live[at < 0 ? 0 : (at + step + live.Count) % live.Count].Focus(FocusState.Keyboard);
        }
        else if (e.Key == VK.Right && m.Rows.Find(r => r.FocusState != FocusState.Unfocused) is { } on && _menuSubs.Contains(on)) { e.Handled = true; on.Act?.Invoke(); }
        return true;
    }
    readonly HashSet<FilesCell> _menuSubs = new();

    /// The menu key, or Shift+F10: by the chosen row, else in the middle of the page.
    void KeyMenu()
    {
        var t = Cur;
        int f = t.Sel.Focus;
        if (t.Sel.Count > 0 && f >= 0 && _live.TryGetValue(f, out var r))
        {
            var p = r.Cell.TransformToVisual(_root).TransformPoint(new Point(40, Math.Min(r.Cell.ActualHeight, 32)));
            ItemMenu(p.X, p.Y);
        }
        else { var p = _list.TransformToVisual(_root).TransformPoint(new Point(40, 40)); if (t.Sel.Count > 0) ItemMenu(p.X, p.Y); else PageMenu(p.X, p.Y); }
    }
}
