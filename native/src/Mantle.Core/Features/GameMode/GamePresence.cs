namespace Mantle.Core.Features.GameMode;

/// <summary>
/// Which listed game is IN FRONT, with the flicker guard: a switch away shorter than <see cref="AwayMs"/> changes
/// nothing. Pure: the caller gives the time. Coming to a game counts at once; a game whose process is gone is over at once.
/// </summary>
public sealed class GamePresence
{
    public const long AwayMs = 1500;
    long? _away;

    /// <summary>The game that counts as in front, or null.</summary>
    public GameEntry? Active { get; private set; }

    /// <summary>One look. <paramref name="front"/>: the listed game in front now. <paramref name="stillOpen"/>: the active
    /// game still runs. Returns in how many ms to look again, or null when nothing is waiting.</summary>
    public long? Next(GameEntry? front, bool stillOpen, long now)
    {
        if (Active is null || (front is not null && GameList.Same(front.Exe, Active.Exe))) { Active = front ?? Active; _away = null; return null; }
        _away ??= now;
        long left = AwayMs - (now - _away.Value);
        if (stillOpen && left > 0) return left;
        Active = front; _away = null;
        return null;
    }

    public void Clear() { Active = null; _away = null; }
}
