using System;
using System.Threading;
using System.Threading.Tasks;

namespace Mantle.Core.Lifecycle;

/// <summary>
/// The last guard of the ONE shutdown (lane quit-exit). When the road has finished, Windows is already put back and
/// the sidecar is down, so nothing is left for the process to do but end. Two live --quit runs on 11-26 (pid 17288)
/// and 11-30 (pid 18472) logged "shut down (...); exit code 0" and then never ended: the app loop did not return
/// from Application.Start, so Main never logged "exit: the app loop ended", and the process sat there until
/// someone ended it by hand. This watch is armed when the road finishes: if the app loop has not ended
/// <see cref="Grace"/> later, or Main has not finished <see cref="Grace"/> after that, it says so in the log and
/// ends the process with the road's exit code (the caller passes the real end: TerminateProcess in the app).
/// It never fires while the road is still running; the road keeps its own 12 s hard stop (Shutdown.HardStop).
/// </summary>
public sealed class ExitWatch
{
    /// Clean live quits end the loop 0.2 to 0.4 s after the road (the 11-26..11-30 log: 261, 421, 185 and 292 ms).
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(3);

    /// The line the watch writes when the app loop did not end in time (the UI test and the CI log check look for "exit: the app loop did not end").
    public const string LoopLine = "exit: the app loop did not end";
    /// The line it writes when the loop ended but Main did not finish in time.
    public const string MainLine = "exit: Main did not finish";

    readonly Action<string> _log;
    readonly Action<int> _end;
    readonly Func<TimeSpan, Task> _delay;
    readonly TimeSpan _grace;
    int _armed, _loopEnded, _mainDone;

    /// <param name="log">a log line (any thread)</param>
    /// <param name="end">ends the process with this exit code; never returns in the app (TerminateProcess)</param>
    /// <param name="delay">the wait (tests pass their own); Task.Delay by default</param>
    public ExitWatch(Action<string> log, Action<int> end, Func<TimeSpan, Task>? delay = null, TimeSpan? grace = null)
    {
        _log = log; _end = end; _delay = delay ?? (t => Task.Delay(t)); _grace = grace ?? Grace;
    }

    public bool Armed => Volatile.Read(ref _armed) == 1;

    /// <summary>The road has finished with this exit code: start the clock (once; a second call changes nothing).</summary>
    /// <returns>the watch's own task (tests await it); it ends when the loop and Main finished, or after it ended the process</returns>
    public Task Arm(int code, string why)
    {
        if (Interlocked.Exchange(ref _armed, 1) == 1) return Task.CompletedTask;
        return Task.Run(() => Watch(code, why));
    }

    /// <summary>Main's thread: Application.Start returned.</summary>
    public void LoopEnded() => Volatile.Write(ref _loopEnded, 1);

    /// <summary>Main's thread: everything after the loop is done (the last thing before Main returns).</summary>
    public void MainDone() => Volatile.Write(ref _mainDone, 1);

    async Task Watch(int code, string why)
    {
        await _delay(_grace).ConfigureAwait(false);
        if (Volatile.Read(ref _loopEnded) == 0 && Volatile.Read(ref _mainDone) == 0) {
            Fire(code, $"{LoopLine} {_grace.TotalSeconds:0} s after the shutdown finished ({why}); Windows is already put back, so the process ends now with exit code {code}");
            return;
        }
        if (Volatile.Read(ref _mainDone) == 1) return;
        await _delay(_grace).ConfigureAwait(false);
        if (Volatile.Read(ref _mainDone) == 0)
            Fire(code, $"{MainLine} {_grace.TotalSeconds:0} s after the app loop ended ({why}); the process ends now with exit code {code}");
    }

    void Fire(int code, string line)
    {
        try { _log(line); } catch (Exception) { /* the end still comes */ }
        _end(code);
    }
}
