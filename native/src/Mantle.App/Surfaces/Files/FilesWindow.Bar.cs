using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Files.Model;
using Microsoft.UI.Dispatching;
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
        void L(Button b, bool plate = false) => _cmdLeft.Children.Add(plate ? TipPlate(b) : b);
        L(_new = Drops("New", "files-new", NewItems));
        L(_cutBtn = IconBtn("\uE8C6", "Cut", "files-cut", () => Clip(cut: true), tip: "Cut (Ctrl+X)"), plate: true);
        L(_copyBtn = IconBtn("\uE8C8", "Copy", "files-copy", () => Clip(cut: false), tip: "Copy (Ctrl+C)"), plate: true);
        L(_pasteBtn = IconBtn("\uE77F", "Paste", "files-paste", Paste, tip: "Paste (Ctrl+V)"), plate: true);
        L(_renameBtn = IconBtn("\uE8AC", "Rename", "files-rename-btn", Rename, tip: "Rename (F2)"), plate: true);
        L(_deleteBtn = IconBtn("\uE74D", "Delete", "files-delete", Delete, hoverInk: "LvBarDown", tip: "Delete (Del)"), plate: true);
        L(_restoreBtn = PillBtn("Restore", "files-restore", () => Restore(all: false)));
        L(_restoreAllBtn = PillBtn("Restore all items", "files-restore-all", () => Restore(all: true)));
        L(_purgeBtn = IconBtn("\uE74D", "Delete permanently", "files-purge", Delete, hoverInk: "LvBarDown", tip: "Delete permanently (Del)"), plate: true);
        L(_emptyBtn = PillBtn("Empty Recycle Bin", "files-empty", () => _ = EmptyBin()));
        Dress(_emptyBtn, "LvBarFillOn", "LvBarDown", "LvBarFillStrong", "LvBarDown");
        _cmdNote = T("", 12.5, "LvBarInk2");
        _cmdNote.Margin = new Thickness(4, 0, 8, 0);
        _cmdLeft.Children.Add(_cmdNote);
        L(_sortBtn = Drops("Sort", "files-sort", SortItems));
        L(_viewBtn = Drops("View", "files-view", ViewItems));
        L(_filterBtn = Drops("Filter", "files-filter", FilterItems));     // FilesWindow.Find.cs
        L(_moreBtn = IconBtn("\uE712", "More commands", "files-more", () => Under(_moreBtn, "More commands", MoreItems())));
        _cmdRight.Children.Add(TipPlate(_undoBtn = IconBtn("\uE7A7", "Undo", "files-undo", Undo)));
        _cmdRight.Children.Add(_redoBtn = IconBtn("\uE7A6", "Redo", "files-redo", Redo));
        g.Children.Add(_cmdLeft); g.Children.Add(_cmdRight);
        return g;
    }

    /// A pill with a small arrow that opens a menu under itself.
    Button Drops(string words, string id, Func<List<FilesMenuItem?>> items)
    {
        Button b = null!;
        b = PillBtn(words, id, () => Under(b, words, items(), items));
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
        bool bin = InBin, here = CanMakeHere, files = Cur.Kind is "folder" or "home", touch = CanTouch, own = Cur.AnyOwn;
        foreach (var b in new[] { _new, _cutBtn, _copyBtn, _pasteBtn, _renameBtn, _deleteBtn }) Show(b, files);
        foreach (var b in new[] { _emptyBtn, _restoreBtn, _restoreAllBtn, _purgeBtn }) Show(b, bin);
        Show(_sortBtn, (files || bin) && !_slim); Show(_viewBtn, (files || bin) && !_slim); Show(_filterBtn, files || bin);
        _new.IsEnabled = here; _pasteBtn.IsEnabled = here;
        _copyBtn.IsEnabled = touch;
        _cutBtn.IsEnabled = _renameBtn.IsEnabled = _deleteBtn.IsEnabled = own;
        _restoreBtn.IsEnabled = _purgeBtn.IsEnabled = Cur.Sel.Count > 0;
        _restoreAllBtn.IsEnabled = _emptyBtn.IsEnabled = Cur.Items.Count > 0;
        string note = files || bin ? "" : Cur.Path == FilesModel.Network ? "Network locations" : "Drives and folders on this PC";
        if (_cmdNote.Text != note) _cmdNote.Text = note;
        Show(_cmdNote, note.Length > 0);
        _undoBtn.IsEnabled = _undoLabel != null;
        SetTip(_undoBtn, _undoLabel != null ? $"Undo: {_undoLabel} (Ctrl+Z)" : "Undo (Ctrl+Z): nothing to undo");
        Show(_redoBtn, _redoLabel != null);
        SetTip(_redoBtn, $"Redo: {_redoLabel} (Ctrl+Y)");

        void Show(FrameworkElement e, bool on) { if (e is Button b && _plates.TryGetValue(b, out var plate)) e = plate; var v = on ? Visibility.Visible : Visibility.Collapsed; if (e.Visibility != v) e.Visibility = v; }
    }

    // ---- what the menus hold ----

    /// <summary>One row of a menu; null in a list is a line. <see cref="Sub"/>: it opens another list beside it; <see cref="Stay"/>: this list again, changed;
    /// <see cref="Asking"/>: what it says while that list is slow to come; <see cref="Wrap"/>: a sentence, read whole.</summary>
    sealed record FilesMenuItem(string Words, Action? Act = null, string? Keys = null, bool On = true, bool Checked = false, bool Warn = false, string? Why = null, Func<Task<List<FilesMenuItem?>>>? Sub = null, bool Stay = false, ImageSource? Pic = null, string? Asking = null, bool Wrap = false);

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

    FilesMenuItem ZipItem() => new("Compress to ZIP file", Zip, On: Cur.AnyOwn, Why: PinWhy);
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
            o.Add(new("Delete permanently", Delete, "Del", Warn: true));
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
        bool own = t.AnyOwn;
        o.Add(new("Cut", () => Clip(cut: true), "Ctrl+X", On: own, Why: PinWhy));
        o.Add(new("Copy", () => Clip(cut: false), "Ctrl+C"));
        if (one && it.D) o.Add(new("Paste into this folder", () => PasteInto(path)));
        o.Add(new("Copy path", () => CopyPath(ChosenPaths()), "Ctrl+Shift+C"));
        o.Add(null);
        o.Add(new("Rename", Rename, "F2", On: own, Why: PinWhy));
        o.Add(new("Delete", Delete, "Del", On: own, Warn: true, Why: PinWhy));
        o.Add(null);
        o.Add(ZipItem());
        if (one && FilesModel.ExtOf(it.N, it.D) == ".zip") o.Add(new("Extract all", () => Unzip(path)));
        if (one && it.D) o.Add(PinItem(path));
        o.Add(null);
        o.Add(MoreItem(ChosenPaths()));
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
            o.Add(null);
            o.Add(HiddenItem()); o.Add(ExtItem());
            if (t.Kind == "folder" && !FilesModel.IsVirtual(t.Path)) { o.Add(null); o.Add(TerminalItem(t.Path) with { On = !t.Searching, Why = "End the search first" }); o.Add(PinItem(t.Path)); o.Add(new("Copy path", () => CopyPath(new() { t.Path }))); o.Add(PropsItem(t.Path)); }
        }
        ShowMenu("Commands", x, y, o);
    }

    void PlaceMenu(double x, double y, string path)
    {
        bool real = !FilesModel.IsVirtual(path);
        var o = new List<FilesMenuItem?>
        {
            new("Open", () => GoTo(path)),
            new("Open in new tab", () => NewTab(path, behind: true)),
            new("Open in new window", () => _ = Shell("newwindow", new JsonObject { ["path"] = path }, "No new window")),
            null,
            PinItem(path, real),
            new("Copy path", () => CopyPath(new() { path }), On: real, Why: "It has no path"),
            new("Properties", () => OpenPane("properties", path), On: real, Why: "It has none"),
        };
        if (path == FilesModel.Recycle) { o.Add(null); o.Add(new("Empty Recycle Bin", () => _ = EmptyBin(), Warn: true)); }
        ShowMenu("Place", x, y, o);
    }

    /// Of what is selected, or of `of` (the folder on show).
    FilesMenuItem PropsItem(string? of = null) => new("Properties", () => OpenPane("properties", of), "Alt+Enter");

    // ---- what only a menu does ----

    /// A command with nothing to show but its failure (or, under test, what it would have done).
    async Task Shell(string cmd, JsonObject args, string failed)
    {
        var r = await Call(cmd, args);
        if (_closing) return;
        if (!r.Ok) Fail(failed, FilesModel.PlainReason(r.Error));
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
                    o.Add(new(name, () => _ = Shell("openwith", new JsonObject { ["path"] = path, ["handler"] = id }, $"It did not open in {name}"), Pic: await Decode(Str(h, "icon"))));
        if (r.Ok && Str(r.Result, "reason") is { } why) o.Add(new("Windows' own list could not be read", On: false, Why: FilesModel.PlainReason(why)));
        if (o.Count == 0) o.Add(new("Windows lists no apps for this kind of file", On: false));
        o.Add(null);
        o.Add(new("Choose another app", () => _ = Shell("openwithdialog", new JsonObject { ["path"] = path }, "The app list did not open")));
        return o;
    }

    // ---- other apps' commands: Core asks them in a process of their own (Core/Features/Files/Menu) ----

    string? _moreToken;                                                     // the list on screen; Core keeps its helper only that long

    FilesMenuItem MoreItem(List<string> paths) => new("More", Sub: () => OtherApps(paths), Asking: "Asking the other apps");

    async Task<List<FilesMenuItem?>> OtherApps(List<string> paths)
    {
        var r = await Call("verbs", new JsonObject { ["paths"] = Words(paths) });
        if (!r.Ok) return new() { new(FilesModel.PlainReason(r.Error), On: false, Wrap: true) };
        if (Str(r.Result, "token") is not { } token) return new() { new(Mantle.Core.Features.Files.Menu.FilesMenu.Nothing, On: false, Wrap: true) };
        var o = Rows(r.Result, "verbs");
        if (o.Count == 0) o.Add(new(Mantle.Core.Features.Files.Menu.FilesMenu.Nothing, On: false, Wrap: true));
        _moreToken = token;
        MoreGone();                                                         // the menu may have gone while they were asked
        return o;

        List<FilesMenuItem?> Rows(JsonElement e, string k)
        {
            var rows = new List<FilesMenuItem?>();
            foreach (var v in Each(e, k))
            {
                if (Str(v, "label") is not { Length: > 0 } label) continue;
                var sub = Rows(v, "sub");
                if (sub.Count > 0) rows.Add(Into(label, () => sub));
                else if (Num(v, "cmd") is { } cmd) rows.Add(new(label, () =>
                {
                    _moreToken = null;                                      // it runs now: Core lets the helper go when it is done
                    _ = Shell("verb", new JsonObject { ["token"] = token, ["cmd"] = (int)cmd }, $"\"{label}\" did not run");
                }));
            }
            return rows;
        }
    }

    /// Once the menu has really gone (a step between two lists closes one and opens the next), its helper is let go too.
    void MoreGone()
    {
        if (_moreToken == null) return;
        _ctx.Dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_closing || _menu != null || _moreToken is not { } token) return;
            _moreToken = null;
            _ = Call("verbsclosed", new JsonObject { ["token"] = token });
        });
    }

    void Zip()
    {
        if (!Cur.AnyOwn) return;
        var paths = OwnPaths();
        string? dir = FilesModel.ParentOf(paths[0]);
        _ = Run("zip", new JsonObject { ["items"] = Words(paths) }, new Job { Label = $"Compressing {ItemsOf(paths.Count)}", Op = "zip", After = dir == null ? null : PickNew(dir) });
    }

    void Unzip(string path)
    {
        string? dir = FilesModel.ParentOf(path);
        _ = Run("unzip", new JsonObject { ["path"] = path }, new Job { Label = $"Extracting \"{FilesModel.BaseName(path)}\"", Op = "unzip", After = dir == null ? null : PickNew(dir) });
    }

    // ---- the menu itself ----

    sealed class MenuUp { public required Floating Card; public Border? Catch; public required List<FilesCell> Rows; /* the list this one came out of */ public Action? Back; public MenuUp? Under; public FilesCell? From; }
    MenuUp? _menu;
    int _menuGen;

    void Under(FrameworkElement el, string name, List<FilesMenuItem?> items, Func<List<FilesMenuItem?>>? fresh = null)
    {
        var p = el.TransformToVisual(_root).TransformPoint(new Point(0, el.ActualHeight + 4));
        ShowMenu(name, p.X, p.Y, items, fresh: fresh);
    }

    void ShowMenu(string name, double x, double y, List<FilesMenuItem?> items, int at = -1, Action? back = null, Func<List<FilesMenuItem?>>? fresh = null, MenuUp? under = null, FilesCell? from = null, bool keys = true)
    {
        CloseMenus(under);
        EndRename(true, left: true);
        if (_closing || _ask != null) return;
        if (items.Count == 0) items = new() { new("Nothing here", On: false) };
        double mark = items.Exists(i => i?.Pic != null) ? 16 : items.Exists(i => i is { Checked: true }) ? 14 : 0;
        var s = new StackPanel { Padding = new Thickness(6) };
        var rows = new List<FilesCell>();
        MenuUp me = null!;
        foreach (var i in items)
        {
            if (i == null) { s.Children.Add(new Border { Height = 1, Margin = new Thickness(8, 5, 8, 5), Background = B("LvBarHair") }); continue; }
            int row = rows.Count;
            var c = MenuRow(i, mark, () => Take(i, row));
            if (i.Sub != null) _menuSubs.Add(c);
            Action rest = () => { CloseMenus(me); if (i is { Sub: not null, Stay: false }) { c.Focus(FocusState.Programmatic); Take(i, row, false); } };
            c.PointerMoved += (_, e) => MenuOver(c, e, rest);
            c.PointerEntered += (_, e) => MenuOver(c, e, rest);
            c.PointerExited += (_, _) => { if (ReferenceEquals(_menuOver, c)) { _menuOver = null; _menuRest?.Stop(); } };
            rows.Add(c); s.Children.Add(c);
        }
        Border? catcher = null;
        if (under == null)
        {
            catcher = new Border { Background = new SolidColorBrush(default) };
            catcher.PointerPressed += (_, e) => { e.Handled = true; CloseMenus(); FocusListSoon(); };
            _over.Children.Add(catcher);
            _menuStill = null;
        }
        else AutomationProperties.SetAutomationId(under.Card.Box, "files-menu-under");   // "files-menu" is the list the keys are in
        var f = Float("menu", 14, new ScrollViewer { Content = s, IsTabStop = false, HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, AutomationControlType.Menu, name, "files-menu");
        f.Box.MinWidth = 200; f.Box.MaxWidth = 380; f.Box.MaxHeight = Math.Max(120, _root.ActualHeight - 16);
        f.Box.HorizontalAlignment = HorizontalAlignment.Left; f.Box.VerticalAlignment = VerticalAlignment.Top;
        _menu = me = new MenuUp { Card = f, Catch = catcher, Rows = rows, Back = back, Under = under, From = from };
        from?.Fill(B("LvBarFillOn"), B("LvBarFillOn"));                      // where the inner list came out of
        f.Box.Measure(new Size(380, f.Box.MaxHeight));
        double w = f.Box.DesiredSize.Width, h = f.Box.DesiredSize.Height;
        if (from != null && under != null)
        {
            var p = from.TransformToVisual(_root).TransformPoint(new Point(0, 0));
            double left = under.Card.Box.Margin.Left, right = left + under.Card.Box.ActualWidth;
            x = right - 4 + w + 8 <= _root.ActualWidth ? right - 4 : left + 4 - w;   // beside its row, on the side with the room
            y = p.Y - 6;
        }
        x = Math.Clamp(x, 8, Math.Max(8, _root.ActualWidth - w - 8));
        y = Math.Clamp(y, 8, Math.Max(8, _root.ActualHeight - h - 8));       // whole, inside the window
        f.Box.Margin = new Thickness(x, y, 0, 0);
        if (keys) f.Box.Loaded += (_, _) => (at >= 0 && at < rows.Count ? rows[at] : rows.Find(r => r.IsEnabled))?.Focus(FocusState.Programmatic);
        if (at < 0) LevitateMotion.PopIn(f.Box);

        async void Take(FilesMenuItem i, int row, bool into = true)
        {
            void Inner(List<FilesMenuItem?> of) => ShowMenu(i.Words, x, y, of, back: () =>
            {
                if (fresh != null) { ShowMenu(name, x, y, fresh(), row, back, fresh, under); return; }
                CloseMenus(me); rows[row].Focus(FocusState.Keyboard);
            }, under: me, from: rows[row], keys: into);
            if (!i.On) return;
            if (i.Sub == null) { CloseMenus(); FocusListSoon(); i.Act?.Invoke(); return; }
            if (!i.Stay && _menu?.From is { } open && ReferenceEquals(open, rows[row]))
            {
                if (into) _menu.Rows.Find(r => r.IsEnabled)?.Focus(FocusState.Programmatic);   // the pointer had opened it already
                return;
            }
            int gen = _menuGen;
            var asked = i.Sub();
            if (i.Asking != null && !ReferenceEquals(await Task.WhenAny(asked, Task.Delay(250)), asked) && gen == _menuGen && !_closing)
            {
                Inner(new() { new(i.Asking, On: false) });
                gen = _menuGen;
            }
            var sub = await asked;
            if (gen != _menuGen || _closing) return;                         // another menu, or none, by now
            if (i.Stay) ShowMenu(name, x, y, sub, row, back, fresh, under); else Inner(sub);
        }
    }

    FilesCell MenuRow(FilesMenuItem i, double mark, Action act)
    {
        var c = new FilesCell(AutomationControlType.MenuItem) { Height = i.Wrap ? double.NaN : 32, MinHeight = 32, IsEnabled = i.On, Act = act, Opacity = i.On || i.Wrap ? 1 : .45 };
        var g = new Grid { Padding = new Thickness(10, 0, 10, 0), ColumnSpacing = 10 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(mark) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (mark == 0) g.ColumnSpacing = 0;
        if (i.Checked) g.Children.Add(G("\uE73E", 12, OwnedInk.AccentKey));
        if (i.Pic != null) g.Children.Add(new Image { Source = i.Pic, Width = 16, Height = 16 });
        var words = T(i.Words, 13, i.Warn ? "LvBarDown" : i.Wrap ? "LvBarInk2" : "LvBarInk");
        if (i.Wrap) { words.TextWrapping = TextWrapping.Wrap; words.TextTrimming = TextTrimming.None; g.Padding = new Thickness(10, 7, 10, 7); }
        g.Children.Add(At(words, 0, 1));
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

    /// Every menu, or only the lists that came out of <paramref name="to"/>.
    void CloseMenus(MenuUp? to = null)
    {
        if (to != null && ReferenceEquals(_menu, to)) return;
        _menuGen++;
        _menuRest?.Stop();
        if (_menu == null) return;
        for (var m = _menu; m != null && !ReferenceEquals(m, to); m = m.Under)
        {
            _menu = m.Under;
            if (m.Catch != null) _over.Children.Remove(m.Catch);
            m.From?.Fill(null, B("LvBarFillOn"));
            Unfloat(m.Card);
        }
        if (_menu != null) { AutomationProperties.SetAutomationId(_menu.Card.Box, "files-menu"); return; }
        MoreGone();
        _menuSubs.Clear();
        _menuOver = null;
    }

    // The pointer that rests on a row opens its list, or shuts the list of the row beside it. One that only happens to
    // lie where a menu came up says nothing.
    DispatcherTimer? _menuRest;
    Action? _menuRested;
    FilesCell? _menuOver;
    Point? _menuStill;
    void MenuOver(FilesCell c, PointerRoutedEventArgs e, Action rest)
    {
        if (ReferenceEquals(_menuOver, c)) return;
        var at = e.GetCurrentPoint(_root).Position;
        if (_menuStill is not { } was) { _menuStill = at; return; }
        if (Math.Abs(at.X - was.X) + Math.Abs(at.Y - was.Y) < 2) return;
        _menuOver = c;
        if (_menu is { From: { } open } && ReferenceEquals(open, c)) { _menuRest?.Stop(); return; }   // its list is up
        _menuRested = rest;
        if (_menuRest == null)
        {
            _menuRest = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
            _menuRest.Tick += (_, _) =>
            {
                if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
                _menuRest.Stop();
                if (!_closing && _menu != null) _menuRested?.Invoke();
            };
        }
        _menuRest.Stop(); _menuRest.Start();
    }

    bool MenuKey(KeyRoutedEventArgs e)
    {
        if (_menu is not { } m) return false;
        int step = e.Key switch { VK.Down => 1, VK.Up => -1, VK.Tab => Shift ? -1 : 1, _ => 0 };
        if (e.Key is VK.Escape or VK.Left)
        {
            e.Handled = true;
            if (m.Back != null) m.Back();                                   // out of the inner list first
            else if (e.Key == VK.Escape) { CloseMenus(); FocusListSoon(); }
        }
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
        else if (!Ctrl && !Alt && e.Key is >= VK.A and <= VK.Z or >= VK.Number0 and <= VK.Number9)
        {
            e.Handled = true;                                               // the next one that starts with it
            int from = m.Rows.FindIndex(r => r.FocusState != FocusState.Unfocused), n = m.Rows.Count;
            for (int k = 1; k <= n; k++)
            {
                var r = m.Rows[(from + k + n) % n];
                if (r.IsEnabled && AutomationProperties.GetName(r) is { Length: > 0 } w && char.ToUpperInvariant(w[0]) == (char)e.Key) { r.Focus(FocusState.Keyboard); break; }
            }
        }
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
