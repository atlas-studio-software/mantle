using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.TaskView;

/// <summary>
/// Something the page wants done: the command <c>taskview.{Verb}</c> with <see cref="Args"/>. <c>ThenMove</c>: the
/// window to put on the desktop this creates (a tile dropped on the + button).
/// </summary>
public sealed record TaskViewAsk(string Verb, string? Op = null, string? Hwnd = null, string? Desktop = null, string? Name = null, string? Why = null, string? ThenMove = null)
{
    public JsonObject Args(long seq)
    {
        var o = new JsonObject { ["seq"] = seq };
        void Put(string k, string? v) { if (v is not null) o[k] = v; }
        Put("op", Op); Put("hwnd", Hwnd); Put("desktop", Desktop); Put("name", Name); Put("why", Why);
        return o;
    }
}

/// <summary>What DWM said about one window's picture.</summary>
public sealed record TaskViewPicture(bool Ok, string? Reason = null, bool Minimized = false);

/// <summary>One desktop card as it is drawn. <c>Mini</c>: how many little window marks (at most 8).</summary>
public sealed record TaskViewDeskCard(string Id, string Name, bool Current, bool Focused, bool CanRemove, bool Renaming, bool DropTarget, int Mini, string Meta, string Tip);

/// <summary>One tile as it is drawn. <c>Words</c>: under the picture; <c>Warn</c>: with the warning mark.</summary>
public sealed record TaskViewTile(int I, TaskViewWindow Window, string App, bool Selected, bool Dragging, double X, double Y, string Words, bool Warn);

/// <summary>
/// The Task View page without a window (ui/taskview/taskview.js): what is listed, what is selected, what a key, a click
/// or a drag asks for, and every word on it. The window draws <see cref="Tiles"/> and <see cref="Desks"/>, sends each
/// ask to the feature and hands the answer to <see cref="Answered"/>. PURE; one thread.
/// </summary>
public sealed class TaskViewPage
{
    public const int DeskClickMs = 260, DragStartDip = 8, MiniMax = 8, ToastMs = 5000;
    public const string CouldNot = "Could not do that.";

    double _w, _h;
    int[] _shown = Array.Empty<int>();
    TaskViewList _list = TaskViewList.Failed("");
    readonly Dictionary<string, TaskViewPicture> _pictures = new(StringComparer.Ordinal);
    IReadOnlyDictionary<string, string> _apps = new Dictionary<string, string>();
    string? _listReason, _picturesWhy, _pendingDesk;
    bool _busy, _justDragged;
    (string Hwnd, double X, double Y, bool On, string? Over, bool OverAdd)? _drag;

    public long Seq { get; private set; }
    public string Query { get; private set; } = "";
    public int Selected { get; private set; } = -1;
    public int FirstRow { get; private set; }
    public bool InStrip { get; private set; }
    /// The strip's chosen stop; the count of desktops = the + button.
    public int DeskSelected { get; private set; }
    public string? Renaming { get; private set; }
    public TaskViewGrid Grid { get; private set; } = TaskViewLayout.Layout(0, 0, 0);
    public bool Dragging => _drag is { On: true };
    public string? DragTitle => _drag is { On: true } d ? _list.Windows.FirstOrDefault(w => w.Hwnd == d.Hwnd)?.Title : null;
    public bool CanWrite => _list.Desktops is { Ok: true, CanWrite: true };
    IReadOnlyList<TaskViewDesk> DeskList => _list.Desktops?.List ?? Array.Empty<TaskViewDesk>();
    int LastStop => DeskList.Count - (CanWrite ? 0 : 1);

    /* ---- the session --------------------------------------------------------------------------- */

    /// <summary>A new session: everything starts over; the first window is chosen (the one the user came from).</summary>
    public void Open(long seq, TaskViewList list, string? listReason, double w, double h)
    {
        Close();
        Seq = seq; _list = list; _listReason = listReason; _w = w; _h = h;
        Lay(null);
    }

    /// <summary>Nothing of a closed session stays: no titles, no pictures' words, no filter.</summary>
    public void Close()
    {
        Seq = 0; _list = TaskViewList.Failed(""); _listReason = _picturesWhy = _pendingDesk = Renaming = null;
        _pictures.Clear(); _apps = new Dictionary<string, string>();
        Query = ""; Selected = 0; FirstRow = 0; DeskSelected = 0; InStrip = _busy = _justDragged = false; _drag = null;
        _shown = Array.Empty<int>();
    }

    public void Resize(double w, double h) { _w = w; _h = h; Lay(SelectedHwnd); }

    /// <summary>A fresh list (after a close, a move, or a last-known list): the chosen window stays chosen.</summary>
    public void Update(TaskViewList list)
    {
        string? keep = SelectedHwnd;
        _list = list; _listReason = null;
        if (Renaming is { } r && DeskList.All(d => d.Id != r)) Renaming = null;
        if (InStrip) DeskSelected = Math.Max(0, Math.Min(DeskSelected, LastStop));
        if (InStrip && DeskList.Count == 0) InStrip = false;
        if (_drag is { } g && list.Windows.All(w => w.Hwnd != g.Hwnd)) { if (g.On) DragEnd = "its window left the list"; _drag = null; }
        Lay(keep);
    }

    /// <summary>The windows' programs (window id to a plain name): searched by the filter, and the letter of a missing icon.</summary>
    public void Apps(IReadOnlyDictionary<string, string> apps) { _apps = apps; Lay(SelectedHwnd); }

    /// <summary>What DWM said. <paramref name="allWhy"/>: no picture could be drawn at all.</summary>
    public void Pictures(IEnumerable<KeyValuePair<string, TaskViewPicture>> got, string? allWhy = null)
    {
        _picturesWhy = allWhy;
        foreach (var p in got) _pictures[p.Key] = p.Value;
    }

    public string? SelectedHwnd => At(Selected)?.Hwnd;
    TaskViewWindow? At(int i) => i >= 0 && i < _shown.Length ? _list.Windows[_shown[i]] : null;
    string AppOf(string hwnd) => _apps.TryGetValue(hwnd, out var a) ? a : "";

    void Lay(string? keep)
    {
        _shown = TaskViewLayout.Filter(_list.Windows.Select(w => ((string?)w.Title, (string?)AppOf(w.Hwnd))).ToArray(), Query).ToArray();
        int at = keep is null ? -1 : Array.FindIndex(_shown, i => _list.Windows[i].Hwnd == keep);
        Selected = at >= 0 ? at : _shown.Length == 0 ? -1 : Math.Max(0, Math.Min(Selected, _shown.Length - 1));
        Grid = TaskViewLayout.Layout(_shown.Length, _w, _h);
        FirstRow = TaskViewLayout.FirstRowFor(Grid, Selected, FirstRow);
    }

    /* ---- what is drawn ------------------------------------------------------------------------- */

    /// <summary>The tiles on screen, in list order (a tile scrolled away is left out: a live picture cannot be clipped).</summary>
    public IReadOnlyList<TaskViewTile> Tiles()
    {
        var shared = SharedReason();
        var o = new List<TaskViewTile>();
        foreach (var p in TaskViewLayout.Place(Grid, FirstRow))
        {
            if (!p.Visible || At(p.I) is not { } w) continue;
            _pictures.TryGetValue(w.Hwnd, out var pic);
            bool bad = pic is { Ok: false };
            string words = bad ? shared is { } s && s.Why == (pic!.Reason ?? "") ? "No preview" : "No preview: " + Why(pic!.Reason)
                : w.Minimized || pic is { Minimized: true } ? "Minimized" : "";
            o.Add(new TaskViewTile(p.I, w, AppOf(w.Hwnd), p.I == Selected && !InStrip, _drag is { On: true } d && d.Hwnd == w.Hwnd, p.X, p.Y, words, bad));
        }
        return o;
    }

    public IReadOnlyList<TaskViewDeskCard> Desks()
    {
        string? cur = _list.Desktops?.Current;
        return DeskList.Select((d, i) =>
        {
            bool current = d.Id == cur;
            var there = _list.Others.Where(o => o.Desktop == d.Id).ToArray();
            int n = current ? _list.Windows.Count(w => string.IsNullOrEmpty(w.Desktop) || w.Desktop == cur) : there.Length;
            string tip = d.Name + (current ? " (this desktop)" : "") + (current ? "" : string.Concat(there.Select(o => "\n" + o.Title)));
            return new TaskViewDeskCard(d.Id, d.Name, current, InStrip && DeskSelected == i, CanWrite && DeskList.Count > 1, Renaming == d.Id,
                _drag is { On: true } g && g.Over == d.Id, Math.Min(n, MiniMax), Windows(n), tip);
        }).ToArray();
    }

    public bool ShowAdd => CanWrite;
    public bool AddFocused => CanWrite && InStrip && DeskSelected == DeskList.Count;
    public bool AddDropTarget => _drag is { On: true, OverAdd: true };
    /// The name box starts with the name the user gave, empty (with the plain name behind it) for "Desktop 2".
    public (string Text, string Placeholder)? RenameBox => DeskList.FirstOrDefault(d => d.Id == Renaming) is { } d ? (d.Named ? d.Name : "", d.Name) : null;

    /// <summary>Why the strip is empty or cannot be changed; "" when it is fine.</summary>
    public string StripWords => _list.Desktops switch
    {
        null => "Reading the desktops...",
        { Ok: false } d => "Desktops are unavailable: " + Why(d.Reason),
        { CanWrite: false } d => "Switching, adding, removing and renaming desktops is off: " + Why(d.WriteReason ?? d.Reason),
        _ => "",
    };
    public bool StripWarn => _list.Desktops is { } d && !(d.Ok && d.CanWrite);

    public string CountWords => Query.Length > 0 ? $"{_shown.Length} of {_list.Windows.Count}" : _list.Windows.Count == 0 ? "" : Windows(_list.Windows.Count);

    /// <summary>Said in the middle when there is no tile; "" when there are.</summary>
    public string EmptyWords => _listReason is { } r ? "The window list could not be read: " + Why(r)
        : _list.Windows.Count == 0 ? "No windows open on this desktop" + (_list.Desktops is { Ok: true } && DeskList.Count > 1 ? ". Pick another desktop above." : "")
        : _shown.Length == 0 ? $"No window matches \"{Query}\"" : "";

    /// <summary>One line per thing that is off, each with its reason. A picture reason three or more windows share is said once, here.</summary>
    public IReadOnlyList<string> FootWarnings()
    {
        var o = new List<string>();
        if (_picturesWhy is { } p) o.Add("No live previews: " + Why(p));
        if (SharedReason() is { } s) o.Add($"No preview for {s.Count} windows: {Why(s.Why)}");
        if (_list.Desktops is { Ok: true, WindowsReason: { Length: > 0 } w }) o.Add(w);
        return o;
    }

    public string ScrollWords => !Grid.Scrolls ? "" :
        $"Rows {FirstRow + 1}-{FirstRow + Grid.VisibleRows} of {Grid.Rows} ({Grid.Rows - Grid.VisibleRows} more with the arrow keys or the wheel)";

    (string Why, int Count)? SharedReason()
    {
        var top = _shown.Select(i => _pictures.TryGetValue(_list.Windows[i].Hwnd, out var p) && !p.Ok ? p.Reason ?? "" : null)
            .Where(r => r is not null).GroupBy(r => r!).Where(g => g.Count() > 2).OrderByDescending(g => g.Count()).FirstOrDefault();
        return top is null ? null : (top.Key, top.Count());
    }

    static string Windows(int n) => n == 1 ? "1 window" : $"{n} windows";
    static string Why(string? r) => string.IsNullOrEmpty(r) ? "no reason was given" : r;

    /* ---- keys ---------------------------------------------------------------------------------- */

    /// <summary>
    /// One key (DOM names, a typed character as itself). <paramref name="ask"/>: what it asks for. False: not Task
    /// View's key (every key belongs to the name box while a desktop is being renamed, except Enter and Escape).
    /// </summary>
    public bool Key(string key, bool ctrl, bool altOrWin, out TaskViewAsk? ask)
    {
        ask = null;
        if (Seq == 0 || Renaming is not null) return false;
        if (key == "Escape") { ask = Dismiss("esc"); return true; }
        if (key == "Tab")
        {
            if (DeskList.Count == 0) return true;
            if (InStrip) InStrip = false; else EnterStrip();
            return true;
        }
        if (InStrip) return StripKey(key, out ask);
        switch (key)
        {
            case "ArrowUp" when Selected >= 0 && Selected / Grid.Cols == 0 && DeskList.Count > 0: EnterStrip(); return true;
            case "ArrowLeft": case "ArrowRight": case "ArrowUp": case "ArrowDown": case "Home": case "End":
                Selected = TaskViewLayout.Move(Grid, Selected, key);
                FirstRow = TaskViewLayout.FirstRowFor(Grid, Selected, FirstRow);
                return true;
            case "Enter": ask = Activate(Selected); return true;
            case "Delete" when ctrl: ask = CloseWindow(Selected); return true;
            case "Backspace": SetQuery(ctrl || Query.Length == 0 ? "" : Query[..^(Query.Length > 1 && char.IsSurrogatePair(Query, Query.Length - 2) ? 2 : 1)]); return true;
        }
        bool one = key.Length == 1 || (key.Length == 2 && char.IsSurrogatePair(key, 0));
        if (!one || ctrl || altOrWin || char.IsControl(key, 0)) return false;
        if (Query.Length > 0 || key != " ") SetQuery(Query + key);
        return true;
    }

    bool StripKey(string key, out TaskViewAsk? ask)
    {
        ask = null;
        var dk = DeskSelected >= 0 && DeskSelected < DeskList.Count ? DeskList[DeskSelected] : null;
        switch (key)
        {
            case "ArrowLeft": case "ArrowRight": DeskSelected = Math.Max(0, Math.Min(LastStop, DeskSelected + (key == "ArrowLeft" ? -1 : 1))); return true;
            case "ArrowDown": InStrip = false; return true;
            case "Enter": ask = dk is null ? Desk("create") : Desk("switch", dk.Id); return true;
            case "F2" when dk is not null: StartRename(dk.Id); return true;
            case "Delete" when dk is not null: ask = Remove(dk.Id); return true;
        }
        return false;
    }

    void EnterStrip()
    {
        InStrip = true;
        DeskSelected = Math.Max(0, DeskList.ToList().FindIndex(d => d.Id == _list.Desktops?.Current));
    }

    public void SetQuery(string q) { Query = q; Selected = 0; FirstRow = 0; Lay(null); }

    /// <summary>The wheel: one row, and the choice moves with it so it stays on screen. True when it moved.</summary>
    public bool Wheel(bool down)
    {
        if (!Grid.Scrolls) return false;
        int next = Math.Max(0, Math.Min(Grid.Rows - Grid.VisibleRows, FirstRow + (down ? 1 : -1)));
        if (next == FirstRow) return false;
        FirstRow = next;
        int row = Math.Max(0, Selected) / Grid.Cols;
        if (row < next) Selected = next * Grid.Cols;
        else if (row >= next + Grid.VisibleRows) Selected = (next + Grid.VisibleRows - 1) * Grid.Cols;
        return true;
    }

    /* ---- asks ---------------------------------------------------------------------------------- */

    public TaskViewAsk Dismiss(string why) => new("dismiss", Why: why);
    public TaskViewAsk? Activate(int i) => At(i) is { } w ? new("activate", Hwnd: w.Hwnd) : null;
    public TaskViewAsk? CloseWindow(int i) => At(i) is { } w ? new("close", Hwnd: w.Hwnd) : null;
    public TaskViewAsk? Create() => CanWrite ? Desk("create") : null;
    public TaskViewAsk? Remove(string id) => CanWrite && DeskList.Count > 1 ? Desk("remove", id) : null;

    /// One desktop change at a time: a second one while the first is on its way is dropped.
    TaskViewAsk? Desk(string op, string? id = null, string? hwnd = null, string? name = null, string? thenMove = null)
    {
        if (_busy) return null;
        _busy = true;
        return new("desk", op, hwnd, id, name, null, thenMove);
    }

    /// <summary>
    /// The answer to an ask. A desktop change frees the next one; <paramref name="created"/> is the new desktop's id.
    /// Returns what follows (the dropped window goes to the desktop just made), or null.
    /// </summary>
    public TaskViewAsk? Answered(TaskViewAsk ask, bool ok, TaskViewList? fresh = null, string? created = null)
    {
        if (ask.Verb != "desk") return null;
        _busy = false;
        if (Seq == 0 || !ok) return null;
        if (fresh is not null) Update(fresh);
        return ask.ThenMove is { } hwnd && !string.IsNullOrEmpty(created) ? Desk("move", created, hwnd) : null;
    }

    /* ---- the mouse ----------------------------------------------------------------------------- */

    /// <summary>A click on a desktop waits <see cref="DeskClickMs"/> before it switches (a switch closes Task View, and
    /// the second click of a double click renames). True: start the wait, then ask <see cref="DeskClickDue"/>.</summary>
    public bool ClickDesk(string id)
    {
        if (TakeDragClick() || !CanWrite || Renaming == id) return false;
        _pendingDesk = id;
        return true;
    }
    public TaskViewAsk? DeskClickDue()
    {
        string? id = _pendingDesk;
        _pendingDesk = null;
        return id is not null && Seq != 0 && CanWrite && Renaming is null && DeskList.Any(d => d.Id == id) ? Desk("switch", id) : null;
    }
    public void DoubleClickDesk(string id) { _pendingDesk = null; StartRename(id); }

    public TaskViewAsk? ClickTile(int i) => TakeDragClick() ? null : Activate(i);
    /// The empty glass: close, as in Windows.
    public TaskViewAsk? ClickEmpty() => TakeDragClick() ? null : Dismiss("click-away");

    /// The click that follows the end of a drag is not a click.
    bool TakeDragClick() { bool was = _justDragged; _justDragged = false; return was; }

    public void StartRename(string id)
    {
        if (CanWrite && DeskList.Any(d => d.Id == id)) { _pendingDesk = null; Renaming = id; }
    }
    /// <summary>Enter or a click elsewhere commits, Escape does not. An empty name gives the desktop its plain name back.</summary>
    public TaskViewAsk? FinishRename(bool commit, string? text)
    {
        string? id = Renaming;
        Renaming = null;
        return id is null || !commit ? null : Desk("rename", id, name: (text ?? "").Trim());
    }

    /// <summary>How the last drag ended, for the log: no title and no desktop's name.</summary>
    public string DragEnd { get; private set; } = "";

    public void Press(int i, double x, double y)
    {
        _justDragged = false; DragEnd = "";
        _drag = At(i) is { } w ? (w.Hwnd, x, y, false, null, false) : null;
    }

    /// <summary>The mouse moved: a drag begins 8 DIP from the press (never when desktops cannot be changed).
    /// <paramref name="desk"/> / <paramref name="add"/>: what is under it. True when something to draw changed.</summary>
    public bool DragTo(double x, double y, string? desk, bool add)
    {
        if (_drag is not { } d) return false;
        bool began = false;
        if (!d.On)
        {
            if (Math.Abs(x - d.X) + Math.Abs(y - d.Y) < DragStartDip || !CanWrite) return false;
            d.On = began = true;
        }
        string? over = desk is not null && desk != _list.Desktops?.Current ? desk : null;
        bool changed = began || over != d.Over || add != d.OverAdd;
        d.Over = over; d.OverAdd = add;
        _drag = d;
        return changed;
    }

    /// <summary>The button came up: on another desktop the window moves there, on + a desktop is made for it.</summary>
    public TaskViewAsk? Release()
    {
        if (_drag is not { } d) return null;
        _drag = null;
        if (!d.On) return null;
        _justDragged = true;
        string on = d.OverAdd ? "let go on the +" : d.Over is not null ? "let go on another desktop" : "let go on nothing";
        var ask = d.OverAdd ? Desk("create", thenMove: d.Hwnd) : d.Over is { } to ? Desk("move", to, d.Hwnd) : null;
        DragEnd = ask is null && (d.OverAdd || d.Over is not null) ? on + ", refused: " + DropBusy : on;
        return ask;
    }

    /// <summary>Why a drop on a desktop moved nothing: one change of the desktops at a time.</summary>
    public const string DropBusy = "the last change to the desktops is not finished yet";

    /// The mouse was taken away mid-drag: nothing moves.
    public void CancelDrag() { if (_drag is { On: true }) DragEnd = "called off"; _drag = null; _justDragged = false; }
}
