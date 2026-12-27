using System;
using System.Collections.Generic;
using System.Linq;

namespace Mantle.Core.Features.Files.Model;

public enum FilesKey { None, Up, Down, Left, Right, Home, End, PageUp, PageDown, Space }

/// <summary>
/// What is selected in one tab, PURE. Port of ui/files/list.js:446-690. Rows are known by <see cref="FileItem.Id"/>, so a
/// refresh or a re-sort keeps them. <see cref="Focus"/> is the row the keys move from, the anchor is where a Shift range starts.
/// </summary>
public sealed class FilesSelection
{
    public const double BandStart = 5;                      // px moved (|dx| + |dy|) before a press on empty space is a band
    public const long TypeResetMs = 900;

    readonly HashSet<string> _sel = new(StringComparer.Ordinal);
    readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
    IReadOnlyList<FileItem> _shown = Array.Empty<FileItem>();
    string? _focus, _anchor;
    int _pendingOnly = -1;
    string _typed = "";
    long _typedAt = long.MinValue / 2;
    HashSet<string>? _bandBase;
    double _bx, _by;

    /// <summary>Counts every change, so a view redraws only when it must.</summary>
    public int Version { get; private set; }
    public int Count => _sel.Count;
    public string? FocusId => _focus;
    public int Focus => IndexOf(_focus);
    public int Anchor => IndexOf(_anchor) is >= 0 and var a ? a : Math.Max(0, Focus);
    public bool Has(int i) => i >= 0 && i < _shown.Count && _sel.Contains(_shown[i].Id);
    public int IndexOf(string? id) => id != null && _index.TryGetValue(id, out int i) ? i : -1;
    public IEnumerable<int> Indexes => _sel.Count == 0 ? Enumerable.Empty<int>() : _sel.Select(k => IndexOf(k)).Where(i => i >= 0).OrderBy(i => i);
    public List<FileItem> Items => Indexes.Select(i => _shown[i]).ToList();

    /// <summary>The rows as they are now drawn; what is no longer there leaves the selection.</summary>
    public void Rows(IReadOnlyList<FileItem> shown)
    {
        _shown = shown;
        _index.Clear();
        for (int i = 0; i < shown.Count; i++) _index[shown[i].Id] = i;
        _sel.RemoveWhere(k => !_index.ContainsKey(k));
        if (Focus < 0) _focus = null;
        if (IndexOf(_anchor) < 0) _anchor = null;
        _pendingOnly = -1;
        Version++;
    }
    public void Forget() { _sel.Clear(); _focus = _anchor = null; _pendingOnly = -1; _bandBase = null; _typed = ""; Version++; }

    public void Only(int i)
    {
        if (i < 0 || i >= _shown.Count) return;
        _sel.Clear();
        _sel.Add(_shown[i].Id);
        _anchor = _focus = _shown[i].Id;
        Version++;
    }
    public void Toggle(int i)
    {
        if (i < 0 || i >= _shown.Count) return;
        string k = _shown[i].Id;
        if (!_sel.Remove(k)) _sel.Add(k);
        _anchor = _focus = k;
        Version++;
    }
    /// <summary>From a to b; the anchor stays, so the next Shift press measures from the same row.</summary>
    public void Range(int a, int b, bool add)
    {
        if (_shown.Count == 0) return;
        a = Math.Clamp(a, 0, _shown.Count - 1);
        b = Math.Clamp(b, 0, _shown.Count - 1);
        if (!add) _sel.Clear();
        for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++) _sel.Add(_shown[i].Id);
        _anchor ??= _shown[a].Id;
        _focus = _shown[b].Id;
        Version++;
    }
    public void All() { foreach (var x in _shown) _sel.Add(x.Id); if (_focus == null && _shown.Count > 0) _focus = _anchor = _shown[0].Id; Version++; }
    public void Invert() { foreach (var x in _shown) if (!_sel.Remove(x.Id)) _sel.Add(x.Id); Version++; }
    public void Clear() { if (_sel.Count == 0) return; _sel.Clear(); Version++; }

    /// <summary>Selects the ones that are there; answers the first of them in the list's order (to scroll to), -1 for none.</summary>
    public int Keys(IEnumerable<string> ids, bool focusFirst = true)
    {
        _sel.Clear();
        int first = -1;
        foreach (string k in ids) if (IndexOf(k) is >= 0 and var i) { _sel.Add(_shown[i].Id); if (first < 0 || i < first) first = i; }
        if (focusFirst && first >= 0) _focus = _anchor = _shown[first].Id;
        Version++;
        return first;
    }
    public void FocusOn(int i) { if (i >= 0 && i < _shown.Count) { _focus = _anchor = _shown[i].Id; Version++; } }

    // ---- the mouse --------------------------------------------------------------------------------------------------

    /// <summary>Left button down on row i. A row that is already selected stays part of the selection until the button comes
    /// up again (<see cref="Up"/>), so several rows can be dragged.</summary>
    public void Down(int i, bool ctrl, bool shift, bool onCheck = false)
    {
        _pendingOnly = -1;
        if (i < 0 || i >= _shown.Count) return;
        if (onCheck) Toggle(i);
        else if (shift) Range(Anchor, i, ctrl);
        else if (ctrl) Toggle(i);
        else if (!Has(i)) Only(i);
        else { _pendingOnly = i; _focus = _anchor = _shown[i].Id; Version++; }
    }
    /// <summary>Left button up. <paramref name="dragged"/>: the press became a drag, so nothing narrows.</summary>
    public void Up(bool ctrl, bool shift, bool dragged = false)
    {
        int i = _pendingOnly;
        _pendingOnly = -1;
        if (i >= 0 && !ctrl && !shift && !dragged && _sel.Count > 1) Only(i);
    }
    /// <summary>Right button: a row that is not selected becomes the only one; a selected one keeps the selection. Empty
    /// space (-1) clears unless Ctrl is held.</summary>
    public void Right(int i, bool ctrl)
    {
        _pendingOnly = -1;
        if (i < 0) { if (!ctrl) Clear(); return; }
        if (!Has(i)) Only(i);
        else { _focus = _shown[i].Id; Version++; }
    }
    public void Group(FileGroup g, bool ctrl)
    {
        if (!ctrl) _sel.Clear();
        for (int i = g.Start; i < g.Start + g.Count && i < _shown.Count; i++) _sel.Add(_shown[i].Id);
        if (g.Start < _shown.Count) _focus = _anchor = _shown[g.Start].Id;
        Version++;
    }

    // ---- the rubber band --------------------------------------------------------------------------------------------

    public bool Banding { get; private set; }
    /// <summary>A press on empty space, in the content's own coordinates.</summary>
    public void BandDown(double x, double y, bool ctrl, bool shift)
    {
        _bx = x; _by = y;
        Banding = false;
        _bandBase = ctrl || shift ? new HashSet<string>(_sel, StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
        if (!ctrl && !shift) Clear();
    }
    /// <summary>The band while the button is held: null until it has moved far enough.</summary>
    public (double X0, double Y0, double X1, double Y1)? BandTo(double x, double y, bool ctrl, FilesLayout layout)
    {
        if (_bandBase == null) return null;
        if (!Banding && Math.Abs(x - _bx) + Math.Abs(y - _by) < BandStart) return null;
        Banding = true;
        var r = (X0: Math.Min(_bx, x), Y0: Math.Min(_by, y), X1: Math.Max(_bx, x), Y1: Math.Max(_by, y));
        var hits = layout.HitRect(r.X0, r.Y0, r.X1, r.Y1);
        _sel.Clear();
        _sel.UnionWith(_bandBase);
        foreach (int i in hits)
        {
            if (i >= _shown.Count) continue;
            string k = _shown[i].Id;
            if (ctrl && _bandBase.Contains(k)) _sel.Remove(k); else _sel.Add(k);
        }
        if (hits.Count > 0 && hits[^1] < _shown.Count) _focus = _shown[hits[^1]].Id;
        Version++;
        return r;
    }
    public void BandUp() { _bandBase = null; Banding = false; }
    /// <summary>How far the list scrolls by itself each 16 ms while the band's end is near or past an edge.</summary>
    public static double EdgeScroll(double y, double top, double bottom) =>
        y < top + 4 ? -Math.Min(40, (top + 4 - y) / 2 + 4) : y > bottom - 4 ? Math.Min(40, (y - bottom + 4) / 2 + 4) : 0;

    // ---- the keyboard -----------------------------------------------------------------------------------------------

    /// <summary>A movement key or Space. <paramref name="reveal"/> is the row to scroll to, -1 for none. False: not handled.</summary>
    public bool Key(FilesKey key, bool ctrl, bool shift, FilesLayout layout, double height, out int reveal)
    {
        reveal = -1;
        if (key == FilesKey.None) return false;
        if (key is FilesKey.Left or FilesKey.Right && layout.Mode == "details") return false;
        int n = _shown.Count, f = Focus;
        if (n == 0) return key != FilesKey.Space;
        if (key == FilesKey.Space)
        {
            if (f < 0) return false;
            if (ctrl) Toggle(f); else if (!Has(f)) Only(f);
            return true;
        }
        int to = f < 0 ? (key == FilesKey.End ? n - 1 : 0) : key switch
        {
            FilesKey.Down => layout.StepLine(f, 1),
            FilesKey.Up => layout.StepLine(f, -1),
            FilesKey.Left => Math.Max(0, f - 1),
            FilesKey.Right => Math.Min(n - 1, f + 1),
            FilesKey.Home => 0,
            FilesKey.End => n - 1,
            _ => Page(f, key == FilesKey.PageDown ? 1 : -1, layout, height),
        };
        if (shift) Range(Anchor, to, ctrl);
        else if (ctrl) { _focus = _shown[to].Id; Version++; }
        else Only(to);
        reveal = to;
        return true;
    }
    static int Page(int i, int d, FilesLayout layout, double height)
    {
        for (int k = layout.PageRows(height); k > 0; k--) { int j = layout.StepLine(i, d); if (j == i) break; i = j; }
        return i;
    }

    /// <summary>A typed character: jumps to the next name that starts with what was typed in the last 0.9 s. A first letter
    /// starts after the focused row, so the same letter again goes on. Answers the row, -1 for none.</summary>
    public int Type(string ch, long now, Func<FileItem, string>? nameOf = null)
    {
        _typed = now - _typedAt > TypeResetMs ? ch : _typed + ch;
        _typedAt = now;
        int i = FilesModel.FindTypeAhead(_shown, _typed, _typed.Length == 1 ? Focus + 1 : Math.Max(0, Focus), nameOf);
        if (i >= 0) Only(i);
        return i;
    }
    /// <summary>Whether a search by letters is running, so Space is part of the name and not a selection key.</summary>
    public bool Typing(long now) => _typed.Length > 0 && now - _typedAt <= TypeResetMs;
}
