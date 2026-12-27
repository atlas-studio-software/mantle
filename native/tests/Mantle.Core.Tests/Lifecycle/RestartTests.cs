using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Lifecycle;
using Mantle.Core.Platform;
using Mantle.Core.State;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

/// CORE-030, 031: Restart Mantle, with a made-up next Mantle. No process is started here.
public class RestartTests
{
    sealed class Next : INextMantle
    {
        public readonly TaskCompletionSource<string?> Said = new();
        public int Stops, Disposed;
        public int Pid => 77;
        public Task<string?> WaitingAsync(TimeSpan limit) => Said.Task;
        public void Stop() => Stops++;
        public void Dispose() => Disposed++;
    }

    sealed class Rig
    {
        public readonly List<string> Log = new(), Quits = new();
        public readonly List<(string Exe, IReadOnlyList<string> Args)> Starts = new();
        public readonly List<Next> Nexts = new();
        public bool Down, Paused, FileThere = true;
        public Exception? Refuse;
        public string? Exe = @"C:\made-up\MantleNative.exe";
        public readonly Restarter R;
        public Rig(params string[] argv) => R = new Restarter(new RestartOptions {
            ExePath = Exe, Exists = _ => FileThere, Argv = argv, Pid = 40, Started = 1234, ShuttingDown = () => Down, Paused = () => Paused,
            Start = (exe, args, _) => { if (Refuse != null) throw Refuse; Starts.Add((exe, args)); var n = new Next(); Nexts.Add(n); return n; },
            Quit = Quits.Add, Log = Log.Add,
        });
    }

    static LaunchArgs Next_args(Rig r) => LaunchArgs.Parse(r.Starts[^1].Args);

    [Theory]
    [InlineData("--live", "--log=C:\\made up\\native.log")]
    [InlineData("--test", "--profile-name=lane", "--theme=dark")]
    public async Task The_next_one_gets_the_same_arguments_and_waits_before_this_one_quits(params string[] argv)
    {
        var r = new Rig(argv);
        var t = r.R.RestartAsync("asked (the tray)");
        Assert.Single(r.Starts);
        Assert.Empty(r.Quits);                                  // the way back is not there yet
        r.Nexts[0].Said.SetResult(null);
        Assert.Equal(RestartAnswer.Yes, await t);
        Assert.Equal("asked (the tray)", r.Quits.Single());
        Assert.Equal(0, r.Nexts[0].Stops);
        var next = Next_args(r);
        Assert.Equal(argv, next.Raw);                           // the wait is never handed on
        Assert.Equal(new AfterExit(40, 1234, 1), next.AfterExit);
        Assert.Empty(next.Unknown);
        Assert.DoesNotContain(r.Log, l => l.Contains("made", StringComparison.Ordinal));   // no path in the log
    }

    [Fact]
    public async Task A_second_press_never_starts_a_second_Mantle_before_or_after_the_quit_was_asked()
    {
        var r = new Rig("--live");
        var first = r.R.RestartAsync("one");
        Assert.Equal(Restarter.Already, (await r.R.RestartAsync("two")).Reason);
        r.Nexts[0].Said.SetResult(null);
        await first;
        Assert.Equal(Restarter.Already, (await r.R.RestartAsync("three")).Reason);
        Assert.Single(r.Starts);
        Assert.Single(r.Quits);
    }

    [Fact]
    public async Task When_it_cannot_be_arranged_Mantle_keeps_running_and_says_why_and_a_later_press_works()
    {
        var r = new Rig("--live") { FileThere = false };
        var a = await r.R.RestartAsync("x");
        Assert.Equal((false, "Mantle's program file was not found"), (a.Ok, a.Reason));

        r.FileThere = true; r.Refuse = new System.ComponentModel.Win32Exception(5, @"C:\secret\path");
        a = await r.R.RestartAsync("x");
        Assert.Equal("Windows did not start the new Mantle", a.Reason);
        Assert.DoesNotContain(r.Log, l => l.Contains("secret", StringComparison.Ordinal));

        r.Refuse = null;
        var t = r.R.RestartAsync("x");
        r.Nexts[0].Said.SetResult("the new Mantle did not get ready in time");
        Assert.Equal("the new Mantle did not get ready in time", (await t).Reason);
        Assert.Equal(1, r.Nexts[0].Stops);                      // it may not come up later by itself

        t = r.R.RestartAsync("x");
        r.Nexts[1].Said.SetException(new InvalidOperationException("raw words"));
        a = await t;
        Assert.DoesNotContain("raw words", a.Reason);
        Assert.Equal(1, r.Nexts[1].Stops);
        Assert.Empty(r.Quits);

        t = r.R.RestartAsync("x");
        r.Nexts[2].Said.SetResult(null);
        Assert.True((await t).Ok);
        Assert.Single(r.Quits);
        Assert.All(r.Nexts, n => Assert.Equal(1, n.Disposed));
    }

    [Fact]
    public async Task A_quit_or_a_sign_out_wins_before_and_during_a_restart()
    {
        var r = new Rig("--live") { Down = true };
        Assert.Equal(Restarter.ShuttingDown, (await r.R.RestartAsync("x")).Reason);
        Assert.Empty(r.Starts);
        r.Down = false;
        var t = r.R.RestartAsync("x");
        r.Down = true;                                          // Quit was pressed while the next one got ready
        r.Nexts[0].Said.SetResult(null);
        Assert.Equal(Restarter.ShuttingDown, (await t).Reason);
        Assert.Equal(1, r.Nexts[0].Stops);
        Assert.Empty(r.Quits);
    }

    [Fact]
    public async Task Paused_a_restart_is_the_way_out_and_an_update_is_refused()
    {
        var r = new Rig("--live") { Paused = true };
        Assert.Equal(Restarter.PausedForUpdate, (await r.R.ForUpdateAsync()).Reason);
        Assert.Empty(r.Starts);
        r.Down = true;
        Assert.Equal(Restarter.ShuttingDown, (await r.R.ForUpdateAsync()).Reason);   // Electron's order: shutting down is said first
        r.Down = false;
        var t = r.R.RestartAsync("x");
        r.Nexts[0].Said.SetResult(null);
        Assert.True((await t).Ok);
    }

    [Fact]
    public async Task An_update_takes_the_same_road_with_the_program_it_names()
    {
        var r = new Rig("--live");
        var t = r.R.ForUpdateAsync(null, @"C:\made-up\new\MantleNative.exe");
        r.Nexts[0].Said.SetResult(null);
        Assert.True((await t).Ok);
        Assert.Equal(@"C:\made-up\new\MantleNative.exe", r.Starts[0].Exe);
        Assert.Equal("Mantle was updated", r.Quits.Single());
    }

    // ---- the next Mantle's half

    sealed class Old : IOldMantle
    {
        public OldMantle State; public bool Ends = true; public readonly List<string> Did = new();
        public OldMantle Look(AfterExit old) { Did.Add("look"); return State; }
        public bool WaitForEnd(TimeSpan limit) { Did.Add("wait"); return Ends; }
        public void Dispose() { }
    }

    static (bool Go, string Said) Wait(Old o, bool told = true) =>
        RestartWait.Run(new AfterExit(40, 1234, 1), o, () => { o.Did.Add("signal"); return told; }, TimeSpan.FromSeconds(45));

    [Fact]
    public void The_next_one_watches_first_then_says_so_then_waits()
    {
        var o = new Old { State = OldMantle.Watched };
        Assert.True(Wait(o).Go);
        Assert.Equal(new[] { "look", "signal", "wait" }, o.Did);
    }

    [Fact]
    public void An_old_one_that_cannot_be_watched_never_hears_that_it_may_quit()
    {
        var o = new Old { State = OldMantle.Unsure };
        Assert.False(Wait(o).Go);
        Assert.Equal(new[] { "look" }, o.Did);
    }

    [Fact]
    public void Gone_goes_on_given_up_leaves_and_the_limit_leaves_it_to_the_claim()
    {
        var gone = new Old { State = OldMantle.Gone };
        Assert.True(Wait(gone, told: false).Go);
        Assert.DoesNotContain("wait", gone.Did);
        Assert.False(Wait(new Old { State = OldMantle.Watched }, told: false).Go);
        var (go, said) = Wait(new Old { State = OldMantle.Watched, Ends = false });
        Assert.True(go);
        Assert.Contains("the single-instance claim decides", said);
        Assert.True(Restarter.OldLimit > Shutdown.HardStop + Shutdown.LastAskDeadline + ExitWatch.Grace + ExitWatch.Grace);
    }

    [Theory]
    [InlineData("")] [InlineData("12")] [InlineData("12.5")] [InlineData("0.5.1")] [InlineData("-3.5.1")] [InlineData("12.5.1.9")] [InlineData("a.b.c")]
    public void A_flag_that_is_not_ours_waits_for_nothing(string value)
    {
        var a = LaunchArgs.Parse(new[] { "--live", "--after-exit=" + value });
        Assert.True(a.Ok);
        Assert.Null(a.AfterExit);
        Assert.Equal(new[] { "--live" }, a.Raw);
        Assert.Equal(new[] { "--after-exit" }, a.Unknown);
    }

    [Fact]
    public void The_signal_reaches_only_a_Mantle_that_still_listens()
    {
        var after = new AfterExit(1, DateTime.UtcNow.Ticks, 1);
        Assert.False(RestartProcess.Signal(after));
        using var e = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.ManualReset, after.EventName);
        Assert.True(RestartProcess.Signal(after));
        Assert.True(e.WaitOne(0));
    }

    [Fact]
    public void This_process_is_known_by_its_number_and_start_time_and_a_reused_number_is_not()
    {
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        long at = RestartProcess.StartedAt(me);
        using (var o = new OldMantleProcess()) Assert.Equal(OldMantle.Watched, o.Look(new AfterExit(me.Id, at, 1)));
        using (var o = new OldMantleProcess()) Assert.Equal(OldMantle.Gone, o.Look(new AfterExit(me.Id, at - 1, 1)));
    }

    [Fact]
    public async Task The_command_answers_with_the_reason_and_both_readers_find_it()
    {
        var bus = new CommandBus();
        string? asked = null;
        var hub = new ShellStateHub(ShellState.Initial(ShellMode.Test, BarEdge.Bottom));
        using var _ = Catalogs.Register(bus, new HostCommands(hub, _ => Task.CompletedTask, _ => { }, () => "", why => { asked = why; return Task.FromResult(RestartAnswer.No("made-up reason")); }));
        var r = await bus.CallAsync("shell.restart", new JsonObject(), "tray");
        Assert.Equal("a restart was requested (tray)", asked);
        Assert.Equal("made-up reason", Mantle.Core.Features.BarShell.BarAnswer.Failure(r));
    }
}
