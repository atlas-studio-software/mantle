using System;
using System.Collections.Generic;

namespace Mantle.Core.Features.Snap;

/// <summary>One display as the snap panel needs it: bounds and work area in screen pixels, and its scale (1.25 = 125 %).</summary>
public readonly record struct SnapDisplay(SnapBox Bounds, SnapBox Work, double Scale);

/// <summary>
/// PIXELS AND DIPS for the snap panel, over the displays of one moment (screen.screenToDipRect, screen.getDisplayMatching).
/// A display's DIP space starts at its own pixel origin and is divided by its own scale from there. Scales are never under
/// 1, so a display's DIP area lies inside its pixel area: two displays never share a DIP point and the way back is exact.
/// </summary>
public sealed class SnapDesk
{
    readonly IReadOnlyList<SnapDisplay> _all;
    public SnapDesk(IReadOnlyList<SnapDisplay> all) => _all = all;

    static double S(SnapDisplay d) => d.Scale >= 1 ? d.Scale : 1;
    static SnapBox DipOf(SnapDisplay d, SnapBox px) => Map(px, d.Bounds, 1 / S(d));

    static SnapBox Map(SnapBox r, SnapBox origin, double by) => SnapBox.Xywh(
        origin.Left + SnapFaces.JsRound((r.Left - origin.Left) * by), origin.Top + SnapFaces.JsRound((r.Top - origin.Top) * by),
        SnapFaces.JsRound(r.Width * by), SnapFaces.JsRound(r.Height * by));

    static long Shared(SnapBox a, SnapBox b) =>
        Math.Max(0L, Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left)) * Math.Max(0L, Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top));

    static double Away(SnapBox a, SnapBox b)
    {
        double dx = (a.Left + a.Right - b.Left - b.Right) / 2.0, dy = (a.Top + a.Bottom - b.Top - b.Bottom) / 2.0;
        return dx * dx + dy * dy;
    }

    /// The display sharing most of the box, else the nearest; null only when there is no display at all.
    SnapDisplay? Best(SnapBox r, Func<SnapDisplay, SnapBox> area)
    {
        SnapDisplay? best = null;
        long most = -1;
        double near = double.MaxValue;
        foreach (var d in _all)
        {
            long s = Shared(r, area(d));
            double a = Away(r, area(d));
            if (s > most || (s == most && a < near)) { best = d; most = s; near = a; }
        }
        return best;
    }

    public SnapDisplay? OfPixels(SnapBox px) => Best(px, d => d.Bounds);
    public SnapDisplay? OfDips(SnapBox dip) => Best(dip, d => DipOf(d, d.Bounds));

    public SnapBox ToDip(SnapBox px) => OfPixels(px) is { } d ? DipOf(d, px) : px;
    public SnapBox ToPixels(SnapBox dip) => OfDips(dip) is { } d ? Map(dip, d.Bounds, S(d)) : dip;

    /// The DIP work area of the display a DIP box is on.
    public SnapBox? WorkOf(SnapBox dip) => OfDips(dip) is { } d ? DipOf(d, d.Work) : null;
    public double ScaleOf(SnapBox dip) => OfDips(dip) is { } d ? S(d) : 1;

    static double Gap(SnapBox a, SnapBox b)
    {
        double dx = Math.Max(0, Math.Max(a.Left - b.Right, b.Left - a.Right)), dy = Math.Max(0, Math.Max(a.Top - b.Bottom, b.Top - a.Bottom));
        return dx * dx + dy * dy;
    }

    /// A place for a window of this size (pixels) that is on no display and nearest to <paramref name="to"/>: beside it, over
    /// it or under it. With other displays on every side there is none, and it waits past the corner of them all.
    public (int X, int Y) Park(SnapDisplay to, int w, int h)
    {
        var b = to.Bounds;
        const int gap = SnapSpot.ParkGap;
        int midX = b.Left + (b.Width - w) / 2, midY = b.Top + (b.Height - h) / 2;   // at a corner the display next door would be just as near
        foreach (var (x, y) in new[] { (b.Left - w - gap, midY), (b.Right + gap, midY), (midX, b.Top - h - gap), (midX, b.Bottom + gap) })
        {
            var at = SnapBox.Xywh(x, y, w, h);
            double mine = Gap(at, b);
            bool good = true;
            foreach (var d in _all)
                if (Shared(at, d.Bounds) > 0 || (d.Bounds != b && Gap(at, d.Bounds) <= mine)) { good = false; break; }
            if (good) return (x, y);
        }
        int left = b.Left, top = b.Top;
        foreach (var d in _all) { left = Math.Min(left, d.Bounds.Left); top = Math.Min(top, d.Bounds.Top); }
        return (left - w - gap, top - h - gap);
    }
}
