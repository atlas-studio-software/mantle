using System;
using System.Diagnostics;
using System.Threading;
using Microsoft.UI.Dispatching;

namespace Mantle.App;

/// <summary>
/// The UI thread goes first while Mantle starts. At a start, a sign-in most of all, everything wants the processor at once,
/// Mantle's own helpers included, and a bar whose thread waits for its turn stands still (docs/lanes/startup.md has the
/// numbers). Only this one thread, only for the first 15 seconds: then it is an ordinary thread again, for good, so nothing
/// is ever taken from a game. UI thread only.
/// </summary>
internal static class StartTurn
{
    static readonly TimeSpan For = TimeSpan.FromSeconds(15);
    static long s_since;   // 0 = not raised

    public static void Take()
    {
        s_since = Stopwatch.GetTimestamp();
        Thread.CurrentThread.Priority = ThreadPriority.Highest;
    }

    /// The end of it, set as soon as this thread has a dispatcher.
    public static void GiveBackLater(DispatcherQueue q, Action<string> log)
    {
        if (s_since == 0) return;
        log($"start: the UI thread goes first on the processor for {For.TotalSeconds:0} s");
        var left = For - Stopwatch.GetElapsedTime(s_since);
        HeldTimer.Once(q, left > TimeSpan.Zero ? left : TimeSpan.Zero, () => {
            Thread.CurrentThread.Priority = ThreadPriority.Normal;
            log($"start: the UI thread is back to normal on the processor after {Stopwatch.GetElapsedTime(s_since).TotalSeconds:0.0} s");
        });
    }
}
