using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Lifecycle;

/// <summary>
/// Every quit road goes through ONE shutdown (main.js shutdown(why), CORE-025/026/027/028): it is
/// idempotent, stands the supervisor down first (except after a crash), runs the restore steps in
/// order, each with its own deadline, stops the platform, and exits with the code. If the whole road
/// has not finished in 12 s it leaves anyway, saying so with the recovery command, after one last ask to the
/// sidecar to put Windows back and quit (<see cref="LastAsk"/>, at most <see cref="LastAskDeadline"/>). Host thread.
/// </summary>
public sealed class Shutdown
{
    public static readonly TimeSpan HardStop = TimeSpan.FromSeconds(12);

    /// One step of the road: a name for the log, its own deadline, and the work (never trusted not to throw).
    public sealed record Step(string Name, TimeSpan Deadline, Func<CancellationToken, Task> Run);

    /// <summary>
    /// The hard-stop leave's last ask (lane leave-restore): when the road runs out of time, the step that stops the
    /// sidecar may never have run, and the app's kill-on-close job then ends the sidecar before its own restore runs.
    /// <paramref name="Gone"/>: true when there is nothing to ask (no wait at all). <paramref name="Run"/>: ask it to
    /// put Windows back and quit; the task ends when it has quit. Both run on the road's thread (the host loop).
    /// </summary>
    public sealed record LastAsk(string Who, TimeSpan Deadline, Func<bool> Gone, Func<Task> Run);

    /// <summary>
    /// The last ask's own deadline: the sidecar's restore-and-exit is capped by its own hard exit, 2 s after the quit
    /// (sidecar/Program.cs HardExitMs, ArmHardExit in RequestShutdown), plus 0.5 s for the quit line to reach it and
    /// its exit to be seen here. Past that it is hung, and waiting longer buys nothing.
    /// </summary>
    public static readonly TimeSpan LastAskDeadline = TimeSpan.FromMilliseconds(2500);

    readonly Action<string> _log;
    readonly string _recovery;
    readonly TimeSpan _hardStop;
    readonly TimeProvider _time;
    Task<int>? _running;

    /// The reason of the first shutdown (later ones are ignored), null until one starts.
    public string? Why { get; private set; }
    public bool Started => _running != null;
    /// The steps that ran, in order, with how they ended ("ok", "timed out", "failed: ...").
    public List<(string Step, string Outcome)> Ran { get; } = new();

    /// <param name="time">the clock for the hard stop and the step deadlines; tests move it by hand (default: the system's)</param>
    public Shutdown(Action<string> log, string recoveryCommand, TimeSpan? hardStop = null, TimeProvider? time = null)
    {
        _log = log; _recovery = recoveryCommand; _hardStop = hardStop ?? HardStop; _time = time ?? TimeProvider.System;
    }

    /// <summary>Run the road once. A second call returns the first one's task.</summary>
    /// <param name="steps">in order: stand the supervisor down (unless crash), stop the features, restore the
    /// shell, stop the platform; the caller builds the list so the order is visible in one place</param>
    /// <param name="last">asked only on the hard-stop leave, under its own deadline (null: nothing is asked)</param>
    /// <returns>the exit code to use</returns>
    public Task<int> RunAsync(string why, int exitCode, IReadOnlyList<Step> steps, LastAsk? last = null)
    {
        if (_running != null) {
            _log($"mantle-native: already shutting down ({Why}); \"{why}\" changes nothing");
            return _running;
        }
        Why = why;
        _log($"mantle-native: shutting down: {why}");
        _running = Road(exitCode, steps, last);
        return _running;
    }

    async Task<int> Road(int exitCode, IReadOnlyList<Step> steps, LastAsk? last)
    {
        // not `using`: on the leave road below, `all` must outlive this method. Its own timer is what cancels the
        // abandoned step; the leave wait is a second timer of the same length, and when that one fired first a disposed
        // `all` never cancelled, so the step ran on to its own deadline (CORE026 race, runs g_3caba1, g_7e244d, g_d1e682).
        var all = new CancellationTokenSource(_hardStop, _time);
        var road = Steps(steps, all.Token);
        var first = await Task.WhenAny(road, Task.Delay(_hardStop, _time)).ConfigureAwait(true);
        // the road also ends when the hard stop cancels its last step: that is the hard stop too, not a finish
        if (first != road || !road.Result) {
            // lane leave-restore: before leaving, the sidecar is asked to put Windows back itself, or the job kill at the
            // process end skips its restore (bounded by the ask's own deadline, so the leave is 12 s + 2.5 s at most)
            if (last != null) await AskAsync(last).ConfigureAwait(true);
            _log($"mantle-native: the restore did not finish in {_hardStop.TotalSeconds:0}s, leaving anyway. If Windows looks wrong, run: {_recovery}");
            // left undisposed: the process is leaving, and its timer still cancels the abandoned step on the timer's
            // thread, not inline here (all.Cancel() would run the step's late line inside this leave)
            return exitCode;
        }
        all.Dispose();
        _log($"mantle-native: shut down ({Why}); exit code {exitCode}");
        return exitCode;
    }

    /// <summary>
    /// The hard-stop leave's last ask: nothing (no wait at all) when it is already gone, else ask it under its own
    /// deadline. Never throws, never waits past the deadline: the leave comes after it either way.
    /// </summary>
    async Task AskAsync(LastAsk last)
    {
        string secs = last.Deadline.TotalSeconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        bool gone;
        try { gone = last.Gone(); }
        catch (Exception e) { _log($"mantle-native: could not tell whether {last.Who} is still running ({PlatformWords.Kind(e)}); asking it anyway"); gone = false; }
        if (gone) { _log($"mantle-native: {last.Who} is already gone, so there is nothing to ask"); return; }
        _log($"mantle-native: the restore did not finish in {_hardStop.TotalSeconds:0}s; asking {last.Who} to put Windows back and quit (up to {secs} s)");
        using var cut = new CancellationTokenSource();
        try {
            var work = last.Run();
            var done = await Task.WhenAny(work, Task.Delay(last.Deadline, _time, cut.Token)).ConfigureAwait(true);
            if (done == work) {
                cut.Cancel();
                await work.ConfigureAwait(true);
                _log($"mantle-native: {last.Who} quit in time (its own restore runs before it exits)");
            } else {
                _log($"mantle-native: {last.Who} did not quit in {secs} s; leaving without it. If Windows looks wrong, run: {_recovery}");
            }
        } catch (Exception e) {
            cut.Cancel();
            _log($"mantle-native: asking {last.Who} to quit failed ({PlatformWords.Kind(e)}). If Windows looks wrong, run: {_recovery}");
        }
    }

    /// True when every step ended before the hard stop.
    async Task<bool> Steps(IReadOnlyList<Step> steps, CancellationToken all)
    {
        foreach (var s in steps) {
            if (all.IsCancellationRequested) { Ran.Add((s.Name, "skipped: out of time")); continue; }
            using var one = CancellationTokenSource.CreateLinkedTokenSource(all);
            one.CancelAfter(s.Deadline);
            string outcome;
            try {
                var work = s.Run(one.Token);
                var done = await Task.WhenAny(work, Task.Delay(s.Deadline, _time, all)).ConfigureAwait(true);
                if (done == work) { await work.ConfigureAwait(true); outcome = "ok"; }
                else outcome = $"timed out after {s.Deadline.TotalSeconds:0.#} s";
            } catch (OperationCanceledException) {
                outcome = $"timed out after {s.Deadline.TotalSeconds:0.#} s";
            } catch (Exception e) {
                outcome = $"failed: {PlatformWords.Kind(e)}";
            }
            Ran.Add((s.Name, outcome));
            if (outcome != "ok") _log($"mantle-native: shutdown step \"{s.Name}\" {outcome}; going on with the next");
        }
        return !all.IsCancellationRequested;
    }
}
