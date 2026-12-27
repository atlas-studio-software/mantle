using System;
using Mantle.Core.Features.Corners;

namespace Mantle.Core.Features.BarShell;

/// <summary>A rectangle in physical px, right and bottom exclusive.</summary>
public readonly record struct BarBox(int Left, int Top, int Right, int Bottom)
{
    public bool Has(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
}

/// <summary>What the reveal rules need of the bar's place: its monitor, its resting pill (or band of islands), the first row
/// of the reveal band and the display's scale. Physical px.</summary>
public readonly record struct BarPlace(BarBox Monitor, BarBox Pill, int BandTop, double Scale);

/// <summary>
/// lib/bar-intent.js, physical px: where the cursor may be and still mean "I am using the bar".
/// "in" = the reveal band, the column under the pill down to the screen edge, or the pill's resting rect grown 8 DIP up and
/// sideways (BAR-095, BAR-098); "overshoot" = grown 28 DIP up and 12 DIP sideways, kept only for a pass (BAR-096); anything
/// else is "out" (BAR-097).
/// </summary>
public static class BarIntent
{
    public const double KeepAbove = 8, KeepSide = 8, OverAbove = 28, OverSide = 12;
    public const int PollHiddenMs = 80, PollShownMs = 60, HideGraceMs = 180, OvershootMs = 500;
    /// <summary>The beat while a game runs and the bar is down: the edge still answers, for a third of the looks (BAR-094).</summary>
    public const int PollRestMs = 250;

    /// <summary>In the reveal band. An active hot corner keeps its own square: pushing into it runs the corner and does not
    /// also reveal the bar (BAR-028).</summary>
    public static bool InBand(in BarPlace g, int x, int y, CornerClaims? corners = null)
    {
        var m = g.Monitor;
        if (x < m.Left || x >= m.Right || y < g.BandTop || y >= m.Bottom) return false;
        if (corners is not { Active: true }) return true;
        double s = g.Scale;
        return corners.Claims(new DipPoint(x / s, y / s), new DipRect(m.Left / s, m.Top / s, (m.Right - m.Left) / s, (m.Bottom - m.Top) / s)) == null;
    }

    public static string Zone(in BarPlace g, int x, int y, CornerClaims? corners = null)
    {
        if (InBand(g, x, y, corners)) return "in";
        var p = g.Pill;
        if (new BarBox(p.Left, p.Top, p.Right, g.Monitor.Bottom).Has(x, y)) return "in";
        if (Grown(g, KeepAbove, KeepSide).Has(x, y)) return "in";
        return Grown(g, OverAbove, OverSide).Has(x, y) ? "overshoot" : "out";
    }

    static BarBox Grown(in BarPlace g, double above, double side) => new(
        (int)Math.Round(g.Pill.Left - side * g.Scale), (int)Math.Round(g.Pill.Top - above * g.Scale),
        (int)Math.Round(g.Pill.Right + side * g.Scale), g.Monitor.Bottom);

    /// <summary>shownStep: hide after the grace once "out", or after 500 ms away from the rest band. leftAt/outAt are -1 while
    /// unset. Returns the reason to hide, or null to stay up.</summary>
    public static string? ShownStep(string zone, long now, ref long leftAt, ref long outAt)
    {
        if (zone == "in") { leftAt = outAt = -1; return null; }
        if (leftAt < 0) leftAt = now;
        if (zone == "out") { if (outAt < 0) outAt = now; } else outAt = -1;
        if (outAt >= 0 && now - outAt >= HideGraceMs) return $"the cursor has been away from the bar for {HideGraceMs} ms";
        if (now - leftAt >= Math.Max(HideGraceMs, OvershootMs)) return $"the cursor rested in the overshoot band for {OvershootMs} ms";
        return null;
    }

    /// <summary>BAR-103: the keep zone in plain words for the log.</summary>
    public static string Describe(in BarPlace g) =>
        $"kept while the cursor is below y {(int)Math.Round(g.Pill.Top - KeepAbove * g.Scale)}, for {OvershootMs} ms below y {(int)Math.Round(g.Pill.Top - OverAbove * g.Scale)}; revealed from y {g.BandTop}";
}
