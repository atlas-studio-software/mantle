using System;
using System.Collections.Concurrent;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Data;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests;

public class WatcherTests
{
    static DataPaths PathsFor(TestDir d) => DataPaths.Resolve(LaunchArgs.Parse(new[] { "--user-data=" + d.Path }), _ => null, Path.GetTempPath());

    static DataChange Next(BlockingCollection<DataChange> q, DataFile want, int seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until) {
            if (q.TryTake(out var c, TimeSpan.FromMilliseconds(250)) && c.File == want) return c;
        }
        throw new Xunit.Sdk.XunitException($"no {want} change within {seconds} s");
    }

    [Fact]
    public void Electrons_tmp_and_rename_save_shows_up_live()
    {
        using var d = new TestDir("watch");
        d.CopyFixtureProfile();
        using var data = new MantleData(PathsFor(d), new ListLog());
        data.Load();
        Assert.Equal(ThemeMode.Dark, data.Theme.Value.Mode);
        var q = new BlockingCollection<DataChange>();
        data.Changed += c => q.Add(c);
        data.StartWatching(TimeSpan.FromSeconds(30));   // a slow poll: the watcher has to carry this one

        d.WriteLikeElectron("theme.json", "{\n  \"mode\": \"light\"\n}");
        Next(q, DataFile.Theme);
        Assert.Equal(ThemeMode.Light, data.Theme.Value.Mode);
    }

    [Fact]
    public void A_file_in_a_folder_that_appears_later_is_picked_up_by_the_poll()
    {
        using var d = new TestDir("watch");
        using var data = new MantleData(PathsFor(d), new ListLog());
        data.Load();
        Assert.Equal(ReadState.Missing, data.SharedLook.State);
        var q = new BlockingCollection<DataChange>();
        data.Changed += c => q.Add(c);
        data.StartWatching(TimeSpan.FromMilliseconds(300));

        d.WriteLikeElectron(@"look-sync\look.json", "{\"schema\":1,\"rev\":1,\"look\":{\"theme\":{\"v\":\"dark\",\"rev\":1,\"by\":\"quartz\"}}}");
        Next(q, DataFile.SharedLook);
        Assert.Equal(ThemeMode.Dark, data.SharedLook.Value.Theme);
    }

    [Fact]
    public void A_deleted_file_falls_back_to_defaults_and_says_missing()
    {
        using var d = new TestDir("watch");
        d.CopyFixtureProfile();
        using var data = new MantleData(PathsFor(d), new ListLog());
        data.Load();
        var q = new BlockingCollection<DataChange>();
        data.Changed += c => q.Add(c);
        data.StartWatching(TimeSpan.FromMilliseconds(500));
        File.Delete(d.File("features.json"));
        var c = Next(q, DataFile.Features);
        Assert.Equal(ReadState.Missing, data.Features.State);
        Assert.Contains("missing", c.Description);
    }

    [Fact]
    public void A_file_turned_corrupt_is_reported_and_the_defaults_used()
    {
        using var d = new TestDir("watch");
        d.CopyFixtureProfile();
        using var data = new MantleData(PathsFor(d), new ListLog());
        data.Load();
        var q = new BlockingCollection<DataChange>();
        data.Changed += c => q.Add(c);
        data.StartWatching(TimeSpan.FromMilliseconds(500));
        d.WriteLikeElectron("theme.json", "{\"mode\": ");
        var c = Next(q, DataFile.Theme);
        Assert.Equal(ReadState.Corrupt, data.Theme.State);
        Assert.Equal(ThemeMode.System, data.Theme.Value.Mode);
        Assert.Contains("corrupt", c.Description);
    }

    [Fact]
    public void Nothing_changed_nothing_raised()
    {
        using var d = new TestDir("watch");
        d.CopyFixtureProfile();
        using var data = new MantleData(PathsFor(d), new ListLog());
        data.Load();
        int n = 0;
        data.Changed += _ => n++;
        data.CheckNow();
        data.CheckNow();
        Assert.Equal(0, n);
    }

    // ---- what the watching costs at rest, on a clock the test turns

    /// A folder watch the test plays: it speaks only when told to.
    sealed class FakeWatch
    {
        public readonly Dictionary<string, (Action<string?> On, Action<Exception?> Lost)> Up = new(StringComparer.OrdinalIgnoreCase);
        public int Attached;
        sealed class Off(Action a) : IDisposable { public void Dispose() => a(); }
        public IDisposable Watch(string dir, Action<string?> on, Action<Exception?> lost)
        {
            Up[dir] = (on, lost); Attached++;
            return new Off(() => Up.Remove(dir));
        }
    }

    static (MantleData Data, ManualTime Time, FakeWatch Watch, List<DataFile> Seen) AtRest(TestDir d, bool look = true)
    {
        d.CopyFixtureProfile();
        Directory.CreateDirectory(d.File("features"));
        var paths = PathsFor(d);
        if (look) Directory.CreateDirectory(paths.LookSyncDir);
        else if (Directory.Exists(paths.LookSyncDir)) Directory.Delete(paths.LookSyncDir, true);
        var w = new FakeWatch();
        var time = new ManualTime();
        var data = new MantleData(paths, new ListLog()) { WatchFolder = w.Watch };
        data.Load();
        var seen = new List<DataFile>();
        data.Changed += c => seen.Add(c.File);
        data.StartWatching(time: time);
        return (data, time, w, seen);
    }

    [Fact]
    public void At_rest_the_files_are_checked_once_a_minute()
    {
        using var d = new TestDir("rest");
        var (data, time, w, seen) = AtRest(d);
        using var _ = data;
        Assert.Equal(3, w.Up.Count);
        time.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(10, data.Checks);   // it was 300 with the check every 2 s
        Assert.Empty(seen);
    }

    [Fact]
    public void A_watchers_event_is_read_120_ms_later_and_a_burst_only_once()
    {
        using var d = new TestDir("rest");
        var (data, time, w, seen) = AtRest(d);
        using var _ = data;
        d.WriteLikeElectron("theme.json", "{\"mode\": \"light\"}");
        for (int i = 0; i < 5; i++) w.Up[d.Path].On("theme.json");
        w.Up[d.Path].On("theme.json.tmp");
        time.AdvanceMs(119);
        Assert.Empty(seen);
        time.AdvanceMs(1);
        Assert.Equal(new[] { DataFile.Theme }, seen);
        Assert.Equal(1, data.Checks);
        w.Up[d.Path].On("some-other-file.json");   // not ours: no look at all
        time.AdvanceMs(1000);
        Assert.Equal(1, data.Checks);
    }

    [Fact]
    public void A_change_the_watcher_never_said_is_seen_by_the_next_safety_check()
    {
        using var d = new TestDir("rest");
        var (data, time, _, seen) = AtRest(d);
        using var __ = data;
        d.WriteLikeElectron("theme.json", "{\"mode\": \"light\"}");
        time.Advance(MantleData.SafetyEvery);
        Assert.Equal(new[] { DataFile.Theme }, seen);
        Assert.Equal(ThemeMode.Light, data.Theme.Value.Mode);
    }

    [Fact]
    public void A_missing_look_folder_is_looked_for_every_5_s_until_it_is_there()
    {
        using var d = new TestDir("rest");
        var (data, time, w, seen) = AtRest(d, look: false);
        using var _ = data;
        Assert.Equal(MantleData.UnwatchedEvery, data.CheckEvery);
        string file = data.PathOf(DataFile.SharedLook);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "{\"schema\":1,\"rev\":1,\"look\":{\"theme\":{\"v\":\"dark\",\"rev\":1,\"by\":\"helm\"}}}");
        time.Advance(MantleData.UnwatchedEvery);
        Assert.Contains(DataFile.SharedLook, seen);
        Assert.Contains(Path.GetDirectoryName(file)!, w.Up.Keys);
        Assert.Equal(MantleData.SafetyEvery, data.CheckEvery);
    }

    [Fact]
    public void A_watcher_that_dies_is_attached_again()
    {
        using var d = new TestDir("rest");
        var (data, time, w, _) = AtRest(d);
        using var __ = data;
        int before = w.Attached;
        w.Up[d.Path].Lost(null);
        Assert.DoesNotContain(d.Path, w.Up.Keys);
        time.AdvanceMs(200);
        Assert.Equal(before + 1, w.Attached);
        Assert.Contains(d.Path, w.Up.Keys);
        Assert.Equal(MantleData.SafetyEvery, data.CheckEvery);
    }

    [Fact]
    public void A_folder_that_cannot_be_watched_is_checked_every_5_s_and_said_once()
    {
        using var d = new TestDir("rest");
        d.CopyFixtureProfile();
        var log = new ListLog();
        var time = new ManualTime();
        using var data = new MantleData(PathsFor(d), log) { WatchFolder = (_, _, _) => throw new IOException("made up") };
        data.Load();
        data.StartWatching(time: time);
        time.AdvanceMs(20000);
        Assert.Equal(4, data.Checks);
        string root = Path.GetFileName(d.Path);
        Assert.Equal(1, log.Lines.Count(l => l.Contains($"data: {root} cannot be watched", StringComparison.Ordinal)));
    }

    [Fact]
    public void Nothing_runs_after_the_end()
    {
        using var d = new TestDir("rest");
        var (data, time, _, _) = AtRest(d);
        data.Dispose();
        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(0, data.Checks);
        Assert.Equal(0, time.PendingTimers);
    }
}
