using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Mantle.Core.Look;
using Mantle.Core.Look.Levitate;

namespace Mantle.Core.Features.TopBar;

// TopBarInk.cs - per-item ink on native's bare top bar (look-sync CONTRACT "v2 Mantle (native): per-item ink on the bare
// top bar", look-sync branch topbar-ink 09fce99 on 9905d43; the CEO via the EM t_be24e4 / t_dbdf57). Pure: no WinUI.
//
// The bar has no islands, and nothing is painted behind an item (no film, separation, tint, scrim or shadow: CONTRACT
// "The ground has no raise"), so readability comes from the ink alone.
//  - Each item (a menu title, a stat, a tool) reads the ground under its own x-range, at least Across (8) samples across
//    by Down (3) down, spread evenly over the item and the bar's item band (up to 64 x 8; a narrower item is still read
//    8 across, a thinner band 3 down). The ground is the picture x (1 - Dim)
//    + rgb(9, 10, 11) x Dim, as the bar lays it, from the same decoded picture (InkGround.FromBgra), never a screen capture.
//  - The item's FIGURE for a side is its worst tenth, not its single worst sample (Figure): per sample the lowest contrast
//    of the side's inks, then the highest value inside the lowest tenth of those (ceil(n / 10) samples).
//  - Two sides: the light ink #EEF6F7 or the dark ink #0F1E21, at FULL strength for every text and icon on the bare bar
//    (no ink-2 there). A warn word adds #E3C47E on the light side, #4C3300 on the dark side. The side with the higher
//    figure wins; an item changes side only when the other figure is better by at least Hyst (0.5:1).
//  - InkPlan: decided again only when the ground is (the picture, Dim, the layout) or the Brightness check switch changes,
//    never per frame at rest and never for a theme change (nothing here takes the theme). With the check off, every item
//    wears the light ink. A re-drawn item starts on its last ink (InkPlan.SideOf).
//  - No contrast promise: the log names the items under Need (4.5:1), rate-limited (InkBelowLog). No scrim floor.
// Electron's idea (ui/topbar/under.js "THE INK", topbar.js underPlan): the pick and the hysteresis, not its scrim pull.

/// <summary>Which ink an item wears: Light = light words (#EEF6F7), Dark = dark words (#0F1E21).</summary>
public enum InkSide { Light, Dark }

/// <summary>The inks an item uses, on each side (text and icons; a warn word adds its warn ink).</summary>
public sealed record InkSet(IReadOnlyList<Rgba> Light, IReadOnlyList<Rgba> Dark);

/// <summary>One item's pick: its side and each side's figure (its worst tenth) over its ground (NaN with no ground).</summary>
public sealed record InkPick(InkSide Side, double LightWorst, double DarkWorst)
{
    /// The figure of the side it wears.
    public double Worst => Side == InkSide.Light ? LightWorst : DarkWorst;
    /// No ground was read under the item (off the picture): the side is the last one, else the light ink.
    public bool NoGround => double.IsNaN(LightWorst) || double.IsNaN(DarkWorst);
}

/// <summary>
/// The ground under the bar's item band: every row [y0, y1) of the decoded picture, every physical column, kept as 8-bit
/// RGB (a 1920 px wide, 33 row band is about 190 KB). Made once per decoded picture on the pool thread, so a pick at rest
/// reads no screen and decodes nothing. Dim is applied at the pick (the picture is the same at every Dim).
/// </summary>
public sealed class InkGround
{
    readonly byte[] _rgb;   // rows x Width x 3, row-major
    readonly int _rows;

    /// Physical columns.
    public int Width { get; }
    /// Rows of the item band kept.
    public int Rows => _rows;

    InkGround(byte[] rgb, int w, int rows) { _rgb = rgb; Width = w; _rows = rows; }

    /// From a decoded picture: BGRA8, opaque (a still), <paramref name="w"/> x <paramref name="h"/>, rows [y0, y1) clamped.
    public static InkGround FromBgra(byte[] px, int w, int h, int y0, int y1)
    {
        ArgumentNullException.ThrowIfNull(px);
        if (w <= 0 || h <= 0 || px.Length < w * h * 4) throw new ArgumentException($"{px.Length} bytes is not a {w}x{h} BGRA picture", nameof(px));
        y0 = Math.Clamp(y0, 0, h - 1); y1 = Math.Clamp(y1, y0 + 1, h);
        int rows = y1 - y0;
        var rgb = new byte[rows * w * 3];
        for (int y = 0; y < rows; y++)
        {
            int src = (y0 + y) * w * 4, dst = y * w * 3;
            for (int x = 0; x < w; x++)
            {
                int i = src + x * 4, o = dst + x * 3;
                rgb[o] = px[i + 2]; rgb[o + 1] = px[i + 1]; rgb[o + 2] = px[i];
            }
        }
        return new InkGround(rgb, w, rows);
    }

    /// From a grid given straight (tests: a fake ground). <paramref name="grid"/>[row][column], every row the same width.
    public static InkGround FromGrid(IReadOnlyList<IReadOnlyList<Rgb>> grid)
    {
        if (grid.Count == 0 || grid[0].Count == 0 || grid.Any(r => r.Count != grid[0].Count)) throw new ArgumentException("the grid must be non-empty and rectangular");
        int w = grid[0].Count, rows = grid.Count;
        var rgb = new byte[rows * w * 3];
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < w; x++)
            {
                var c = grid[y][x]; int o = (y * w + x) * 3;
                rgb[o] = B(c.R); rgb[o + 1] = B(c.G); rgb[o + 2] = B(c.B);
            }
        return new InkGround(rgb, w, rows);
    }

    /// One colour for every pixel, <paramref name="rows"/> rows (tests).
    public static InkGround Flat(Rgb c, int w, int rows = TopBarInk.Down) =>
        FromGrid(Enumerable.Range(0, rows).Select(_ => (IReadOnlyList<Rgb>)Enumerable.Repeat(c, w).ToArray()).ToArray());

    static byte B(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);

    /// The ground under columns [x0, x1) as the bar lays it, every sample x (1 - dim) + the wash x dim: a grid spread evenly over the range
    /// and the band, Across..MaxAcross columns (one per physical column up to MaxAcross) by Down..MaxDown rows (one per
    /// kept row up to MaxDown; a band thinner than Down is repeated). Empty when the range misses the picture.
    public List<Rgb> Under(int x0, int x1, double dim)
    {
        var o = new List<Rgb>();
        x0 = Math.Max(0, x0); x1 = Math.Min(Width, x1);
        if (x1 <= x0) return o;
        double d = Math.Clamp(dim, 0, 1), k = 1 - d, r0 = LevitateTokens.WashR * d, g0 = LevitateTokens.WashG * d, b0 = LevitateTokens.WashB * d;
        int span = x1 - x0;
        int across = Math.Max(TopBarInk.Across, Math.Min(span, TopBarInk.MaxAcross)), down = Math.Max(TopBarInk.Down, Math.Min(_rows, TopBarInk.MaxDown));
        for (int j = 0; j < down; j++)
        {
            int y = Math.Min(_rows - 1, (int)((j + 0.5) * _rows / down));
            for (int i = 0; i < across; i++)
            {
                int x = x0 + Math.Min(span - 1, (int)((i + 0.5) * span / across));
                int p = (y * Width + x) * 3;
                o.Add(new Rgb(_rgb[p] * k + r0, _rgb[p + 1] * k + g0, _rgb[p + 2] * k + b0));
            }
        }
        return o;
    }
}

public static class TopBarInk
{
    /// The other side must be better by this much (contrast ratio units, between figures) before an item changes side.
    public const double Hyst = 0.5;
    /// The contrast the log measures against (no promise: nothing is painted to reach it).
    public const double Need = 4.5;
    /// The least samples per item: across its x-range, and down the item band.
    public const int Across = 8, Down = 3;
    /// The most samples per item (a 450 px title is read at 64 x 8 = 512 points, not 15 000): a decision stays well under
    /// a millisecond per item on the UI thread, and the grid is still far above the contract's 8 x 3.
    public const int MaxAcross = 64, MaxDown = 8;

    /// The contract's inks, full strength (CONTRACT topbar-ink 09fce99): text and icons, and the warn word, per side.
    public static readonly Rgba LightInk = new(0xEE, 0xF6, 0xF7), DarkInk = new(0x0F, 0x1E, 0x21);
    public static readonly Rgba LightWarn = new(0xE3, 0xC4, 0x7E), DarkWarn = new(0x4C, 0x33, 0x00);

    /// The inks an item uses on each side: the ink, and the warn pair for a warn word.
    public static InkSet For(bool warn) => warn
        ? new InkSet(new[] { LightInk, LightWarn }, new[] { DarkInk, DarkWarn })
        : new InkSet(new[] { LightInk }, new[] { DarkInk });

    /// The colour an item draws in on a side: every text and icon role (ink, ink-2, ink-3 alike: no ink-2 on the bare
    /// bar) is the full-strength ink; a warn role is the side's warn ink.
    public static Rgba InkOf(InkSide side, bool warn) =>
        side == InkSide.Light ? (warn ? LightWarn : LightInk) : (warn ? DarkWarn : DarkInk);

    /// An ink (alpha in 0..1) over a ground colour, the way it composites (sRGB, over).
    public static Rgb Over(Rgba ink, Rgb g)
    {
        double a = Math.Clamp(ink.A, 0, 1);
        return new Rgb(ink.R * a + g.R * (1 - a), ink.G * a + g.G * (1 - a), ink.B * a + g.B * (1 - a));
    }

    static double L(Rgb c) => GlassAdapt.Lum(c.R, c.G, c.B);

    /// Per sample, the lowest contrast of any of <paramref name="inks"/> over it (empty with no ground or no ink).
    public static double[] Contrasts(IReadOnlyList<Rgb> ground, IReadOnlyList<Rgba> inks)
    {
        if (ground.Count == 0 || inks.Count == 0) return Array.Empty<double>();
        var c = new double[ground.Count];
        for (int i = 0; i < ground.Count; i++)
        {
            var g = ground[i]; double lg = L(g), worst = double.MaxValue;
            foreach (var ink in inks) worst = Math.Min(worst, GlassAdapt.Contrast(L(Over(ink, g)), lg));
            c[i] = worst;
        }
        return c;
    }

    /// The item's figure: its worst tenth. Of the per-sample contrasts, the lowest ceil(n / 10) are the worst tenth; the
    /// figure is the highest of them (so one stray sample in ten or more cannot set it). NaN with no ground.
    public static double Figure(IReadOnlyList<Rgb> ground, IReadOnlyList<Rgba> inks)
    {
        var c = Contrasts(ground, inks);
        if (c.Length == 0) return double.NaN;
        Array.Sort(c);
        return c[TenthIndex(c.Length)];
    }

    /// The index, in ascending order, of the last sample inside the worst tenth of <paramref name="n"/>.
    public static int TenthIndex(int n) => Math.Max(0, (int)Math.Ceiling(n / 10.0) - 1);

    /// The side for an item over <paramref name="ground"/>: the higher figure, but a side already worn
    /// (<paramref name="prev"/>) is left only for one better by at least <see cref="Hyst"/>. With no ground the side is
    /// <paramref name="prev"/>, else the light ink; a tie with nothing worn is the light ink. No theme goes in.
    public static InkPick Pick(IReadOnlyList<Rgb> ground, InkSet inks, InkSide? prev)
    {
        double lw = Figure(ground, inks.Light), dw = Figure(ground, inks.Dark);
        if (double.IsNaN(lw) || double.IsNaN(dw)) return new InkPick(prev ?? InkSide.Light, lw, dw);
        InkSide side;
        if (prev is { } p)
        {
            double cur = p == InkSide.Light ? lw : dw, other = p == InkSide.Light ? dw : lw;
            side = other - cur >= Hyst - 1e-9 ? Other(p) : p;
        }
        else side = dw > lw ? InkSide.Dark : InkSide.Light;
        return new InkPick(side, lw, dw);
    }

    public static InkSide Other(InkSide s) => s == InkSide.Light ? InkSide.Dark : InkSide.Light;

    /// The theme's own side, for a bar with NO picture under it only (its plain fill is the theme's): dark theme -> light
    /// words, light theme -> dark words. Never used while a picture is laid.
    public static InkSide ThemeSide(bool dark) => dark ? InkSide.Light : InkSide.Dark;
}

/// <summary>One item to decide: its automation id, its x-range in the picture's physical columns, and whether it uses a
/// warn ink now.</summary>
public sealed record InkItem(string Id, int X0, int X1, bool Warn);

/// <summary>What one InkPlan.Decide did. <c>Decided</c> false: nothing the ink depends on moved, so nothing was read.
/// <c>Changed</c>: some item's side is new, its first decision included, so the bar must re-draw.</summary>
public sealed record InkRound(bool Decided, bool Changed, int Light, int Dark, IReadOnlyList<(string Id, double Worst)> Below);

/// <summary>
/// The bar's per-item sides and when they are decided again: only when the picture, Dim, the layout (each item's id,
/// x-range and warn) or the Brightness check switch changed since the last decision. Nothing here takes the theme, so a
/// theme change with the same ground decides nothing. With the check off every item wears the light ink (each figure is
/// still worked out, for the log). Not thread-safe: the bar's UI thread only.
/// </summary>
public sealed class InkPlan
{
    readonly Dictionary<string, InkSide> _side = new(StringComparer.Ordinal);
    InkGround? _ground;
    double _dim = double.NaN;
    bool? _check;
    string? _layout;

    /// The side an item wore last, or null when it has never been decided (or the picture went).
    public InkSide? SideOf(string id) => _side.TryGetValue(id, out var s) ? s : null;

    /// Every decided side (ids in ordinal order).
    public IEnumerable<KeyValuePair<string, InkSide>> Sides => _side.OrderBy(k => k.Key, StringComparer.Ordinal);

    /// The picture went (a plain fill): every side is forgotten, so the items wear the plain fill's (the theme's) ink.
    /// True when there was anything to forget.
    public bool Forget()
    {
        bool had = _side.Count > 0 || _ground != null;
        _side.Clear(); _ground = null; _dim = double.NaN; _check = null; _layout = null;
        return had;
    }

    /// Decide every item over <paramref name="ground"/> at <paramref name="dim"/>, unless nothing it depends on moved.
    public InkRound Decide(InkGround ground, double dim, bool checkOn, IReadOnlyList<InkItem> items)
    {
        ArgumentNullException.ThrowIfNull(ground); ArgumentNullException.ThrowIfNull(items);
        string layout = Layout(items);
        if (ReferenceEquals(ground, _ground) && dim.Equals(_dim) && _check == checkOn && layout == _layout)
            return new InkRound(false, false, 0, 0, Array.Empty<(string, double)>());
        _ground = ground; _dim = dim; _check = checkOn; _layout = layout;
        bool changed = false; int light = 0, dark = 0;
        var below = new List<(string, double)>();
        foreach (var it in items)
        {
            InkSide? prev = SideOf(it.Id);
            var pick = TopBarInk.Pick(ground.Under(it.X0, it.X1, dim), TopBarInk.For(it.Warn), prev);
            if (!checkOn) pick = pick with { Side = InkSide.Light };
            // Any new side is a change, the FIRST decision too: an item never decided may have been drawn in the plain fill's
            // (the theme's) ink before the picture was laid (TopBarSurface.Ink.cs SideOf), so "undecided = light" is not
            // something the plan can assume (the light theme over night-fjord kept the dark ink: the CEO, t_cc3a28).
            if (prev != pick.Side) { changed = true; _side[it.Id] = pick.Side; }
            if (pick.Side == InkSide.Light) light++; else dark++;
            if (!pick.NoGround && pick.Worst < TopBarInk.Need) below.Add((it.Id, pick.Worst));
        }
        return new InkRound(true, changed, light, dark, below);
    }

    static string Layout(IReadOnlyList<InkItem> items)
    {
        var sb = new StringBuilder();
        foreach (var it in items) sb.Append(it.Id).Append(':').Append(it.X0).Append('-').Append(it.X1).Append(it.Warn ? "w" : "").Append(';');
        return sb.ToString();
    }
}

/// <summary>
/// The log line for the items under <see cref="TopBarInk.Need"/>: said on each change of the set, else at most once a
/// minute while it lasts, and once when it empties. Items are named by their automation ids only (no app, window or
/// menu text: nothing personal in the log).
/// </summary>
public sealed class InkBelowLog
{
    public const long RepeatMs = 60_000;
    string? _key;
    long _at = long.MinValue / 2;

    /// The line to log now, or null. <paramref name="below"/>: (id, the figure of the side it wears).
    public string? Next(IEnumerable<(string Id, double Worst)> below, long nowMs)
    {
        var list = below.OrderBy(b => b.Id, StringComparer.Ordinal).ToList();
        string key = string.Join(",", list.Select(b => b.Id));
        if (list.Count == 0)
        {
            if (string.IsNullOrEmpty(_key)) { _key = ""; return null; }
            _key = ""; _at = nowMs;
            return "ink: every item reads 4.5:1 or more over its ground again";
        }
        if (key == _key && nowMs - _at < RepeatMs) return null;
        _key = key; _at = nowMs;
        return "ink: " + list.Count + " item(s) under 4.5:1 over their ground (no layer is painted to fix it): "
            + string.Join(", ", list.Select(b => b.Id + " " + b.Worst.ToString("0.00", CultureInfo.InvariantCulture) + ":1"));
    }
}
