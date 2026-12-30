using System;

namespace Mantle.Core.Lifecycle;

/// <summary>
/// When Mantle gives back what its closed windows held: once, a moment after its windows stopped coming and going, and not
/// again before <see cref="GapMs"/> have passed. Nothing is planned while nothing opens or closes, so rest costs nothing.
/// Never while a listed game is in front: clearing up stops every thread of Mantle for a moment, and it can wait.
/// The caller owns the one-shot timer: each answer is how long to wait, or null for no wait at all.
/// </summary>
public sealed class TidyPlan
{
    public const int SettleMs = 10_000, GapMs = 60_000;

    long _moved;
    long? _tidied;
    bool _game, _parked;   // parked: owed, and no wait is set because of the game

    /// True between a window's coming or going and the tidying after it.
    public bool Owed { get; private set; }

    /// A window of Mantle's came or went. Answers the wait to set, or null when one is set already (it looks again then).
    public int? Moved(long now)
    {
        _moved = now;
        if (Owed) return null;
        Owed = true;
        if (_game) { _parked = true; return null; }
        return Wait(now);
    }

    /// A listed game came to the front, or none is there any more. Answers the wait to set, or null for none.
    public int? Game(bool front, long now)
    {
        _game = front;
        if (front || !_parked) return null;
        _parked = false;
        _moved = now;                          // not in the moment the game is left: it may be back at once
        return Wait(now);
    }

    /// The wait is over: 0 = tidy now, null = not while the game is in front (<see cref="Game"/> says when), else wait that long again.
    public int? Due(long now)
    {
        if (!Owed) return 0;
        if (_game) { _parked = true; return null; }
        int more = Wait(now);
        if (more > 0) return more;
        Owed = false;
        _tidied = now;
        return 0;
    }

    int Wait(long now) => (int)Math.Max(0, Math.Max(_moved + SettleMs - now, _tidied is { } t ? t + GapMs - now : 0));
}
