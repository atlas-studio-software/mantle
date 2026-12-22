using System;
using System.Collections.Generic;
using System.Globalization;

namespace Mantle.Core.Features.Screenshot;

/// <summary>A rectangle in the pixels of the whole desktop (physical, can be negative left of or above the primary).</summary>
public readonly record struct PxRect(int X, int Y, int W, int H)
{
    public int Right => X + W;
    public int Bottom => Y + H;
    public bool Holds(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;   // right and bottom edges are the neighbour's
}

/// <summary>A rectangle in one overlay page's own units (DIP): its origin is the monitor's top left corner.</summary>
public readonly record struct ViewRect(double X, double Y, double W, double H);

public readonly record struct ViewPoint(double X, double Y);
public readonly record struct ViewSize(double W, double H);

/// <summary>A window that can be picked (physical, topmost first in a list). Kind "desktop" = the empty desktop.</summary>
public sealed record PickWindow(long Hwnd, string Kind, PxRect Rect);

/// <summary>
/// The arithmetic of picking a region of the screen: ui/screenshot/geometry.js, one for one. Nothing here is about
/// screenshots, so the screen recorder can use it too. A page covers ONE monitor, so it has one scale: the monitor's
/// physical size over the page's own size, never a DPI number (SHOT-058).
/// </summary>
public static class RegionGeometry
{
    /// A selection smaller than this on either side (physical px) is a click, not a drag (SHOT-026).
    public const int MinSide = 2;

    /// JavaScript's Math.round: halves go up, also below zero (C#'s default rounds halves to even).
    static int Round(double v) => (int)Math.Floor(v + 0.5);

    public static ViewRect Norm(ViewPoint a, ViewPoint b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));

    public static PxRect? Intersect(PxRect a, PxRect b)
    {
        int l = Math.Max(a.X, b.X), t = Math.Max(a.Y, b.Y), r = Math.Min(a.Right, b.Right), m = Math.Min(a.Bottom, b.Bottom);
        return r > l && m > t ? new PxRect(l, t, r - l, m - t) : null;
    }

    /// EDGES are converted, not origin + size, so two selections that share an edge on screen share it in the file; the
    /// result is clamped to the monitor (SHOT-059).
    public static PxRect ToPhysical(ViewRect r, PxRect mon, ViewSize view)
    {
        double sx = mon.W / view.W, sy = mon.H / view.H;
        int x0 = Math.Clamp(mon.X + Round(r.X * sx), mon.X, mon.Right), x1 = Math.Clamp(mon.X + Round((r.X + r.W) * sx), mon.X, mon.Right);
        int y0 = Math.Clamp(mon.Y + Round(r.Y * sy), mon.Y, mon.Bottom), y1 = Math.Clamp(mon.Y + Round((r.Y + r.H) * sy), mon.Y, mon.Bottom);
        return new PxRect(x0, y0, x1 - x0, y1 - y0);
    }

    /// The inverse, for drawing: may hang off the page.
    public static ViewRect ToView(PxRect r, PxRect mon, ViewSize view)
    {
        double sx = mon.W / view.W, sy = mon.H / view.H;
        return new ViewRect((r.X - mon.X) / sx, (r.Y - mon.Y) / sy, r.W / sx, r.H / sy);
    }

    /// The physical pixel the pointer is ON (floor, SHOT-061).
    public static (int X, int Y) ToPixel(ViewPoint p, PxRect mon, ViewSize view) =>
        (mon.X + (int)Math.Floor(p.X * mon.W / view.W), mon.Y + (int)Math.Floor(p.Y * mon.H / view.H));

    /// The first window in z-order whose rect holds the point; the desktop, or no window at all, is the whole monitor
    /// (SHOT-027, 028).
    public static PickWindow WindowAt(IReadOnlyList<PickWindow>? windows, int x, int y, PxRect mon)
    {
        foreach (var w in windows ?? Array.Empty<PickWindow>())
            if (w.Rect.Holds(x, y))
                return w.Kind == "desktop" ? new PickWindow(w.Hwnd, "desktop", mon) : w;
        return new PickWindow(0, "desktop", mon);
    }

    /// Pairs each captured monitor with a display by the largest overlap, never by order; a display is used once; -1 = none
    /// (SHOT-063, 323).
    public static int[] MatchDisplays(IReadOnlyList<PxRect> monitors, IReadOnlyList<PxRect> displays)
    {
        var used = new bool[displays.Count];
        var res = new int[monitors.Count];
        for (int m = 0; m < monitors.Count; m++)
        {
            int best = -1; long area = 0;
            for (int d = 0; d < displays.Count; d++)
            {
                if (used[d] || Intersect(monitors[m], displays[d]) is not { } o) continue;
                long a = (long)o.W * o.H;
                if (a > area) { area = a; best = d; }
            }
            if (best >= 0) used[best] = true;
            res[m] = best;
        }
        return res;
    }

    /// Windows' own name for a screenshot, local time, no extension (SHOT-065).
    public static string ScreenshotName(DateTime local) =>
        "Screenshot " + local.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture);

    /// The live size readout, in the physical pixels the file will have (SHOT-019).
    public static string SizeText(int w, int h) =>
        w.ToString(CultureInfo.InvariantCulture) + " \u00D7 " + h.ToString(CultureInfo.InvariantCulture);

    /// Where the readout goes: below the selection's bottom-right corner, above when no room, else inside (SHOT-020).
    public static ViewPoint LabelSpot(ViewRect sel, ViewSize view, double lw, double lh, double gap = 8)
    {
        double x = sel.X + sel.W - lw, y = sel.Y + sel.H + gap;
        if (y + lh > view.H) y = sel.Y - lh - gap;
        if (y < 0) y = Math.Max(0, sel.Y + sel.H - lh - gap);
        return new ViewPoint(Math.Max(4, Math.Min(view.W - lw - 4, x)), y);
    }

    public static bool IsCapture(PxRect r) => r.W >= MinSide && r.H >= MinSide;
}
