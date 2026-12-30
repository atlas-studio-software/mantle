using System.Collections.Generic;

namespace Mantle.Core.Look;

/// <summary>The dim on the half that swings open (the launcher, Task View): how much black lies over it from the hinge (0) to the
/// free edge (1). Nothing at the hinge, so the two halves meet without a line (ui/shared/unfold-live.css, .ul-shade).</summary>
public static class FoldShade
{
    public static readonly IReadOnlyList<(double At, double Black)> Stops =
    [
        (0, 0), (.07, .08), (.20, .12), (.34, .15), (.48, .18), (.62, .20), (.76, .32), (.89, .57), (1, .60),
    ];
}
