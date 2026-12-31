using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Mantle.Core.Lifecycle;

/// <summary>What one connected game controller says now, in XInput's own numbers.</summary>
public readonly record struct PadReading(ushort Buttons, byte LeftTrigger, byte RightTrigger, short LeftX, short LeftY, short RightX, short RightY)
{
    /// XInput's own dead zones: a resting stick or trigger is never quite at zero.
    public const int LeftDead = 7849, RightDead = 8689, TriggerDead = 30;

    public bool Used => Buttons != 0 || LeftTrigger > TriggerDead || RightTrigger > TriggerDead
        || Beyond(LeftX, LeftY, LeftDead) || Beyond(RightX, RightY, RightDead);

    static bool Beyond(int x, int y, int dead) => (long)x * x + (long)y * y > (long)dead * dead;
}

/// <summary>
/// How long ago a game controller was last used; Windows does not count one as input. There is no watcher: each look reads
/// <see cref="Reads"/> times within a second, and what happened between two looks is not known. So the first look that finds a
/// controller counts as use. The reads and waits run on the caller's thread: never the UI's or the host's.
/// </summary>
/// <param name="read">The connected controllers now (none: empty), or null when Windows could not be asked.</param>
public sealed class ControllerUse(Func<IReadOnlyList<PadReading>?> read, TimeProvider time, Func<TimeSpan, Task>? wait = null)
{
    public const int Reads = 10;
    public static readonly TimeSpan Between = TimeSpan.FromMilliseconds(100);

    readonly Func<TimeSpan, Task> _wait = wait ?? (t => Task.Delay(t, time));
    readonly SemaphoreSlim _one = new(1, 1);
    long? _used;   // when a look last saw one used; null: none was connected at the last look

    /// Seconds since a look last saw one used; infinity = none is connected; null = not known.
    public async Task<double?> SinceAsync()
    {
        await _one.WaitAsync().ConfigureAwait(false);
        try
        {
            for (int i = 0; i < Reads; i++)
            {
                if (i > 0) await _wait(Between).ConfigureAwait(false);
                if (read() is not { } pads) return null;
                if (pads.Count == 0) { _used = null; return double.PositiveInfinity; }
                if (_used is null || pads.Any(p => p.Used)) { _used = time.GetTimestamp(); return 0; }
            }
            return time.GetElapsedTime(_used!.Value).TotalSeconds;
        }
        finally { _one.Release(); }
    }
}
