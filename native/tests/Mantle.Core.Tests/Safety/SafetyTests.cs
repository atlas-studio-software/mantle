using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Lifecycle;
using Mantle.Core.Safety;
using Xunit;

namespace Mantle.Core.Tests.Safety;

// main.js crashPlan / recoveryLine / makeRejectionLog / shutdown / dirtyStartGuard as the spec, plus the
// new never-two-shells row.
public class SafetyTests
{
    const long Min = 60_000;

    [Fact]
    public void SAFE018_three_restarts_in_10_minutes_then_the_4th_stays_down_and_the_record_is_written()
    {
        long now = 100 * Min;
        Assert.Equal("stopped with an error, so it is starting again", Crash.Decide(null, now).Why);
        var third = Crash.Decide(new long[] { now - 2 * Min, now - Min, now - 30 * Min }, now);
        Assert.True(third.Restart);
        Assert.Equal(3, third.Recent);
        var fourth = Crash.Decide(new long[] { now - 3 * Min, now - 2 * Min, now - Min }, now);
        Assert.False(fourth.Restart);
        Assert.Equal("stopped with an error 4 times in 10 minutes, so it was not started again", fourth.Why);
        Assert.Equal("first line", Crash.What("first   line\n   at Stack.Frame()"));
        Assert.Equal(160, Crash.What(new string('x', 400)).Length);
        using var d = new TestDir("crash");
        var plan = Crash.Record(d.Path, new Mantle.Core.Data.SafeFile(Mantle.Core.Data.WriteGate.Scratch(d.Path)), "boom", now);
        Assert.True(plan.Restart);
        var back = Crash.Read(Path.Combine(d.Path, Crash.FileName));
        Assert.Equal(new List<long> { now }, back.History);
        Assert.Equal((long?)now, back.At);
        Assert.True(back.Restarted);
        Assert.False(Crash.Record(d.Path, new Mantle.Core.Data.SafeFile(Mantle.Core.Data.WriteGate.Never("closed")), "boom", now + 1).Restart);
    }

    [Fact]
    public void SAFE019_the_next_start_says_it_for_an_hour()
    {
        long now = 1000 * Min;
        Assert.Equal("Restarted by itself after an error at 09:41", Crash.RecoveryLine(now - 5 * Min, true, now, _ => "09:41"));
        Assert.Equal("Stopped after repeated errors at 09:41", Crash.RecoveryLine(now - 59 * Min, false, now, _ => "09:41"));
        Assert.Null(Crash.RecoveryLine(now - 61 * Min, true, now, _ => "x"));
        Assert.Null(Crash.RecoveryLine(null, true, now, _ => "x"));
    }

    [Fact]
    public void CORE038_a_rejection_is_logged_once_then_at_the_10th_100th_repeat()
    {
        var lines = new List<string>();
        var log = new RejectionLog(lines.Add);
        for (int i = 0; i < 100; i++) log.Note("socket closed", "Error: socket closed\n at x");
        Assert.Equal(3, lines.Count);
        Assert.StartsWith("mantle: unhandled promise rejection: Error: socket closed", lines[0]);
        Assert.Equal("mantle: the same unhandled promise rejection has now happened 10 times: socket closed", lines[1]);
        Assert.EndsWith("100 times: socket closed", lines[2]);
    }

    [Fact]
    public async Task CORE025_shutdown_runs_once_in_order_and_a_failing_step_does_not_stop_the_road()
    {
        var lines = new List<string>();
        var order = new List<string>();
        var sd = new Shutdown(lines.Add, "powershell -File restore-windows.ps1");
        var steps = new List<Shutdown.Step> {
            new("stand the supervisor down", TimeSpan.FromSeconds(2), _ => { order.Add("supervisor"); return Task.CompletedTask; }),
            new("stop the features", TimeSpan.FromSeconds(2), _ => throw new InvalidOperationException("clips would not stop")),
            new("stop the platform", TimeSpan.FromSeconds(2), _ => { order.Add("platform"); return Task.CompletedTask; }),
        };
        var first = sd.RunAsync("the tray's Quit Mantle", ExitCodes.Ok, steps);
        var second = sd.RunAsync("--quit from a second start", ExitCodes.Failed, steps);
        Assert.Same(first, second);
        Assert.Equal(0, await first);
        Assert.Equal(new[] { "supervisor", "platform" }, order);
        Assert.Equal("failed: InvalidOperationException: clips would not stop", sd.Ran[1].Outcome);
        Assert.Contains(lines, l => l.Contains("already shutting down (the tray's Quit Mantle)"));
    }

    [Fact]
    public async Task CORE026_a_road_that_does_not_finish_in_the_hard_stop_leaves_anyway_with_the_recovery_command()
    {
        // a locked sink, read through a snapshot: the abandoned step writes its late line from another thread (see below)
        var lines = new LockedLines();
        using var lateIn = new System.Threading.ManualResetEventSlim();
        var sd = new Shutdown(l => { lines.Add(l); if (l.Contains(LateLine)) lateIn.Set(); }, "powershell -File restore-windows.ps1", TimeSpan.FromMilliseconds(300));
        var hang = new TaskCompletionSource();
        // Task.Run: the road starts with no test synchronization context, as in the test below. Started on xUnit's context
        // (one thread per core), the road's ConfigureAwait(true) continuations, the late line's included, waited for a
        // thread of that context while this test blocked one in lateIn.Wait and the unit stage kept the rest busy: run
        // 47277616930 waited the full 5 s for a late line that never got a thread.
        int code = await Task.Run(() => sd.RunAsync("Windows is ending the session", 0, new[] { new Shutdown.Step("restore the shell", TimeSpan.FromSeconds(30), _ => hang.Task) }));
        Assert.Equal(0, code);
        Assert.Contains(lines.Snapshot(), l => l.Contains("the restore did not finish in 0s, leaving anyway. If Windows looks wrong, run: powershell -File restore-windows.ps1"));
        // the abandoned step still says it timed out (waited for, bounded: it may come just before the leave or after it)
        Assert.True(lateIn.Wait(5000), "the abandoned step never wrote its late line");
        Assert.Contains(lines.Snapshot(), l => l.Contains(LateLine));
    }

    /// The abandoned step's own line (Shutdown.cs:86).
    const string LateLine = "shutdown step \"restore the shell\" timed out after 30 s; going on with the next";

    /// A test's log sink that another thread may write while the test reads: every Add and every read under one lock, and
    /// reads get a copy (lane core026-sink, run g_3caba1).
    sealed class LockedLines
    {
        readonly object _gate = new();
        readonly List<string> _lines = new();
        public void Add(string line) { lock (_gate) _lines.Add(line); }
        public string[] Snapshot() { lock (_gate) return _lines.ToArray(); }
    }

    /// The hard stop leaves while the abandoned step is still in its loop (Shutdown.cs:57-61); that loop then writes its own
    /// "shutdown step … timed out … going on with the next" line (:86) from the thread that fired the hard stop's token. In
    /// the app every one of those continuations runs on the host loop and MantleLog.Write locks, but a test's sink sees the
    /// late line on another thread while it reads (run g_3caba1, Actions 47020218548: "Collection was modified" at the
    /// Assert.Contains above). Here the late line is held by events until the test is reading the lines, so the overlap
    /// happens every time, not one run in many. Task.Run: no test synchronization context, as on the CI runner.
    [Fact]
    public async Task CORE026_the_abandoned_steps_late_line_may_land_while_the_lines_are_read()
    {
        var lines = new LockedLines();
        using var reading = new System.Threading.ManualResetEventSlim();
        using var lateIn = new System.Threading.ManualResetEventSlim();
        void Sink(string l)
        {
            if (l.Contains(LateLine)) { reading.Wait(5000); lines.Add(l); lateIn.Set(); }
            else lines.Add(l);
        }
        var sd = new Shutdown(Sink, "powershell -File restore-windows.ps1", TimeSpan.FromMilliseconds(300));
        var hang = new TaskCompletionSource();
        int code = await Task.Run(() => sd.RunAsync("Windows is ending the session", 0, new[] { new Shutdown.Step("restore the shell", TimeSpan.FromSeconds(30), _ => hang.Task) }));
        Assert.Equal(0, code);
        var seen = new List<string>();
        foreach (var l in lines.Snapshot())
        {
            seen.Add(l);
            reading.Set();   // let the late line in while this read is still going
            Assert.True(lateIn.Wait(5000), "the abandoned step never wrote its late line");
        }
        Assert.Contains(seen, l => l.Contains("leaving anyway"));
        Assert.DoesNotContain(seen, l => l.Contains(LateLine));   // the read was a copy taken before the late line
        // held until the leave was said, the late line comes after it: the road leaves without waiting for the step
        var all = lines.Snapshot();
        int leave = Array.FindIndex(all, l => l.Contains("leaving anyway"));
        int late = Array.FindIndex(all, l => l.Contains(LateLine));
        Assert.True(leave >= 0 && late > leave, $"the leave is line {leave} and the late step line is line {late}: " + string.Join(" / ", all));
    }

    [Fact]
    public void SAFE038_native_refuses_live_while_electron_mantle_runs_live()
    {
        var none = new ShellStateNote(false, false, null, null, null);
        Assert.Null(TwoShells.Verdict(new TwoShells.Facts(LockState.Absent, Array.Empty<int>(), none, false, null)));
        var locked = TwoShells.Verdict(new TwoShells.Facts(LockState.Held, Array.Empty<int>(), none, false, null))!;
        Assert.StartsWith("Mantle (the Electron app) is running live, so this native Mantle did not start", locked);
        Assert.Contains("its single-instance lock is held in its profile", locked);
        Assert.Contains("Mantle.exe is running (pid 42)", TwoShells.Verdict(new TwoShells.Facts(LockState.Absent, new[] { 42 }, none, false, null)));
        var live = new ShellStateNote(true, true, false, 77, null);
        Assert.Contains("owned by pid 77 (Mantle.Sidecar), which is still running", TwoShells.Verdict(new TwoShells.Facts(LockState.Absent, Array.Empty<int>(), live, true, "Mantle.Sidecar")));
        Assert.Null(TwoShells.Verdict(new TwoShells.Facts(LockState.Absent, Array.Empty<int>(), live, false, null)));   // dead owner: a dirty start, not a live shell
    }

    [Fact]
    public void SAFE038_a_live_session_owned_by_this_natives_own_sidecar_is_not_electron()
    {
        // a live native writes the shared shell-state.json through ITS sidecar: that owner is ours, so neither the start
        // check nor the write gate may read it as Electron (the gate refused notif-banners.json etc. while native ran live)
        var live = new ShellStateNote(true, true, false, 77, null);
        var ours = new TwoShells.Facts(LockState.Absent, Array.Empty<int>(), live, true, "Mantle.Sidecar", null, StatePidOurs: true);
        Assert.Null(TwoShells.Verdict(ours));
        Assert.Null(TwoShells.GateWords(ours));
        // the other signals still count when the session is ours
        Assert.Contains("its single-instance lock is held in its profile", TwoShells.GateWords(ours with { Lock = LockState.Held }));
        Assert.Contains("Mantle.exe is running (pid 42)", TwoShells.GateWords(ours with { InstalledPids = new[] { 42 } }));
        // not ours: unchanged
        Assert.Contains("owned by pid 77 (Mantle.Sidecar), which is still running", TwoShells.GateWords(ours with { StatePidOurs = false }));
    }

    [Fact]
    public void SAFE038_in_folder_means_directly_in_this_natives_own_folder()
    {
        Assert.True(TwoShells.InFolder(@"C:\N\4d8bae8e\Mantle.Sidecar.exe", @"C:\N\4d8bae8e"));
        Assert.True(TwoShells.InFolder(@"c:\n\4D8BAE8E\mantle.sidecar.exe", @"C:\N\4d8bae8e\"));
        Assert.False(TwoShells.InFolder(@"C:\N\4d8bae8e-old\Mantle.Sidecar.exe", @"C:\N\4d8bae8e"));     // a prefix is not the folder
        Assert.False(TwoShells.InFolder(@"C:\N\4d8bae8e\bin\Mantle.Sidecar.exe", @"C:\N\4d8bae8e"));     // a subfolder is not the folder
        Assert.False(TwoShells.InFolder(@"C:\live\sidecar\bin\Mantle.Sidecar.exe", @"C:\N\4d8bae8e"));   // Electron's sidecar
        Assert.False(TwoShells.InFolder(null, @"C:\N\4d8bae8e"));
        Assert.False(TwoShells.InFolder(@"C:\N\4d8bae8e\Mantle.Sidecar.exe", null));
        Assert.False(TwoShells.InFolder(@"C:\N\4d8bae8e\Mantle.Sidecar.exe", "  "));
    }

    [Fact]
    public void SAFE038_the_probe_marks_a_live_owner_ours_only_when_its_exe_is_in_our_folder()
    {
        string dir = Path.Combine(Path.GetTempPath(), "mantle-twoshells-own-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c ping -n 30 127.0.0.1 >nul")
            { UseShellExecute = false, CreateNoWindow = true };
        using var owner = System.Diagnostics.Process.Start(psi)!;
        try {
            File.WriteAllText(Path.Combine(dir, "shell-state.json"), "{\"restored\":false,\"pid\":" + owner.Id + "}");
            // read the moment the owner starts (Process.MainModule threw here on the runner: run 46191237635)
            Assert.Equal(Path.Combine(Environment.SystemDirectory, "cmd.exe"), TwoShells.ImagePath(owner.Id), StringComparer.OrdinalIgnoreCase);
            Assert.Equal(Environment.ProcessPath, TwoShells.ImagePath(Environment.ProcessId), StringComparer.OrdinalIgnoreCase);
            Assert.Null(TwoShells.ImagePath(0));   // the idle process: not readable, so not ours
            var mine = TwoShells.Probe(dir, null, Environment.SystemDirectory);
            Assert.True(mine.StatePidAlive);
            Assert.True(mine.StatePidOurs);
            Assert.Null(TwoShells.GateWords(mine));
            var theirs = TwoShells.Probe(dir, null, dir);
            Assert.True(theirs.StatePidAlive);
            Assert.False(theirs.StatePidOurs);
            Assert.Contains("which is still running", TwoShells.GateWords(theirs));
        } finally {
            try { owner.Kill(); owner.WaitForExit(5000); } catch (Exception) { }
            try { Directory.Delete(dir, true); } catch (Exception) { }
        }
    }

    [Fact]
    public void SAFE038_the_probe_reads_the_lock_file_and_the_state_file_and_writes_nothing()
    {
        using var d = new TestDir("shells");
        d.Write("lockfile", "");
        d.Write("shell-state.json", "{\"pid\":" + Environment.ProcessId + ",\"restored\":false}");
        var before = Directory.GetFiles(d.Path).Select(f => (f, File.GetLastWriteTimeUtc(f))).ToList();
        var f = TwoShells.Probe(d.Path, null);
        Assert.Equal(LockState.Stale, f.Lock);   // a 0-byte lockfile nobody holds: Electron has exited
        Assert.Equal(false, f.State.Restored);
        Assert.False(f.StatePidAlive);   // our own pid never counts as the other shell
        Assert.Equal(before, Directory.GetFiles(d.Path).Select(x => (x, File.GetLastWriteTimeUtc(x))).ToList());
    }

    [Fact]
    public void SAFE017_a_live_start_after_an_unrestored_run_restores_first_and_an_unreadable_note_is_said()
    {
        Assert.True(DirtyStart.Judge(true, new ShellStateNote(true, true, false, 1, null)).RunRestore);
        Assert.False(DirtyStart.Judge(false, new ShellStateNote(true, true, false, 1, null)).RunRestore);
        Assert.False(DirtyStart.Judge(true, new ShellStateNote(true, true, true, 1, null)).RunRestore);
        var bad = DirtyStart.Judge(true, new ShellStateNote(true, false, null, null, "JsonException: x"));
        Assert.False(bad.RunRestore);
        Assert.Contains("shell-state.json could not be read: JsonException: x", bad.Note);
        Assert.Equal("(the previous run died without restoring; Windows was put back before this one started)", DirtyStart.Outcome(true, "cmd", null));
        Assert.Contains("run this by hand: cmd", DirtyStart.Outcome(false, "cmd", "it exited with code 1"));
        using var d = new TestDir("note");
        d.Write("shell-state.json", "{\"restored\":");
        Assert.False(ShellStateNote.Read(d.File("shell-state.json")).Readable);
    }
}
