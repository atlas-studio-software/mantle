namespace Mantle.Core.Features.BarShell;

/// <summary>Why a wait for the pointer's next move ended.</summary>
public enum ParkEnd
{
    /// The pointer moved: look now, and poll again.
    Moved,
    /// The safety look is due (nothing was heard).
    Safety,
    /// Something else asked for a look: a rest began or ended, a reveal, the end.
    Called,
    /// Windows sends so much else on the same hook that the plain poll is cheaper.
    Busy,
    /// Windows refused the hook.
    Refused,
}

/// <summary>
/// When the hidden bar's hover poll may stop polling (BAR-027). While the pointer moves it is read every
/// <see cref="BarIntent.PollHiddenMs"/>. Once it has been still for <see cref="StillMs"/>, away from the edge, the poll
/// waits for Windows' own "the pointer moved" event instead, with a look every <see cref="SafetyMs"/> behind it. So a PC
/// nobody touches costs 2 looks a second and not 12, and the first move is looked at at once and not up to 80 ms later.
/// The event is never trusted blindly: a move the safety look finds that no event told about puts the poll back for
/// <see cref="DistrustMs"/>; a flood of other events puts it back for <see cref="BusyMs"/>; a refused hook, for good.
/// One thread, the caller's clock.
/// </summary>
public sealed class HoverRest
{
    public const int StillMs = 1000, SafetyMs = 500, DistrustMs = 60_000, BusyMs = 10_000;
    /// Other events in one wait of <see cref="SafetyMs"/> from which the poll (6 looks in that time) is the cheaper way.
    public const int BusyEvents = 20;

    bool _any, _afterSafety, _saidPark, _saidMiss;
    int _x, _y;
    long _stillSince, _notBefore;

    /// <summary>May the poll wait for a move now? Never while the bar is up, in the band, or resting for a game (the caller
    /// asks only then).</summary>
    public bool MayPark(long now) => _any && now >= _notBefore && now - _stillSince >= StillMs;

    /// <summary>One look at the pointer. <paramref name="busy"/>: the bar is up, or the pointer is in the reveal band (what
    /// the band may do changes without a move, so it is polled). Returns a line for the log, or null.</summary>
    public string? Look(int x, int y, bool busy, long now)
    {
        bool moved = !_any || x != _x || y != _y;
        bool missed = moved && _afterSafety;
        _any = true; _afterSafety = false; _x = x; _y = y;
        if (moved || busy) _stillSince = now;
        if (!missed) return null;
        _notBefore = now + DistrustMs;
        if (_saidMiss) return null;
        _saidMiss = true;
        return $"hover poll: the pointer moved and Windows did not say so; back to polling for {DistrustMs / 1000} s (said once)";
    }

    /// <summary>A wait ended. Returns a line for the log, or null.</summary>
    public string? Woke(ParkEnd end, long now)
    {
        _afterSafety = end == ParkEnd.Safety;
        switch (end) {
            case ParkEnd.Moved: _stillSince = now; break;
            case ParkEnd.Busy: _notBefore = now + BusyMs; break;
            case ParkEnd.Refused:
                _notBefore = long.MaxValue;
                return $"hover poll: Windows refused the pointer's move event; it polls every {BarIntent.PollHiddenMs} ms all the time";
        }
        if (_saidPark || end == ParkEnd.Busy) return null;
        _saidPark = true;
        return $"hover poll: a still pointer is waited for, not polled (a look every {SafetyMs} ms behind it)";
    }
}
