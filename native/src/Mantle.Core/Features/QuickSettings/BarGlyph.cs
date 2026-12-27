using System;
using System.Collections.Generic;

namespace Mantle.Core.Features.QuickSettings;

/// <summary>One path of a bar glyph on the 16 DIP grid: filled, or stroked at <c>Stroke</c>. <c>Ink</c> names a theme
/// key when the part is not in the bar's own icon ink (null).</summary>
public sealed record GlyphPart(string Path, bool Fill, double Stroke = 0, double Opacity = 1, string? Ink = null);

/// <summary>Path strings shared by the bar's status glyphs. Pure.</summary>
public static class BarGlyph
{
    public static string Circle(double cx, double cy, double r)
        => FormattableString.Invariant($"M{N(cx - r)} {N(cy)} a{N(r)} {N(r)} 0 1 0 {N(2 * r)} 0 a{N(r)} {N(r)} 0 1 0 {N(-2 * r)} 0 Z");

    public static string Rect(double x, double y, double w, double h, double r)
    {
        r = Math.Max(0, Math.Min(r, Math.Min(w, h) / 2));
        double iw = w - 2 * r, ih = h - 2 * r;
        return FormattableString.Invariant($"M{N(x + r)} {N(y)} h{N(iw)} a{N(r)} {N(r)} 0 0 1 {N(r)} {N(r)} v{N(ih)} a{N(r)} {N(r)} 0 0 1 {N(-r)} {N(r)} h{N(-iw)} a{N(r)} {N(r)} 0 0 1 {N(-r)} {N(-r)} v{N(-ih)} a{N(r)} {N(r)} 0 0 1 {N(r)} {N(-r)} Z");
    }

    public static string Polygon(IReadOnlyList<(double X, double Y)> p)
    {
        if (p.Count < 3) return "";
        var s = new System.Text.StringBuilder();
        for (int i = 0; i < p.Count; i++) s.Append(FormattableString.Invariant($"{(i == 0 ? "M" : " L")}{N(p[i].X)} {N(p[i].Y)}"));
        return s.Append(" Z").ToString();
    }

    /// The part of polygon <paramref name="p"/> inside a box (Sutherland-Hodgman, one side at a time).
    public static List<(double X, double Y)> Clip(IReadOnlyList<(double X, double Y)> p, double left, double top, double right, double bottom)
    {
        var o = new List<(double X, double Y)>(p);
        o = Half(o, q => q.X - left);
        o = Half(o, q => right - q.X);
        o = Half(o, q => q.Y - top);
        return Half(o, q => bottom - q.Y);
    }

    static List<(double X, double Y)> Half(List<(double X, double Y)> p, Func<(double X, double Y), double> side)
    {
        var o = new List<(double X, double Y)>();
        for (int i = 0; i < p.Count; i++) {
            var a = p[(i + p.Count - 1) % p.Count];
            var b = p[i];
            double da = side(a), db = side(b);
            if ((da >= 0) != (db >= 0)) {
                double t = da / (da - db);
                o.Add((a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t));
            }
            if (db >= 0) o.Add(b);
        }
        return o;
    }

    static double N(double v) => Math.Round(v, 3) + 0.0;
}
