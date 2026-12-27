namespace Mantle.Core.Features;

/// <summary>One chord at a time (lane n-snap): a feature whose surface answers only SOME of its chords gives just those
/// back to Windows while the surface cannot be made, and keeps the rest. Window snapping needs it: Win+Z draws a
/// panel, the Win+arrows do not. A chord it never names here is taken as the [Feature] line says. The health of the
/// feature does not change. A new interface, because IFeatureContext is frozen; every context the host makes has it.</summary>
public interface IFeatureChordHold
{
    /// <param name="chord">One of the feature's own Chords.</param>
    /// <param name="take">false = Windows answers it from now on.</param>
    /// <param name="why">Said in the log, and to whoever still delivers the chord.</param>
    void HoldChord(string chord, bool take, string? why);
}
