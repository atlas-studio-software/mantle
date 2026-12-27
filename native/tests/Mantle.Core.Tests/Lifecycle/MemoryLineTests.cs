using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Lifecycle;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

// CORE-020, LOG-019 (main.js logMemory): one line 30 s after start, then every 30 min.
public class MemoryLineTests
{
    static readonly double Min30 = TimeSpan.FromMinutes(30).TotalMilliseconds;

    sealed class Kit
    {
        public readonly ManualScheduler Host = new();
        public readonly List<string> Lines = new();
        public readonly List<int> Read = new();
        public int? Watcher = 30;
        public Func<int, MemoryOf> Of = pid => new(pid, pid + 0.25);
        public readonly MemoryLine M;
        public Kit() => M = new MemoryLine(Host, () => new (string, int?)[] { ("sidecar", 20), ("crash watcher", Watcher) }, Lines.Add,
            pid => { Read.Add(pid); return Of(pid); }, () => 12.5, self: 10);
    }

    [Fact]
    public void CORE020_one_line_30_s_after_start_and_one_every_30_min_and_nothing_is_read_in_between()
    {
        var k = new Kit();
        k.Host.Advance(60_000); Assert.Empty(k.Lines);   // not started
        k.M.Start(); k.M.Start();
        k.Host.Advance(29_999); Assert.Empty(k.Read);
        k.Host.Advance(1);
        Assert.StartsWith("mantle: memory (30 s after start): ", Assert.Single(k.Lines));
        k.Read.Clear();
        k.Host.Advance(Min30 - 1); Assert.Empty(k.Read);
        k.Host.Advance(1);
        Assert.StartsWith("mantle: memory (every 30 min): ", k.Lines[1]);
        k.Host.Advance(3 * Min30);
        Assert.Equal(5, k.Lines.Count);
        k.M.Dispose();
        k.Host.Advance(3 * Min30);
        Assert.Equal(5, k.Lines.Count);
    }

    [Fact]
    public void LOG019_the_line_has_Mantles_memory_its_managed_heap_and_each_helper_program()
    {
        var k = new Kit();
        Assert.Equal("Mantle pid 10: private 10.0 MB, working set 10.3 MB, managed heap 12.5 MB"
            + " | sidecar pid 20: private 20.0 MB, working set 20.3 MB | crash watcher pid 30: private 30.0 MB, working set 30.3 MB", k.M.Text());
    }

    [Fact]
    public void LOG019_what_is_not_known_is_said_as_unknown_never_as_0()
    {
        var k = new Kit { Watcher = null, Of = pid => pid == 20 ? new(0, 0, "it has ended") : throw new UnauthorizedAccessException(@"C:\Users\alice\secret") };
        Assert.Equal("Mantle pid 10: unknown (UnauthorizedAccessException), managed heap 12.5 MB | sidecar pid 20: unknown (it has ended) | crash watcher: not running", k.M.Text());
    }

    [Fact]
    public void CORE020_a_resting_Mantle_has_no_timer_and_the_wake_starts_the_wait_again()
    {
        var k = new Kit();
        k.M.Rest(true); k.M.Start();
        k.Host.Advance(5 * Min30); Assert.Empty(k.Read);
        k.M.Rest(false);
        k.Host.Advance(30_000); Assert.Single(k.Lines);
        k.Host.Advance(Min30 - 10);
        k.M.Rest(true); k.M.Rest(true); k.Host.Advance(5 * Min30); Assert.Single(k.Lines);
        k.M.Rest(false); k.M.Rest(false);
        k.Host.Advance(Min30 - 1); Assert.Single(k.Lines);
        k.Host.Advance(1); Assert.Equal(2, k.Lines.Count);
    }

    [Fact]
    public void LOG019_this_very_process_can_be_read()
    {
        var text = new MemoryLine(new ManualScheduler(), () => Enumerable.Empty<(string, int?)>(), _ => { }).Text();
        Assert.Matches(@"^Mantle pid \d+: private [1-9]\d*\.\d MB, working set [1-9]\d*\.\d MB, managed heap \d+\.\d MB$", text);
    }
}
