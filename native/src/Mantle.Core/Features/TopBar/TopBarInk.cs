using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Mantle.Core.Look;
using Mantle.Core.Look.Levitate;

namespace Mantle.Core.Features.TopBar;

// TopBarInk.cs - per-item ink on native's bare top bar (lane r19-topbar-stats; look-sync CONTRACT DRAFT "v2 Mantle (native):
// per-item ink on the bare top bar", look-sync branch topbar-ink 9905d43, the CEO via the EM t_72eab1). Pure: no WinUI.
//
// The bar has no islands, and nothing is painted behind an item (no film, separation, tint, scrim or shadow: CONTRACT
// "The ground has no raise"), so readability comes from the ink. Each item (a menu title, a stat, a tool) reads the
// ground under its own x-range, the picture x (1 - Dim) as the bar lays it (from the same decoded picture, never a
// screen capture). It takes the LIGHT ink (the dark theme's ink / ink-2) or the DARK ink (the light theme's), whichever
// gives the higher WORST contrast over those samples for every ink the item uses (a warn word adds the warn pair). It
// changes side only when the other ink's worst contrast is better by at least Hyst (0.5:1), so a ground near the middle
// cannot make it flicker. No contrast promise: the log names the items under Need (4.5:1), rate-limited (InkBelowLog).
// Electron's idea (ui/topbar/under.js "THE INK", topbar.js underPlan): the pick and the hysteresis, not its scrim pull.

/// <summary>Which ink an item wears: Light = the dark theme's inks (light words), Dark = the light theme's (dark words).</summary>
public enum InkSide { Light, Dark }

/// <summary>The inks an item uses, on each side (the same roles: ink, ink-2, and warn for a warn word).</summary>
public sealed record InkSet(IReadOnlyList<Rgba> Light, IReadOnlyList<Rgba> Dark);

/// <summary>One item's pick: its side and the worst contrast each side gives over its ground (NaN with no ground).</summary>
public sealed record InkPick(InkSide Side, double LightWorst, double DarkWorst)
{
    /// The worst contrast of the side it wears.
    public double Worst => Side == InkSide.Light ? LightWorst : DarkWorst;
    /// No ground was read under the item (off the picture, or no picture): the side is the last one or the theme's.
    public bool NoGround => double.IsNaN(LightWorst) || double.IsNaN(DarkWorst);
}

/// <summary>
/// The ground's extremes under the bar's text rows, one pair per physical column of the picture: the darkest and the
/// brightest pixel (by luminance) in rows [y0, y1). Made once per decoded picture (a few KB), so a pick at rest reads no
/// pixel. The worst contrast of a light ink is over the brightest ground and of a dark ink over the darkest, so the two
/// extremes stand for the column; Dim is applied at the pick (the picture is the same at every Dim).
/// </summary>
public sealed class InkGround
{
    readonly Rgb[] _lo, _hi;

    /// Physical columns.
    public int Width => _lo.Length;

    InkGround(Rgb[] lo, Rgb[] hi) { _lo = lo; _hi = hi; }

    /// From a decoded picture: BGRA8, opaque (a still), <paramref name="w"/> x <paramref name="h"/>, rows [y0, y1) clamped.
    public static InkGround FromBgra(byte[] px, int w, int h, int y0, int y1)
    {
        ArgumentNullException.ThrowIfNull(px);
        if (w <= 0 || h <= 0 || px.Length < w * h * 4) throw new ArgumentException($"{px.Length} bytes is not a {w}x{h} BGRA picture", nameof(px));
        y0 = Math.Clamp(y0, 0, h - 1); y1 = Math.Clamp(y1, y0 + 1, h);
        var lo = new Rgb[w]; var hi = new Rgb[w];
        var lmin = new double[w]; var lmax = new double[w];
        Array.Fill(lmin, double.MaxValue); Array.Fill(lmax, double.MinValue);
        for (int y = y0; y < y1; y++)
        {
            int row = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                int i = row + x * 4;
                int b = px[i], g = px[i + 1], r = px[i + 2];
                double l = NativeGuard.Lum(r, g, b);
                if (l < lmin[x]) { lmin[x] = l; lo[x] = new Rgb(r, g, b); }
                if (l > lmax[x]) { lmax[x] = l; hi[x] = new Rgb(r, g, b); }
            }
        }
        return new InkGround(lo, hi);
    }

    /// From columns given straight (tests: a fake ground).
    public static InkGround FromColumns(IReadOnlyList<Rgb> lo, IReadOnlyList<Rgb> hi)
    {
        if (lo.Count != hi.Count || lo.Count == 0) throw new ArgumentException("lo and hi must be the same, non-zero length");
        return new InkGround(lo.ToArray(), hi.ToArray());
    }

    /// One colour for every column (tests).
    public static InkGround Flat(Rgb c, int w) => FromColumns(Enumerable.Repeat(c, w).ToArray(), Enumerable.Repeat(c, w).ToArray());

    /// The ground under columns [x0, x1) as the bar lays it, each extreme x (1 - dim); empty when the range misses the
    /// picture.
    public List<Rgb> Under(int x0, int x1, double dim)
    {
        var o = new List<Rgb>();
        x0 = Math.Max(0, x0); x1 = Math.Min(Width, x1);
        double k = 1 - Math.Clamp(dim, 0, 1);
        for (int x = x0; x < x1; x++) { o.Add(_lo[x].Times(k)); o.Add(_hi[x].Times(k)); }
        return o;
    }
}

public static class TopBarInk
{
    /// The other side must be better by this much (contrast ratio units) before an item changes side.
    public const double Hyst = 0.5;
    /// The contrast the log measures against (no promise: nothing is painted to reach it).
    public const double Need = 4.5;

    /// An ink (alpha in 0..1) over a ground colour, the way it composites (sRGB, over).
    public static Rgb Over(Rgba ink, Rgb g)
    {
        double a = Math.Clamp(ink.A, 0, 1);
        return new Rgb(ink.R * a + g.R * (1 - a), ink.G * a + g.G * (1 - a), ink.B * a + g.B * (1 - a));
    }

    static double L(Rgb c) => GlassAdapt.Lum(c.R, c.G, c.B);

    /// The worst contrast of any of <paramref name="inks"/> over any of <paramref name="ground"/>; NaN with no ground.
    public static double Worst(IReadOnlyList<Rgb> ground, IReadOnlyList<Rgba> inks)
    {
        if (ground.Count == 0 || inks.Count == 0) return double.NaN;
        double worst = double.MaxValue;
        foreach (var g in ground)
        {
            double lg = L(g);
            foreach (var ink in inks)
            {
                double c = GlassAdapt.Contrast(L(Over(ink, g)), lg);
                if (c < worst) worst = c;
            }
        }
        return worst;
    }

    /// The side for an item over <paramref name="ground"/>: the higher worst contrast, but a side already worn
    /// (<paramref name="prev"/>) is left only for one better by at least <see cref="Hyst"/>. With no ground, or a tie with
    /// nothing worn, the side is <paramref name="prev"/> or else <paramref name="fallback"/> (the theme's own ink).
    public static InkPick Pick(IReadOnlyList<Rgb> ground, InkSet inks, InkSide? prev, InkSide fallback)
    {
        double lw = Worst(ground, inks.Light), dw = Worst(ground, inks.Dark);
        if (double.IsNaN(lw) || double.IsNaN(dw)) return new InkPick(prev ?? fallback, lw, dw);
        InkSide side;
        if (prev is { } p)
        {
            double cur = p == InkSide.Light ? lw : dw, other = p == InkSide.Light ? dw : lw;
            side = other - cur >= Hyst - 1e-9 ? Other(p) : p;
        }
        else side = lw > dw ? InkSide.Light : dw > lw ? InkSide.Dark : fallback;
        return new InkPick(side, lw, dw);
    }

    public static InkSide Other(InkSide s) => s == InkSide.Light ? InkSide.Dark : InkSide.Light;

    /// The theme's own side: dark theme -> light words, light theme -> dark words.
    public static InkSide ThemeSide(bool dark) => dark ? InkSide.Light : InkSide.Dark;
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

    /// The line to log now, or null. <paramref name="below"/>: (id, the worst contrast of the side it wears).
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
