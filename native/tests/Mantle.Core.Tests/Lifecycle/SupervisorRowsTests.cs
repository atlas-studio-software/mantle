using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mantle.Core.Data;
using Mantle.Core.Lifecycle;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

/// <summary>
/// Crash recovery from the main program's side, with a made-up launcher: when it is off, what a test run starts, how a
/// watcher that is really gone is told from one that is there, and who may write its files.
/// </summary>
public class SupervisorRowsTests
{
    sealed record Child(int Pid) : ISupervisorChild;

    sealed class Rig : IDisposable
    {
        public readonly TestDir D = new("suprow");
        public readonly ManualScheduler Host = new();
        public readonly List<IReadOnlyList<string>> Started = new();
        public readonly List<Action<string>> Say = new();
        public readonly List<string> Log = new();
        public readonly HashSet<int> Alive = new();
        public bool LockFree;
        public Supervisor Make(bool live = true, bool test = false, bool supervise = false, bool noSupervise = false, string? adopt = null) => new(new SupervisorOptions {
            DataRoot = D.Path, Files = new SafeFile(WriteGate.Scratch(D.Path)), Host = Host, SidecarExe = D.Write("Mantle.Sidecar.exe", "x"),
            ExePath = @"C:\n\MantleNative.exe", Live = live, Test = test, Supervise = supervise, NoSupervise = noSupervise, ProfileName = test ? "lane" : null,
            AdoptPid = adopt, Pid = 4242, Alive = Alive.Contains, LockFree = _ => LockFree, Log = Log.Add, Now = () => 1000,
            Spawn = (_, a, line, _) => { Started.Add(a); Say.Add(line); return new Child(7 + Started.Count); },
        });
        public string Main => Path.Combine(D.Path, Supervisor.MainFile);
        public void State(int pid, bool held) => D.Write(Supervisor.StateFile, $"{{\"supervisorPid\":{pid},\"lock\":{(held ? "true" : "false")}}}");
        public void Dispose() => D.Dispose();
    }

    [Theory]
    [InlineData(false, false, false, false, "not a live run")]
    [InlineData(true, false, false, true, "started with --no-supervise")]
    [InlineData(false, true, false, false, "test instance")]
    [InlineData(false, true, true, true, "started with --no-supervise")]
    public void SC101_a_run_that_is_not_watched_starts_nothing_writes_nothing_and_says_why(bool live, bool test, bool supervise, bool no, string why)
    {
        using var r = new Rig();
        var s = r.Make(live, test, supervise, no);
        var st = s.Start();
        Assert.False(st.On);
        Assert.StartsWith(why, st.Why, StringComparison.Ordinal);
        Assert.Empty(r.Started);
        Assert.False(File.Exists(r.Main));
        Assert.Contains(r.Log, l => l.StartsWith("crash recovery is off: " + why, StringComparison.Ordinal));
        s.CrashNote("a crash nobody watches");
        s.StandDown("asked to quit");
        Assert.False(File.Exists(r.Main));
    }

    [Fact]
    public void SC101_a_watched_test_run_keeps_its_own_name_and_folder()
    {
        using var r = new Rig();
        Assert.True(r.Make(live: false, test: true, supervise: true).Start().On);
        Assert.Equal(new[] { "--supervise=4242", "--supervise-dir=" + r.D.Path, "--supervise-test", "--profile-name=lane", "--supervise-detach" }, Assert.Single(r.Started));
    }

    [Theory]
    [InlineData(99, true, true, true)]     // its own lock is free: the number belongs to another program now
    [InlineData(99, true, false, false)]   // the lock is held: it is there
    [InlineData(99, false, true, false)]   // it never held the lock: a free lock says nothing
    [InlineData(98, true, true, false)]    // the note is about another watcher
    public void SC111_a_watcher_whose_number_was_reused_is_found_by_its_free_lock(int noted, bool held, bool free, bool gone)
    {
        using var r = new Rig();
        r.Make().Start();
        r.Alive.Add(99);
        r.Say[0]("{\"supervisor\":99,\"detached\":true}");
        r.State(noted, held);
        r.LockFree = free;
        r.Host.Advance(9999);
        Assert.Single(r.Started);
        r.Host.Advance(1);
        Assert.Equal(gone ? 2 : 1, r.Started.Count);
        Assert.Equal(gone, r.Log.Any(l => l.Contains("its supervisor.lock is free, so pid 99 belongs to another process now); starting a new one")));
        r.LockFree = true; r.State(99, true);   // and it is looked at again and again, not once
        r.Host.Advance(10000);
        Assert.Equal(2, r.Started.Count);
    }

    [Fact]
    public void SC106_the_program_started_after_a_crash_keeps_its_watcher_and_replaces_it_only_when_it_dies()
    {
        using var r = new Rig();
        r.Alive.Add(77);
        var s = r.Make(adopt: "77");
        Assert.Equal("adopted", s.Start().Via);
        Assert.Equal(77, s.WatcherPid);
        Assert.Empty(r.Started);
        r.Host.Advance(30000);
        Assert.Empty(r.Started);
        r.Alive.Remove(77);
        r.Host.Advance(10000);
        Assert.Single(r.Started);

        using var g = new Rig();
        Assert.Equal("spawned", g.Make(adopt: "77").Start().Via);
        Assert.Single(g.Started);
        Assert.Contains(g.Log, l => l.Contains("the supervisor that started this process (pid 77) is gone; starting a new one"));
    }

    [Fact]
    public void SC109_the_main_program_writes_only_its_own_file_of_the_two()
    {
        using var r = new Rig();
        r.State(99, true);
        string state = Path.Combine(r.D.Path, Supervisor.StateFile), before = File.ReadAllText(state);
        r.Alive.Add(99);
        var s = r.Make();
        s.Start();
        r.Say[0]("{\"supervisor\":99,\"detached\":true}");
        s.CrashNote("a made-up crash");
        r.Host.Advance(20000);
        s.StandDown("asked to quit");
        Assert.Equal(before, File.ReadAllText(state));
        Assert.Equal(new[] { "Mantle.Sidecar.exe", Supervisor.MainFile, Supervisor.StateFile },
            Directory.GetFiles(r.D.Path).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray());
    }
}
