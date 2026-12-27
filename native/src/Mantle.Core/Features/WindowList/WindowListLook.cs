using System;

namespace Mantle.Core.Features.WindowList;

/// <summary>
/// The window list's layout in the islands look (apps-r3/mantle-bar panels/jumplist.css .jw), in DIPs: 284 wide with 8
/// around it, a 40 head, the reason it is a list, one 36 row per window with a 32 X beside it. The pop-up is as high as
/// that, up to the levitated pop-ups' cap; past it only the rows scroll.
/// </summary>
public static class WindowListLook
{
    public const double Width = 284, Pad = 8, HeadH = 40, RowH = 36, RowPadX = 12, XBox = 32, Gap = 2, Radius = 8;
    /// The accent bar of the window in front.
    public const double BarW = 3, BarH = 16, BarLeft = 4;

    /// <paramref name="noteH"/>: the reason's height with its margins. <paramref name="cap"/>: 0 or less = no cap known.
    public static double Height(int windows, double noteH, double cap)
    {
        double h = 2 * Pad + HeadH + Math.Max(0, Math.Ceiling(noteH)) + Math.Max(0, windows) * RowH;
        return cap > 0 ? Math.Min(h, cap) : h;
    }
}
