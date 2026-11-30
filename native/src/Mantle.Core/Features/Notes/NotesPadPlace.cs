using System;

namespace Mantle.Core.Features.Notes;

/// <summary>A rectangle in DIP (the primary display's bounds, or the pad window's place).</summary>
public readonly record struct PadRect(int X, int Y, int Width, int Height);

/// <summary>
/// Round 3b (NOTE-017, Core half): where the notes pad's window goes, PURE, ported for FUNCTION from Electron master
/// 6f5735bb lib/features/notes.js place() and its sizes (BAR_H, GAP, PAD_W/PAD_H, SIDE/BOTTOM, WIN_W/WIN_H). It goes on the
/// primary display only. The pad's RIGHT edge is at the notes icon's x, else 8 DIP in from the display's right edge.
/// The pad stays 4 DIP inside the display's edges. The window's top is the display's top + the bar (28) + 2. The window
/// is the pad plus 16 DIP on each side and 24 below for its shadow. How it looks is the screen's (the PD spec).
/// </summary>
public static class NotesPadPlace
{
    public const int BarH = 28, Gap = 2;
    public const int PadW = 380, PadH = 340;
    public const int Side = 16, Bottom = 24;
    public const int WinW = PadW + 2 * Side, WinH = PadH + Bottom;
    /// Where a closed pad's window waits (notes.js park()).
    public const int Parked = -32000;

    /// <summary>The window's place on <paramref name="primary"/> (DIP). <paramref name="iconX"/> = the notes icon's x (the
    /// pad's right edge), or null / not a number for the chord.</summary>
    public static PadRect Place(PadRect primary, double? iconX)
    {
        var right = iconX is double x && double.IsFinite(x) ? x : primary.X + primary.Width - 8;
        var left = (int)Math.Floor(right - PadW - Side + 0.5);   // JS Math.round: a half goes up, also below zero
        left = Math.Max(primary.X + 4 - Side, Math.Min(left, primary.X + primary.Width - 4 - Side - PadW));
        return new PadRect(left, primary.Y + BarH + Gap, WinW, WinH);
    }

    /// The parked place (off every screen).
    public static PadRect Park => new(Parked, Parked, WinW, WinH);
}
