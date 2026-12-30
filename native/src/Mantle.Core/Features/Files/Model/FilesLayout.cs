using System;
using System.Collections.Generic;

namespace Mantle.Core.Features.Files.Model;

/// <summary>
/// Where every row, tile and group heading of the list sits: pure numbers, so ten thousand items cost nothing to scroll and the
/// tests need no window. Port of the geometry in ui/files/list.js (fixed cell sizes, binary search over the line tops).
/// A LINE is one heading or one run of cells; <see cref="Visible"/> says which cells a viewport needs.
/// </summary>
public sealed class FilesLayout
{
    public const double RowH = 28, RowHCompact = 22, ListW = 250, HeadH = 36, Pad = 8, TopGap = 4, Overscan = 240;
    /// <summary>Icon view: tile width and height, icon size, thumbnail pixels.</summary>
    public static (double W, double H, double Icon, int Px) Tile(string? size) => size switch { "small" => (96, 104, 48, 48), "large" => (200, 222, 172, 256), _ => (132, 150, 96, 96) };

    public string Mode { get; }
    public double CellW { get; }
    public double CellH { get; }
    public int PerLine { get; }
    public double RowW { get; }
    public double Total { get; }
    public int Lines { get; }
    public int Count { get; }
    readonly double[] _top;
    readonly int[] _start, _count, _lineOf;

    public FilesLayout(string mode, string? tile, double width, int items, IReadOnlyList<FileGroup>? groups, double colsWidth = 0, bool compact = false)
    {
        Mode = mode;
        Count = items;
        double inner = Math.Max(120, width) - 2 * Pad;
        double row = compact ? RowHCompact : RowH;
        RowW = inner;
        if (mode == "details") { RowW = Math.Max(colsWidth, inner); CellW = RowW; CellH = row; PerLine = 1; }
        else if (mode == "list") { PerLine = Math.Max(1, (int)(inner / ListW)); CellW = Math.Floor(inner / PerLine); CellH = row; }
        else { var g = Tile(tile); PerLine = Math.Max(1, (int)(inner / g.W)); CellW = g.W; CellH = g.H; }
        bool heads = groups is { Count: > 0 };
        IReadOnlyList<FileGroup> segs = heads ? groups! : new[] { new FileGroup("", 0, items) };
        int lines = 0;
        foreach (var g in segs) lines += (heads ? 1 : 0) + (g.Count + PerLine - 1) / PerLine;
        Lines = lines;
        _top = new double[lines + 1];
        _start = new int[lines];
        _count = new int[lines];
        _lineOf = new int[items];
        double y = TopGap;
        int l = 0;
        for (int gi = 0; gi < segs.Count; gi++)
        {
            var g = segs[gi];
            if (heads) { _top[l] = y; _start[l] = gi; _count[l] = -1; y += HeadH; l++; }
            for (int s = g.Start; s < g.Start + g.Count; s += PerLine)
            {
                int c = Math.Min(PerLine, g.Start + g.Count - s);
                _top[l] = y; _start[l] = s; _count[l] = c;
                for (int k = 0; k < c; k++) _lineOf[s + k] = l;
                y += CellH; l++;
            }
        }
        _top[l] = y;
        Total = y + Pad;
    }

    int LineAt(double y)
    {
        int lo = 0, hi = Lines - 1;
        while (lo < hi) { int mid = (lo + hi + 1) >> 1; if (_top[mid] <= y) lo = mid; else hi = mid - 1; }
        return Math.Max(0, lo);
    }
    public (double X, double Y) At(int i) { int l = _lineOf[i]; return (Mode == "details" ? Pad : Pad + (i - _start[l]) * CellW, _top[l]); }

    /// <summary>The cells (item indexes, in order) and headings (group index, y) between scroll and scroll + height, with the overscan.</summary>
    public void Visible(double scroll, double height, List<int> cells, List<(int Group, double Y)> heads, double overscan = Overscan)
    {
        cells.Clear();
        heads.Clear();
        if (Lines == 0) return;
        double end = scroll + height + overscan;
        for (int l = LineAt(Math.Max(0, scroll - overscan)); l < Lines && _top[l] < end; l++)
        {
            if (_count[l] < 0) heads.Add((_start[l], _top[l]));
            else for (int k = 0; k < _count[l]; k++) cells.Add(_start[l] + k);
        }
    }
    /// <summary>The first item at or below the top of the viewport (kept in place over a resize), -1 for none.</summary>
    public int FirstVisible(double scroll)
    {
        for (int l = LineAt(scroll + 1); l < Lines; l++) if (_count[l] > 0) return _start[l];
        return -1;
    }
    /// <summary>The item under a point of the content, -1 for the empty space (a press there starts the band).</summary>
    public int HitTest(double x, double y)
    {
        if (Lines == 0 || y < TopGap || y >= _top[Lines]) return -1;
        int l = LineAt(y);
        if (_count[l] < 0 || x < Pad) return -1;
        if (Mode == "details") return x < Pad + RowW ? _start[l] : -1;
        int c = (int)((x - Pad) / CellW);
        return c < _count[l] ? _start[l] + c : -1;
    }
    /// <summary>The group whose heading is under y, -1 for none.</summary>
    public int HeadAt(double y)
    {
        if (Lines == 0 || y < TopGap || y >= _top[Lines]) return -1;
        int l = LineAt(y);
        return _count[l] < 0 ? _start[l] : -1;
    }
    /// <summary>Every item a rubber band touches.</summary>
    public List<int> HitRect(double x0, double y0, double x1, double y1)
    {
        var res = new List<int>();
        for (int l = Lines == 0 ? 0 : LineAt(y0); l < Lines && _top[l] < y1; l++)
        {
            if (_count[l] < 0 || _top[l] + CellH <= y0) continue;
            if (Mode == "details") { if (x1 >= Pad && x0 <= Pad + RowW) res.Add(_start[l]); continue; }
            int c0 = Math.Max(0, (int)Math.Floor((x0 - Pad) / CellW)), c1 = Math.Min(_count[l] - 1, (int)Math.Floor((x1 - Pad) / CellW));
            for (int c = c0; c <= c1; c++) res.Add(_start[l] + c);
        }
        return res;
    }
    /// <summary>Where to scroll so item i is wholly in view (with its heading when it is the first under it); the same value when it is.</summary>
    public double Reveal(int i, double scroll, double height)
    {
        if (i < 0 || i >= Count) return scroll;
        int l = _lineOf[i];
        double y = _top[l], head = l > 0 && _count[l - 1] < 0 ? HeadH : 0;
        if (y - head < scroll) return Math.Max(0, y - head - TopGap);
        return y + CellH > scroll + height ? y + CellH - height + Pad : scroll;
    }
    /// <summary>Whether item i is wholly in view.</summary>
    public bool Sees(int i, double scroll, double height) => i >= 0 && i < Count && Reveal(i, scroll, height) == scroll;
    /// <summary>The item d lines up or down in the same column, over headings; the same item at the ends.</summary>
    public int StepLine(int i, int d)
    {
        if (i < 0 || i >= Count) return 0;
        int l = _lineOf[i], col = i - _start[l], m = l + d;
        while (m >= 0 && m < Lines && _count[m] < 0) m += d;
        return m < 0 || m >= Lines ? i : _start[m] + Math.Min(col, _count[m] - 1);
    }
    public int PageRows(double height) => Math.Max(1, (int)(height / CellH) - 1);
}
