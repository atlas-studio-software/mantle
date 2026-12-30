using System;

namespace Mantle.Core.Lifecycle;

/// <summary>
/// When Mantle gives back what its closed windows held: once, a moment after its windows stopped coming and going, and not
/// again before <see cref="GapMs"/> have passed. Nothing is planned while nothing opens or closes, so rest costs nothing.
/// The caller owns the one-shot timer: each answer is how long to wait, or null for no wait at all.
/// </summary>
public sealed class TidyPlan
{
    public const int SettleMs = 10_000, GapMs = 60_000;

    long _moved;
    long? _tidied;

    /// True between a window's coming or going and the tidying after it.
    public bool Owed { get; private set; }

    /// A window of Mantle's came or went. Answers the wait to set, or null when one is set already (it looks again then).
    public int? Moved(long now)
    {
        _moved = now;
        if (Owed) return null;
        Owed = true;
        return Wait(now);
    }

    /// The wait is over: 0 = tidy now, else wait that long again.
    public int Due(long now)
    {
        if (!Owed) return 0;
        int more = Wait(now);
        if (more > 0) return more;
        Owed = false;
        _tidied = now;
        return 0;
    }

    int Wait(long now) => (int)Math.Max(0, Math.Max(_moved + SettleMs - now, _tidied is { } t ? t + GapMs - now : 0));
}
