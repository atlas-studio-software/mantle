using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Features.QuickSettings;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.QuickSettings;

/// <summary>Watch arming with its retries, the re-read after a gap, and the coalescing sender (main-recover.test.js, qs-send.test.js).</summary>
public class WatchArmerTests
{
    static void T(Func<ManualScheduler, List<string>, Task> body) => HostLoop.Run(async (_, _) => await body(new ManualScheduler(), new List<string>()));

    static async Task Pass(ManualScheduler s, double ms)
    {
        s.Advance(ms);
        for (int i = 0; i < 6; i++) await Task.Yield();
    }

    [Fact]
    public void A_refused_watch_is_tried_again_at_2_5_15_and_60_seconds_then_says_it_stopped() => T(async (s, log) => {
        int tries = 0;
        var a = new WatchArmer(s, log.Add, () => null);
        await a.ArmAsync("network", () => { tries++; return Task.FromResult(ArmTry.Refused("no answer")); });
        var at = new List<int> { tries };
        foreach (double ms in new[] { 1999.0, 1, 5000, 15000, 60000, 600000 }) { await Pass(s, ms); at.Add(tries); }
        Assert.Equal(new[] { 1, 1, 2, 3, 4, 5, 5 }, at);
        Assert.Equal("mantle: the network watch did not arm (no answer); trying again in 2 s (retry 1 of 4)", log[0]);
        Assert.Contains("trying again in 60 s (retry 4 of 4)", log[3]);
        Assert.Equal("mantle: the network watch could not be armed after 5 tries (no answer); it is tried again when the sidecar restarts or the PC wakes", log[4]);
        Assert.Empty(a.Pending);
    });

    [Fact]
    public void A_retry_that_works_says_how_many_tries_it_took() => T(async (s, log) => {
        int tries = 0;
        var a = new WatchArmer(s, log.Add, () => null);
        await a.ArmAsync("volume", () => Task.FromResult(++tries < 3 ? ArmTry.Refused(null) : ArmTry.Armed));
        Assert.Contains("(it did not say why)", log[0]);
        Assert.Equal(new[] { "volume" }, a.Pending);
        await Pass(s, 2000);
        await Pass(s, 5000);
        Assert.Equal("mantle: the volume watch is armed (it took 3 tries)", log[^1]);
        await Pass(s, 600000);
        Assert.Equal(3, tries);
    });

    [Fact]
    public void Nothing_is_tried_while_blocked_and_an_old_sidecar_is_not_asked_again() => T(async (s, log) => {
        int tries = 0;
        string? blocked = null;
        var a = new WatchArmer(s, log.Add, () => blocked);
        await a.ArmAsync("battery", () => { tries++; return Task.FromResult(ArmTry.Refused("x")); });
        blocked = "the sidecar is down";
        await Pass(s, 600000);
        Assert.Equal(1, tries);
        blocked = null;
        await a.ArmAsync("battery", () => { tries++; return Task.FromResult(ArmTry.Never); });
        await Pass(s, 600000);
        Assert.Equal(2, tries);
        Assert.Single(log);
    });

    [Fact]
    public void A_newer_arm_replaces_an_older_ones_tries() => T(async (s, log) => {
        int old = 0, now = 0;
        var a = new WatchArmer(s, log.Add, () => null);
        await a.ArmAsync("network", () => { old++; return Task.FromResult(ArmTry.Refused("x")); });
        await a.ArmAsync("network", () => { now++; return Task.FromResult(ArmTry.Armed); });
        await Pass(s, 600000);
        Assert.Equal((1, 1), (old, now));
        await a.RearmAllAsync();
        Assert.Equal((1, 2), (old, now));
    });

    [Fact]
    public void Gap_triggers_close_together_share_one_schedule() => T(async (s, log) => {
        var passes = new List<string>();
        var g = new GapReader(s, (p, why) => passes.Add($"{s.NowMs}:{p}:{why}"));
        g.Trigger("a wake");
        await Pass(s, 1000);
        g.Trigger("an unlock");
        await Pass(s, 60000);
        Assert.Equal(new[] { "4000:0:a wake and an unlock", "21000:1:a wake and an unlock, 20 s on" }, passes);
        g.Trigger("a wake");
        await Pass(s, 3000);
        Assert.Equal("64000:0:a wake", passes[^1]);
        Assert.Empty(log);
    });

    [Fact]
    public void Wheel_sends_are_one_at_a_time_with_a_gap_and_only_the_newest_waits() => T(async (s, log) => {
        var sent = new List<int>();
        var answers = new List<TaskCompletionSource<bool>>();
        int idle = 0;
        var q = new LatestSender<int>(v => {
            sent.Add(v);
            var t = new TaskCompletionSource<bool>();
            answers.Add(t);
            return t.Task;
        }, (d, f) => s.Delay(d, f), () => s.NowMs, 16, () => idle++);
        Assert.True(q.Push(42));
        Assert.True(q.Push(44));
        Assert.True(q.Push(46));
        Assert.Equal(new[] { 42 }, sent);
        answers[0].SetResult(true);
        await Pass(s, 0);
        Assert.Equal(new[] { 42 }, sent);   // 16 ms between starts
        await Pass(s, 16);
        Assert.Equal(new[] { 42, 46 }, sent);
        Assert.True(q.Busy);
        Assert.False(q.Push(46));           // already on its way
        Assert.Equal(0, idle);
        answers[1].SetResult(true);
        await Pass(s, 16);
        Assert.Equal(1, idle);
        Assert.False(q.Push(46));           // Windows has it
        Assert.True(q.Push(48));
        answers[2].SetResult(false);
        await Pass(s, 16);
        Assert.True(q.Push(48));            // a refused value may be asked for again
        Assert.Equal(new[] { 42, 46, 48, 48 }, sent);
        Assert.Empty(log);
    });
}
