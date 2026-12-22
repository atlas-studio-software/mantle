using System;
using System.Collections.Generic;
using System.Globalization;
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
using Microsoft.UI.Xaml.Media;
using VK = Windows.System.VirtualKey;

namespace Mantle.App.Surfaces.Files;

/// Finding: the search box beside the address, the strip over the results, and the filter. What matches is Core's
/// (files.search) and FilesModel's (FilterItems); words: Electron's ui/files.
internal sealed partial class FilesWindow
{
    const int FindMs = 450;
    TextBox _find = null!;
    Button _findClear = null!, _filterBtn = null!;
    Grid _findBar = null!;
    Brush? _bannerFill;
    DispatcherQueueTimer? _findT;
    string _findAt = "", _findBarSig = "";
    string? _filterSig;                                                     // null until first drawn
    bool _findWas;
    int _findSeq;
    /// The search each tab is in: which one it is (its answers carry the number) and Core's job for it.
    readonly Dictionary<string, (int Run, string? Job)> _finds = new();

    static bool Wild(string q) => q.Contains('*') || q.Contains('?');

    /// A text box with no box of its own: the pill round it is the box.
    void Bare(TextBox t)
    {
        t.BorderThickness = new Thickness(0); t.MinHeight = 0; t.Height = 32; t.FontSize = 13; t.IsSpellCheckEnabled = false; t.IsTextPredictionEnabled = false;
        foreach (string s in new[] { "", "PointerOver", "Focused" })
        {
            t.Resources["TextControlBackground" + s] = B(""); t.Resources["TextControlBorderBrush" + s] = B("");
            t.Resources["TextControlForeground" + s] = B("LvBarInk"); t.Resources["TextControlPlaceholderForeground" + s] = B("LvBarInk3");
        }
        t.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        t.SelectionHighlightColor = B(OwnedInk.AccentKey, .4);
        NoClear(t);
    }

    /// The box template's own clear (x): these boxes have their own way out (Esc, or our x), and two of them read as a mistake.
    static void NoClear(TextBox t)
    {
        bool done = false;
        t.Loaded += (_, _) => Hide();
        t.GotFocus += (_, _) => Hide();                                     // a box built collapsed has no template until it shows
        void Hide()
        {
            if (done || Part(t) is not { } b) return;
            b.Width = 0; b.MinWidth = 0; b.Margin = new Thickness(0); b.Opacity = 0; b.IsHitTestVisible = false; b.IsTabStop = false;
            done = true;
        }
        static Control? Part(DependencyObject d)
        {
            for (int i = 0, n = VisualTreeHelper.GetChildrenCount(d); i < n; i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is Control { Name: "DeleteButton" } b) return b;
                if (Part(c) is { } f) return f;
            }
            return null;
        }
    }

    Grid BuildFind()
    {
        var pill = new Grid { Height = 32, Width = 220, CornerRadius = new CornerRadius(16), Background = B("LvBarSunk"), Margin = new Thickness(6, 0, 0, 0) };
        pill.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        pill.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pill.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var glass = G("\uE721", 13, "LvBarInk2");
        glass.HorizontalAlignment = HorizontalAlignment.Center; glass.VerticalAlignment = VerticalAlignment.Center; glass.IsHitTestVisible = false;
        pill.Children.Add(glass);
        _find = At(new TextBox { Padding = new Thickness(0, 6, 4, 0), PlaceholderText = "Search" }, 0, 1);
        Bare(_find);
        Named(_find, "Search this folder", "files-search");
        ToolTipService.SetToolTip(_find, "Search this folder (Ctrl+F)");
        pill.Children.Add(_find);
        _findClear = At(IconBtn("\uE711", "Clear the search", "files-search-clear", () => EndFind(true), 24, 10, tip: "Clear the search (Esc)"), 0, 2);
        _findClear.Margin = new Thickness(0, 0, 4, 0); _findClear.Visibility = Visibility.Collapsed;
        pill.Children.Add(_findClear);
        _find.TextChanged += (_, _) =>
        {
            if (_closing || _tabs.Count == 0) return;
            _findClear.Visibility = _find.Text.Length > 0 || Cur.Searching ? Visibility.Visible : Visibility.Collapsed;
            if (_find.Text.Trim() == (Cur.Searching ? Cur.SearchText : "")) { _findT?.Stop(); return; }
            _findT ??= Once(FindMs, FindNow);
            Again(_findT);
        };
        _find.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == VK.Enter) { e.Handled = true; FindNow(); }
            else if (e.Key == VK.Escape) { e.Handled = true; EndFind(true); }
            else if (e.Key == VK.Down)
            {
                e.Handled = true;
                if (Cur.Arr.Shown.Count > 0) { _keyFocus = true; Cur.Sel.Only(0); _list.Focus(FocusState.Keyboard); Picked(0); }
            }
        };
        return pill;
    }

    void FocusFind() { _find.Focus(FocusState.Programmatic); _find.SelectAll(); }

    void FindNow()
    {
        _findT?.Stop();
        if (_closing || _tabs.Count == 0) return;
        string q = _find.Text.Trim();
        if (q.Length == 0) { if (Cur.Searching) EndFind(false); return; }
        if (Cur.Kind != "folder" || FilesModel.IsVirtual(Cur.Path)) { Toast("Search works inside a folder: open one first"); return; }
        _ = Find(Cur, q);
    }

    async Task Find(FilesTab t, string q)
    {
        if (_finds.Remove(t.Id, out var old)) DropJob(old.Job);
        if (t == Cur && !t.Searching) KeepScroll();
        bool contents = _contents && !Wild(q);                              // * and ? are for names
        if (!t.StartSearch(q, contents, Now())) { Toast("Search works inside a folder: open one first"); return; }
        _asked[t.Id] = t.Ask;                                               // the folder itself is not read again for this
        int run = ++_findSeq;
        _finds[t.Id] = (run, null);
        Changed();
        var r = await Call("search", new JsonObject { ["path"] = t.Path, ["query"] = q, ["tab"] = t.Id + "~" + run.ToString(CultureInfo.InvariantCulture), ["contents"] = contents });
        string? job = r.Ok ? Str(r.Result, "job") : null;
        if (_closing || !_finds.TryGetValue(t.Id, out var now) || now.Run != run) { DropJob(job); return; }
        _finds[t.Id] = (run, job);
        t.SearchStarted(job, r.Ok && job == null ? "the search gave no answer" : r.Error, Now());
        Changed();
    }

    void DropJob(string? job) { if (job != null) _ = Call("cancel", new JsonObject { ["job"] = job }); }

    /// files.found: only the search the tab is in now is heard; a late row of the one before it is not.
    bool Found(JsonElement e)
    {
        string tag = Str(e, "tab") ?? "";
        int cut = tag.LastIndexOf('~');
        if (cut < 0 || _tabs.Find(x => x.Id == tag[..cut]) is not { } t) return false;
        if (!_finds.TryGetValue(t.Id, out var f) || f.Run.ToString(CultureInfo.InvariantCulture) != tag[(cut + 1)..]) return false;
        t.OnFound(Str(e, "job"), e.TryGetProperty("items", out var hits) ? hits : default, Flag(e, "done"), Flag(e, "capped"), Num(e, "denied") ?? 0, Str(e, "error"), Now());
        if (t.SearchDone) t.Skipped = Num(e, "skipped") ?? 0;
        return true;
    }

    /// A search whose tab went elsewhere or closed stops reading the disk.
    void FindSweep()
    {
        foreach (string id in _finds.Keys.ToArray())
            if (_tabs.Find(t => t.Id == id) is not { Searching: true } && _finds.Remove(id, out var f)) DropJob(f.Job);
    }

    void EndFind(bool toList)
    {
        _findT?.Stop();
        _find.Text = "";
        if (Cur.Searching) { Cur.EndSearch(Now()); Changed(); }
        if (toList) FocusListSoon();
    }

    async Task SetContents(bool on)
    {
        var t = Cur;
        var r = await Call("setopt", new JsonObject { ["key"] = "searchContents", ["value"] = on });
        if (_closing) return;
        if (!r.Ok) { Toast("That setting was not changed", r.Error); return; }
        _contents = on;
        if (_tabs.Contains(t) && t.Searching) _ = Find(t, t.SearchText); else Changed();
        FocusListSoon();
    }

    // ---- the filter ----

    void SetFilter(FilesFilter? f)
    {
        KeepScroll();
        Cur.Filter = f is { Active: true } ? f : null;
        Cur.Arrange(Now());
        Changed();
    }

    List<FilesMenuItem?> FilterItems()
    {
        var f = Cur.Filter ?? new FilesFilter();
        return new()
        {
            Into("Kind", KindItems),
            Into("Date modified", () => OneOf(FilesModel.DateFilters, "Any date", x => x.Date, (x, k) => x with { Date = k })),
            Into("Size", () => OneOf(FilesModel.SizeFilters, "Any size", x => x.Size, (x, k) => x with { Size = k })),
            null,
            new("Search file contents too", () => _ = SetContents(!_contents), Checked: _contents),
            null,
            new("Clear filters", () => SetFilter(null), On: f.Active, Why: "No filter is set"),
        };
    }

    /// Several kinds can be on at once, so this list stays up while they are picked.
    List<FilesMenuItem?> KindItems() => FilesModel.Kinds.Select(k => (FilesMenuItem?)new FilesMenuItem(k.Label, Checked: Cur.Filter?.Kind?.Contains(k.Key) == true, Stay: true, Sub: () =>
    {
        var f = Cur.Filter ?? new FilesFilter();
        var on = new List<string>(f.Kind ?? Array.Empty<string>());
        if (!on.Remove(k.Key)) on.Add(k.Key);
        SetFilter(f with { Kind = on });
        return Task.FromResult(KindItems());
    })).ToList();

    List<FilesMenuItem?> OneOf((string Key, string Label)[] list, string any, Func<FilesFilter, string?> get, Func<FilesFilter, string?, FilesFilter> set)
    {
        var f = Cur.Filter ?? new FilesFilter();
        var o = new List<FilesMenuItem?> { new(any, () => SetFilter(set(f, null)), Checked: string.IsNullOrEmpty(get(f))) };
        foreach (var (key, label) in list) o.Add(new(label, () => SetFilter(set(f, key)), Checked: get(f) == key));
        return o;
    }

    // ---- what they show ----

    Grid BuildFindBar()
    {
        _findBar = new Grid { ColumnSpacing = 6, Margin = new Thickness(8, 4, 8, 0), MinHeight = 28, Visibility = Visibility.Collapsed };
        for (int i = 0; i < 4; i++) _findBar.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 3 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        return _findBar;
    }

    void FindRender(FilesTab t)
    {
        string at = t.Id + "|" + t.Path;
        if (at != _findAt || (_findWas && !t.Searching))                    // another place: the box says that place's search
        {
            _findAt = at;
            _findT?.Stop();
            string q = t.Searching ? t.SearchText : "";
            if (_find.Text != q) _find.Text = q;
        }
        _findWas = t.Searching;
        string hint = t.Kind == "folder" ? "Search " + t.Title : "Search";
        if (_find.PlaceholderText != hint) _find.PlaceholderText = hint;
        _findClear.Visibility = _find.Text.Length > 0 || t.Searching ? Visibility.Visible : Visibility.Collapsed;

        string words = FilesModel.FilterWords(t.Filter);
        if (words != _filterSig)
        {
            _filterSig = words;
            bool on = words.Length > 0;
            if (_filterBtn.Content is StackPanel sp && sp.Children.Count > 0 && sp.Children[0] is TextBlock w) w.Text = on ? "Filtered" : "Filter";
            _filterBtn.Background = B(on ? "LvBarFillStrong" : "LvBarFillOn");
            AutomationProperties.SetItemStatus(_filterBtn, on ? "on" : "");
            ToolTipService.SetToolTip(_filterBtn, on ? words : "Show only some kinds, dates or sizes");
        }

        string note = !t.Searching ? "" : t.SearchContents ? "Reads text, Word, Excel, PowerPoint and OpenDocument files."
            : _contents && Wild(t.SearchText) ? "A * or ? search matches names only." : "";
        string sig = t.Searching + "|" + _contents + "|" + note + "|" + words;
        if (sig == _findBarSig) return;
        _findBarSig = sig;
        _findBar.Children.Clear();
        _findBar.Visibility = t.Searching || words.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (t.Searching)
        {
            var seg = new LauncherStack(AutomationControlType.Group) { Orientation = Orientation.Horizontal, Spacing = 2, CornerRadius = new CornerRadius(14), Background = B("LvBarSunk"), Padding = new Thickness(2) };
            Named(seg, "Search in", "files-search-in");
            seg.Children.Add(Seg("File names", "files-search-names", false));
            seg.Children.Add(Seg("Names and contents", "files-search-contents", true));
            _findBar.Children.Add(seg);
        }
        if (words.Length > 0)
        {
            var chip = PillBtn(words, "files-filter-chip", () => { SetFilter(null); FocusListSoon(); });
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new TextBlock { Text = words, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 320 });
            var x = G("\uE711", 9); x.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(x);
            chip.Content = row;
            AutomationProperties.SetName(chip, "Clear the filter: " + words);
            ToolTipService.SetToolTip(chip, "Clear the filter");
            _findBar.Children.Add(At(chip, 0, 1));
        }
        if (note.Length > 0)
        {
            var n = At(T(note, 12, "LvBarInk2"), 0, 3);
            n.TextTrimming = TextTrimming.CharacterEllipsis; n.VerticalAlignment = VerticalAlignment.Center; n.Margin = new Thickness(6, 0, 0, 0);
            AutomationProperties.SetAutomationId(n, "files-search-note");
            _findBar.Children.Add(n);
        }

        Button Seg(string label, string id, bool v)
        {
            var b = PillBtn(label, id, () => { if (_contents != v) _ = SetContents(v); });
            b.Height = 24; b.CornerRadius = new CornerRadius(12);
            Dress(b, _contents == v ? "LvBarFillStrong" : "", _contents == v ? "LvBarInk" : "LvBarInk2");
            AutomationProperties.SetItemStatus(b, _contents == v ? "on" : "");
            return b;
        }
    }

    /// What the search says over its results.
    static string FindWords(FilesTab t)
    {
        if (t.SearchError != null) return "The search did not finish. " + t.SearchError;
        string found = FilesModel.Plural(t.Items.Count, "result"), where = $"\"{t.SearchText}\" in {t.Title} and its subfolders";
        if (!t.SearchDone) return $"Searching {where}\u2026 {found} so far";
        string s = $"{found} for {where}";
        if (t.Capped) s += $" \u00B7 stopped at {FilesModel.FmtCount(t.Items.Count)}: type more to narrow it";
        if (t.Denied > 0) s += $" \u00B7 {FilesModel.Plural((int)t.Denied, "folder")} could not be read";
        return s;
    }
}
