using System.Threading;

namespace Mantle.Core.Logging;

/// <summary>
/// For a line a timer would write for ever: a fault is said once, and again only when its reason changes or after the
/// thing worked in between. Thread-safe; one per thing that can fail.
/// </summary>
public sealed class SaidOnce
{
    string? _why;

    /// True when this reason is news: say it now.
    public bool News(string why) => !string.Equals(Interlocked.Exchange(ref _why, why), why, System.StringComparison.Ordinal);

    /// It worked: the next fault is news again, whatever its reason.
    public void Worked() => Volatile.Write(ref _why, null);
}
