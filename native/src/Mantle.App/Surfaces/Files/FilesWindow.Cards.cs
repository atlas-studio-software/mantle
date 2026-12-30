using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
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

/// What stands over the list for a moment: questions, the name box, and the strip of jobs under way. A floating card is
/// the island's own material; while a question is up the window behind it fades and hears nothing.
internal sealed partial class FilesWindow
{
    Grid _all = null!, _over = null!;                                       // everything the window draws; what floats above it
    StackPanel _jobStrip = null!;

    sealed record Floating(LevitatePanel Lev, LauncherGrid Box);
    readonly List<Floating> _floats = new();

    void BuildOver(Grid all)
    {
        _all = all;
        _over = new Grid { Visibility = Visibility.Collapsed };
        _panelGrid.Children.Add(_over);
    }

    // ---- floating cards ----

    Floating Float(string name, double radius, UIElement content, AutomationControlType type, string title, string id)
    {
        var r = new CornerRadius(radius);
        var f = new Floating(new LevitatePanel("files " + name, r), new LauncherGrid(type) { CornerRadius = r, TabFocusNavigation = KeyboardNavigationMode.Cycle });
        foreach (var l in f.Lev.Layers) f.Box.Children.Add(l);
        f.Box.Children.Add(new Border { CornerRadius = r, Background = B("LvBarFillHover"), IsHitTestVisible = false });
        f.Box.Children.Add(content);
        f.Box.Children.Add(new Border { CornerRadius = r, BorderThickness = new Thickness(1), BorderBrush = B("LvBarHair"), IsHitTestVisible = false });
        Named(f.Box, title, id);
        f.Box.SizeChanged += (_, _) => LevCards();
        f.Box.PointerPressed += (_, e) => e.Handled = true;                 // never through to the list or the catcher
        _floats.Add(f);
        _over.Children.Add(f.Box);
        _over.Visibility = Visibility.Visible;
        return f;
    }

    void Unfloat(Floating f)
    {
        if (!_floats.Remove(f)) return;
        f.Lev.Release();
        _over.Children.Remove(f.Box);
        if (_floats.Count == 0) { _over.Children.Clear(); _over.Visibility = Visibility.Collapsed; }
    }

    /// Each card shows the part of the wallpaper it stands on.
    void LevCards()
    {
        if (_win == null || _closing || _minimized || _floats.Count == 0) return;
        var a = _win.AppWindow;
        var o = (Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(a.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest) ?? Microsoft.UI.Windowing.DisplayArea.Primary).OuterBounds;
        double s = _scale;
        foreach (var f in _floats)
        {
            if (f.Box.ActualWidth <= 0) continue;
            var p = f.Box.TransformToVisual(_root).TransformPoint(new Point(0, 0));
            f.Lev.Place(o.Width / s, o.Height / s, (a.Position.X - o.X) / s + p.X, (a.Position.Y - o.Y) / s + p.Y, f.Box.ActualWidth, f.Box.ActualHeight, _dark);
        }
    }

    // ---- questions ----

    sealed class Question
    {
        public required Floating Card;
        public required Border Catch;
        public string? Enter;                                               // the answer Enter in a text box gives
        public Action? Fresh;                                               // draws the question for what its boxes say now: a box tells of a change late
        public readonly TaskCompletionSource<string?> Said = new();
    }
    Question? _ask;

    readonly record struct Choice(string Words, string Key, string Kind = "", string? Tip = null);

    Button ChoiceBtn(Choice c, string id, Action act)
    {
        var b = PillBtn(c.Words, id, act);
        b.Height = 32; b.CornerRadius = new CornerRadius(16); b.Padding = new Thickness(16, 0, 16, 0);
        if (c.Kind == "danger") Dress(b, "LvBarFillHover", "LvBarDown", "LvBarFillStrong", "LvBarDown");
        else if (c.Kind == "main") Dress(b, "LvBarFillStrong", "LvBarInk", "LvBarFillPressed");
        if (c.Tip != null) ToolTipService.SetToolTip(b, c.Tip);
        return b;
    }

    /// <summary>Puts a question over the window and waits for the answer: the key of a choice, or null for Cancel and Esc.
    /// One at a time; the next waits its turn.</summary>
    async Task<string?> AskAny(string name, string title, UIElement body, Choice[] choices, string focus, double width = 420, string? enter = null, FrameworkElement? first = null, Action<Dictionary<string, Button>>? ready = null, Action? fresh = null)
    {
        while (_ask != null) await _ask.Said.Task;
        if (_closing || _win == null) return null;
        CloseMenus();
        EndRename(false);
        var s = new StackPanel { Padding = new Thickness(20, 18, 20, 18), Spacing = 12 };
        var head = T(title, 16, semi: true);
        head.TextWrapping = TextWrapping.Wrap; head.TextTrimming = TextTrimming.None;
        AutomationProperties.SetAutomationId(head, "files-dialog-title");
        s.Children.Add(head);
        s.Children.Add(body);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0) };
        var btns = new Dictionary<string, Button>();
        foreach (var c in choices) { string key = c.Key; var b = ChoiceBtn(c, "files-dialog-" + key, () => Answer(key == "cancel" ? null : key)); btns[key] = b; row.Children.Add(b); }
        s.Children.Add(row);

        var catcher = new Border { Background = new SolidColorBrush(default) };
        catcher.PointerPressed += (_, e) => e.Handled = true;
        _over.Children.Add(catcher);
        var f = Float("question", 16, new ScrollViewer { Content = s, IsTabStop = false, HorizontalScrollMode = ScrollMode.Disabled }, AutomationControlType.Window, title, "files-dialog");
        f.Box.Width = width; f.Box.MaxWidth = Math.Max(320, _root.ActualWidth - 48); f.Box.MaxHeight = Math.Max(200, _root.ActualHeight - 48);
        f.Box.HorizontalAlignment = HorizontalAlignment.Center; f.Box.VerticalAlignment = VerticalAlignment.Center;
        var q = _ask = new Question { Card = f, Catch = catcher, Enter = enter, Fresh = fresh };
        _all.Opacity = .35; _all.IsHitTestVisible = false;
        AutomationProperties.SetHelpText(f.Box, name);
        ready?.Invoke(btns);
        f.Box.Loaded += (_, _) => { if (first != null) first.Focus(FocusState.Programmatic); else btns[focus].Focus(FocusState.Keyboard); };
        LevitateMotion.PopIn(f.Box);
        Log("asked: " + name);
        return await q.Said.Task;
    }

    void Answer(string? key)
    {
        if (_ask is not { } q) return;
        _ask = null;
        _over.Children.Remove(q.Catch);
        Unfloat(q.Card);
        _all.Opacity = 1; _all.IsHitTestVisible = true;
        if (!_closing) FocusListSoon();
        q.Said.TrySetResult(key);
    }

    /// <summary>"Are you sure?" for something that can't be undone: Cancel has the focus.</summary>
    async Task<bool> Ask(string name, string title, string body, string yes) =>
        await AskAny(name, title, Para(body, "files-dialog-body"), new[] { new Choice("Cancel", "cancel"), new Choice(yes, "yes", "danger") }, "cancel") == "yes";

    TextBlock Para(string words, string? id = null, string ink = "LvBarInk2")
    {
        var t = T(words, 13, ink);
        t.TextWrapping = TextWrapping.Wrap; t.TextTrimming = TextTrimming.None;
        if (id != null) AutomationProperties.SetAutomationId(t, id);
        return t;
    }

    // ---- "already there" ----

    /// <summary>One clash at a time, each told apart by size and date. Null: cancelled. Else what to do per source path.</summary>
    async Task<Dictionary<string, string>?> AskClash(string op, int items, string dest, List<JsonElement> clash)
    {
        var each = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < clash.Count; i++)
        {
            var c = clash[i];
            int left = clash.Count - i;
            string name = FilesModel.BaseName(Str(c, "dst") ?? Str(c, "src") ?? "");
            string intro = clash.Count == 1
                ? $"{(op == "move" ? "Moving" : "Copying")} {ItemsOf(items)}. Replace it, keep both, or skip this one?"
                : $"{ItemsOf(clash.Count)} have the same name as one already there. This is {i + 1} of {clash.Count}.";
            long mine = (long)(Num(c, "m") ?? 0), theirs = (long)(Num(c, "dstM") ?? 0);
            var body = new StackPanel { Spacing = 10 };
            body.Children.Add(Para(intro, "files-dialog-body"));
            var two = new StackPanel { Spacing = 4 };
            two.Children.Add(Side("Coming", Flag(c, "d"), Num(c, "s"), mine, mine > theirs && theirs > 0, "files-clash-coming"));
            two.Children.Add(Side("There now", Flag(c, "dstD"), Num(c, "dstS"), theirs, theirs > mine && mine > 0, "files-clash-there"));
            body.Children.Add(new Border { CornerRadius = new CornerRadius(8), Background = B("LvBarSunk"), Padding = new Thickness(12, 8, 12, 8), Child = two });
            bool rest = false;
            if (left > 1)
                body.Children.Add(Tick(left == 2 && i == 0 ? "Do this for both" : i == 0 ? $"Do this for all {left}" : $"Do this for the last {left}", "files-clash-rest", () => rest, () => rest = !rest));
            string? say = await AskAny("clash", $"\"{name}\" is already in {dest}", body, new[]
            {
                new Choice("Cancel", "cancel", Tip: "Stop: nothing is copied or moved (Esc)"),
                new Choice("Skip", "skip", Tip: "Leave the one already there alone; do not " + (op == "move" ? "move" : "copy") + " this one"),
                new Choice("Replace", "replace", "danger", "Overwrite the one already there"),
                new Choice("Keep both", "keepboth", "main", "Windows gives the new one a name of its own, like \"name (2)\""),
            }, "keepboth", 460);
            if (say == null) return null;
            for (int k = i; k < (rest ? clash.Count : i + 1); k++) if (Str(clash[k], "src") is { } src) each[src] = say;
            if (rest) break;
        }
        return each;
    }

    UIElement Side(string head, bool folder, double? size, long at, bool newer, string id)
    {
        var g = new Grid { ColumnSpacing = 10 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(T(head, 12, "LvBarInk2"));
        var parts = new[] { folder ? "Folder" : size is { } b ? FilesModel.FmtSize(b) : "", FilesModel.FmtDate(at), newer ? "newer" : "" }.Where(p => p.Length > 0);
        var t = At(T(string.Join(" · ", parts), 12.5, semi: newer), 0, 1);
        AutomationProperties.SetAutomationId(t, id);
        g.Children.Add(t);
        return g;
    }

    /// A small box with words that the mouse, Space and Enter turn on and off. radio: one of several.
    FilesCell Tick(string words, string id, Func<bool> on, Action flip, bool radio = false)
    {
        var c = new FilesCell(radio ? AutomationControlType.RadioButton : AutomationControlType.CheckBox) { MinHeight = 28, IsOn = on, HorizontalAlignment = HorizontalAlignment.Left };
        var mark = G("", 16);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(6, 4, 10, 4) };
        row.Children.Add(mark); row.Children.Add(T(words, 13));
        c.Plate.Child = row;
        void Draw()
        {
            bool y = on();
            mark.Text = radio ? (y ? "\uECCB" : "\uECCA") : y ? "\uE73A" : "\uE739";
            mark.Foreground = B(y ? OwnedInk.AccentKey : "LvBarInk2");
            AutomationProperties.SetItemStatus(c, y ? "on" : "off");
        }
        c.Act = () => { flip(); Draw(); };
        c.Tapped += (_, _) => c.Act();
        c.Tag = (Action)Draw;
        c.Fill(null, B("LvBarFillHover"));
        c.Stop();
        Named(c, words, id);
        Draw();
        return c;
    }

    // ---- text boxes ----

    TextBox Field(string words, string id, string text)
    {
        var t = new TextBox
        {
            Text = text, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 6, 10, 0), MinHeight = 0, Height = 32, FontSize = 13,
            IsSpellCheckEnabled = false, IsTextPredictionEnabled = false,
        };
        DressBox(t, "LvBarSunk");
        Named(t, words, id);
        return t;
    }

    void DressBox(TextBox t, string back)
    {
        foreach (string s in new[] { "", "PointerOver", "Focused" })
        {
            t.Resources["TextControlBackground" + s] = B(back); t.Resources["TextControlBorderBrush" + s] = B(s == "Focused" ? OwnedInk.AccentKey : "LvBarHair");
            t.Resources["TextControlForeground" + s] = B("LvBarInk"); t.Resources["TextControlPlaceholderForeground" + s] = B("LvBarInk3");
        }
        t.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(1);
        t.SelectionHighlightColor = B(OwnedInk.AccentKey, .4);
    }

    // ---- rename in place ----

    TextBox? _nameBox;
    Border? _nameBack;
    string _nameId = "", _nameHidden = "";
    (FilesTab? Tab, string Path) _nameAt = (null, "");

    void Rename()
    {
        if (Cur.Kind is not ("folder" or "home") || Cur.Sel.Count == 0) return;
        var own = Cur.Own;
        if (own.Count == 0) { Toast("A pinned folder can't be renamed from Home", PinWhy + "."); return; }
        if (own.Count > 1) { _ = RenameMany(); return; }
        StartRename(own[0]);
    }

    void StartRename(FileItem it)
    {
        EndRename(false);
        int i = Cur.Sel.IndexOf(it.Id);
        if (i < 0) return;
        Reveal(i);
        string shown = FilesModel.DisplayName(it.N, it.D, _showExt);
        _nameId = it.Id; _nameAt = (Cur, Cur.Path); _nameHidden = it.N[shown.Length..];
        var box = _nameBox = new TextBox
        {
            Text = shown, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 3, 6, 0), MinHeight = 0, MinWidth = 0, Height = 28, FontSize = 13,
            IsSpellCheckEnabled = false, IsTextPredictionEnabled = false, MaxLength = 255,
        };
        DressBox(box, "LvBarFillOn");
        Named(box, $"New name for {shown}", "files-rename");
        NoClear(box);
        _nameBack = new Border { CornerRadius = new CornerRadius(6), Background = B("LvFallback"), Child = box };   // the old name never shows through
        Canvas.SetZIndex(_nameBack, 20);
        box.KeyDown += (_, e) =>
        {
            if (e.Key == VK.Enter) { e.Handled = true; EndRename(true); }
            else if (e.Key == VK.Escape) { e.Handled = true; EndRename(false); FocusListSoon(); }
        };
        box.PointerPressed += (_, e) => e.Handled = true;
        box.LostFocus += (_, _) => { if (ReferenceEquals(_nameBox, box)) EndRename(true, left: true); };
        box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.Select(0, FilesModel.StemLength(shown, it.D)); };
        _canvas.Children.Add(_nameBack);
        RenamePlace();
    }

    /// The name box stands where its row is, also after the rows moved. A row that went takes its box with it.
    void RenamePlace()
    {
        if (_nameBack == null)
        {
            if (_renameNext is not { } next) return;
            if (Now() > next.Until || Cur.Searching) { _renameNext = null; return; }
            int at = Cur.Sel.IndexOf(next.Id);
            if (at < 0 || _held || _lay.Count != Cur.Arr.Shown.Count || !Cur.Sel.Has(at)) return;
            _renameNext = null;
            StartRename(Cur.Arr.Shown[at]);
            return;
        }
        int i = Cur.Sel.IndexOf(_nameId);
        if (i < 0 || _held || !NameHere || _lay.Count != Cur.Arr.Shown.Count) { EndRename(false); return; }
        var (x, y) = _lay.At(i);
        if (_lay.Mode == "details") { _nameBack.Width = Math.Max(80, Cur.Cols.Count > 0 ? Cur.Cols[0].Width - 34 : 200); x += 27; y += (_lay.CellH - 28) / 2; }
        else if (_lay.Mode == "grid") { _nameBack.Width = Math.Max(80, _lay.CellW - 8); x += 2; y += FilesLayout.Tile(Cur.Size).Icon + 12; }
        else { _nameBack.Width = Math.Max(80, _lay.CellW - 34); x += 27; y += (_lay.CellH - 28) / 2; }
        Canvas.SetLeft(_nameBack, x); Canvas.SetTop(_nameBack, y);
    }

    /// Rows go by their names, and another folder may hold the same one: the box is only ever for the file it was opened on.
    bool NameHere => ReferenceEquals(_nameAt.Tab, Cur) && _nameAt.Path == Cur.Path;

    /// Before another tab or folder comes forward: what was typed is kept, as by Enter, and a menu goes, because its rows
    /// act on what is chosen then (Back chooses the folder it came out of, so an open "Delete" would have meant that one).
    /// So does a path being typed: it was this folder's, and would stand over the next one's.
    void Leaving() { CloseMenus(); EndAddress(true); EndRename(true, left: true); _renameNext = null; KeepScroll(); }

    void EndRename(bool keep, bool left = false)
    {
        if (_nameBox is not { } box) return;
        string typed = box.Text.Trim() + _nameHidden, id = _nameId;
        int i = Cur.Sel.IndexOf(id);
        var it = i >= 0 && NameHere ? Cur.Arr.Shown[i] : null;
        if (keep && it != null && box.Text.Trim().Length > 0 && typed != it.N && FilesModel.ValidName(typed) is { } why)
        {
            Toast($"\"{it.N}\" was not renamed", Cap(why));
            if (!left) { box.Focus(FocusState.Programmatic); return; }      // still there to put right
            keep = false;
        }
        var back = _nameBack;
        _nameBox = null; _nameBack = null;
        if (back != null) _canvas.Children.Remove(back);
        if (!left) FocusListSoon();
        if (!keep || it == null || box.Text.Trim().Length == 0 || typed == it.N) return;
        bool found = Cur.Searching;
        var t = Cur;
        string at = t.Path;
        _ = Run("op", new System.Text.Json.Nodes.JsonObject { ["op"] = "rename", ["items"] = Words(new[] { t.PathOf(it) }), ["name"] = typed }, new Job
        {
            Label = $"Renaming \"{it.N}\"", Op = "rename",
            After = e =>
            {
                if (Results(e).FirstOrDefault(r => r.Ok).Dst is not { Length: > 0 } dst) return;
                if (t.Path != at) return;       // this tab shows another folder by now, maybe with the same name in it
                if (found) t.Renamed(it.Id, dst, Now()); else { t.Want(new[] { FilesModel.BaseName(dst) }, Now(), FilesModel.BaseName(dst)); t.Refresh(Now()); }
            },
        });
    }

    async Task RenameMany()
    {
        var t = Cur;
        var rows = t.Own;
        var taken = t.Searching ? null : t.Items.Select(i => i.N).ToList();
        string mode = "number", ext = "keep";
        bool whole = false, match = false;
        var ticks = new List<FilesCell>();
        Button? go = null;
        RenamePlan plan = null!;
        var name = Field("Base name", "files-many-base", FilesModel.DisplayName(rows[0].N, rows[0].D, false));
        var from = Field("Start at", "files-many-start", "1");
        var find = Field("Find", "files-many-find", "");
        var with = Field("Replace with", "files-many-with", "");
        var number = Pair(("Base name", name), ("Start at", from));
        var replace = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };
        replace.Children.Add(Pair(("Find", find), ("Replace with", with)));
        var sum = Para("", "files-many-sum");
        var list = new StackPanel { Spacing = 2, Padding = new Thickness(10, 6, 10, 6) };
        Named(list, "New names", "files-many-list");

        void Draw()
        {
            double start = double.TryParse(from.Text.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out double n) ? n : 1;
            plan = FilesModel.PlanRename(rows, new RenameSpec(mode, name.Text, start, find.Text, with.Text, whole, match, ext), taken);
            number.Visibility = mode == "number" ? Visibility.Visible : Visibility.Collapsed;
            replace.Visibility = mode == "number" ? Visibility.Collapsed : Visibility.Visible;
            list.Children.Clear();
            foreach (var r in plan.Rows.Take(60))
            {
                var g = new Grid { ColumnSpacing = 8 };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.Children.Add(T(r.From, 12, "LvBarInk2"));
                g.Children.Add(At(T(r.Why == null ? r.To : $"{r.To}: {r.Why}", 12, r.Why != null ? "LvBarDown" : r.To == r.From ? "LvBarInk3" : "LvBarInk"), 0, 1));
                list.Children.Add(g);
            }
            if (plan.Rows.Count > 60) list.Children.Add(T($"and {plan.Rows.Count - 60} more", 12, "LvBarInk3"));
            sum.Text = plan.Ok ? $"{ItemsOf(plan.Changed)} will be renamed. Ctrl+Z puts every one back." : Cap(plan.Why ?? "nothing would change") + ".";
            sum.Foreground = B(plan.Ok || plan.Changed == 0 ? "LvBarInk2" : "LvBarDown");
            if (go != null) go.IsEnabled = plan.Ok;
            foreach (var c in ticks) ((Action)c.Tag)();
        }
        FilesCell Add(string words, string id, Func<bool> on, Action set, bool radio = false) { var c = Tick(words, id, on, () => { set(); Draw(); }, radio); ticks.Add(c); return c; }
        StackPanel Across(params UIElement[] els) { var s = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 }; foreach (var x in els) s.Children.Add(x); return s; }

        replace.Children.Add(Across(Add("Match case", "files-many-case", () => match, () => match = !match), Add("Regular expression (the whole name)", "files-many-regex", () => whole, () => whole = !whole)));
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(Across(Add("Number them", "files-many-number", () => mode == "number", () => mode = "number", true), Add("Find and replace", "files-many-replace", () => mode == "replace", () => mode = "replace", true)));
        body.Children.Add(number); body.Children.Add(replace);
        body.Children.Add(Across(Add("Keep extensions", "files-many-keep", () => ext == "keep", () => ext = "keep", true), Add("lower case", "files-many-lower", () => ext == "lower", () => ext = "lower", true), Add("UPPER CASE", "files-many-upper", () => ext == "upper", () => ext = "upper", true)));
        body.Children.Add(new Border { CornerRadius = new CornerRadius(8), Background = B("LvBarSunk"), Child = new ScrollViewer { Content = list, MaxHeight = 160, IsTabStop = false } });
        body.Children.Add(sum);
        foreach (var f in new[] { name, from, find, with }) f.TextChanged += (_, _) => Draw();
        name.Loaded += (_, _) => name.SelectAll();
        Draw();
        string? say = await AskAny("rename many", $"Rename {ItemsOf(rows.Count)}", body, new[] { new Choice("Cancel", "cancel"), new Choice("Rename", "yes", "main") }, "yes", 520, enter: "yes", first: name,
            ready: b => { go = b["yes"]; go.IsEnabled = plan.Ok; }, fresh: Draw);
        if (say != "yes" || _closing || !plan.Ok) return;
        var pairs = new System.Text.Json.Nodes.JsonArray();
        var names = new List<string>();
        for (int i = 0; i < rows.Count; i++)
        {
            names.Add(plan.Rows[i].To);
            if (plan.Rows[i].To != plan.Rows[i].From) pairs.Add((System.Text.Json.Nodes.JsonNode?)new System.Text.Json.Nodes.JsonObject { ["src"] = t.PathOf(rows[i]), ["name"] = plan.Rows[i].To });
        }
        int many = pairs.Count;
        await Run("op", new System.Text.Json.Nodes.JsonObject { ["op"] = "rename", ["items"] = pairs }, new Job
        {
            Label = $"Renaming {ItemsOf(many)}", Op = "rename", Undo = e => $"Renamed {ItemsOf(Results(e).Count(r => r.Ok))}",
            After = e => { if (!t.Searching) { t.Want(names, Now()); t.Refresh(Now()); } else foreach (var r in Results(e)) if (r is { Ok: true, Src: { } a, Dst: { } b }) t.Renamed(a, b, Now()); },
        });
    }

    Grid Pair((string Words, TextBox Box) a, (string Words, TextBox Box) b)
    {
        var g = new Grid { ColumnSpacing = 10, RowSpacing = 4 };
        for (int i = 0; i < 2; i++) { g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); }
        g.Children.Add(At(T(a.Words, 12, "LvBarInk2"), 0, 0)); g.Children.Add(At(T(b.Words, 12, "LvBarInk2"), 0, 1));
        g.Children.Add(At(a.Box, 1, 0)); g.Children.Add(At(b.Box, 1, 1));
        return g;
    }

    // ---- jobs under way ----

    sealed record JobCard(FrameworkElement El, TextBlock Item, TextBlock Sum, Border Run, Grid Track, Button Stop);

    /// Jobs take their own strip above the status line, like the news: neither ever covers a file.
    StackPanel BuildJobs()
    {
        _jobStrip = new StackPanel { Spacing = 4, Margin = new Thickness(12, 0, 12, 0) };
        Named(_jobStrip, "Under way", "files-jobs");
        return _jobStrip;
    }

    void JobsRender()
    {
        if (_closing) return;
        var up = _jobs.Where(j => j.Up).ToList();
        foreach (var j in up) j.Card ??= MakeCard(j);
        var want = up.Select(j => (UIElement)j.Card!.El).ToList();
        if (!_jobStrip.Children.SequenceEqual(want)) { _jobStrip.Children.Clear(); foreach (var el in want) _jobStrip.Children.Add(el); }
        foreach (var j in up) CardRender(j);
    }

    JobCard MakeCard(Job j)
    {
        var g = new Grid { ColumnSpacing = 12, RowSpacing = 3 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int i = 0; i < 3; i++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var head = T(j.Label, 13, semi: true);
        AutomationProperties.SetAutomationId(head, "files-job");
        var item = T("", 12, "LvBarInk2");
        var sum = T("Starting…", 12, "LvBarInk2");
        AutomationProperties.SetAutomationId(sum, "files-job-sum");
        var run = new Border { CornerRadius = new CornerRadius(2), Background = B(OwnedInk.AccentKey), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        var track = At(new Grid { Height = 4, CornerRadius = new CornerRadius(2), Background = B("LvBarFillHover"), Margin = new Thickness(0, 3, 0, 1) }, 2);
        track.Children.Add(run);
        track.SizeChanged += (_, _) => CardRender(j);
        Grid.SetColumnSpan(track, 2);
        var words = At(new Grid { ColumnSpacing = 12 }, 1);
        words.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        words.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        words.Children.Add(item); words.Children.Add(At(sum, 0, 1));
        var stop = At(PillBtn("Cancel", "files-job-cancel", () => Cancel(j)), 0, 1);
        ToolTipService.SetToolTip(stop, "Stop it; what is already done stays done (Ctrl+Z puts it back)");
        Grid.SetRowSpan(stop, 2);
        g.Children.Add(head); g.Children.Add(words); g.Children.Add(stop); g.Children.Add(track);
        return new JobCard(new Border { Child = g, CornerRadius = new CornerRadius(12), Background = B("LvBarFillOn"), Padding = new Thickness(14, 8, 10, 8) }, item, sum, run, track, stop);
    }

    void CardRender(Job j)
    {
        if (j.Card is not { } c) return;
        string item = j.Item == null ? "" : FilesModel.BaseName(j.Item);
        if (c.Item.Text != item) c.Item.Text = item;
        double part = j.Total > 0 ? j.Done / j.Total : j.ItemsTotal > 0 ? j.Items / j.ItemsTotal : 0;
        c.Run.Width = Math.Max(0, c.Track.ActualWidth * Math.Clamp(part, 0, 1));
        var said = new List<string>();
        if (j.ItemsTotal > 0) said.Add($"{FilesModel.FmtCount(j.Items)} of {ItemsOf((int)j.ItemsTotal)}");
        // Only the ZIP jobs count bytes. For the rest Windows gives steps of work with no unit: good for the bar, never a size.
        if (j.Total > 0 && j.Bytes) said.Add($"{FilesModel.FmtSize(j.Done)} of {FilesModel.FmtSize(j.Total)}");
        string left = j.Total > 0 ? FilesModel.TimeLeft(j.Done, j.Total, Now() - j.Since) : FilesModel.TimeLeft(j.Items, j.ItemsTotal, Now() - j.Since);
        if (part > 0) said.Add(left.Length > 0 ? left : Math.Round(part * 100) + "%");
        string sum = said.Count == 0 ? (j.Id == null ? "Checking…" : "Starting…") : string.Join(" · ", said);
        if (c.Sum.Text != sum) c.Sum.Text = sum;
        c.Stop.IsEnabled = j.Id != null && !j.Cancelling;
        ((TextBlock)c.Stop.Content).Text = j.Cancelling ? "Cancelling…" : "Cancel";
    }

    // ---- the keyboard while something floats ----

    /// <summary>True: what floats has the keyboard, and the window's own keys wait.</summary>
    bool OverKey(KeyRoutedEventArgs e)
    {
        if (_ask is { } q)
        {
            if (e.Key == VK.Escape) { e.Handled = true; Answer(null); }
            else if (e.Key == VK.Enter && q.Enter is { } yes && e.OriginalSource is TextBox) { e.Handled = true; q.Fresh?.Invoke(); if (_floats.Count > 0) PressEnter(yes); }
            return true;
        }
        return MenuKey(e) || _nameBox != null;                              // FilesWindow.Bar.cs
    }

    void PressEnter(string key)
    {
        if (_ask?.Card.Box is { } box && Find(box, "files-dialog-" + key) is { IsEnabled: true }) Answer(key);
    }

    static Button? Find(DependencyObject at, string id)
    {
        for (int i = 0, n = VisualTreeHelper.GetChildrenCount(at); i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(at, i);
            if (c is Button b && AutomationProperties.GetAutomationId(b) == id) return b;
            if (Find(c, id) is { } deep) return deep;
        }
        return null;
    }
}
