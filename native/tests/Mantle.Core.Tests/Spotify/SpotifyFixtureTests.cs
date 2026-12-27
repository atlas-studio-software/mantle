using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Spotify;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.Spotify;

/// <summary>MANTLE_TEST_SPOTIFY, the made-up Spotify the UI tests press: it changes as Spotify would, and the real one is never reached.</summary>
public sealed class SpotifyFixtureTests
{
    const string Three = """{"current":"Now|A","queued":["One|A","Two|B"],"nextUp":["Three|C"],"library":["Focus|Me"],"search":["Four|D"]}""";

    readonly List<string> _log = new();
    SpotifyFixture Of(string json) => SpotifyFixture.Of(json, _log.Add);
    static JsonObject Ask(SpotifyFixture f, string verb, JsonObject? args = null) => f.Answer(verb, args ?? new JsonObject(), out _);
    static string Names(JsonObject answer, string key) => string.Join(",", answer[key]!.AsArray().Select(i => i.S("name")));
    static JsonObject Who(JsonNode? item) => new() { ["uri"] = item.S("uri"), ["uid"] = item.S("uid") };

    [Fact]
    public void A_song_played_from_the_queue_skips_the_ones_before_it()
    {
        var f = Of(Three);
        var q = Ask(f, "queue");
        Assert.Equal(("One,Two", "Three", "Now"), (Names(q, "queued"), Names(q, "nextUp"), q["current"].S("name")));
        Assert.True(Ask(f, "play", Who(q["queued"]![1])).Is("verified"));
        q = Ask(f, "queue");
        Assert.Equal(("", "Three", "Two"), (Names(q, "queued"), Names(q, "nextUp"), q["current"].S("name")));
        Assert.Equal(q["current"].S("uri"), Ask(f, "info")["player"].S("item"));
    }

    [Fact]
    public void Songs_move_leave_and_are_added_and_a_song_that_left_is_said()
    {
        var f = Of(Three);
        var two = Who(Ask(f, "queue")["queued"]![1]);
        two["dir"] = "up";
        Assert.True(Ask(f, "move", two).Is("ok"));
        Assert.Equal("Two,One", Names(Ask(f, "queue"), "queued"));
        Assert.Equal("moved", Ask(f, "move", two).S("state"));
        Assert.True(Ask(f, "remove", two).Is("ok"));
        Assert.Equal("moved", Ask(f, "remove", two).S("state"));
        var found = Ask(f, "searchAll", new JsonObject { ["q"] = "four" });
        Assert.Equal("Four", Names(found, "tracks"));
        Assert.True(Ask(f, "add", Who(found["tracks"]![0])).Is("ok"));
        Assert.Equal("One,Four", Names(Ask(f, "queue"), "queued"));
    }

    [Fact]
    public void The_player_the_heart_and_the_window_follow_what_was_asked()
    {
        var f = Of(Three);
        Assert.True(Ask(f, "shuffle", new JsonObject { ["on"] = true })["player"].Is("shuffle"));
        Assert.Equal(2, (int)Ask(f, "repeat", new JsonObject { ["mode"] = 2 })["player"]!["repeat"]!);
        Assert.True(Ask(f, "like", new JsonObject { ["on"] = true }).Is("liked"));
        Assert.True(Ask(f, "info").Is("liked"));
        Assert.Equal("shown", f.Answer("openWindow", new JsonObject(), out var changed)["window"].S("state"));
        Assert.True(changed);
        Assert.True(Ask(f, "info").Is("visible"));
    }

    [Fact]
    public void Quit_leaves_a_Spotify_that_is_not_running_until_it_is_started()
    {
        var f = Of(Three);
        f.Answer("quit", new JsonObject(), out var changed);
        Assert.True(changed);
        Assert.Equal(("notrunning", false), (Ask(f, "queue").S("state"), Ask(f, "queue").Is("ok")));
        Ask(f, "start");
        Assert.Equal("connected", f.View(true, true).S("state"));
    }

    [Fact]
    public void A_refusal_has_the_reason_the_test_gave_it()
    {
        var a = Ask(Of("""{"refuse":{"library":"no answer"}}"""), "library");
        Assert.Equal((false, "no answer"), (a.Is("ok"), a.S("reason")));
    }

    [Theory]
    [InlineData("{oops")]
    [InlineData("[]")]
    public void What_cannot_be_read_is_a_Spotify_that_cannot_be_reached_never_the_real_one(string json)
    {
        var v = Of(json).View(true, true);
        Assert.Equal(("error", "MANTLE_TEST_SPOTIFY is not JSON"), (v.S("state"), v.S("reason")));
        Assert.Contains(_log, l => l.StartsWith("MANTLE_TEST_SPOTIFY is not JSON (", StringComparison.Ordinal));
    }

    static void Hosted(bool test, Func<Rig, SpotifyRig, ManualTime, Task> body) => HostLoop.Run(async (loop, time) =>
    {
        var (rig, real) = (new Rig(time, test), new SpotifyRig(time));
        var h = new SpotifyFeature.Host(Clock: new HostClock(time, loop), Wire: real.Wire, Proc: real.Proc, Exe: SpotifyRig.Exe,
            Art: _ => Task.FromResult<(string, byte[])?>(null), Bus: new SpotifyBus(), Media: () => null, Fixture: Three);
        var a = typeof(SpotifyFeature).GetCustomAttribute<FeatureAttribute>()!;
        rig.Host.Load(new[] { FeatureDescriptor.Of(a, () => new SpotifyFeature(h), SpotifyFeature.Options) });
        await rig.Host.Installed;
        try { await body(rig, real, time); }
        finally { await rig.Host.StopAllAsync("the test ended"); }
    });

    static async Task<JsonObject> Call(Rig rig, ManualTime time, string verb, JsonObject? args = null)
    {
        var r = await time.Finish(rig.Bus.CallAsync("spotify." + verb, args).AsTask());
        Assert.True(r.Ok, $"{verb}: {r.Error}");
        return JsonNode.Parse(((JsonElement)r.Result!).GetRawText())!.AsObject();
    }

    [Fact]
    public void In_a_test_run_every_command_is_the_made_up_one_and_the_real_Spotify_is_never_asked() => Hosted(true, async (rig, real, time) =>
    {
        Assert.True(rig.Logged(SpotifyFixture.Told));
        Assert.Equal("connected", (await Call(rig, time, "status")).S("state"));
        foreach (var verb in new[] { "queue", "info", "library", "openWindow", "hideWindow", "quit", "start", "restart" })
            Assert.True((await Call(rig, time, verb)).Is("ok"), verb);
        Assert.Equal((0, 0, 0), (real.Wire.Lists, real.Wire.Sockets.Count, real.Proc.Did.Count));
    });

    [Fact]
    public void Its_two_switches_are_saved_and_pushed_like_the_real_ones() => Hosted(true, async (rig, _, time) =>
    {
        Assert.True((await Call(rig, time, "gameclose", new JsonObject { ["on"] = false })).Is("ok"));
        var pushed = (JsonElement)rig.Events.Published.Last(p => p.Name == SpotifyFeature.StatusEvent).Payload!;
        Assert.False(pushed.GetProperty("revive").GetProperty("closeOn").GetBoolean());
        Assert.True(pushed.GetProperty("revive").GetProperty("on").GetBoolean());
    });

    [Fact]
    public void Outside_a_test_run_it_is_never_used() => Hosted(false, (rig, _, _) =>
    {
        Assert.False(rig.Logged(SpotifyFixture.Told));
        return Task.CompletedTask;
    });
}
