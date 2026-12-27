namespace Mantle.Core.Look;

/// <summary>
/// The numbers of the hinge opening the launcher and Task View share (ui/shared/unfold-live.js, size "pop"): the pane is its
/// left half, opens round a centre hinge, lands at 85 % and the dim on the moving half goes over the rest. Drawn by
/// Mantle.App Shell/Levitate/HingeMotion.cs.
/// </summary>
public static class Hinge
{
    public const double PopMs = 340, ReducedMs = 120, Land = 0.85, GoneFrom = 0.875;
    /// A close that got no frame is answered this long after its full length.
    public const double AnswerMs = PopMs + 150;
    public static readonly Levitate.Bezier In = new(.4, 0, .1, 1), Out = new(.9, 0, .6, 1);

    /// What is cut off the right of a pane this wide while it is shut (<paramref name="over"/>: what it draws past its edge, a shadow).
    public static double Shut(double paneW, double over) => paneW / 2 + over;
}

/// <summary>Which movement is running: a newer one ends the older one's right to answer, and each answers once.</summary>
public sealed class HingeTurn
{
    long _n;
    public bool Closing { get; private set; }

    public long Start(bool closing) { Closing = closing; return ++_n; }
    public void Cancel() { _n++; Closing = false; }

    /// True once, for the movement that is still the newest.
    public bool Finish(long turn)
    {
        if (turn != _n) return false;
        Cancel();
        return true;
    }
}
