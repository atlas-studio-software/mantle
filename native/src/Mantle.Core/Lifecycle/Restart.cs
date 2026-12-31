using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;

namespace Mantle.Core.Lifecycle;

/// <summary>
/// <c>--after-exit=&lt;pid&gt;.&lt;start time&gt;.&lt;try&gt;</c>, native only and never typed by anyone: the Mantle a restart started
/// waits for that one to end before it asks for the single-instance claim. The start time (UTC file time) tells the old
/// Mantle from a stranger that was given its number later. LaunchArgs takes the flag out of <c>Raw</c>, so it never
/// reaches the next restart, the crash supervisor's record or a hand-off.
/// </summary>
public sealed record AfterExit(int Pid, long Started, int Try)
{
    public const string Flag = "after-exit";

    public string Argument => string.Create(CultureInfo.InvariantCulture, $"--{Flag}={Pid}.{Started}.{Try}");
    /// The event the waiting Mantle sets once it watches the old one: this sign-in session only.
    public string EventName => string.Create(CultureInfo.InvariantCulture, $@"Local\MantleNative-restart-{Pid}.{Started}.{Try}");

    public static AfterExit? Parse(string? value)
    {
        var p = (value ?? "").Split('.');
        return p.Length == 3 && int.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out int pid) && pid > 0
            && long.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out long at) && at > 0
            && int.TryParse(p[2], NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n > 0
            ? new AfterExit(pid, at, n) : null;
    }
}

/// <summary>shell.restart's answer. Ok = the next Mantle is up and waiting, and this one is about to quit.</summary>
public sealed record RestartAnswer(bool Ok, string? Reason)
{
    public static readonly RestartAnswer Yes = new(true, null);
    public static RestartAnswer No(string reason) => new(false, reason);
}

/// <summary>The next Mantle, started and not yet doing anything.</summary>
public interface INextMantle : IDisposable
{
    int Pid { get; }
    /// Null once it says it watches the old one; else why it never will, in plain words.
    Task<string?> WaitingAsync(TimeSpan limit);
    /// End it (only ever the process this object started).
    void Stop();
}

public sealed class RestartOptions
{
    /// This program, or null when Windows does not say.
    public required string? ExePath { get; init; }
    public required Func<string, bool> Exists { get; init; }
    /// The arguments this Mantle was started with (LaunchArgs.Raw).
    public required IReadOnlyList<string> Argv { get; init; }
    public required int Pid { get; init; }
    /// This process's start time, UTC file time.
    public required long Started { get; init; }
    public required Func<bool> ShuttingDown { get; init; }
    /// Paused by "Put Windows back".
    public required Func<bool> Paused { get; init; }
    /// Start the program with these arguments; throws when Windows refuses.
    public required Func<string, IReadOnlyList<string>, AfterExit, INextMantle> Start { get; init; }
    /// The ONE shutdown road, exit code 0.
    public required Action<string> Quit { get; init; }
    public required Action<string> Log { get; init; }
}

/// <summary>
/// "Restart Mantle" (CORE-030, 031; main.js arrangeRestart, shell.restart, restartForUpdate). The way back is arranged
/// FIRST: the same program is started with the same arguments and says that it is waiting for this one to end. Only then
/// does this Mantle quit, by the one normal road, which stands the crash supervisor down as its first step. Whatever goes
/// wrong before that is an answer with a reason, and Mantle keeps running.
/// <para>No scheduled task is read or run: a Mantle the sign-in task started exits with 0, so the task does not start one
/// either. Host thread.</para>
/// </summary>
public sealed class Restarter
{
    /// How long the next Mantle may take to say that it is waiting (a cold start of the program on a busy PC).
    public static readonly TimeSpan ReadyLimit = TimeSpan.FromSeconds(15);
    /// How long the next Mantle waits for this one: longer than the shutdown's hard stop, its last ask and the exit guard together.
    public static readonly TimeSpan OldLimit = TimeSpan.FromSeconds(45);

    public const string Already = "Mantle is already restarting", ShuttingDown = "Mantle is already shutting down",
        PausedForUpdate = "Mantle is paused because Windows was put back: restart Mantle first, then update";

    readonly RestartOptions _o;
    int _try;
    bool _busy;

    public Restarter(RestartOptions o) { _o = o; }

    /// <summary>Bar and tray. Allowed while paused (it is the way out of a pause) and while a game is on: it was pressed.</summary>
    public Task<RestartAnswer> RestartAsync(string why) => RunAsync(why, _o.ExePath);

    /// <summary>For a program that replaced Mantle's files; nothing calls it today (in an update the installer closes Mantle and starts the new one). <paramref name="exePath"/>: the program to come back as, null = this one.
    /// Not ok = nothing was closed, so the updater can put its files back.</summary>
    public Task<RestartAnswer> ForUpdateAsync(string? why = null, string? exePath = null)
        => !_o.ShuttingDown() && _o.Paused() ? Task.FromResult(Refuse(PausedForUpdate)) : RunAsync(why ?? "Mantle was updated", exePath ?? _o.ExePath);

    RestartAnswer Refuse(string reason) { _o.Log("restart: refused: " + reason); return RestartAnswer.No(reason); }

    async Task<RestartAnswer> RunAsync(string why, string? exe)
    {
        if (_o.ShuttingDown()) return Refuse(ShuttingDown);
        if (_busy) return Refuse(Already);
        _busy = true;   // stays set once the quit was asked: a second press can never start a second Mantle
        bool leaving = false;
        try {
            if (string.IsNullOrEmpty(exe) || !_o.Exists(exe)) return Refuse("Mantle's program file was not found");
            var after = new AfterExit(_o.Pid, _o.Started, ++_try);
            var args = new List<string>(_o.Argv) { after.Argument };
            INextMantle next;
            try { next = _o.Start(exe, args, after); }
            catch (Exception e) {
                _o.Log($"restart: the next Mantle did not start ({e.GetType().Name}, 0x{e.HResult:x8})");
                return Refuse("Windows did not start the new Mantle");
            }
            using (next) {
                string? no;
                try { no = await next.WaitingAsync(ReadyLimit).ConfigureAwait(true); }
                catch (Exception e) { _o.Log($"restart: the next Mantle could not be watched ({e.GetType().Name})"); no = "the new Mantle could not be watched"; }
                // a Quit or a sign-out came meanwhile: that one is meant, so nothing may come back
                if (no == null && _o.ShuttingDown()) { next.Stop(); return Refuse(ShuttingDown); }
                if (no != null) { next.Stop(); return Refuse(no); }
                _o.Log($"restart: the next Mantle (pid {next.Pid}) is waiting for this one to end; quitting: {why}");
                leaving = true;
                _o.Quit(why);
                return RestartAnswer.Yes;
            }
        } finally { if (!leaving) _busy = false; }
    }
}

public enum OldMantle { Watched, Gone, Unsure }

/// <summary>The old Mantle as the next one sees it.</summary>
public interface IOldMantle : IDisposable
{
    OldMantle Look(AfterExit old);
    /// True once it ended.
    bool WaitForEnd(TimeSpan limit);
}

/// <summary>The next Mantle's half: before its log, its data and its claim, it waits for the old one to end.</summary>
public static class RestartWait
{
    /// <returns>Go false = leave without a trace, and without the "waiting" signal, so the old Mantle keeps running.</returns>
    public static (bool Go, string Said) Run(AfterExit old, IOldMantle process, Func<bool> signal, TimeSpan limit)
    {
        var seen = process.Look(old);
        if (seen == OldMantle.Unsure) return (false, "restart: the Mantle to wait for could not be watched");
        bool told = signal();
        // it is alive and does not listen any more: it gave this one up, so there is nothing to come back for
        if (seen == OldMantle.Watched && !told) return (false, "restart: the Mantle that asked for this one gave it up");
        if (seen == OldMantle.Gone) return (true, "restart: the Mantle before this one was already gone");
        return process.WaitForEnd(limit)
            ? (true, "restart: the Mantle before this one ended, so this one goes on")
            // still not two: the single-instance claim is asked next, and only one can hold it
            : (true, string.Create(CultureInfo.InvariantCulture, $"restart: the Mantle before this one was still there after {limit.TotalSeconds:0} s; the single-instance claim decides"));
    }
}
