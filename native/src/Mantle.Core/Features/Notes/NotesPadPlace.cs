using System;

namespace Mantle.Core.Features.Notes;

/// <summary>A rectangle in DIP (a display's bounds, its work area, or the pad's place).</summary>
public readonly record struct PadRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

/// <summary>
/// Round 3b (NOTE-017): where the notes pad island goes, PURE. The numbers are the Product Designer's native spec
/// apps-r3/native/NOTES-PAD.md (proto/designs b1854f3), "spec over Electron 380x340": Electron master 6f5735bb
/// lib/features/notes.js place() drew a 380 x 340 pad 2 DIP under a 28 DIP bar and 4 DIP inside the display. Here the
/// island is 400 x 360. Its top is the top bar's bottom + 12. Its RIGHT edge lines up with the notes button's right edge,
/// kept 12 from the display's edges. Win+Alt+N puts it under the button too (the caller reads the button). With no top
/// bar (off, or hidden) it sits 12 from the top right of the work area. Only the island is placed here; the window round
/// it (the shadow's room) is the surface's.
/// </summary>
public static class NotesPadPlace
{
    public const int PadW = 400, PadH = 360, Air = 12;
    /// Where a parked window waits (off every screen).
    public const int Parked = -32000;

    /// <summary>The island on <paramref name="display"/> / <paramref name="work"/> (DIP). <paramref name="buttonRight"/> and
    /// <paramref name="barBottom"/> = the notes button's right edge and the top bar's bottom on the screen; both must be
    /// real numbers, else the pad goes to the work area's top right.</summary>
    public static PadRect Place(PadRect display, PadRect work, double? buttonRight, double? barBottom)
    {
        bool bar = buttonRight is double r && double.IsFinite(r) && barBottom is double b && double.IsFinite(b);
        double right = bar ? buttonRight!.Value : work.Right - Air;
        double top = bar ? barBottom!.Value + Air : work.Y + Air;
        int left = Round(right - PadW);
        left = Math.Max(display.X + Air, Math.Min(left, display.Right - Air - PadW));
        return new PadRect(left, Round(top), PadW, PadH);
    }

    /// A half goes up, also below zero (JS Math.round, as the top bar rounds the button's edge).
    static int Round(double v) => (int)Math.Floor(v + 0.5);
}
