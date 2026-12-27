using System;
using System.Threading;

namespace Mantle.Core.Features.Unfold;

/// <summary>
/// The one promise of the unfold: no window of it stays over the screen. Every show goes through here, and this
/// takes the windows away when their time is up, on its own timer thread: it needs neither the feature, the host
/// thread, the UI thread nor the sidecar to be alive. (A dead process takes its windows along.)
/// </summary>
/// <remarks>
/// A black window waiting for the unlock has no set time, so it is looked at every 2 s instead: when Windows says the
/// session is not locked and somebody used the keyboard or mouse in two looks running, the feature has missed it.
/// </remarks>
public sealed class UnfoldFuse : IDisposable
{
    readonly object _gate = new();
    readonly TimeProvider _time;
    readonly IUnfoldWindows _windows;
    readonly Func<bool?> _locked;
    readonly Func<long?> _sinceInputMs;
    readonly Action<string> _burned;
    readonly ITimer _timer;
    bool _waiting, _disposed;
    int _looks, _tries;
    long _lookedAt;

    /// <param name="locked">Is the session locked, asked of Windows; null = it did not say (then only input counts).</param>
    /// <param name="sinceInputMs">Milliseconds since the last key or mouse input; null = unknown (then it counts as input).</param>
    /// <param name="burned">Told in words after the windows were taken away. On the timer's thread.</param>
    public UnfoldFuse(TimeProvider time, IUnfoldWindows windows, Func<bool?> locked, Func<long?> sinceInputMs, Action<string> burned)
    {
        _time = time; _windows = windows; _locked = locked; _sinceInputMs = sinceInputMs; _burned = burned;
        _timer = time.CreateTimer(static s => ((UnfoldFuse)s!).Fire(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// The windows must be gone in <paramref name="ms"/>.
    public void By(int ms) { lock (_gate) Set(false, ms); }

    /// The windows are black and wait for the unlock.
    public void WhileDark() { lock (_gate) { _looks = 0; _lookedAt = _time.GetTimestamp(); Set(true, UnfoldTimes.FuseLook); } }

    void Set(bool waiting, int ms)
    {
        if (_disposed) return;
        _waiting = waiting; _tries = 0;
        _timer.Change(TimeSpan.FromMilliseconds(ms), Timeout.InfiniteTimeSpan);
    }

    void Fire()
    {
        lock (_gate)
        {
            if (_disposed || !_windows.Up) return;
            if (_waiting && !Missed()) { _timer.Change(TimeSpan.FromMilliseconds(UnfoldTimes.FuseLook), Timeout.InfiniteTimeSpan); return; }
            _tries++;
            // Looked at once more, and taken away again, for as long as one is still up (a hung UI thread never says so).
            _timer.Change(TimeSpan.FromSeconds(Math.Min(60, _tries)), Timeout.InfiniteTimeSpan);
        }
        try { _windows.Vanish(); } catch (Exception) { /* tried again above */ }
        if (_tries == 1) _burned(_waiting ? "the unlock was missed" : "its time was up");
    }

    bool Missed()
    {
        bool? locked = Ask(_locked);
        long? since = Ask(_sinceInputMs);
        double passed = _time.GetElapsedTime(_lookedAt).TotalMilliseconds;
        _lookedAt = _time.GetTimestamp();
        if (locked == true) { _looks = 0; return false; }
        _looks = since == null || since < passed ? _looks + 1 : 0;
        return _looks >= 2;
    }

    static T? Ask<T>(Func<T?> f) where T : struct { try { return f(); } catch (Exception) { return null; } }

    public void Dispose() { lock (_gate) { _disposed = true; _timer.Dispose(); } }
}
