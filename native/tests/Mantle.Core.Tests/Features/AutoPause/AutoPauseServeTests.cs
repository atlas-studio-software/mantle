using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.AutoPause;
using Xunit;

namespace Mantle.Core.Tests.Features.AutoPause;

/// <summary>
/// OFF STILL SERVES, READ-ONLY (EM t_255e02, the CEO's decision; a difference from Electron master 6f5735bb,
/// lib/features/autopause.js:151/:169). Quartz's Home music island said "The Spotify bridge is not running" on the
/// owner's PC: native auto-pause was switched off, so the link never started and nothing served /now. Now, with the
/// switch off (and the standalone helper not in charge), Mantle still joins the election and serves /ping and /now as
/// a host Quartz can find, and makes no auto-pause decision: a hold is refused (a can=host client gets the port), /resume
/// is ignored. /control (the Home island's Previous/Pause/Next) is passed to Spotify (lane now-control, EM t_61f216; it
/// was refused before). Switching on or off keeps the port.
/// Over the feature rig with ONE made-up test port (PortsFor(true, "48787"), what MANTLE_AUTOPAUSE_PORT gives in --test)
/// and a socket-free bind, and over the socket-free FakeNet for the step-down: no real port, no Spotify (--test dry runs).
/// </summary>
public class AutoPauseServeTests
{
    const string Sp = "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify";
    const int Port = 48787;
    static readonly AutoPauseCoexist.Verdict Free = new(false, "absent", null, null, "");
    static readonly string[] NowKeys = { "ok", "source", "title", "artist", "album", "status", "positionMs", "durationMs", "canNext", "canPrev", "canPlayPause", "held", "art", "artMime", "artHash" };

    sealed class Unsub : IDisposable { readonly Action _a; public Unsub(Action a) { _a = a; } public void Dispose() => _a(); }

    sealed class Kit
    {
        public Rig R = null!;
        public ManualTime T = null!;
        public AutoPauseHost? Host;
        public readonly List<int> Binds = new();
        public int Closed;
        public AutoPauseCoexist.Verdict Helper = Free;
        public void Ms(double ms) { for (double t = 0; t < ms; t += 50) T.AdvanceMs(Math.Min(50, ms - t)); }
        public bool Logged(string part) => R.Lines.Any(l => l.Contains(part, StringComparison.Ordinal));
        /// Every transport command the feature sent (each is a --test dry run): play, pause, toggle, next, previous.
        public int Transport => R.Platform.Calls.Count(c => c.Verb == "media");
    }

    static JsonObject Media() => new()
    {
        ["ok"] = true,
        ["sessions"] = new JsonArray(new JsonObject
        {
            ["aumid"] = Sp, ["status"] = "playing", ["playing"] = true, ["title"] = "Song", ["artist"] = "Artist", ["album"] = "Album",
            ["app"] = new JsonObject { ["name"] = "Spotify" },
            ["timeline"] = new JsonObject { ["positionMs"] = 61000, ["durationMs"] = 200000 },
            ["can"] = new JsonObject { ["next"] = true, ["previous"] = true, ["toggle"] = true },
        }),
    };

    /// <param name="switchOn">The saved switch in features.json (null = none saved: the feature's default, on).</param>
    static void T(bool? switchOn, Func<Kit, Task> body) => HostLoop.Run(async (loop, time) =>
    {
        var k = new Kit { T = time, R = new Rig(time) };
        k.R.Platform.Start();
        k.R.Platform.Answer("media", "{\"ok\":true,\"dryRun\":true}");
        k.R.Platform.Answer("autopause.peaks", "{\"ok\":true,\"warming\":false,\"sessions\":[]}");
        if (switchOn is bool on) k.R.Stores.Get("features.json").Put("autopause", JsonValue.Create(on));
        var media = Media();
        var h = new AutoPauseFeature.Host(Clock: new HostClock(time, loop), Check: () => Task.FromResult(k.Helper),
            Get: (port, route, ms, c) => Task.FromResult(LinkReply.Failed("ECONNREFUSED")),   // nobody else hosts
            Bind: (p, host) => { k.Binds.Add(p); k.Host = host; return new Unsub(() => k.Closed++); },
            Ports: AutoPauseFeature.PortsFor(true, Port.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            NowPlaying: new AutoPauseFeature.Media(() => media, fn => new Unsub(() => { })));
        var a = typeof(AutoPauseFeature).GetCustomAttribute<FeatureAttribute>()!;
        k.R.Host.Load(new[] { FeatureDescriptor.Of(a, () => new AutoPauseFeature(h), AutoPauseFeature.Options) });
        await k.R.Host.Installed;
        try { await body(k); }
        catch (Exception e) { throw new Xunit.Sdk.XunitException(e.Message + " || host log: " + string.Join(" / ", k.R.Lines.TakeLast(25))); }
        finally { await k.R.Host.StopAllAsync("the test ended"); }
    });

    static async Task<JsonElement> Switch(Kit k, bool on)
    {
        var r = await k.R.Bus.CallAsync("autopause.switch", new JsonObject { ["on"] = on });
        Assert.True(r.Ok, "autopause.switch: " + r.Error);
        return r.Result;
    }

    static async Task<JsonObject> Get(Kit k, string target, string method = "GET", string body = "")
    {
        Assert.NotNull(k.Host);
        var a = await k.Host!.Handle(Ap.Req(target, Port, method, body: body));
        Assert.NotNull(a);
        Assert.Equal(200, a!.Code);
        return a.Json!;
    }

    static void Serving(Kit k)
    {
        Assert.Equal(new[] { Port }, k.Binds);
        Assert.True(k.Logged("serving the bridge-compatible API on 127.0.0.1:" + Port), "no serving line");
        Assert.True(k.Logged("auto-pause link: this app is the host on " + Port), "no host line");
    }

    static async Task PingAndNow(Kit k, bool readOnly)
    {
        var ping = await Get(k, "/ping");
        Assert.Equal((true, "spotify-autopause", "mantle", 2, Port), ((bool)ping["ok"]!, (string)ping["app"]!, (string)ping["server"]!, (int)ping["protocol"]!, (int)ping["port"]!));
        Assert.Equal(readOnly, ping["readOnly"] is JsonValue ro && ro.TryGetValue(out bool b) && b);
        // the shape Quartz's Home island reads (contracts/spotify-autopause.md, Quartz nowJson)
        var now = await Get(k, "/now");
        foreach (var key in NowKeys) Assert.True(now.ContainsKey(key), "/now has no " + key);
        Assert.Equal((true, Sp, "Song", "Artist", "playing"), ((bool)now["ok"]!, (string)now["source"]!, (string)now["title"]!, (string)now["artist"]!, (string)now["status"]!));
        Assert.Equal((61000L, 200000L, true, true, true), ((long)now["positionMs"]!, (long)now["durationMs"]!, (bool)now["canNext"]!, (bool)now["canPrev"]!, (bool)now["canPlayPause"]!));
    }

    // (a) FAILS on d47df403: with the switch off nothing was bound (k.Host stays null)
    [Fact]
    public void Switch_off_the_in_charge_host_still_serves_ping_and_now_read_only_on_the_test_port() => T(false, async k =>
    {
        k.Ms(2000);
        Assert.True(k.Logged("in charge: the standalone helper is off"));
        Serving(k);
        await PingAndNow(k, readOnly: true);
        Assert.Equal(0, k.Transport);
    });

    // AUTO-110: the port is closed for the standalone helper, whatever the switch says, and opened again when the helper goes
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_port_is_closed_while_the_standalone_helper_is_in_charge_and_opened_again_after(bool on) => T(on, async k =>
    {
        k.Ms(2000);
        Serving(k);
        k.Helper = new(true, "enabled", null, null, AutoPauseCoexist.InChargeWords);
        k.Ms(AutoPauseFeature.CoexistMsDefault + 100);
        Assert.Equal(1, k.Closed);
        k.Ms(5000);
        Assert.Single(k.Binds);
        k.Helper = Free;
        k.Ms(AutoPauseFeature.CoexistMsDefault + 2000);
        Assert.Equal(new[] { Port, Port }, k.Binds);
        Assert.Equal(1, k.Closed);
        await PingAndNow(k, readOnly: !on);
        Assert.Equal(0, k.Transport);
    });

    // (b) with the switch off a hold is refused and /resume ignored (no auto-pause decision), but the island's transport
    // presses reach Spotify (lane now-control, EM t_61f216: Quartz's Previous/Pause/Next did nothing on the owner's PC)
    [Fact]
    public void Switch_off_a_hold_is_refused_and_resume_ignored_but_transport_reaches_Spotify() => T(false, async k =>
    {
        k.Ms(2000);
        Serving(k);
        var hold = await Get(k, "/pause?src=browser");                         // a client that cannot host
        Assert.Equal((false, AutoPauseHost.OffReason, false), ((bool)hold["ok"]!, (string)hold["reason"]!, (bool)hold["stepDown"]!));
        Assert.Equal(0, k.Transport);                                          // the refused hold paused nothing
        foreach (var cmd in new[] { "play", "pause", "toggle", "next", "prev" })
        {
            var c = await Get(k, "/control?cmd=" + cmd);
            Assert.Equal((true, cmd), ((bool)c["ok"]!, (string)c["cmd"]!));
        }
        var posted = await Get(k, "/control", "POST", "{\"cmd\":\"play\"}");
        Assert.True((bool)posted["ok"]!);
        var resume = await Get(k, "/resume?src=browser");                      // nothing is held here: ignored, in words
        Assert.Equal((true, "none", AutoPauseHost.OffWords), ((bool)resume["ok"]!, (string)resume["action"]!, (string)resume["reason"]!));
        k.Ms(3000);
        Assert.Equal(6, k.Transport);                                          // the 6 presses, each a --test dry run; nothing else
        Assert.Equal(0, (await Get(k, "/ping"))["holds"]!.AsArray().Count);
        Assert.Equal(0, k.Closed);                                             // no can=host client: the port stays
    });

    // (b) a can=host client: refused, and the read-only host steps down so it can host; Mantle looks again 1.5 s later
    [Fact]
    public void Switch_off_a_can_host_hold_makes_Mantle_step_down_and_bind_again_when_nobody_took_the_port() => T(false, async k =>
    {
        k.Ms(2000);
        Serving(k);
        var hold = await Get(k, "/pause?src=quartz&can=host");
        Assert.Equal((false, AutoPauseHost.OffReason, true), ((bool)hold["ok"]!, (string)hold["reason"]!, (bool)hold["stepDown"]!));
        k.Ms(200);
        Assert.Equal(1, k.Closed);
        Assert.True(k.Logged("bridge-compatible API closed (an app that can decide asked to hold Spotify)"), "no step-down close line");
        k.Ms(AutoPauseLink.StepDownMs - 500);
        Assert.Equal(1, k.Binds.Count);                                        // the quiet: the other app gets the port first
        k.Ms(1000);
        Assert.Equal(new[] { Port, Port }, k.Binds);                           // nobody took it: read-only again
        Assert.Equal(0, k.Transport);
    });

    // (c) unchanged with the switch on: it serves as the deciding host, and /control reaches Spotify (a dry run)
    [Fact]
    public void Switch_on_the_host_serves_ping_and_now_and_decides_as_before() => T(null, async k =>
    {
        k.Ms(2000);
        Serving(k);
        await PingAndNow(k, readOnly: false);
        var next = await Get(k, "/control?cmd=next");
        Assert.Equal((true, "next"), ((bool)next["ok"]!, (string)next["cmd"]!));
        Assert.Equal(1, k.Transport);
    });

    // switching at run time changes the mode, never the port
    [Fact]
    public void Turning_the_switch_on_and_off_keeps_the_port_and_only_changes_the_mode() => T(false, async k =>
    {
        k.Ms(2000);
        Serving(k);
        Assert.True((bool)(await Get(k, "/ping"))["readOnly"]!);
        Assert.True((await Switch(k, true)).GetProperty("on").GetBoolean());
        k.Ms(2000);
        Assert.Null((await Get(k, "/ping"))["readOnly"]);
        Assert.True((bool)(await Get(k, "/control?cmd=next"))["ok"]!);
        Assert.False((await Switch(k, false)).GetProperty("on").GetBoolean());
        k.Ms(2000);
        Assert.True((bool)(await Get(k, "/ping"))["readOnly"]!);
        Assert.True((bool)(await Get(k, "/control?cmd=next"))["ok"]!);         // read-only still passes transport (lane now-control)
        Assert.Equal(new[] { Port }, k.Binds);                                 // one bind,
        Assert.Equal(0, k.Closed);                                             // never closed
        Assert.False(k.Logged("bridge-compatible API closed"));
    });

    // over FakeNet: a read-only Mantle hosting, then Quartz (auto-pause on) holds: Quartz becomes the host and pauses,
    // Mantle becomes its client, and Mantle never paused or played (docs/autopause-protocol.md Roles 1 and 4)
    [Fact]
    public void A_read_only_Mantle_hands_the_port_to_Quartz_when_Quartz_holds_and_follows_it() => HostLoop.Run(async (loop, time) =>
    {
        var sp = new FakeSpotify(); var net = new FakeNet(); var c = Ap.Clock(loop, time);
        async Task Step(double ms) { for (double t = 0; t < ms; t += 50) { time.AdvanceMs(Math.Min(50, ms - t)); for (int i = 0; i < 10; i++) await Task.Yield(); } }
        var m = new LinkApp("mantle", Ap.Ports, sp, net, c, decides: () => false);
        await m.Link.Start();
        Assert.Equal(("host", true), (m.Link.Role, m.Host.Running));
        var q = new LinkApp("quartz", Ap.Ports, sp, net, c);
        await q.Link.Start();
        Assert.Equal("client", q.Link.Role);
        await q.Link.SetHeld(true);
        await Step(AutoPauseLink.StepDownMs + 1000);
        await q.Engine.Idle();
        string Logs() => $"mantle: {string.Join(" / ", m.Logs.TakeLast(12))} || quartz: {string.Join(" / ", q.Logs.TakeLast(12))}";
        Assert.True(q.Link.Role == "host" && m.Link.Role == "client", Logs());
        Assert.Equal(("paused", 1), (sp.State, sp.Pauses.GetValueOrDefault("quartz")));
        Assert.Equal((0, 0), (sp.Pauses.GetValueOrDefault("mantle"), sp.Plays.GetValueOrDefault("mantle")));
        await q.Link.SetHeld(false);
        await q.Engine.Idle();
        Assert.Equal("playing", sp.State);
        Assert.Equal(0, sp.Plays.GetValueOrDefault("mantle"));
        await Task.WhenAll(m.Link.Stop("done"), q.Link.Stop("done"));
    });
}
