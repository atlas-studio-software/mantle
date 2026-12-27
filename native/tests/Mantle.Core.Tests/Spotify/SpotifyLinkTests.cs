using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Spotify;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.Spotify;

/// <summary>The connection to Spotify's page, against a pretend port on a hand-moved clock.</summary>
public class SpotifyLinkTests
{
    static void Run(Func<SpotifyLink, FakeWire, ManualTime, Task> body) => HostLoop.Run(async (_, time) =>
    {
        var wire = new FakeWire();
        await body(new SpotifyLink(wire, new HostClock(time)), wire, time);
    });

    static JsonObject Ask() => new() { ["expression"] = "1" };

    [Fact]
    public void Finds_only_Spotifys_own_page_and_rebuilds_its_loopback_address() => Run(async (link, wire, _) =>
    {
        wire.Body = FakeWire.Page(FakeWire.GoodUrl, "ws://localhost:47292/devtools/page/AB12");
        Assert.Equal("ws://127.0.0.1:47292/devtools/page/AB12", (await link.Find()).Url);
        wire.Body = FakeWire.Page("https://example.com/?u=https://xpui.app.spotify.com/", "ws://127.0.0.1:47292/devtools/page/AB12");
        Assert.Equal("port 47292 is a debugging port, but none of its 1 page(s) is Spotify’s", (await link.Find()).Busy);
        wire.Body = FakeWire.Page(FakeWire.GoodUrl, "ws://192.0.2.1:47292/devtools/page/AB12");
        Assert.StartsWith("Spotify’s page gave an unexpected socket address (", (await link.Find()).Busy);
        wire.Body = FakeWire.Page(FakeWire.GoodUrl, "ws://127.0.0.1:9222/devtools/page/AB12");
        Assert.NotNull((await link.Find()).Busy);
    });

    [Fact]
    public void Tells_a_closed_port_from_one_another_program_uses() => Run(async (link, wire, _) =>
    {
        wire.Fault = "refused";
        Assert.Equal("nothing listens on the port", (await link.Find()).Closed);
        wire.Fault = "timeout";
        Assert.Equal("no answer within 1500 ms", (await link.Find()).Closed);
        wire.Fault = "HTTP 404";
        Assert.Equal("port 47292 answers, but not like a Chromium debugging port (HTTP 404)", (await link.Find()).Busy);
        wire.Fault = null;
        wire.Body = "hello";
        Assert.Equal("port 47292 answers, but not like a Chromium debugging port (not JSON)", (await link.Find()).Busy);
        wire.Body = "{}";
        Assert.Equal("port 47292 answers, but not with a list of pages", (await link.Find()).Busy);
    });

    [Fact]
    public void Two_calls_at_once_share_one_connection() => Run(async (link, wire, _) =>
    {
        wire.Connecting = "silent";
        var a = link.Open("ws://x");
        var b = link.Open("ws://x");
        Assert.Single(wire.Sockets);
        wire.Sockets[0].Opened();
        await a;
        await b;
        Assert.True(link.IsOpen);
        await link.Open("ws://x");
        Assert.Single(wire.Sockets);
    });

    [Fact]
    public void A_connection_dropped_while_it_opens_never_becomes_the_live_one() => Run(async (link, wire, _) =>
    {
        wire.Connecting = "silent";
        var a = link.Open("ws://x");
        link.Drop("stopped");
        wire.Sockets[0].Opened();
        var e = await Assert.ThrowsAsync<SpotifyException>(() => a);
        Assert.Equal("ECLOSED", e.Code);
        Assert.True(wire.Sockets[0].IsClosed);
        Assert.False(link.IsOpen);
    });

    [Fact]
    public void Refused_and_unanswered_connections_say_so() => Run(async (link, wire, time) =>
    {
        wire.Connecting = "refuse";
        Assert.Equal("Spotify’s page refused the connection", (await Assert.ThrowsAsync<SpotifyException>(() => link.Open("ws://x"))).Message);
        wire.Connecting = "silent";
        var t = link.Open("ws://x");
        time.AdvanceMs(2500);
        Assert.Equal("Spotify’s page did not accept the connection within 2500 ms", (await Assert.ThrowsAsync<SpotifyException>(() => t)).Message);
        Assert.True(wire.Sockets.Last().IsClosed);
    });

    [Fact]
    public void A_page_that_does_not_answer_costs_the_connection_and_leaves_no_timer() => Run(async (link, wire, time) =>
    {
        await link.Open("ws://x");
        wire.Sockets[0].Dead = true;
        var a = link.Send("Runtime.evaluate", Ask(), 6000);
        var b = link.Send("Runtime.evaluate", Ask(), 9000);
        time.AdvanceMs(6000);
        var e = await Assert.ThrowsAsync<SpotifyException>(() => a);
        Assert.Equal(("ETIMEDOUT", "Spotify did not answer within 6 s"), (e.Code, e.Message));
        Assert.Equal("ECLOSED", (await Assert.ThrowsAsync<SpotifyException>(() => b)).Code);
        Assert.False(link.IsOpen);
        Assert.Equal(0, time.PendingTimers);
    });

    [Fact]
    public void Spotify_closing_the_connection_is_told_once_and_only_for_the_live_one() => Run(async (link, wire, _) =>
    {
        var lost = 0;
        link.Lost = () => lost++;
        await link.Open("ws://x");
        await link.Open("ws://y");
        wire.Sockets[0].Closed();
        Assert.Equal(0, lost);
        wire.Sockets[1].Closed();
        Assert.Equal(1, lost);
        Assert.False(link.IsOpen);
    });

    [Fact]
    public void The_pages_value_its_error_and_its_silence_are_three_answers() => Run(async (link, wire, _) =>
    {
        await link.Open("ws://x");
        wire.Answer = (op, arg) => new JsonObject { ["ok"] = true, ["op"] = op, ["n"] = arg!["n"]!.GetValue<int>() };
        var v = await link.Evaluate(SpotifyPage.Expression("probe", new JsonObject { ["n"] = 7 }), 1000);
        Assert.Equal("probe", v.S("op"));
        Assert.Equal(7, SpotifyRules.Num(v, "n"));
        wire.Answer = (_, _) => JsonValue.Create("words");
        Assert.Equal("noanswer", (await link.Evaluate(SpotifyPage.Expression("probe", null), 1000)).S("code"));

        wire.Sockets[0].Dead = true;
        var t = link.Evaluate("x", 1000);
        wire.Sockets[0].Say("not json");
        wire.Sockets[0].Say("""{"id":999,"result":{}}""");
        Assert.False(t.IsCompleted);
        wire.Sockets[0].Say("""{"id":3,"result":{"exceptionDetails":{"text":"boom"}}}""");
        var threw = await t;
        Assert.Equal(("threw", "Spotify’s page threw: boom"), (threw.S("code"), threw.S("reason")));
        var u = link.Evaluate("x", 1000);
        wire.Sockets[0].Say("""{"id":4,"error":{"message":"no such thing"}}""");
        var e = await Assert.ThrowsAsync<SpotifyException>(() => u);
        Assert.Equal(("ECDP", "Spotify’s debugger said: no such thing"), (e.Code, e.Message));
    });
}
