using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Lifecycle;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

/// ExitWatch (lane quit-exit): after the ONE shutdown's road, the app loop must end and Main must finish; if either
/// does not in time, the watch logs why and ends the process with the road's exit code. Each wait is a gate the test
/// opens by hand, so no test sleeps.
public class ExitWatchTests
{
    sealed class Gates
    {
        readonly BlockingCollection<TaskCompletionSource> _asked = new();
        public readonly List<TimeSpan> Waits = new();
        public Task Delay(TimeSpan t)
        {
            var g = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (Waits) Waits.Add(t);
            _asked.Add(g);
            return g.Task;
        }
        /// The next wait the watch asked for (up to 5 s for it to ask), opened.
        public void OpenNext() => Next().SetResult();

        /// The next wait the watch asked for (up to 5 s for it to ask), NOT opened yet: the test can change what the watch
        /// will see before it looks again (lane quit-capture, EM t_b63997).
        public TaskCompletionSource Next()
        {
            Assert.True(_asked.TryTake(out var g, 5000), "the watch never asked for its next wait");
            return g!;
        }

        /// How many waits the watch has asked for so far.
        public int Asked { get { lock (Waits) return Waits.Count; } }
    }

    static (ExitWatch W, Gates G, List<string> Lines, List<int> Ends) Make()
    {
        var g = new Gates();
        var lines = new List<string>();
        var ends = new List<int>();
        var w = new ExitWatch(l => { lock (lines) lines.Add(l); }, c => { lock (ends) ends.Add(c); }, g.Delay);
        return (w, g, lines, ends);
    }

    [Fact]
    public async Task A_loop_that_never_ends_is_said_in_the_log_and_the_process_is_ended_with_the_roads_code()
    {
        var (w, g, lines, ends) = Make();
        var t = w.Arm(0, "Mantle was asked to quit (--quit)");
        g.OpenNext();
        await t.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { 0 }, ends);
        var line = Assert.Single(lines);
        Assert.StartsWith(ExitWatch.LoopLine + " 3 s after the shutdown finished (Mantle was asked to quit (--quit))", line);
        Assert.Contains("exit code 0", line);
        Assert.Equal(new[] { ExitWatch.Grace }, g.Waits);
    }

    [Fact]
    public async Task A_loop_that_ends_and_a_Main_that_finishes_end_nothing_and_say_nothing()
    {
        var (w, g, lines, ends) = Make();
        var t = w.Arm(0, "the bar window was closed");
        w.LoopEnded();
        w.MainDone();
        g.OpenNext();
        await t.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(ends);
        Assert.Empty(lines);
    }

    [Fact]
    public async Task A_Main_stuck_after_the_loop_is_ended_after_a_second_wait_with_its_own_line()
    {
        var (w, g, lines, ends) = Make();
        var t = w.Arm(1, "Mantle stopped with an error");
        w.LoopEnded();
        g.OpenNext();   // the loop ended in time: the watch waits once more for Main
        g.OpenNext();
        await t.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { 1 }, ends);
        Assert.StartsWith(ExitWatch.MainLine + " 3 s after the app loop ended (Mantle stopped with an error)", Assert.Single(lines));
    }

    /// Lane quit-capture (EM t_b63997): CI run 46620182837 failed this with "the watch never asked for its next wait". The old
    /// test opened the first wait and called MainDone at once; the gate runs the watch's continuation asynchronously, so when
    /// MainDone landed BEFORE the watch looked (ExitWatch.cs:64) the watch rightly asked for no second wait and OpenNext
    /// waited 5 s for nothing. A test-ordering race, not the product. Now the test waits on the CONDITION (the watch has
    /// asked for its second wait) before Main finishes, so "during the second wait" is what it tests.
    [Fact]
    public async Task A_Main_that_finishes_during_the_second_wait_ends_nothing()
    {
        var (w, g, lines, ends) = Make();
        var t = w.Arm(0, "x");
        w.LoopEnded();
        g.OpenNext();
        var second = g.Next();   // the watch is IN its second wait now
        w.MainDone();
        second.SetResult();
        await t.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { ExitWatch.Grace, ExitWatch.Grace }, g.Waits);
        Assert.Empty(ends);
        Assert.Empty(lines);
    }

    /// The other order of the same race, pinned: Main finishes after the loop ended but before the watch looks again, so
    /// the watch ends quietly after ONE wait and never asks for a second (ExitWatch.cs:64).
    [Fact]
    public async Task A_Main_that_finishes_before_the_watch_looks_again_needs_no_second_wait()
    {
        var (w, g, lines, ends) = Make();
        var t = w.Arm(0, "x");
        var first = g.Next();
        w.LoopEnded();
        w.MainDone();
        first.SetResult();
        await t.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, g.Asked);
        Assert.Empty(ends);
        Assert.Empty(lines);
    }

    [Fact]
    public async Task It_arms_once_and_a_log_that_throws_still_ends_the_process()
    {
        var g = new Gates();
        var ends = new List<int>();
        var w = new ExitWatch(_ => throw new InvalidOperationException("the log is gone"), c => { lock (ends) ends.Add(c); }, g.Delay);
        Assert.False(w.Armed);
        var t = w.Arm(0, "first");
        Assert.True(w.Armed);
        Assert.True(w.Arm(7, "second").IsCompleted);   // a second arm changes nothing
        g.OpenNext();
        await t.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { 0 }, ends);
    }

    [Fact]
    public void The_grace_is_3_s_well_above_the_clean_quits_measured_and_far_under_the_ui_tests_20_s()
    {
        Assert.Equal(TimeSpan.FromSeconds(3), ExitWatch.Grace);
        Assert.True(Shutdown.HardStop + ExitWatch.Grace + ExitWatch.Grace < TimeSpan.FromSeconds(20));
    }

    // ------------------------------------------------------------------ the app's side, pinned from the sources
    // (Mantle.App is not referenced by the unit tests; Boot/AppWiringTests does the same for the live lock)
    static string NativeDir([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));
    static string Read(params string[] parts) => File.ReadAllText(Path.Combine(parts));

    [Fact]
    public void The_app_ends_its_loop_only_on_the_shutdowns_word_and_arms_the_guard_before_it_asks()
    {
        string app = Read(NativeDir(), "src", "Mantle.App", "App.xaml.cs");
        int launched = app.IndexOf("protected override void OnLaunched(", StringComparison.Ordinal);
        int mode = app.IndexOf("DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;", StringComparison.Ordinal);
        int bar = app.IndexOf("_window = new BarWindow();", StringComparison.Ordinal);
        Assert.True(launched > 0 && mode > launched && bar > mode, "OnLaunched sets OnExplicitShutdown before the bar is made");

        // the road's end and the early quit both leave through LeaveLoop; nothing else calls Exit()
        Assert.Equal(2, Regex.Matches(app, @"LeaveLoop\((exit|code), why\);").Count);
        int leave = app.IndexOf("void LeaveLoop(int code, string why)", StringComparison.Ordinal);
        int arm = app.IndexOf("Host.Exit?.Arm(code, why);", leave, StringComparison.Ordinal);
        int queue = app.IndexOf("_queue?.TryEnqueue(() => ExitOnUi(code))", leave, StringComparison.Ordinal);
        Assert.True(leave > 0 && arm > leave && queue > arm, "the guard is armed before the UI thread is asked");
        Assert.Single(Regex.Matches(app, @"ExitStep\(""Application\.Exit"", Exit\)"));
        Assert.DoesNotMatch(@"TryEnqueue\(Exit\)", app);

        string main = Read(NativeDir(), "src", "Mantle.App", "Program.cs");
        int made = main.IndexOf("Host.Exit = new Mantle.Core.Lifecycle.ExitWatch(log.Line, EndNow);", StringComparison.Ordinal);
        int start = main.IndexOf("Microsoft.UI.Xaml.Application.Start(", StringComparison.Ordinal);
        int ended = main.IndexOf("exit.LoopEnded();", StringComparison.Ordinal);
        int line = main.IndexOf("log.Line(\"exit: the app loop ended\");", StringComparison.Ordinal);
        Assert.True(made > 0 && start > made && ended > start && line > ended, "the watch is made before the loop and told it ended before the line");
        string fin = main.Substring(main.LastIndexOf("} finally {", StringComparison.Ordinal));
        int done = fin.IndexOf("exit.MainDone();", StringComparison.Ordinal), logGone = fin.IndexOf("log.Dispose();", StringComparison.Ordinal);
        Assert.True(done > 0 && logGone > done, "MainDone is the last thing before the log goes");
        Assert.Contains("TerminateProcess(GetCurrentProcess(), unchecked((uint)code))", main);
    }
}
