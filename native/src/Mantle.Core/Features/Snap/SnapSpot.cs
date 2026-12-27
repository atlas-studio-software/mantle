using System;

namespace Mantle.Core.Features.Snap;

/// <summary>
/// Where the snap panel's real window goes, worked out from the DIP box Core chose for one face. Core's box holds a
/// margin round the panel (16; 10 for Snap Assist) which is too little for the floating shadow, so the real window is
/// bigger by the rest. <see cref="ParkX"/>/<see cref="ParkY"/> is where it waits, already at its size, before it is shown:
/// off every display but nearest to its own, so Windows gives it that display's scale before the first frame.
/// </summary>
/// <param name="Window">The real window on its display, screen pixels.</param>
/// <param name="MonW">The display's size, DIP.</param>
/// <param name="X">The panel's corner on its display, DIP.</param>
/// <param name="Side">The panel's corner inside the window, DIP.</param>
public sealed record SnapSpot(SnapBox Window, int ParkX, int ParkY, double Scale, double MonW, double MonH, double X, double Y, double W, double H, double Side, double Top)
{
    /// Room the floating shadow needs round the panel, DIP (LevitateShadow.FloatHi: 44 at the sides, 26 above, 88 below).
    public const int RoomSide = 44, RoomTop = 26, RoomBelow = 88;
    /// How far off its display a waiting window is parked, pixels.
    public const int ParkGap = 50;
    /// The margin inside Core's box: the picker and the notice, and Snap Assist.
    public const int Margin = 16, AssistMargin = 10;

    /// Null = there is no display to put it on.
    public static SnapSpot? For(SnapDesk desk, SnapBox dip, int margin)
    {
        if (desk.OfDips(dip) is not { } d) return null;
        double s = d.Scale >= 1 ? d.Scale : 1;
        var px = desk.ToPixels(dip);
        int By(double v) => SnapFaces.JsRound(v * s);
        var win = new SnapBox(px.Left - By(RoomSide - margin), px.Top - By(RoomTop - margin), px.Right + By(RoomSide - margin), px.Bottom + By(RoomBelow - margin));
        var (x, y) = desk.Park(d, win.Width, win.Height);
        return new(win, x, y, s, d.Bounds.Width / s, d.Bounds.Height / s, dip.Left - d.Bounds.Left + margin, dip.Top - d.Bounds.Top + margin,
            dip.Width - 2 * margin, dip.Height - 2 * margin, RoomSide, RoomTop);
    }
}
