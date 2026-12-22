using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Mantle.Core.Args;
using Xunit;

namespace Mantle.Core.Tests.Args;

/// CORE-018 / LAU-275: the first ping's ladder, with the waits and the answers in the test's hands.
public class FirstPingTests
{
    sealed class Rig
    {
        public readonly Queue<(bool, bool?, bool, string)> Answers = new();
        public readonly List<int> Waits = new();
        public readonly List<string> Waiting = new(), Log = new();
        public bool Gone;
        public int Asks;
        public Func<int, Task> Wait = _ => Task.CompletedTask;
        public readonly FirstPing Ping;
        public Rig() => Ping = new FirstPing(() => { Asks++; return ValueTask.FromResult(Answers.Dequeue()); }, () => Gone,
            ms => { Waits.Add(ms); return Wait(ms); }, Waiting.Add, Log.Add);
        public Rig Silent(int times) { for (int i = 0; i < times; i++) Answers.Enqueue((false, null, false, "timed out")); return this; }
        public Rig Good() { Answers.Enqueue((true, true, true, "current")); return this; }
    }

    [Fact]
    public async Task A_sidecar_that_answers_at_once_is_asked_once_and_nothing_waits()
    {
        var r = new Rig().Good();
        Assert.True((await r.Ping.AskAsync())!.Value.Current);
        Assert.Equal(1, r.Asks);
        Assert.Empty(r.Waits); Assert.Empty(r.Waiting); Assert.Empty(r.Log);
    }

    [Fact]
    public async Task A_late_one_is_asked_again_after_2_and_5_s_and_the_pieces_say_so()
    {
        var r = new Rig().Silent(2).Good();
        Assert.True((await r.Ping.AskAsync())!.Value.Current);
        Assert.Equal(new[] { 2000, 5000 }, r.Waits);
        Assert.Equal(2, r.Waiting.Count);
        Assert.Contains("Windows is untouched for now; asking again in 2 s (ask 2 of 4): timed out", r.Waiting[0]);
        Assert.Equal("mantle: the sidecar answered its ping on ask 3: current", r.Log[^1]);
    }

    [Fact]
    public async Task A_silent_one_is_given_up_after_four_asks_with_the_whole_story()
    {
        var r = new Rig().Silent(4);
        var a = (await r.Ping.AskAsync())!.Value;
        Assert.False(a.Current);
        Assert.Equal("timed out (asked 4 times over 22 s)", a.Reason);
        Assert.Equal(new[] { 2000, 5000, 15000 }, r.Waits);
    }

    [Fact]
    public async Task An_old_exe_is_final_and_never_asked_again()
    {
        var r = new Rig();
        r.Answers.Enqueue((false, null, true, "sidecar exe is older than the protocol: x"));
        Assert.False((await r.Ping.AskAsync())!.Value.Current);
        Assert.Equal(1, r.Asks);
        Assert.Empty(r.Waiting);
    }

    [Fact]
    public async Task A_quit_or_a_pause_while_it_waits_ends_it_with_no_answer()
    {
        var r = new Rig().Silent(1).Good();
        r.Wait = _ => { r.Gone = true; return Task.CompletedTask; };
        Assert.Null(await r.Ping.AskAsync());
        Assert.Equal(1, r.Asks);
    }

    [Fact]
    public async Task A_newer_sidecar_start_takes_over_from_the_older_ask()
    {
        var r = new Rig().Silent(1).Good();
        var hold = new TaskCompletionSource();
        r.Wait = _ => hold.Task;
        var first = r.Ping.AskAsync();
        Assert.True((await r.Ping.AskAsync())!.Value.Current);
        hold.SetResult();
        Assert.Null(await first);
        Assert.Equal(2, r.Asks);
    }
}
