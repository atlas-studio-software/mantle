namespace Mantle.Core.Features.Settings.Kit;

/// <summary>A thin bar under a <see cref="StatusRow"/>'s words: how much of something is used, 0 to 1 (a drive, a kind of
/// file on it). <paramref name="Warn"/> = drawn in the warning colour.</summary>
public sealed record UsedBar(double Share, bool Warn = false) : RowData
{
    /// A share of nothing, or of an unknown whole, is an empty bar.
    public static UsedBar Of(double? part, double? whole, bool warn = false)
        => new(part is { } p && whole is > 0 and { } w ? System.Math.Clamp(p / w, 0, 1) : 0, warn);
}
