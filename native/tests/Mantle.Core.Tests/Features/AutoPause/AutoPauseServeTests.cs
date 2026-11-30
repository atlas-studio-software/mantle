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
/// WHEN Mantle serves the bridge-compatible API (EM t_37e3da: Quartz's Home music island said "The Spotify bridge is not
/// running" while the owner's live native r19 had logged only "installed" and "in charge: the standalone helper is off").
/// The API (and so /now, which the island reads) is served only by the link's HOST, and the link takes part only while
/// the auto-pause switch is on: AutoPauseFeature.cs:116 (CanHost) and :184-193 (SyncLink), the same as Electron master
/// 6f5735bb lib/features/autopause.js:151 and :168-172. So with the switch off nothing is bound and the link logs
/// nothing at all (Stop on a link that never started returns silently, AutoPauseLink.cs:302): exactly the owner's log.
/// Over the feature rig with ONE made-up test port (PortsFor(true, "48787"), what MANTLE_AUTOPAUSE_PORT gives in --test)
/// and a socket-free bind: nothing touches a real port or Spotify (every command is a --test dry run).
/// </summary>
public class AutoPauseServeTests
{
    const string Sp = "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify";
    const int Port = 48787;
    static readonly AutoPauseCoexist.Verdict Free = new(false, "absent", null, null, "");

    sealed class Unsub : IDisposable { readonly Action _a; public Unsub(Action a) { _a = a; } public void Dispose() => _a(); }

    sealed class Kit
    {
        public Rig R = null!;
        public ManualTime T = null!;
        public AutoPauseHost? Host;
        public readonly List<int> Binds = new();
        public int Closed;
        public void Ms(double ms) { for (double t = 0; t < ms; t += 50) T.AdvanceMs(Math.Min(50, ms - t)); }
        public bool Logged(string part) => R.Lines.Any(l => l.Contains(part, StringComparison.Ordinal));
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
        var h = new AutoPauseFeature.Host(Clock: new HostClock(time, loop), Check: () => Task.FromResult(Free),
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

    static async Task<JsonObject> Get(Kit k, string target)
    {
        Assert.NotNull(k.Host);
        var a = await k.Host!.Handle(Ap.Req(target, Port));
        Assert.NotNull(a);
        Assert.Equal(200, a!.Code);
        return a.Json!;
    }

    static void NoLinkLine(Kit k)
    {
        Assert.Empty(k.Binds);
        Assert.DoesNotContain(k.R.Lines, l => l.Contains("auto-pause link:", StringComparison.Ordinal));
        Assert.DoesNotContain(k.R.Lines, l => l.Contains("bridge-compatible API", StringComparison.Ordinal));
        Assert.DoesNotContain(k.R.Lines, l => l.Contains("threw", StringComparison.Ordinal));
    }

    [Fact]
    public void Switch_off_binds_no_port_and_the_log_has_only_installed_and_in_charge_as_on_the_owners_PC() => T(false, k =>
    {
        k.Ms(2000);
        Assert.True(k.Logged("installed") && k.Logged("in charge: the standalone helper is off"));
        NoLinkLine(k);
        k.Ms(AutoPauseFeature.CoexistMsDefault * 2 + 100);    // later coexistence checks change nothing while it is off
        NoLinkLine(k);
        return Task.CompletedTask;
    });

    [Fact]
    public void Switch_on_the_in_charge_host_serves_ping_and_now_on_the_test_port() => T(null, async k =>
    {
        k.Ms(2000);
        Assert.Equal(new[] { Port }, k.Binds);
        Assert.True(k.Logged("serving the bridge-compatible API on 127.0.0.1:" + Port), "no serving line");
        Assert.True(k.Logged("auto-pause link: this app is the host on " + Port), "no host line");
        var ping = await Get(k, "/ping");
        Assert.Equal((true, "spotify-autopause", "mantle", 2), ((bool)ping["ok"]!, (string)ping["app"]!, (string)ping["server"]!, (int)ping["protocol"]!));
        Assert.Equal(Port, (int)ping["port"]!);
        // the shape Quartz's Home island reads (contracts/spotify-autopause.md, Quartz nowJson)
        var now = await Get(k, "/now");
        foreach (var key in new[] { "ok", "source", "title", "artist", "album", "status", "positionMs", "durationMs", "canNext", "canPrev", "canPlayPause", "held", "art", "artMime", "artHash" })
            Assert.True(now.ContainsKey(key), "/now has no " + key);
        Assert.Equal((true, Sp, "Song", "Artist", "playing"), ((bool)now["ok"]!, (string)now["source"]!, (string)now["title"]!, (string)now["artist"]!, (string)now["status"]!));
        Assert.Equal((61000L, 200000L, true, true, true), ((long)now["positionMs"]!, (long)now["durationMs"]!, (bool)now["canNext"]!, (bool)now["canPrev"]!, (bool)now["canPlayPause"]!));
    });

    [Fact]
    public void Turning_the_switch_on_serves_at_once_and_off_closes_the_API_again() => T(false, async k =>
    {
        k.Ms(2000);
        NoLinkLine(k);
        var on = await Switch(k, true);
        Assert.True(on.GetProperty("on").GetBoolean());
        k.Ms(2000);
        Assert.Equal(new[] { Port }, k.Binds);
        Assert.True(k.Logged("serving the bridge-compatible API on 127.0.0.1:" + Port), "no serving line after the switch went on");
        Assert.Equal("spotify-autopause", (string)(await Get(k, "/ping"))["app"]!);
        var off = await Switch(k, false);
        Assert.False(off.GetProperty("on").GetBoolean());
        k.Ms(500);
        Assert.Equal(1, k.Closed);
        Assert.True(k.Logged("bridge-compatible API closed (" + AutoPauseFeature.TurnedOff + ")"), "no closed line after the switch went off");
    });
}
