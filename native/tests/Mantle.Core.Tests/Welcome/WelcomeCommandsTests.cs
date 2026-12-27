using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Commands;
using Mantle.Core.Data;
using Mantle.Core.Features.Welcome;
using Mantle.Core.Lifecycle;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.Welcome;

/// <summary>The welcome's road (WelcomeCommands): when the first start shows it, what makes it wait, and welcome.show / state /
/// done / closed over the bus. The surface is a list of what was asked; the clock is moved by hand; every profile is a scratch folder.</summary>
public sealed class WelcomeCommandsTests
{
    sealed class Surfaces : ISurfaceControl
    {
        public readonly List<string> Asked = new();
        public SurfaceAnswer Answer = new(true, "welcome", true, "shown");
        public Task<SurfaceAnswer> RunAsync(string verb, string name, string why, SurfaceAsk ask = SurfaceAsk.Other) { Asked.Add(verb + "|" + name + "|" + why); return Task.FromResult(Answer); }
        public Task<IReadOnlyList<SurfaceInfo>> ListAsync() => Task.FromResult<IReadOnlyList<SurfaceInfo>>([]);
    }

    sealed class Rig : IDisposable
    {
        public readonly TestDir Dir = new("welcome-road");
        public readonly ManualTime Time = new();
        public readonly Surfaces S = new();
        public readonly CommandBus Bus = new();
        public readonly List<string> Log = new();
        public string? InTheWay;
        public readonly WelcomeHost Host;
        public readonly WelcomeCommands C;
        readonly SafeFile _files;

        public Rig(bool test = false, bool optIn = false, bool canWrite = true)
        {
            _files = new SafeFile(canWrite ? WriteGate.Scratch(Dir.Path) : WriteGate.Scratch(Dir.Path + "-elsewhere"));
            var v = FirstRun.Judge(Dir.Path, test, optIn, () => "2026-11-24T12:00:00.000Z");
            var rec = new WelcomeRecorder(v, Dir.Path, test, _files, Log.Add, () => "2026-11-24T12:00:00.000Z");
            Host = new WelcomeHost(rec, false, Log.Add);
            Host.Record(true);
            C = new WelcomeCommands(new() { Host = Host, Surfaces = S, Clock = HostClock.Inline(Time), Busy = () => InTheWay, Log = Log.Add });
            Catalogs.Register(Bus, C);
        }

        public void Wait(int ms) => Time.Advance(TimeSpan.FromMilliseconds(ms));
        public async Task<CommandResult> Ask(string name, string args = "{}") => await Bus.CallAsync(name, (JsonObject)JsonNode.Parse(args)!, "welcome");
        public string State => FirstRun.ReadFlag(Dir.Path).Flag?.State ?? "none";
        public string? How => FirstRun.ReadFlag(Dir.Path).Flag?.How;
        public void Dispose() { C.Dispose(); Dir.Dispose(); }
    }

    [Fact]
    public void The_first_start_shows_it_once_1200_ms_after_the_bar_is_ready_and_not_before()
    {
        using var r = new Rig();
        Assert.Equal(0, r.Time.PendingTimers);                             // nothing runs before the bar is up
        r.C.BarReady();
        r.Wait(1199);
        Assert.Empty(r.S.Asked);
        r.Wait(1);
        Assert.Equal(["show|welcome|first start"], r.S.Asked);
        r.C.BarReady();
        r.Wait(60_000);
        Assert.Single(r.S.Asked);
        Assert.Equal(0, r.Time.PendingTimers);
        Assert.Equal("pending", r.State);                                  // nobody answered yet
    }

    [Fact]
    public void A_profile_that_has_been_used_gets_no_window_and_no_timer()
    {
        using var r = new Rig(test: true);                                 // a test run without --first-run
        r.C.BarReady();
        Assert.Equal(0, r.Time.PendingTimers);
        r.Wait(60_000);
        Assert.Empty(r.S.Asked);
    }

    [Theory]
    [InlineData("a game is running")]
    [InlineData("Mantle is paused")]
    [InlineData("the PC is locked")]
    public void Something_in_the_way_makes_it_wait_without_polling_and_it_comes_when_that_ends(string why)
    {
        using var r = new Rig { InTheWay = why };
        r.C.BarReady();
        r.Wait(1200);
        Assert.Empty(r.S.Asked);
        Assert.Equal(why, r.C.WaitingFor);
        Assert.Equal(0, r.Time.PendingTimers);
        r.C.Changed();                                                     // a change that did not clear it
        r.Wait(5000);
        Assert.Empty(r.S.Asked);
        r.InTheWay = null;
        r.C.Changed(); r.C.Changed();
        r.Wait(1200);
        Assert.Equal(["show|welcome|first start"], r.S.Asked);
        Assert.Single(r.Log, l => l.Contains("the welcome waits: " + why, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Taken_away_by_a_game_it_is_not_an_answer_and_it_comes_back()
    {
        using var r = new Rig();
        r.C.BarReady(); r.Wait(1200);
        r.InTheWay = "a game is running";
        Assert.True((await r.Ask("welcome.closed", """{"taken":true}""")).Ok);
        Assert.Equal("pending", r.State);
        r.Wait(5000);
        Assert.Single(r.S.Asked);
        r.InTheWay = null;
        r.C.Changed(); r.Wait(1200);
        Assert.Equal(2, r.S.Asked.Count);
        Assert.True((await r.Ask("welcome.done", """{"how":"finished"}""")).Ok);
        Assert.Equal(("done", "finished"), (r.State, r.How));
        await r.Ask("welcome.closed", "{}");
        r.C.Changed(); r.Wait(5000);
        Assert.Equal(("done", "finished", 2), (r.State, r.How, r.S.Asked.Count));
    }

    [Fact]
    public async Task Closed_by_hand_is_Skip_and_a_quit_leaves_it_owed()
    {
        using (var r = new Rig())
        {
            r.C.BarReady(); r.Wait(1200);
            await r.Ask("welcome.closed");
            Assert.Equal(("done", "skipped"), (r.State, r.How));
            Assert.False(r.C.Owed);
        }
        using var q = new Rig();
        q.C.BarReady(); q.Wait(1200);
        q.C.Dispose();
        await q.Ask("welcome.closed");                                     // the surface's own word comes after
        Assert.Equal("pending", q.State);
        Assert.Contains(q.Log, l => l.Contains("Mantle is quitting", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Show_again_works_on_a_used_profile_says_already_open_and_passes_a_refusal_on()
    {
        using var r = new Rig(test: true);
        var a = await r.Ask("welcome.show", """{"via":"Settings"}""");
        Assert.True(a.Ok, a.Error);
        Assert.False(a.Result.GetProperty("already").GetBoolean());
        Assert.Equal("asked from Settings", (await r.Ask("welcome.state")).Result.GetProperty("via").GetString());
        var b = await r.Ask("welcome.show", """{"via":"Settings"}""");
        Assert.True(b.Result.GetProperty("already").GetBoolean());
        Assert.Equal(2, r.S.Asked.Count);                                  // asked again = brought to the front
        await r.Ask("welcome.done", """{"how":"skipped"}""");
        await r.Ask("welcome.closed");

        r.S.Answer = new(false, "welcome", false, "Mantle rests while a game is in front");
        var no = await r.Ask("welcome.show", """{"via":"Settings"}""");
        Assert.Equal((false, "Mantle rests while a game is in front"), (no.Ok, no.Error));
        Assert.False(r.Host.IsOpen);
        r.S.Answer = new(true, "welcome", true, "shown");
        Assert.False((await r.Ask("welcome.show")).Result.GetProperty("already").GetBoolean());   // the refused one is not "open"
    }

    [Fact]
    public async Task A_record_that_cannot_be_written_is_a_failed_answer_with_its_reason_and_the_window_stays()
    {
        using var r = new Rig(canWrite: false);
        r.C.BarReady(); r.Wait(1200);
        var a = await r.Ask("welcome.done", """{"how":"finished"}""");
        Assert.False(a.Ok);
        Assert.False(string.IsNullOrWhiteSpace(a.Error));
        Assert.True(r.Host.IsOpen);
        Assert.False((await r.Ask("welcome.done", """{"how":"maybe"}""")).Ok);
    }

    [Fact]
    public async Task A_window_that_could_not_be_made_leaves_it_owed_to_the_next_start_and_says_so_once()
    {
        using var r = new Rig();
        r.S.Answer = new(false, "welcome", false, "no screen for it");
        r.C.BarReady(); r.Wait(1200);
        await r.Ask("welcome.failed", """{"why":"no screen for it"}""");
        r.C.Changed(); r.Wait(60_000);
        Assert.Single(r.S.Asked);
        Assert.Equal("pending", r.State);
        Assert.Single(r.Log, l => l.Contains("no screen for it", StringComparison.Ordinal));
    }

    [Fact]
    public async Task State_carries_what_the_cards_need()
    {
        using var r = new Rig(test: true, optIn: true);
        var v = (await r.Ask("welcome.state")).Result;
        Assert.Equal((true, false, true), (v.GetProperty("test").GetBoolean(), v.GetProperty("packaged").GetBoolean(), v.GetProperty("firstRun").GetBoolean()));
        r.C.BarReady(); r.Wait(1200);
        Assert.Single(r.S.Asked);
        await r.Ask("welcome.shown", """{"keyboard":false,"why":"Windows refused"}""");
        Assert.Contains(r.Log, l => l.Contains("shown (first start)", StringComparison.Ordinal));
        Assert.Contains(r.Log, l => l.Contains("could not take the keyboard (Windows refused)", StringComparison.Ordinal));
    }
}
