using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Data;
using Mantle.Core.Lifecycle;
using Mantle.Core.Platform;
using Mantle.Core.Safety;
using Mantle.Core.State;
using Mantle.Core.Tests.Platform;
using Xunit;

namespace Mantle.Core.Tests.Safety;

// main.js applyLive (shell part), applyEdgeClip, applyTaskbarHide, restoreShell, markRestored/markUnrestored,
// sidecarUnavailable and the sidecar event handlers as the spec; plus the one write gate fed by TwoShells.
public class ShellGuardTests
{
    sealed class Rig
    {
        public readonly FakePlatform P = new();
        public readonly ShellStateHub Hub = new(ShellState.Initial(ShellMode.Live, BarEdge.Bottom));
        public readonly ManualScheduler Host = new();
        public readonly List<string> Log = new();
        public readonly List<string> Stopped = new();
        public bool ScriptOk = true;
        public int ScriptRuns;
        public string? Blocked;
        public ShellGuard G;
        public Rig(bool test = false, bool tbhide = true, bool edgeclip = true, bool pill = true)
        {
            P.SetStatus(PlatformState.Ok, "sidecar 0.3.0 running");
            G = new ShellGuard(new ShellGuardOptions {
                Platform = P, State = Hub, Host = Host, Test = test, TbHide = tbhide, EdgeClip = edgeclip, Pill = pill, RecoveryCommand = "RECOVER",
                Log = Log.Add, Blocked = () => Blocked, StopFeatures = w => { Stopped.Add(w); return Task.CompletedTask; },
                RunScript = () => { ScriptRuns++; return ScriptOk ? (true, null) : (false, "exit 1"); },
            });
        }
        public ShellState S => Hub.Current;
    }

    [Fact]
    public async Task SAFE002_SAFE007_live_start_sets_only_autohide_then_the_edge_clip_and_says_what_it_was()
    {
        var r = new Rig();
        r.P.Answer("taskbar", "{\"autohide\":true,\"wasAutohide\":false}").Answer("edgeclip", "{\"applied\":true}").Answer("tbhide", "{\"applied\":true,\"reason\":\"region empty\"}");
        await r.G.ApplyLiveAsync();
        Assert.Equal("taskbar", r.P.Calls[0].Verb);
        Assert.Contains("\"mode\":\"autohide\"", r.P.Calls[0].ArgsJson);
        Assert.True(r.S.Taskbar.Autohide);
        Assert.Contains("it was always visible before", r.S.Taskbar.Reason);
        Assert.True(r.S.EdgeClip.Applied);
        Assert.Contains("2 px short of the bottom row", r.S.EdgeClip.Reason);
        Assert.Equal(new[] { "taskbar", "edgeclip", "tbhide" }, r.P.Calls.Select(c => c.Verb).ToArray());
        Assert.DoesNotContain(r.P.Calls, c => c.Verb is "move" or "hide" or "show");   // never moves or hides an Explorer window
    }

    [Fact]
    public async Task BAR_167_an_edge_clip_that_is_not_used_says_why_and_asks_nothing_when_it_is_off()
    {
        // turned off by the switch: the cursor is left alone and the sidecar is never asked
        var off = new Rig(edgeclip: false);
        await off.G.ApplyEdgeClipAsync();
        Assert.Empty(off.P.Calls);
        Assert.Equal((false, false), (off.S.EdgeClip.On, off.S.EdgeClip.Applied));
        Assert.Equal("--no-edgeclip: the cursor can reach the bottom row, so the Windows taskbar may slide up through the island's gaps", off.S.EdgeClip.Reason);

        // the full-width bar covers the edge itself, so a refusal is no fault of the shell
        var flush = new Rig(pill: false);
        flush.P.Handle("edgeclip", _ => PlatformReply.Fail(PlatformOutcome.Failed, "more than one monitor"));
        await flush.G.ApplyEdgeClipAsync();
        Assert.False(flush.S.EdgeClip.On);
        Assert.Equal("not used: the full-width bar covers the bottom edge itself, and the clip was unavailable anyway (more than one monitor)", flush.S.EdgeClip.Reason);

        // the island: the same refusal is a gap the user is told about, and an old exe says what to do
        var island = new Rig();
        island.P.Handle("edgeclip", _ => PlatformReply.Fail(PlatformOutcome.Failed, "unknown command: edgeclip"));
        await island.G.ApplyEdgeClipAsync();
        Assert.Equal((true, false), (island.S.EdgeClip.On, island.S.EdgeClip.Applied));
        Assert.StartsWith("the Windows taskbar can slide up through the island's gaps: the sidecar exe has no \"edgeclip\" command yet: ", island.S.EdgeClip.Reason);
    }

    [Fact]
    public void CORE018_waiting_for_the_first_ping_says_so_on_the_pieces_and_touches_nothing()
    {
        var r = new Rig();
        r.G.Waiting("asking again in 2 s");
        Assert.Equal("waiting: asking again in 2 s", r.S.Taskbar.Reason);
        Assert.Equal("waiting: asking again in 2 s", r.S.Desktop.Reason);
        Assert.Equal("waiting: asking again in 2 s", r.S.Hotkey.Reason);
        Assert.False(r.S.Taskbar.Autohide);
        Assert.Empty(r.P.Calls);
        var t = new Rig(test: true);
        t.G.Waiting("asking again in 2 s");
        Assert.NotEqual("waiting: asking again in 2 s", t.S.Taskbar.Reason);
    }

    [Fact]
    public async Task R19_item6_a_refused_autohide_is_retried_and_the_taskbar_pip_clears_when_it_works()
    {
        var r = new Rig();
        int asked = 0;
        r.P.Handle("taskbar", _ => ++asked == 1
            ? PlatformReply.Fail(PlatformOutcome.Failed, "Explorer did not answer")
            : PlatformReply.Success(JsonDocument.Parse("{\"autohide\":true,\"wasAutohide\":false}").RootElement.Clone()));
        Assert.False(TaskbarProblem.Showing(r.S));   // nothing asked yet: the start-up gap is no problem
        await r.G.ApplyLiveAsync();   // edgeclip / tbhide are unanswered here; only the auto-hide flag matters
        Assert.False(r.S.Taskbar.Autohide);
        Assert.Contains("could not put the Windows taskbar on auto-hide, so it is untouched: Explorer did not answer; trying again in 1 s (attempt 2)", r.S.Taskbar.Reason);
        Assert.True(r.G.AutohideRetrying);
        Assert.True(TaskbarProblem.Showing(r.S));    // refused: the pip is honest
        r.Host.Advance(1000); await Task.Yield(); await Task.Yield();
        Assert.Equal(2, asked);
        Assert.True(r.S.Taskbar.Autohide);
        Assert.Equal(0, r.G.AutohideTries);
        Assert.False(r.G.AutohideRetrying);
        Assert.False(TaskbarProblem.Showing(r.S));   // the pip clears on the answer that works
        Assert.Contains(r.Log, l => l.Contains("taskbar auto-hide in force on attempt 2"));
    }

    [Fact]
    public async Task R19_item6_still_always_visible_is_retried_too_and_quitting_stops_the_ladder()
    {
        var r = new Rig();
        r.P.Answer("taskbar", "{\"autohide\":false,\"wasAutohide\":false}");
        await r.G.ApplyLiveAsync();
        Assert.Contains("still always visible; trying again in 1 s (attempt 2)", r.S.Taskbar.Reason);
        r.Host.Advance(1000); await Task.Yield(); await Task.Yield();
        Assert.Equal(2, r.P.Calls.Count(c => c.Verb == "taskbar"));
        Assert.True(r.G.AutohideRetrying);
        r.P.Answer("edgeclip", "{}").Answer("tbhide", "{\"reason\":\"region cleared\"}").Answer("taskbar", "{\"restored\":true,\"state\":0}").Answer("hotkey", "{}");
        await r.G.RestoreAsync("quit");
        Assert.False(r.G.AutohideRetrying);
        int calls = r.P.Calls.Count(c => c.Verb == "taskbar");
        r.Host.Advance(300000);
        Assert.Equal(calls, r.P.Calls.Count(c => c.Verb == "taskbar"));
        var test = new Rig(test: true);
        test.P.Answer("taskbar", "{\"autohide\":false}");
        await test.G.ApplyLiveAsync();
        Assert.False(test.G.AutohideRetrying);   // never in a test run
    }

    [Fact]
    public async Task Explorer_back_puts_auto_hide_on_again_in_a_live_run_and_never_after_Windows_was_put_back()
    {
        static int Asked(Rig r) => r.P.Calls.Count(c => c.Verb == "taskbar" && c.ArgsJson.Contains("\"mode\":\"autohide\""));
        var r = new Rig();
        r.P.Answer("taskbar", "{\"autohide\":true,\"wasAutohide\":false}").Answer("edgeclip", "{}").Answer("tbhide", "{\"applied\":true}").Answer("hotkey", "{}");
        await r.G.ExplorerBackAsync();
        Assert.Equal(0, Asked(r));   // no live start yet: the taskbar was never taken
        await r.G.ApplyLiveAsync();
        int others = r.P.Calls.Count(c => c.Verb != "taskbar");
        await r.G.ExplorerBackAsync();
        Assert.Equal(2, Asked(r));
        Assert.Equal(others, r.P.Calls.Count(c => c.Verb != "taskbar"));   // the auto-hide only
        Assert.True(r.S.Taskbar.Autohide);
        Assert.Contains("mantle: Explorer is back: its taskbar is on auto-hide again", r.Log);

        r.Blocked = "the sidecar is not running";   // the next helper's start does it
        await r.G.ExplorerBackAsync();
        Assert.Equal(2, Asked(r));
        r.Blocked = null;

        // the new taskbar does not take it at once: the same ladder as at the start
        r.P.Answer("taskbar", "{\"autohide\":false,\"wasAutohide\":false}");
        await r.G.ExplorerBackAsync();
        Assert.True(r.G.AutohideRetrying);

        r.P.Answer("taskbar", "{\"restored\":true,\"verified\":true,\"state\":0}");
        await r.G.RestoreAsync("the tray menu");
        int asked = Asked(r);
        await r.G.ExplorerBackAsync();
        r.Host.Advance(300000);
        Assert.Equal(asked, Asked(r));

        var test = new Rig(test: true);
        test.P.Answer("taskbar", "{\"autohide\":true}");
        await test.G.ApplyLiveAsync();
        asked = Asked(test);
        await test.G.ExplorerBackAsync();
        Assert.Equal(asked, Asked(test));
    }

    [Fact]
    public void R19_item6_the_taskbar_pip_rule_skips_the_start_gap_the_put_back_and_test_runs()
    {
        var live = ShellState.Initial(ShellMode.Live, BarEdge.Bottom);
        Assert.False(TaskbarProblem.Showing(null));
        Assert.False(TaskbarProblem.Showing(live));                                                                  // not started yet
        Assert.True(TaskbarProblem.Showing(live with { Taskbar = new TaskbarPiece(false, false, "refused") }));
        Assert.False(TaskbarProblem.Showing(live with { Taskbar = new TaskbarPiece(true, false, "auto-hide") }));
        Assert.False(TaskbarProblem.Showing(live with { Taskbar = new TaskbarPiece(false, false, "put back", PutBack: true) }));
        Assert.False(TaskbarProblem.Showing(ShellState.Initial(ShellMode.Test, BarEdge.Bottom) with { Taskbar = new TaskbarPiece(false, false, "refused") }));
        var r = new Rig();
        r.Hub.Set(s => s with { Taskbar = new TaskbarPiece(true, false, "auto-hide") });
        r.G.MarkRestored("asked to quit");
        Assert.True(r.S.Taskbar.PutBack);
        Assert.False(TaskbarProblem.Showing(r.S));   // the quit's put-back used to flash "Windows would not let Mantle hide its taskbar"
    }

    [Fact]
    public async Task SAFE003_SAFE004_a_refused_tbhide_climbs_the_ladder_and_stops_once_quitting()
    {
        var r = new Rig();
        r.P.Answer("tbhide", "{\"applied\":false,\"reason\":\"Explorer said no\"}");
        await r.G.ApplyTbHideAsync(fresh: true);
        Assert.False(r.S.TbHide.Applied);
        Assert.Contains("trying again in 1 s (attempt 2)", r.S.TbHide.Reason);
        for (int i = 0; i < 10; i++) { r.Host.Advance(1000); await Task.Yield(); }
        Assert.Contains("trying again in 2 s", r.S.TbHide.Reason);
        Assert.Equal(11, r.G.TbHideTries);
        Assert.Equal(1000, ShellGuard.TbHideRetryMs[9]);
        Assert.Equal(120000, ShellGuard.TbHideRetryMs[^1]);
        await r.G.RestoreAsync("quit");
        Assert.False(r.G.TbHideRetrying);
        int calls = r.P.Calls.Count(c => c.Verb == "tbhide");
        r.Host.Advance(300000);
        Assert.Equal(calls, r.P.Calls.Count(c => c.Verb == "tbhide"));
        var test = new Rig(test: true);
        test.P.Answer("tbhide", "{\"applied\":false}");
        await test.G.ApplyTbHideAsync(true);
        Assert.False(test.G.TbHideRetrying);   // never in a test run without --test-tbhide
    }

    [Fact]
    public async Task BAR155_a_new_sidecar_takes_the_shell_again_but_never_after_Windows_was_put_back()
    {
        var r = new Rig();
        r.P.Answer("taskbar", "{\"autohide\":true,\"wasAutohide\":false}").Answer("edgeclip", "{\"applied\":true}").Answer("tbhide", "{\"applied\":true}");
        Assert.True(await r.G.SidecarReadyAsync());
        int once = r.P.Calls.Count;
        Assert.True(await r.G.SidecarReadyAsync());   // it crashed and came back: everything is asked for again
        Assert.Equal(once * 2, r.P.Calls.Count);
        await r.G.RestoreAsync("the tray menu asked for it");
        int after = r.P.Calls.Count;
        Assert.False(await r.G.SidecarReadyAsync());  // false: the features and the Win key are not armed either
        Assert.Equal(after, r.P.Calls.Count);
        Assert.Contains(r.Log, l => l.Contains("Mantle is paused (Windows was put back), so nothing of Windows' was changed"));
    }

    [Fact]
    public async Task SAFE005_SAFE010_SAFE013_restore_releases_in_order_verifies_and_marks_every_piece()
    {
        var r = new Rig();
        r.P.Answer("edgeclip", "{}").Answer("tbhide", "{\"reason\":\"region cleared\"}").Answer("taskbar", "{\"restored\":true,\"state\":0}").Answer("hotkey", "{}");
        await r.G.RestoreAsync("Mantle was asked to quit");
        Assert.Equal(new[] { "edgeclip", "tbhide", "taskbar", "hotkey" }, r.P.Calls.Select(c => c.Verb).ToArray());
        Assert.Contains("\"on\":false", r.P.Calls[1].ArgsJson);
        // lane r17-wintap: the restore turns the Win tap (and every other hook use) off, whatever the start asked
        Assert.Contains("\"winTap\":false", r.P.Calls[3].ArgsJson);
        Assert.Contains("\"altTab\":false", r.P.Calls[3].ArgsJson);
        Assert.Contains("\"chords\":[]", r.P.Calls[3].ArgsJson);
        Assert.Equal("the Windows taskbar is back the way you had it: Mantle was asked to quit", r.S.Taskbar.Reason);
        Assert.StartsWith("the app bar is gone", r.S.Workarea.Reason);
        Assert.StartsWith("the desktop layer is detached", r.S.Desktop.Reason);
        Assert.StartsWith("the Win key opens the Windows Start menu again", r.S.Hotkey.Reason);
        Assert.Contains(r.Log, l => l.Contains("restored: no app bar was registered; taskbar auto-hide back to always visible; verified"));
        Assert.Equal(new[] { "Mantle was asked to quit" }, r.Stopped);
        var never = new Rig();
        never.P.Answer("edgeclip", "{}").Answer("tbhide", "{}").Answer("taskbar", "{\"restored\":false,\"changedByUs\":false}").Answer("hotkey", "{}");
        await never.G.RestoreAsync("quit");
        Assert.Contains(never.Log, l => l.Contains("taskbar auto-hide left as it was (Mantle never changed it)"));
        var bad = new Rig();
        bad.P.Answer("edgeclip", "{}").Answer("tbhide", "{}").Answer("taskbar", "{\"restored\":false,\"state\":1}").Answer("hotkey", "{}");
        await bad.G.RestoreAsync("quit");
        Assert.Contains("NOT back to auto-hide", bad.S.Taskbar.Reason);
        Assert.EndsWith("Run this and Windows comes back: RECOVER", bad.S.Taskbar.Reason);
    }

    [Fact]
    public async Task SAFE011_SAFE012_a_test_run_restores_nothing_and_a_blocked_sidecar_runs_the_script()
    {
        var t = new Rig(test: true);
        await t.G.RestoreAsync("test quit");
        Assert.Empty(t.P.Calls);
        Assert.Equal("test mode: nothing was changed, so there is nothing to restore", t.S.Taskbar.Reason);
        Assert.Single(t.Stopped);
        var b = new Rig { Blocked = "the sidecar is not answering" };
        await b.G.RestoreAsync("quit");
        Assert.Equal(1, b.ScriptRuns);
        Assert.Contains("tools/restore-windows.ps1 put Windows back and verified it", b.S.Taskbar.Reason);
        var f = new Rig { Blocked = "gone", ScriptOk = false };
        await f.G.RestoreAsync("quit");
        Assert.Contains("did not finish cleanly (exit 1)", f.S.Taskbar.Reason);
        Assert.Contains(f.Log, l => l.Contains("RESTORE NOT VERIFIED. Run this, and if it still looks wrong add -RestartExplorer"));
    }

    [Fact]
    public void SAFE006_SAFE014_SAFE015_the_sidecars_own_words_set_state()
    {
        var r = new Rig();
        r.P.Raise("taskbar", "{\"hidden\":true}");
        Assert.Contains("old shape", r.S.Taskbar.Reason);
        Assert.Contains("Mantle.Sidecar.exe next to MantleNative.exe is older", r.S.Taskbar.Reason);
        r.P.Raise("tbhide", "{\"applied\":true,\"reason\":\"re-applied\",\"guard\":\"pid 9\"}");
        Assert.Equal("re-applied; guard pid 9", r.S.TbHide.Reason);
        r.P.Raise("edgeclip", "{\"applied\":false,\"reason\":\"a fullscreen app took the cursor\"}");
        Assert.Contains("the 2 px edge clip is not in force", r.S.EdgeClip.Reason);
        r.P.Raise("restore", "{\"done\":true,\"detail\":\"auto-hide back\"}");
        Assert.Contains("the sidecar put Windows back on its way out: auto-hide back", r.S.Taskbar.Reason);
        r.P.Raise("died", "{\"code\":0}");
        Assert.Contains("the sidecar restored Windows and then exited (code 0)", r.S.Taskbar.Reason);
        var d = new Rig();
        d.P.Raise("died", "{\"code\":3221225477}");
        Assert.Contains("without confirming it put Windows back. Run this and Windows comes back: RECOVER", d.S.Taskbar.Reason);
        var t = new Rig(test: true);
        t.P.Raise("restore", "{\"done\":true,\"detail\":\"nothing\"}");
        Assert.StartsWith("test mode: the Windows taskbar was left exactly as it is", t.S.Taskbar.Reason);
    }

    [Fact]
    public void SAFE016_while_the_sidecar_is_down_every_piece_says_what_windows_does_instead()
    {
        var r = new Rig();
        r.Hub.Set(s => s with { EdgeClip = new EdgeClipPiece(true, true, "x"), TbHide = new TbHidePiece(true, true, "y") });
        r.P.SetStatus(PlatformState.Down, "sidecar gave up");
        Assert.Equal("the Windows taskbar is untouched and still where you put it: sidecar gave up", r.S.Taskbar.Reason);
        Assert.StartsWith("Mantle's bar is not registered as an app bar", r.S.Workarea.Reason);
        Assert.StartsWith("the Win key still opens the Windows Start menu", r.S.Hotkey.Reason);
        Assert.Equal(new TrayPiece(false, "cannot read the notification area: sidecar gave up", false, ShellState.NotStartedYet), r.S.Tray);   // the bar has said nothing yet
        Assert.False(r.S.EdgeClip.Applied);
        Assert.StartsWith("the Windows taskbar is visible again (the sidecar's guard clears its region", r.S.TbHide.Reason);
    }

    [Fact]
    public void SAFE016_the_bars_own_watch_on_the_taskbar_goes_on_while_the_sidecar_is_down()
    {
        var r = new Rig();
        r.Hub.Set(s => s with { Tray = new TrayPiece(true, "3 notification-area items", true, "watching") });
        r.P.SetStatus(PlatformState.Down, "sidecar gave up");
        Assert.Equal(new TrayPiece(false, "cannot read the notification area: sidecar gave up", true, "watching"), r.S.Tray);
        r = new Rig();
        r.Hub.Set(s => s with { Tray = new TrayPiece(true, "", false, "the bar gave up after 20 raises") });
        r.P.SetStatus(PlatformState.Down, "sidecar gave up");
        Assert.False(r.S.Tray.Watch); Assert.Equal("the bar gave up after 20 raises", r.S.Tray.WatchReason);   // the bar's own bad word stays too
    }

    [Fact]
    public void SAFE038_a_held_lock_is_electron_running_and_a_leftover_0_byte_lockfile_is_not()
    {
        using var d = new TestDir("lock");
        string file = d.Write("lockfile", "");
        Assert.Equal(LockState.Stale, TwoShells.ProbeLock(file).State);
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.Read)) {   // how Chromium holds it
            Assert.Equal(LockState.Held, TwoShells.ProbeLock(file).State);
            Assert.Equal(LockState.Held, TwoShells.Probe(d.Path, null).Lock);
        }
        Assert.Equal(LockState.Stale, TwoShells.Probe(d.Path, null).Lock);
        Assert.Equal(LockState.Absent, TwoShells.ProbeLock(Path.Combine(d.Path, "none")).State);
        Assert.Equal(0, new FileInfo(file).Length);   // the probe never wrote it
        var none = new ShellStateNote(false, false, null, null, null);
        Assert.Null(TwoShells.Verdict(new TwoShells.Facts(LockState.Stale, Array.Empty<int>(), none, false, null)));
        Assert.Contains("could not be checked", TwoShells.Verdict(new TwoShells.Facts(LockState.Unknown, Array.Empty<int>(), none, false, null, "its lock file could not be checked (X)"))!);
    }

    [Fact]
    public void SAFE038_one_write_gate_refuses_the_users_files_while_electron_holds_its_lock()
    {
        using var d = new TestDir("gate");
        string lockFile = d.Write("lockfile", "");
        var live = DataPaths.Resolve(LaunchArgs.Parse(new[] { "--live" }), n => n == "APPDATA" ? d.Path : null, Path.GetTempPath());
        double now = 0;
        var other = TwoShells.OtherShell(() => TwoShells.Probe(Path.Combine(d.Path, "mantle"), null), () => now, TimeSpan.FromSeconds(3));
        Directory.CreateDirectory(Path.Combine(d.Path, "mantle"));
        string elock = Path.Combine(d.Path, "mantle", "lockfile");
        File.WriteAllText(elock, "");
        var gate = WriteGate.For(live, LaunchArgs.Parse(new[] { "--live" }), other);
        string theme = Path.Combine(live.DataRoot, "theme.json");
        Assert.Null(gate.Refusal(theme));                     // a leftover lockfile: native is the only shell
        using (new FileStream(elock, FileMode.Open, FileAccess.ReadWrite, FileShare.Read)) {
            Assert.Null(gate.Refusal(theme));                 // cached for 3 s
            now = 3000;
            Assert.Contains("Electron Mantle is running (its single-instance lock is held", gate.Refusal(theme));
        }
        now = 6000;
        Assert.Null(gate.Refusal(theme));
        Assert.Null(typeof(DataPaths).Assembly.GetType("Mantle.Core.Safety.WriteGate"));   // no second gate in Safety
    }

    [Fact]
    public void SAFE023_a_crash_is_told_once_over_starts_and_again_when_that_could_not_be_written()
    {
        using var d = new TestDir("told");
        var log = new List<string>();
        var gate = WriteGate.Scratch(d.Path);
        Supervisor New(WriteGate g, bool off = false) => new(new SupervisorOptions {
            DataRoot = d.Path, Files = new SafeFile(g), Host = new ManualScheduler(), SidecarExe = d.Write("Mantle.Sidecar.exe", "x"), ExePath = @"C:\n\MantleNative.exe",
            Argv = new[] { "--live" }, Live = true, NoSupervise = off, Pid = 1, Alive = _ => true, Log = log.Add, Now = () => 100_000,
            Spawn = (e, a, line, ex) => new Child(7),
        });
        Assert.Null(New(gate, off: true).TakeNotice(90_000, true, _ => "09:41"));   // recovery off: no record, no pop-up
        var one = New(gate); one.Start();
        Assert.Equal("Mantle restarted after a crash", one.TakeNotice(90_000, true, _ => "09:41")!.Value.Title);
        Assert.Null(one.TakeNotice(90_000, true, _ => "09:41"));
        var two = New(gate); two.Start();
        Assert.Null(two.TakeNotice(90_000, true, _ => "09:41"));                    // the next start carries it on
        File.SetAttributes(Path.Combine(d.Path, Supervisor.MainFile), FileAttributes.ReadOnly);
        try { Assert.NotNull(two.TakeNotice(95_000, false, _ => "09:42")); }
        finally { File.SetAttributes(Path.Combine(d.Path, Supervisor.MainFile), FileAttributes.Normal); }
        Assert.Contains(log, l => l.Contains("so the next start says it again"));
        var three = New(gate); three.Start();
        Assert.NotNull(three.TakeNotice(95_000, false, _ => "09:42"));
    }

    [Fact]
    public async Task SAFE020_SAFE021_SAFE024_the_supervisor_record_names_native_and_stands_down_first()
    {
        using var d = new TestDir("sup");
        string exe = d.Write("Mantle.Sidecar.exe", "x");
        var host = new ManualScheduler();
        var spawned = new List<IReadOnlyList<string>>();
        Action<string>? say = null; Action<int?>? exit = null;
        bool alive = true;
        var log = new List<string>();
        var sup = new Supervisor(new SupervisorOptions {
            DataRoot = d.Path, Files = new SafeFile(WriteGate.Scratch(d.Path)), Host = host, SidecarExe = exe, ExePath = @"C:\n\MantleNative.exe",
            Argv = new[] { "--live" }, Live = true, Pid = 4242, Alive = _ => alive, Log = log.Add, Now = () => 1000,
            Spawn = (e, a, line, ex) => { spawned.Add(a); say = line; exit = ex; return new Child(7); },
        });
        Assert.Equal((false, "test instance (crash recovery is opt-in there: --supervise)"), Supervisor.Wanted(false, true, false, false));
        Assert.True(Supervisor.Wanted(false, true, true, false).On);
        Assert.False(Supervisor.Wanted(true, false, false, true).On);
        var st = sup.Start();
        Assert.True(st.On);
        Assert.Equal(new[] { "--supervise=4242", "--supervise-dir=" + d.Path, "--supervise-detach" }, spawned[0]);
        var rec = JsonDocument.Parse(File.ReadAllText(Path.Combine(d.Path, Supervisor.MainFile))).RootElement;
        Assert.Equal(@"C:\n\MantleNative.exe", rec.GetProperty("exe").GetString());
        Assert.Equal(JsonValueKind.Null, rec.GetProperty("standDown").ValueKind);
        say!("{\"supervisor\":99,\"detached\":true}");
        exit!(0);
        Assert.Equal(99, sup.WatcherPid);
        Assert.Equal("detached", sup.Via);
        alive = false;
        for (int i = 0; i < 4; i++) { host.Advance(10000); say!("{\"supervisor\":" + (100 + i) + ",\"detached\":true}"); }
        Assert.Contains(log, l => l.Contains("crash recovery is OFF") && l.Contains("stopped 3 times in 10 minutes"));
        var down = sup.StandDown("Mantle was asked to quit");
        Assert.Equal((true, "record"), down);
        rec = JsonDocument.Parse(File.ReadAllText(Path.Combine(d.Path, Supervisor.MainFile))).RootElement;
        Assert.Equal("Mantle was asked to quit", rec.GetProperty("standDown").GetProperty("why").GetString());
        await Task.CompletedTask;
    }

    sealed class SupRig : IDisposable
    {
        public readonly TestDir D = new("sup2");
        public readonly ManualScheduler Host = new();
        public readonly List<Action<string>> Say = new();
        public readonly List<Action<int?>> Exit = new();
        public readonly List<string> Log = new();
        public readonly List<int> Killed = new();
        public readonly Supervisor Sup;
        public string Exe => Path.Combine(D.Path, "Mantle.Sidecar.exe");
        long _t = 1000;
        public SupRig(ISidecarProcs? procs = null)
        {
            string exe = D.Write("Mantle.Sidecar.exe", "x");
            Sup = new Supervisor(new SupervisorOptions {
                DataRoot = D.Path, Files = new SafeFile(WriteGate.Scratch(D.Path)), Host = Host, SidecarExe = exe, ExePath = @"C:\n\MantleNative.exe",
                Argv = new[] { "--live" }, Live = true, Pid = 4242, Alive = _ => true, LockFree = _ => false, Kill = Killed.Add, Log = Log.Add, Now = () => _t++, Procs = procs,
                Spawn = (_, _, line, ex) => { Say.Add(line); Exit.Add(ex); return new Child(6 + Say.Count); },
            });
            Assert.True(Sup.Start().On);
        }
        /// From here on the record cannot be written: a folder stands where its file was.
        public void BlockRecord() { string f = Path.Combine(D.Path, Supervisor.MainFile); File.Delete(f); Directory.CreateDirectory(f); File.WriteAllText(Path.Combine(f, "x"), "x"); }
        public void Dispose() => D.Dispose();
    }

    [Fact]
    public void SC100_a_supervisor_that_could_not_leave_the_tree_says_why_and_its_exit_starts_a_new_one()
    {
        using var r = new SupRig();
        r.Say[0]("{\"supervisor\":7,\"detached\":false,\"why\":\"made-up reason\"}");
        Assert.Contains(r.Log, l => l.Contains("could not move out of Mantle's process tree (made-up reason)"));
        Assert.DoesNotContain(r.Log, l => l.Contains("no readable answer"));
        Assert.Equal((7, "spawned"), (r.Sup.WatcherPid, r.Sup.Via));
        r.Host.Advance(60_000);
        Assert.Single(r.Say);
        r.Exit[0](3);
        Assert.Equal(2, r.Say.Count);
        Assert.Contains(r.Log, l => l.Contains("it exited (code 3); starting a new one"));
    }

    [Fact]
    public void SC100_one_that_was_already_watching_is_adopted_and_said_so()
    {
        using var r = new SupRig();
        r.Say[0]("{\"supervisor\":55,\"detached\":true,\"existing\":true}");
        r.Exit[0](0);
        r.Host.Advance(60_000);
        Assert.Single(r.Say);
        Assert.Equal((55, "detached"), (r.Sup.WatcherPid, r.Sup.Via));
        Assert.Contains(r.Log, l => l.Contains("supervisor pid 55") && l.Contains("as it already did"));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1]")]
    [InlineData("{\"supervisor\":\"7\",\"detached\":true}")]
    [InlineData("{\"supervisor\":0,\"detached\":true}")]
    public void SC112_an_answer_that_cannot_be_read_is_said_once_without_its_text_and_the_launcher_stays_watched(string line)
    {
        using var r = new SupRig();
        r.Say[0](line);
        Assert.Contains(r.Log, l => l.Contains("no readable answer") && !l.Contains(line));
        Assert.True(r.Sup.On);
        r.Exit[0](1);
        Assert.Equal(2, r.Say.Count);
        r.Say[1](line);
        Assert.Single(r.Log, l => l.Contains("no readable answer"));
    }

    [Fact]
    public void SC112_a_late_answer_is_taken_and_no_second_supervisor_is_started()
    {
        using var r = new SupRig();
        r.Host.Advance(20_000);
        Assert.Single(r.Log, l => l.Contains("has not answered --supervise-detach in 5 s"));
        r.Say[0]("{\"supervisor\":99,\"detached\":true}");
        r.Exit[0](0);
        r.Host.Advance(20_000);
        Assert.Single(r.Say);
        Assert.Equal(99, r.Sup.WatcherPid);
    }

    [Fact]
    public void SC112_an_exit_heard_before_the_answer_waits_3_s_for_it()
    {
        using (var r = new SupRig()) {
            r.Exit[0](0);
            Assert.Single(r.Say);
            r.Host.Advance(2900);
            r.Say[0]("{\"supervisor\":99,\"detached\":true}");
            r.Host.Advance(20_000);
            Assert.Single(r.Say);
            Assert.Equal(99, r.Sup.WatcherPid);
        }
        using (var r = new SupRig()) {
            r.Exit[0](5);
            r.Host.Advance(3000);
            Assert.Equal(2, r.Say.Count);
            Assert.Contains(r.Log, l => l.Contains("it exited (code 5) before it said which process watches; starting a new one"));
            r.Say[0]("{\"supervisor\":99,\"detached\":true}");   // the first one's words come too late to count
            r.Exit[0](5);
            Assert.Equal(8, r.Sup.WatcherPid);
        }
    }

    /// <summary>A made-up process list: nothing real is read or ended.</summary>
    sealed class MadeUpProcs : ISidecarProcs
    {
        public sealed class P : ISidecarProc
        {
            public string? Exe { get; init; }
            public string? CommandLine { get; init; }
            public bool Refuses, Throws;
            public int Ended, Open;
            public bool End() { if (Throws) throw new InvalidOperationException("raw words"); if (Refuses) return false; Ended++; return true; }
            public void Dispose() => Open--;
        }
        public readonly Dictionary<int, P?> List = new();
        public readonly List<string> Asked = new();
        public bool NoList;
        public IReadOnlyList<int> Named(string fileName) { Asked.Add(fileName); return NoList ? throw new InvalidOperationException("raw words") : List.Keys.ToArray(); }
        public ISidecarProc? Open(int pid) { var p = List[pid]; if (p != null) p.Open++; return p; }
        public P Add(int pid, string? exe, string? line) { var p = new P { Exe = exe, CommandLine = line }; List[pid] = p; return p; }
    }

    [Fact]
    public void SC100_a_failed_stand_down_ends_only_the_sidecar_program_that_watches_exactly_this_process()
    {
        var m = new MadeUpProcs();
        using var r = new SupRig(m);
        string e = r.Exe, q = "\"" + e + "\" ";
        var mine = m.Add(50, e.ToUpperInvariant(), q + "--supervise=4242 --user-data=x");
        var last = m.Add(51, e, q + "--user-data=\"a b\" \"--supervise=4242\"");
        var left = new[] {
            m.Add(60, e, q + "--supervise=42421"),                               // a longer number
            m.Add(61, e, q + "--supervise=77"),                                  // the next Mantle's, or another one's
            m.Add(62, e, q + "--live"),                                          // a sidecar at work
            m.Add(63, e, q + "\"--say=x --supervise=4242\""),                    // the words inside another argument
            m.Add(64, @"C:\other\Mantle.Sidecar.exe", q + "--supervise=4242"),   // the same name somewhere else
            m.Add(65, null, q + "--supervise=4242"),
            m.Add(66, e, null),
            m.Add(4242, e, q + "--supervise=4242"),                              // never this process itself
        };
        m.List[67] = null;                                                       // Windows would not open it
        r.Sup.StandDown("written: nothing is looked for");
        Assert.Empty(m.Asked);
        r.BlockRecord();
        Assert.Equal((true, "kill"), r.Sup.StandDown("x"));
        Assert.Equal((1, 1), (mine.Ended, last.Ended));
        Assert.All(left, p => Assert.Equal(0, p.Ended));
        Assert.All(m.List.Values, p => Assert.Equal(0, p?.Open ?? 0));
        Assert.Equal(new[] { "Mantle.Sidecar.exe" }, m.Asked);
        foreach (int pid in new[] { 65, 66, 67 }) Assert.Single(r.Log, l => l.Contains($"process {pid} ") && l.EndsWith("left alone"));
        Assert.DoesNotContain(r.Log, l => l.Contains(r.D.Path));
    }

    [Fact]
    public void SC100_a_copy_that_was_still_starting_is_found_later_and_nothing_goes_on_after_that()
    {
        var m = new MadeUpProcs { NoList = true };
        using var r = new SupRig(m);
        r.Sup.LastLook();
        Assert.Empty(m.Asked);                                                   // no failed stand-down: never a look
        r.BlockRecord();
        Assert.Equal((true, "kill"), r.Sup.StandDown("x"));
        Assert.Contains(r.Log, l => l.Contains("could not be looked for (InvalidOperationException)"));
        m.NoList = false;
        var refuses = m.Add(70, r.Exe, "s --supervise=4242"); refuses.Refuses = true;
        var throws = m.Add(71, r.Exe, "s --supervise=4242"); throws.Throws = true;
        var late = m.Add(72, r.Exe, "s --supervise=4242");
        r.Host.Advance(799);
        Assert.Equal(0, late.Ended);
        r.Host.Advance(1);
        Assert.Equal(1, late.Ended);
        Assert.Contains(r.Log, l => l.Contains("(pid 70) was NOT stopped"));
        Assert.Contains(r.Log, l => l.Contains("process 71 could not be checked"));
        m.List.Clear();
        r.Sup.StandDown("a second time");
        int looks = m.Asked.Count;
        r.Host.Advance(60_000);
        Assert.Equal(looks + 1, m.Asked.Count);                                  // the 3.3 s one; the second call armed no more
        r.Sup.LastLook();
        Assert.Equal(looks + 2, m.Asked.Count);
        Assert.DoesNotContain(r.Log, l => l.Contains("raw words"));
    }

    [Fact]
    public void SC103_a_stand_down_that_cannot_be_written_stops_the_launcher_and_the_copy_it_names_later()
    {
        using var r = new SupRig();
        r.BlockRecord();
        Assert.Equal((true, "kill"), r.Sup.StandDown("Mantle was asked to quit"));
        Assert.Equal(new[] { 7 }, r.Killed);
        r.Say[0]("{\"supervisor\":99,\"detached\":true}");
        Assert.Equal(new[] { 7, 99 }, r.Killed);
        r.Exit[0](1);
        r.Host.Advance(60_000);
        Assert.Single(r.Say);
    }

    sealed class Child : ISupervisorChild { public Child(int pid) { Pid = pid; } public int Pid { get; } }

    [Fact]
    public void CORE028_session_end_answers_yes_once_and_ending_runs_the_one_shutdown()
    {
        var log = new List<string>(); var downs = new List<string>(); double now = 0;
        var se = new SessionEnd(log.Add, downs.Add, () => now);
        Assert.True(se.Query(SessionEnd.ENDSESSION_LOGOFF));
        Assert.True(se.Query(SessionEnd.ENDSESSION_LOGOFF));
        Assert.Single(log);
        Assert.True(se.HoldReloads);
        now = 61000;
        Assert.False(se.HoldReloads);
        se.End(true, SessionEnd.ENDSESSION_LOGOFF | SessionEnd.ENDSESSION_CRITICAL);
        Assert.Equal(new[] { "Windows is ending the session (critical, logoff)" }, downs);
        se.End(true, 0);
        Assert.Equal("Windows is ending the session (shutdown or restart)", downs[1]);
    }

    [Fact]
    public void CORE007_second_launch_probes_route_only_in_a_test_instance()
    {
        Assert.Equal((SecondAsk.Quit, (string?)null), SecondLaunch.Route(new[] { "x.exe", "--quit" }, false));
        Assert.Equal((SecondAsk.Open, "wallpapers"), SecondLaunch.Route(new[] { "--open=wallpapers" }, false));
        Assert.Equal(SecondAsk.Plain, SecondLaunch.Route(new[] { "--test-tray" }, false).Ask);
        Assert.Equal(SecondAsk.Tray, SecondLaunch.Route(new[] { "--test-tray" }, true).Ask);
        Assert.Equal((SecondAsk.Tray, "launcher"), SecondLaunch.Route(new[] { "--test-tray=launcher" }, true));
        Assert.Equal(SecondAsk.Report, SecondLaunch.Route(new[] { "--test-report" }, true).Ask);
        Assert.Equal((SecondAsk.Chord, "Win+V"), SecondLaunch.Route(new[] { "--test-chord=Win+V" }, true));
        Assert.Equal((SecondAsk.Key, "VolumeUp"), SecondLaunch.Route(new[] { "--test-key=VolumeUp" }, true));
        Assert.Equal((SecondAsk.Memory, "asked"), SecondLaunch.Route(new[] { "--test-memory=" }, true));
        Assert.Equal((SecondAsk.Click, "start"), SecondLaunch.Route(new[] { "--test-click=start" }, true));
        Assert.Equal(SecondAsk.Crash, SecondLaunch.Route(new[] { "--test-crash" }, true).Ask);
        Assert.Equal(SecondAsk.Unload, SecondLaunch.Route(new[] { "--test-unload" }, true).Ask);
    }

    [Fact]
    public void LOG015_LOG016_every_state_change_is_broadcast_and_replayed_on_subscribe()
    {
        var hub = new ShellStateHub(ShellState.Initial(ShellMode.Test, BarEdge.Bottom));
        var events = new EventHub(_ => { });
        var log = new List<string>(); int tray = 0;
        using var b = new StateBroadcast(hub, events, log.Add, () => tray++);
        var seen = new List<ShellState>();
        using var sub = events.Subscribe<ShellState>("state", seen.Add);
        Assert.Single(seen);                                   // replay on subscribe
        Assert.Same(hub.Current, seen[0]);
        hub.Set(s => s with { Taskbar = new TaskbarPiece(false, null, "changed") });
        Assert.Equal(2, seen.Count);
        Assert.Equal(1, tray);
        Assert.Equal("changed", seen[1].Taskbar.Reason);
        Assert.False(events.HasReplay("no-such-name"));        // unknown name: {has:false}
    }

    [Fact]
    public void LOG015_the_log_gets_the_whole_problem_list_once_and_then_only_what_changed()
    {
        var hub = new ShellStateHub(ShellState.Initial(ShellMode.Test, BarEdge.Bottom));
        var log = new List<string>();
        using var b = new StateBroadcast(hub, new EventHub(_ => { }), log.Add);
        hub.Set(s => s with { Desktop = s.Desktop with { Attached = false, Reason = "one" } });
        Assert.Contains("desktop layer: one", Assert.Single(log));
        Assert.Contains("window glass: ", log[0]);                          // the whole list, once
        hub.Set(s => s with { Taskbar = s.Taskbar with { Reason = "not on the list in a test run" } });
        Assert.Single(log);                                                 // nothing new in the list: no line
        hub.Set(s => s with { Desktop = s.Desktop with { Reason = "two" } });
        int left = ShellStateHub.Problems(hub.Current).Count;
        Assert.Equal($"mantle: mantle-native: state: desktop layer: two ({left} not working in all)", log[1]);
        hub.Set(s => s with { Desktop = s.Desktop with { Attached = true, Reason = "" } });
        Assert.Equal($"mantle: mantle-native: state: desktop layer: working now ({left - 1} not working in all)", log[2]);
        Assert.Equal("mantle-native: state: everything Mantle manages is working", ShellStateHub.ProblemChange(ShellStateHub.Problems(hub.Current), Array.Empty<Problem>()));
    }

    [Fact]
    public void SC_iconDiff_lists_get_their_icons_back_in_place_and_a_miss_is_counted()
    {
        var c = new WindowIconCache();
        var first = c.Full(JsonDocument.Parse("{\"ev\":\"windows\",\"iconDiff\":true,\"list\":[{\"hwnd\":1,\"title\":\"a\",\"icon\":\"data:A\",\"iconFrom\":\"exe\"}]}").RootElement);
        Assert.Empty(first.Missed);
        var next = c.Full(JsonDocument.Parse("{\"ev\":\"windows\",\"iconDiff\":true,\"list\":[{\"hwnd\":1,\"title\":\"b\",\"iconFrom\":\"exe\"},{\"hwnd\":2,\"title\":\"c\"}]}").RootElement);
        Assert.Equal("{\"ev\":\"windows\",\"list\":[{\"hwnd\":1,\"title\":\"b\",\"icon\":\"data:A\",\"iconFrom\":\"exe\"},{\"hwnd\":2,\"title\":\"c\",\"icon\":null}]}", next.Message.GetRawText());
        Assert.Equal(new[] { "2" }, next.Missed);
        c.Fill(JsonDocument.Parse("[{\"hwnd\":2,\"icon\":\"data:C\"}]").RootElement, next.Missed);
        var third = c.Full(JsonDocument.Parse("{\"ev\":\"windows\",\"iconDiff\":true,\"list\":[{\"hwnd\":2}]}").RootElement);
        Assert.Contains("data:C", third.Message.GetRawText());
        Assert.Equal(1, c.Count);                              // a closed window's icon goes with it
        c.Reset();
        Assert.Equal(0, c.Count);
    }

    [Fact]
    public async Task GEN_the_generated_catalog_registers_the_host_and_feature_commands_without_reflection()
    {
        Assert.Contains(Catalogs.Commands, x => x.Name == "state.get" && x.Owner == "HostCommands" && !x.Static);
        Assert.Contains(Catalogs.Commands, x => x.Name == "features.list" && x.Owner == "FeatureCommands");
        var hub = new ShellStateHub(ShellState.Initial(ShellMode.Test, BarEdge.Bottom));
        var quits = new List<string>();
        var bus = new CommandBus();
        using (Catalogs.Register(bus, new HostCommands(hub, _ => Task.CompletedTask, quits.Add, () => "asked"))) {
            Assert.True(bus.Has("shell.quit"));
            var r = await bus.CallAsync("shell.quit", null, "the tray");
            Assert.True(r.Ok);
            Assert.Equal("Mantle was asked to quit (the tray)", quits.Single());
            var dup = Assert.Throws<SaidException>(() => Catalogs.Register(bus, new HostCommands(hub, _ => Task.CompletedTask, quits.Add, () => "")));
            Assert.Contains("already registered by host", dup.Message);
            Assert.True(bus.Has("state.get"));                 // a refused batch leaves the first one whole
        }
        Assert.False(bus.Has("shell.quit"));
        Assert.NotNull(Catalogs.Features);
    }

    [Fact]
    public void LOG001_the_log_file_is_appended_with_a_blank_line_between_runs_and_every_line_reaches_the_terminal()
    {
        using var d = new TestDir("tee");
        string file = Path.Combine(d.Path, "sub", "native.log");
        var said = new List<string>();
        using (var a = new Mantle.Core.Logging.MantleLog(file, new Mantle.Core.Logging.LogOptions { Echo = said.Add })) { a.Start("===== run 1"); a.Line("one"); }
        using (var b = new Mantle.Core.Logging.MantleLog(file, new Mantle.Core.Logging.LogOptions { Echo = said.Add })) { b.Start("===== run 2"); b.Line("two"); }
        var lines = File.ReadAllLines(file);
        Assert.Contains(lines, l => l.EndsWith("===== run 1"));
        Assert.Contains("", lines);                            // the blank line between runs
        Assert.Contains(lines, l => l.EndsWith("mantle-native: two"));
        Assert.Equal(4, said.Count);
        Assert.EndsWith("mantle-native: one", said[1]);
    }

    [Fact]
    public void DEV6_the_native_build_names_its_own_fix_never_npm()
    {
        Assert.DoesNotContain("npm", PlatformWords.Rebuild);
        Assert.DoesNotContain("npm", PlatformWords.KeepsStopping);
        Assert.Contains(@"sidecar\bin\Mantle.Sidecar.exe", PlatformWords.Rebuild);
    }
}
