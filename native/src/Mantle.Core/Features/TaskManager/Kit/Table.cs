using System;
using System.Collections.Generic;
using System.Linq;

namespace Mantle.Core.Features.TaskManager.Kit;

public enum ItemKind { Group, Row, Loading }

/// What is drawn in one cell. <see cref="Missing"/> = the dash, its reason in <see cref="Tip"/>.
public readonly record struct Cell(string Text, string? Tip, bool Missing, int Heat, Mark? Mark)
{
    public static Cell Blank { get; } = new("", null, false, 0, null);
}

public enum NoteLook { Busy, Good, Bad }

/// The line under a row: what an action on it is doing or did. <see cref="Do"/> puts a button at its end.
public sealed record RowNote(string Text, NoteLook Look = NoteLook.Busy, string? Do = null, string? DoLabel = null)
{
    /// The <see cref="Do"/> button is red.
    public bool Danger { get; init; }
    /// A second button, for a question asked on the row: it has the keys first, and Escape presses it.
    public string? No { get; init; }
    public string? NoLabel { get; init; }
    /// It has a line of its own under the row. Only a short word on what is being done now ("Ending...") stands beside the name:
    /// a sentence would be cut off by the name's column, and push the name out of it.
    public bool Under => No != null || Do != null || Look == NoteLook.Bad || Text.Length > 24 || !Text.EndsWith("...", System.StringComparison.Ordinal);
}

/// <summary>One line of the list. The same object stays with the same key from tick to tick, so a drawing keeps its
/// element and redraws it only when <see cref="Version"/> moved.</summary>
public abstract class TableItem
{
    public required string Key { get; init; }
    public ItemKind Kind { get; internal init; } = ItemKind.Row;
    public int Depth { get; internal set; }
    /// The row it is under, null at the top.
    public string? Parent { get; internal set; }
    /// A group's heading, or the words of a "Loading..." line.
    public string Title { get; internal set; } = "";
    /// The program whose picture stands before the name; <see cref="AppIcons.Of"/> has it. Null = none is drawn.
    public string? Icon { get; internal set; }
    public bool CanOpen { get; internal set; }
    public bool Open { get; internal set; }
    public bool Selected { get; internal set; }
    /// Something is wrong with it (a program that is not responding): the whole row is lit, not one cell.
    public bool Lit { get; internal set; }
    public RowNote? Note { get; internal set; }
    public int Version { get; internal set; }

    /// One per column of the table, in <see cref="ITaskTable.Heads"/>' order.
    public IReadOnlyList<Cell> Cells => Drawn;
    internal Cell[] Drawn = Array.Empty<Cell>();
    internal int Columns = -1;

    // what the cells were made from
    internal double[] Nums = Array.Empty<double>();
    // this tick, and where it sorts
    internal int Tick;
    internal string Level = "";
    internal int Stamp;
    internal bool Placed;
    internal double SortNum;
    internal string? SortText;
    internal string SortKey = "";
}

/// What one update changed. <see cref="Order"/> = lines came, went or moved.
public sealed record TableChange(bool Order, bool Heads, IReadOnlyList<TableItem> Items)
{
    public static TableChange None { get; } = new(false, false, Array.Empty<TableItem>());
    public bool Any => Order || Heads || Items.Count > 0;
}

/// How much one update did. The speed test counts this, not milliseconds.
public readonly record struct TableWork(int Made, int Read, int Formatted, int Compared);

public enum TableKey { Up, Down, Home, End, PageUp, PageDown, Left, Right, Enter, Delete, Menu }

/// What the page still has to do after a key.
public enum TableAsk { None, Moved, Enter, Delete, Menu }

/// <summary>What the heading menu's lines ask for; the shell answers them on every page.</summary>
public static class TableDo
{
    /// With the column's id behind it.
    public const string Column = "column:";
    public const string Columns = "columns";
}

/// <summary>The table as a drawing sees it: no row type. <see cref="Table{T}"/> is the one that pages make.</summary>
public interface ITaskTable
{
    string Id { get; }
    IReadOnlyList<Head> Heads { get; }
    IReadOnlyList<TableItem> Items { get; }
    /// How many top rows there are, and how many the search left.
    int Count { get; }
    int Found { get; }
    TableItem? Selected { get; }
    /// The lines or the headings changed.
    event Action<TableChange>? Changed;
    /// The person changed a column, a width or the sort: save it.
    event Action? Kept;

    /// The pointer is on the list or a menu is open: rows keep their places until it is false again.
    bool Held { get; set; }
    /// The window is under 720 px: the columns' narrow widths.
    bool Narrow { get; set; }
    /// Only rows with these letters in them. Empty = all.
    string Find { get; set; }

    bool Select(string? key);
    /// Chooses a row the person did not press, so the list has to bring it on screen; <see cref="Sought"/> counts them.
    bool Seek(string key);
    int Sought { get; }
    TableAsk Press(TableKey key, int page);
    bool Letter(char c, long nowMs);
    bool Toggle(string key);
    void OpenAll();
    void CloseAll();

    void SortBy(string column);
    void Resize(string column, double width);
    void ResetWidth(string column);
    void SetShown(string column, bool shown);
    bool IsShown(string column);
    /// The heading's own menu: a tick per column, the parts, then "Select columns".
    IReadOnlyList<MenuItem> HeadMenu();
    /// Every column the "Select columns" dialog lists.
    IReadOnlyList<(string Id, string Title, bool Shown)> Choices();
    void Choose(IReadOnlySet<string> shown);

    TableSave Saved { get; }
    void Restore(TableSave save);
}

/// One part of the list with a heading. Without a title the rows stand alone.
public sealed record RowGroup<T>(string Id, string? Title, IReadOnlyList<T> Rows) where T : class
{
    /// Shown even with no rows in it.
    public bool Keep { get; init; }
}

/// <summary>What a page's table is made of.</summary>
public sealed record TableSpec<T>(string Id, IReadOnlyList<Column<T>> Columns, Func<T, string> Key) where T : class
{
    /// The column it is sorted by until the person picks another. Null = the first.
    public string? SortBy { get; init; }
    /// 1 or -1; 0 = numbers biggest first, words A to Z.
    public int SortDir { get; init; }
    /// The rows come in the order they are shown in, and the headings do not sort.
    public bool NoSort { get; init; }
    public Func<T, bool>? CanOpen { get; init; }
    /// An open row's children. Null = not read yet: a "Loading..." line.
    public Func<T, IReadOnlyList<T>?>? Children { get; init; }
    /// Whether a row has the letters in it. Null = the search leaves this table alone.
    public Func<T, string, bool>? Match { get; init; }
    public Func<T, RowNote?>? Note { get; init; }
    /// Added to the heading's menu, before "Select columns".
    public Func<IReadOnlyList<MenuItem>>? HeadMenu { get; init; }
    /// The path of the program whose picture a row has.
    public Func<T, string?>? Icon { get; init; }
    /// Whether the whole row is lit (<see cref="TableItem.Lit"/>).
    public Func<T, bool>? Lit { get; init; }
}

public sealed class TableItem<T> : TableItem where T : class
{
    /// Null on a heading and on a "Loading..." line.
    public T? Row { get; internal set; }
}

/// <summary>A sorted, searchable list with columns. Give it the rows on every read with <see cref="Update"/>; it keeps the
/// lines by key and says what changed. Nothing here draws or reads.</summary>
public sealed class Table<T> : ITaskTable where T : class
{
    public const string Dash = "—";
    private const int LetterMs = 900;

    private sealed class Level { public readonly List<TableItem<T>> Order = new(); public int Tick; }

    private readonly TableSpec<T> _spec;
    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TableItem<T>> _all = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Level> _levels = new(StringComparer.Ordinal);
    private readonly HashSet<string> _open = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _widths = new(StringComparer.Ordinal);
    private readonly IComparer<TableItem<T>> _comparer;
    private IReadOnlyList<RowGroup<T>> _groups = Array.Empty<RowGroup<T>>();
    private List<TableItem<T>> _flat = new();
    private List<TableItem<T>> _spare = new();
    private List<TableItem>? _changed;
    private List<int> _shown = new();
    private Head[] _heads = Array.Empty<Head>();
    private int _sort, _dir, _columns, _tick, _stamp;
    private int _made, _read, _formatted, _compared;
    private bool _held, _narrow;
    private string _find = "";
    private string? _selected;
    private string _typed = "";
    private long _typedAt = long.MinValue / 2;

    public Table(TableSpec<T> spec)
    {
        _spec = spec;
        if (spec.Columns.Count == 0) throw new ArgumentException("A table needs a column.", nameof(spec));
        for (var i = 0; i < spec.Columns.Count; i++)
            if (!_index.TryAdd(spec.Columns[i].Id, i)) throw new ArgumentException($"The table \"{spec.Id}\" has the column \"{spec.Columns[i].Id}\" twice.", nameof(spec));
        _comparer = Comparer<TableItem<T>>.Create(Compare);
        Restore(TableSave.None);
    }

    public string Id => _spec.Id;
    public IReadOnlyList<Head> Heads => _heads;
    public IReadOnlyList<TableItem> Items => _flat;
    public IReadOnlyList<TableItem<T>> Rows => _flat;
    public int Count { get; private set; }
    public int Found { get; private set; }
    public TableWork Work { get; private set; }
    public TableItem? Selected => _selected is { } k && _all.TryGetValue(k, out var it) ? it : null;
    public T? SelectedRow => (Selected as TableItem<T>)?.Row;
    public event Action<TableChange>? Changed;
    public event Action? Kept;
    /// A row was opened or closed: a page that reads children only when they show listens here.
    public event Action<T, bool>? Opened;

    public bool Held
    {
        get => _held;
        set { if (_held == value) return; _held = value; if (!value) Again(); }
    }

    public bool Narrow
    {
        get => _narrow;
        set { if (_narrow == value) return; _narrow = value; Again(); }
    }

    public string Find
    {
        get => _find;
        set { var q = (value ?? "").Trim(); if (_find == q) return; _find = q; Again(); }
    }

    public TableItem<T>? this[string key] => _all.TryGetValue(key, out var it) && it.Tick == _tick ? it : null;

    // ---- the rows ----

    public TableChange Update(IReadOnlyList<T> rows) => Update(new[] { new RowGroup<T>("", null, rows) });

    public TableChange Update(IReadOnlyList<RowGroup<T>> groups) { _groups = groups; return Again(); }

    /// The columns are written another way from now on (percents in place of values): every cell is made again.
    public TableChange Rewrite() { _columns++; return Again(); }

    /// The same rows once more: after a sort, a search, an opened row, or an action's outcome.
    public TableChange Again()
    {
        _made = _read = _formatted = _compared = 0;
        _tick++;
        _stamp++;
        _changed = null;
        Count = Found = 0;
        var flat = _spare;
        flat.Clear();
        foreach (var g in _groups)
        {
            var rows = g.Rows;
            Count += rows.Count;
            if (_find.Length > 0 && _spec.Match is { } match)
            {
                var some = new List<T>();
                foreach (var r in rows) if (match(r, _find)) some.Add(r);
                rows = some;
            }
            Found += rows.Count;
            if (g.Title is not null)
            {
                if (rows.Count == 0 && !g.Keep) continue;
                var head = Line("g:" + g.Id, ItemKind.Group, 0, null);
                var title = $"{g.Title} ({rows.Count})";
                if (head.Title != title) { head.Title = title; Touch(head); }
                flat.Add(head);
            }
            Place("g:" + g.Id, rows, 0, null, flat);
        }
        if (_all.Count > flat.Count) Forget();
        if (_selected is not null && !_all.ContainsKey(_selected)) _selected = null;

        var order = flat.Count != _flat.Count;
        for (var i = 0; !order && i < flat.Count; i++) order = !ReferenceEquals(flat[i], _flat[i]);
        (_spare, _flat) = (_flat, flat);
        var heads = MakeHeads();
        Work = new TableWork(_made, _read, _formatted, _compared);
        var change = order || heads || _changed is not null ? new TableChange(order, heads, (IReadOnlyList<TableItem>?)_changed ?? Array.Empty<TableItem>()) : TableChange.None;
        if (change.Any) Changed?.Invoke(change);
        return change;
    }

    private void Place(string level, IReadOnlyList<T> rows, int depth, TableItem<T>? parent, List<TableItem<T>> into)
    {
        if (!_levels.TryGetValue(level, out var lv)) _levels[level] = lv = new Level();
        lv.Tick = _tick;
        var order = lv.Order;
        var column = _spec.Columns[_sort];
        var given = _spec.NoSort && !_held; // the page's own order
        List<TableItem<T>>? fresh = null;
        foreach (var r in rows)
        {
            var own = _spec.Key(r);
            var key = parent is null ? own : parent.Key + ">" + own;
            if (_all.TryGetValue(key, out var was) && was.Tick == _tick) continue; // the same key twice: the first one counts
            var it = Line(key, ItemKind.Row, depth, parent?.Key);
            if (it.Level != level) { it.Level = level; it.Placed = false; }
            it.Row = r;
            it.SortKey = own;
            if (!_spec.NoSort)
            {
                _read++;
                if (column.Number) it.SortNum = column.Value!(r) is { } n && double.IsFinite(n) ? n : double.NaN;
                else it.SortText = (column.By ?? column.Words)?.Invoke(r);
            }
            if (given || !it.Placed) (fresh ??= new List<TableItem<T>>()).Add(it);
        }
        // last tick's order first: most ticks move few rows, and a held list moves none
        var kept = 0;
        if (!given) for (var i = 0; i < order.Count; i++) if (order[i].Tick == _tick && order[i].Level == level) order[kept++] = order[i];
        order.RemoveRange(kept, order.Count - kept);
        if (fresh is not null) foreach (var it in fresh) { it.Placed = true; order.Add(it); }
        if (!_spec.NoSort) Sort(order, _held ? kept : 0);

        foreach (var it in order)
        {
            into.Add(it);
            Fill(it);
            if (!it.Open) continue;
            var children = _spec.Children?.Invoke(it.Row!);
            if (children is { Count: > 0 }) Place(it.Key, children, depth + 1, it, into);
            else if (children is null)
            {
                var wait = Line(it.Key + ">~", ItemKind.Loading, depth + 1, it.Key);
                if (wait.Title.Length == 0) wait.Title = "Loading...";
                into.Add(wait);
            }
        }
    }

    private TableItem<T> Line(string key, ItemKind kind, int depth, string? parent)
    {
        if (!_all.TryGetValue(key, out var it))
        {
            _all[key] = it = new TableItem<T> { Key = key, Kind = kind, Depth = depth, Parent = parent };
            _made++;
            Touch(it);
        }
        it.Tick = _tick;
        return it;
    }

    private void Touch(TableItem it)
    {
        if (it.Stamp == _stamp) return;
        it.Stamp = _stamp;
        it.Version++;
        (_changed ??= new List<TableItem>()).Add(it);
    }

    private void Forget()
    {
        foreach (var (key, it) in _all) if (it.Tick != _tick) _all.Remove(key);
        foreach (var (key, lv) in _levels) if (lv.Tick != _tick) _levels.Remove(key);
    }

    private void Fill(TableItem<T> it)
    {
        var r = it.Row!;
        var touched = false;
        var can = _spec.CanOpen?.Invoke(r) ?? false;
        var open = can && _open.Contains(it.Key);
        if (it.CanOpen != can || it.Open != open) { it.CanOpen = can; it.Open = open; touched = true; }
        var selected = it.Key == _selected;
        if (it.Selected != selected) { it.Selected = selected; touched = true; }
        var note = _spec.Note?.Invoke(r);
        if (it.Note != note) { it.Note = note; touched = true; }
        var icon = _spec.Icon?.Invoke(r);
        if (it.Icon != icon) { it.Icon = icon; touched = true; }
        var lit = _spec.Lit?.Invoke(r) == true;
        if (it.Lit != lit) { it.Lit = lit; touched = true; }

        var again = it.Columns != _columns; // other columns: every cell is new
        if (it.Drawn.Length != _shown.Count)
        {
            it.Drawn = new Cell[_shown.Count];
            it.Nums = new double[_shown.Count];
        }
        it.Columns = _columns;
        for (var i = 0; i < _shown.Count; i++)
        {
            var c = _spec.Columns[_shown[i]];
            _read++;
            ref var cell = ref it.Drawn[i];
            string? text;
            if (c.Number)
            {
                var n = c.Value!(r) is { } v && double.IsFinite(v) ? v : double.NaN;
                if (double.IsNaN(n)) text = null;
                else if (!again && n == it.Nums[i]) text = cell.Text;
                else { _formatted++; text = c.Format is { } f ? f(n) : Fmt.Num(n); }
                it.Nums[i] = n;
            }
            else
            {
                text = c.Words?.Invoke(r);
                if (text is not null && !again && !cell.Missing && text == cell.Text) text = cell.Text;
                else if (text is not null) _formatted++;
            }
            Cell next;
            if (text is null)
            {
                var why = c.Why is { } w ? w(r) ?? "Not reported" : "Not reported";
                next = why.Length == 0 ? Cell.Blank : new Cell(Dash, why, true, 0, null);
            }
            else next = new Cell(text, c.CellTip?.Invoke(r), false, c.Heat?.Invoke(r) ?? 0, c.Mark?.Invoke(r));
            if (again || next != cell) { cell = next; touched = true; }
        }
        if (touched) Touch(it);
    }

    // ---- the order ----

    private void Sort(List<TableItem<T>> order, int from)
    {
        // almost always already right: one look along the list instead of a sort
        var i = from + 1;
        for (; i < order.Count; i++) if (Compare(order[i - 1], order[i]) > 0) break;
        if (i >= order.Count) return;
        order.Sort(from, order.Count - from, _comparer);
    }

    /// Empty ones last whichever way it is sorted; equal ones by key, so two rows never swap back and forth.
    private int Compare(TableItem<T> a, TableItem<T> b)
    {
        if (ReferenceEquals(a, b)) return 0;
        _compared++;
        int d;
        if (_spec.Columns[_sort].Number)
        {
            bool na = double.IsNaN(a.SortNum), nb = double.IsNaN(b.SortNum);
            if (na != nb) return na ? 1 : -1;
            d = na ? 0 : a.SortNum.CompareTo(b.SortNum);
        }
        else
        {
            if (a.SortText is null != b.SortText is null) return a.SortText is null ? 1 : -1;
            d = a.SortText is null ? 0 : Words(a.SortText, b.SortText!);
        }
        return d != 0 ? d * _dir : string.CompareOrdinal(a.SortKey, b.SortKey);
    }

    private static int Words(string a, string b)
    {
        var n = Math.Min(a.Length, b.Length);
        for (var i = 0; i < n; i++)
        {
            char x = a[i], y = b[i];
            if (x == y) continue;
            x = char.ToLowerInvariant(x); y = char.ToLowerInvariant(y);
            if (x != y) return x - y;
        }
        return a.Length - b.Length;
    }

    public void SortBy(string column)
    {
        if (_spec.NoSort || !_index.TryGetValue(column, out var at)) return;
        if (_sort == at) _dir = -_dir;
        else { _sort = at; _dir = _spec.Columns[at].Number ? -1 : 1; }
        Kept?.Invoke();
        var held = _held; // the person asked for it: a held list moves too
        _held = false;
        Again();
        _held = held;
    }

    // ---- the columns ----

    private double WidthOf(Column<T> c) => _widths.TryGetValue(c.Id, out var w) ? w : _narrow && c.Narrow > 0 ? c.Narrow : c.Width;

    private bool MakeHeads()
    {
        var same = _heads.Length == _shown.Count;
        var next = same ? _heads : new Head[_shown.Count];
        for (var i = 0; i < _shown.Count; i++)
        {
            var c = _spec.Columns[_shown[i]];
            var h = new Head(c.Id, c.Title, c.Tip ?? c.Title, WidthOf(c), c.Flex, c.Number, !_spec.NoSort && _shown[i] == _sort ? _dir : 0, c.Total?.Invoke());
            if (h == next[i]) continue;
            if (same) { next = (Head[])_heads.Clone(); same = false; }
            next[i] = h;
        }
        if (same) return false;
        _heads = next;
        return true;
    }

    public void Resize(string column, double width)
    {
        if (!_index.TryGetValue(column, out var at) || !double.IsFinite(width)) return;
        _widths[column] = Math.Round(Math.Clamp(width, _spec.Columns[at].Number ? 48 : 70, 4000));
        Kept?.Invoke();
        Again();
    }

    public void ResetWidth(string column) { if (_widths.Remove(column)) { Kept?.Invoke(); Again(); } }

    public bool IsShown(string column) => _index.TryGetValue(column, out var at) && _shown.Contains(at);

    public void SetShown(string column, bool shown)
    {
        if (!_index.TryGetValue(column, out var at) || _spec.Columns[at].Fixed || _shown.Contains(at) == shown) return;
        Columns(i => i == at ? shown : _shown.Contains(i));
        Kept?.Invoke();
        Again();
    }

    public IReadOnlyList<(string Id, string Title, bool Shown)> Choices() =>
        _spec.Columns.Where(c => !c.Fixed && c.Listed).Select(c => (c.Id, c.Title, IsShown(c.Id))).ToList();

    /// The dialog's OK: these are shown and every other listed column is not.
    public void Choose(IReadOnlySet<string> shown)
    {
        var was = _shown;
        Columns(i => _spec.Columns[i] is { Fixed: false, Listed: true } c ? shown.Contains(c.Id) : was.Contains(i));
        if (was.SequenceEqual(_shown)) return;
        Kept?.Invoke();
        Again();
    }

    private void Columns(Func<int, bool> want)
    {
        var next = new List<int>();
        for (var i = 0; i < _spec.Columns.Count; i++) if (_spec.Columns[i].Fixed || want(i)) next.Add(i);
        _shown = next;
        _columns++;
    }


    public IReadOnlyList<MenuItem> HeadMenu()
    {
        var list = new List<MenuItem>();
        MenuItem Tick(Column<T> c) => new(c.Title, TableDo.Column + c.Id) { Checked = IsShown(c.Id) };
        var listed = _spec.Columns.Where(c => !c.Fixed && c.Listed).ToList();
        list.AddRange(listed.Where(c => c.Menu is null).Select(Tick));
        foreach (var part in listed.Where(c => c.Menu is not null).GroupBy(c => c.Menu!))
            list.Add(new MenuItem(part.Key, "") { Items = part.Select(Tick).ToList() });
        list.Add(MenuItem.Separator);
        if (_spec.HeadMenu is { } more) list.AddRange(more());
        list.Add(new MenuItem("Select columns", TableDo.Columns));
        return list;
    }

    public TableSave Saved => new(_shown.Select(i => _spec.Columns[i].Id).ToList(), new Dictionary<string, double>(_widths), _spec.Columns[_sort].Id, _dir);

    /// What was saved, without the columns this version does not have.
    public void Restore(TableSave save)
    {
        var ids = save.Shown?.ToHashSet(StringComparer.Ordinal);
        Columns(i => ids is null ? _spec.Columns[i].Shown : ids.Contains(_spec.Columns[i].Id));
        _widths.Clear();
        foreach (var (id, w) in save.Widths) if (_index.ContainsKey(id)) _widths[id] = w;
        if (save.SortBy is { } by && save.SortDir is 1 or -1 && _index.TryGetValue(by, out var at)) { _sort = at; _dir = save.SortDir; }
        else
        {
            _sort = _spec.SortBy is { } own && _index.TryGetValue(own, out var i) ? i : 0;
            _dir = _spec.SortDir != 0 ? _spec.SortDir : _spec.Columns[_sort].Number ? -1 : 1;
        }
        Again();
    }

    // ---- the person ----

    public bool Select(string? key)
    {
        if (key is not null && (this[key] is not { Kind: ItemKind.Row })) return false;
        if (_selected == key) return true;
        var was = Selected as TableItem<T>;
        _selected = key;
        _changed = null;
        _stamp++;
        if (was is not null) { was.Selected = false; Touch(was); }
        if (Selected is { } now) { now.Selected = true; Touch(now); }
        if (_changed is not null) Changed?.Invoke(new TableChange(false, false, _changed));
        return true;
    }

    public int Sought { get; private set; }

    public bool Seek(string key)
    {
        if (!Select(key)) return false;
        Sought++;
        Changed?.Invoke(TableChange.None);   // the row may have been the chosen one already
        return true;
    }

    private bool SelectAt(int at, int step)
    {
        for (; at >= 0 && at < _flat.Count; at += step) if (_flat[at].Kind == ItemKind.Row) return Select(_flat[at].Key);
        return false;
    }

    private int At() => _selected is null ? -1 : _flat.FindIndex(i => i.Key == _selected);

    /// <summary>A key on the list. <paramref name="page"/> is how many rows fit: Page Up and Page Down move by one less.</summary>
    public TableAsk Press(TableKey key, int page)
    {
        var at = At();
        var it = at < 0 ? null : _flat[at];
        var jump = Math.Max(1, page - 1);
        switch (key)
        {
            case TableKey.Up: return at < 0 ? Moved(SelectAt(0, 1)) : Moved(SelectAt(at - 1, -1));
            case TableKey.Down: return Moved(SelectAt(at + 1, 1));
            case TableKey.Home: return Moved(SelectAt(0, 1));
            case TableKey.End: return Moved(SelectAt(_flat.Count - 1, -1));
            case TableKey.PageUp: return Moved(at < 0 ? SelectAt(0, 1) : at - jump <= 0 ? SelectAt(0, 1) : SelectAt(at - jump, -1) || SelectAt(0, 1));
            case TableKey.PageDown: return Moved(at + jump >= _flat.Count ? SelectAt(_flat.Count - 1, -1) : SelectAt(Math.Max(0, at) + jump, 1));
            case TableKey.Right:
                if (it is not { CanOpen: true }) return TableAsk.None;
                if (!it.Open) { Toggle(it.Key); return TableAsk.Moved; }
                return at + 1 < _flat.Count && _flat[at + 1].Depth > it.Depth ? Moved(SelectAt(at + 1, 1)) : TableAsk.None;
            case TableKey.Left:
                if (it is null) return TableAsk.None;
                if (it.Open) { Toggle(it.Key); return TableAsk.Moved; }
                return it.Parent is { } up ? Moved(Select(up)) : TableAsk.None;
            case TableKey.Enter: return it is null ? TableAsk.None : TableAsk.Enter;
            case TableKey.Delete: return it is null ? TableAsk.None : TableAsk.Delete;
            case TableKey.Menu: return it is null ? TableAsk.None : TableAsk.Menu;
            default: return TableAsk.None;
        }
    }

    private static TableAsk Moved(bool did) => did ? TableAsk.Moved : TableAsk.None;

    /// Type a name to go to it. One letter goes to the next row that starts with it; more letters within a second narrow it.
    public bool Letter(char c, long nowMs)
    {
        if (char.IsControl(c)) return false;
        _typed = nowMs - _typedAt > LetterMs ? c.ToString() : _typed + c;
        _typedAt = nowMs;
        var name = _spec.Columns.FirstOrDefault(x => x.Flex) ?? _spec.Columns[0];
        var from = Math.Max(0, At() + (_typed.Length == 1 ? 1 : 0));
        for (var i = 0; i < _flat.Count; i++)
        {
            var it = _flat[(from + i) % _flat.Count];
            if (it.Row is { } r && name.Words?.Invoke(r) is { } text && text.StartsWith(_typed, StringComparison.OrdinalIgnoreCase)) return Select(it.Key);
        }
        return false;
    }

    public bool Toggle(string key)
    {
        if (this[key] is not { CanOpen: true } it) return false;
        SetOpen(new[] { it }, !it.Open);
        return true;
    }

    public void OpenAll() => SetOpen(_flat.Where(it => it is { Depth: 0, CanOpen: true }).ToArray(), true);

    public void CloseAll()
    {
        var were = _flat.Where(it => it.Open).ToArray();
        _open.Clear();
        SetOpen(were, false);
    }

    /// The lines are made first, so whoever hears of it finds them.
    private void SetOpen(IReadOnlyList<TableItem<T>> items, bool open)
    {
        foreach (var it in items) if (open) _open.Add(it.Key); else _open.Remove(it.Key);
        Again();
        foreach (var it in items) if (it.Row is { } row) Opened?.Invoke(row, open);
    }
}
