using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Mantle.Core.Features.QuickSettings;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Mantle.Core.Tests.Platform;
using Xunit;

namespace Mantle.Core.Tests.QuickSettings;

/// <summary>Quick settings' store: what a part that cannot be read says, how pushes reach the panel, what a new listener gets, and the watch that stops (main.js qsStore, qsWatch).</summary>
public class QsServiceRowsTests
{
    sealed class Kit
    {
        public readonly FakePlatform P = new();
        public readonly TestEvents E = new();
        public readonly ManualScheduler S = new();
        public readonly List<string> Lines = new();
        public readonly QsService Svc;

        public Kit(bool start = true)
        {
            P.Answer("wifi", "{\"ok\":true,\"present\":true,\"on\":true,\"connected\":true,\"ssid\":\"Home\",\"signal\":60}")
                .Answer("bluetooth", "{\"ok\":true,\"present\":true,\"on\":false}")
                .Answer("brightness", "{\"ok\":true,\"present\":true,\"level\":70}")
                .Answer("volume", "{\"level\":40,\"muted\":false}")
                .Answer("power", "{\"ok\":true,\"present\":true,\"percent\":72,\"ac\":false,\"charging\":false}");
            Svc = new QsService(new QsOptions { Platform = P, Events = E, Host = S, Test = false, Log = Lines.Add });
            if (start) P.Start();
        }

        public Kit NightLight() { P.Answer("nightlight", "{\"ok\":true,\"present\":true,\"on\":false}"); return this; }
        public int Reads(string verb) => P.Calls.Count(c => c.Verb == verb && c.ArgsJson == "{}");
        public JsonElement[] Sent => E.Published.Where(p => p.Name == QsService.Event).Select(p => ((QsSnapshot)p.Payload!).Body).ToArray();
        public JsonElement Replayed => ((QsSnapshot)E.ReplayValue(QsService.Event)!).Body;
    }

    static void T(Func<Task> body) => HostLoop.Run(async (_, _) => await body());

    static async Task Pass(Kit k, double ms)
    {
        for (int i = 0; i < 6; i++) await Task.Yield();
        k.S.Advance(ms);
        for (int i = 0; i < 6; i++) await Task.Yield();
    }

    static string[] Parts(JsonElement body) => QsParts.All.Select(p => p.Key).Where(key => body.TryGetProperty(key, out _)).ToArray();

    [Fact]
    public void A_send_that_throws_does_not_jam_the_slider() => T(async () => {
        var s = new ManualScheduler();
        var sent = new List<int>();
        int idle = 0;
        bool broken = true;
        var q = new LatestSender<int>(v => {
            sent.Add(v);
            return broken ? throw new InvalidOperationException("the bridge went away") : Task.FromResult(true);
        }, (d, f) => s.Delay(d, f), () => s.NowMs, 16, () => idle++);
        Assert.True(q.Push(30));
        await Task.Yield();
        Assert.False(q.Busy);
        Assert.Equal(1, idle);
        broken = false;
        Assert.True(q.Push(30));   // the value Windows never got may be asked for again
        s.Advance(16);
        await Task.Yield();
        Assert.Equal(new[] { 30, 30 }, sent);
        Assert.False(q.Busy);
        Assert.False(q.Push(30));   // and now Windows has it
        Assert.True(q.Push(31));
    });

    [Fact]
    public void A_part_an_older_sidecar_does_not_know_says_to_rebuild_it() => T(async () => {
        var k = new Kit();   // no night light command
        var part = await k.Svc.ReadPartAsync(QsParts.Find("nightlight")!);
        Assert.False(QsParts.IsOk(part));
        Assert.Equal("Night light cannot be read: the sidecar exe has no \"nightlight\" command yet: " + PlatformWords.Rebuild, QsParts.Str(part["reason"]));
        k.P.Handle("nightlight", _ => PlatformReply.Fail(PlatformOutcome.Failed, "the registry key is missing"));
        part = await k.Svc.ReadPartAsync(QsParts.Find("nightlight")!);
        Assert.Equal("Night light cannot be read: the registry key is missing", QsParts.Str(part["reason"]));
        // the other parts are not touched by it
        Assert.True(QsParts.IsOk(await k.Svc.ReadPartAsync(QsParts.Find("wifi")!)));
    });

    [Fact]
    public void A_burst_of_pushed_parts_reaches_the_panel_in_one_go() => T(async () => {
        var k = new Kit();
        k.P.Raise("qs", "{\"part\":\"wifi\",\"state\":{\"ok\":true,\"present\":true,\"on\":false}}");
        k.P.Raise("qs", "{\"part\":\"bluetooth\",\"state\":{\"ok\":true,\"present\":true,\"on\":true}}");
        k.P.Raise("qs", "{\"part\":\"wifi\",\"state\":{\"ok\":true,\"present\":true,\"on\":true,\"connected\":true,\"ssid\":\"Cafe\"}}");
        await Pass(k, 7);
        Assert.Empty(k.Sent);
        await Pass(k, 1);
        var body = Assert.Single(k.Sent);
        Assert.Equal("Cafe", body.GetProperty("wifi").GetProperty("ssid").GetString());
        Assert.True(body.GetProperty("bluetooth").GetProperty("on").GetBoolean());
        await Pass(k, 1000);
        Assert.Single(k.Sent);
        k.P.Raise("qs", "{\"part\":\"bluetooth\",\"state\":{\"ok\":true,\"present\":true,\"on\":false}}");
        await Pass(k, 8);
        Assert.Equal(2, k.Sent.Length);
        Assert.Equal("Cafe", k.Sent[1].GetProperty("wifi").GetProperty("ssid").GetString());   // the whole picture each time
    });

    [Fact]
    public void A_new_panel_gets_what_was_read_so_far_and_never_a_part_that_was_not() => T(async () => {
        var k = new Kit().NightLight();
        Assert.Empty(Parts(k.Replayed));
        k.P.Raise("qs", "{\"part\":\"wifi\",\"state\":{\"ok\":true,\"present\":true,\"on\":true}}");
        Assert.Equal(new[] { "wifi" }, Parts(k.Replayed));
        await k.Svc.ReadAllAsync();
        Assert.Equal(QsParts.All.Select(p => p.Key), Parts(k.Replayed));
        JsonElement? got = null;
        using (k.E.Subscribe<QsSnapshot>(QsService.Event, s => got = s.Body)) { }
        Assert.Equal(40, got!.Value.GetProperty("volume").GetProperty("level").GetDouble());
    });

    [Fact]
    public void Every_part_is_read_2500_ms_after_the_sidecar_is_up_before_any_panel_opens() => T(async () => {
        var k = new Kit(start: false).NightLight();
        k.P.Answer("volwatch", "{\"ok\":true}").Answer("net", "{\"ok\":true,\"state\":\"none\"}").Answer("battery", "{\"ok\":true,\"present\":false}");
        _ = new BarReadouts(new ReadoutOptions { Platform = k.P, Events = k.E, Host = k.S, Qs = k.Svc, Log = k.Lines.Add, Quitting = () => false });
        k.P.Start();
        await Pass(k, 2400);
        Assert.Equal(0, k.Reads("wifi"));
        await Pass(k, 200);
        foreach (var p in QsParts.All) Assert.True(k.Reads(p.Verb) >= 1, p.Label + " was not read");
        Assert.Equal(QsParts.All.Select(p => p.Key), Parts(k.Replayed));
        Assert.False(k.Svc.Watching);
    });

    [Fact]
    public void A_watch_that_stops_in_the_sidecar_is_a_re_read_every_2_seconds_until_the_lease_is_renewed() => T(async () => {
        var k = new Kit().NightLight();
        k.P.Answer("qswatch", "{\"ok\":true}");
        await k.Svc.WatchAsync(true, "the panel opened");
        await Pass(k, 5000);
        Assert.Equal(0, k.Reads("wifi"));   // pushed, so nothing is asked for
        k.P.Raise("qs", "{\"reason\":\"the Wi-Fi listener stopped\"}");
        Assert.Contains("qs: the Wi-Fi listener stopped; the panel re-reads every 2 s instead", k.Lines);
        await Pass(k, 2001);
        Assert.Equal(1, k.Reads("wifi"));
        await Pass(k, 2001);
        Assert.Equal(2, k.Reads("wifi"));
        k.P.Raise("qs", "{}");
        Assert.Contains("qs: the sidecar's watch stopped without a reason; the panel re-reads every 2 s instead", k.Lines);
        await Pass(k, QsService.RenewMs);   // the next lease is answered: pushes again
        int n = k.Reads("wifi");
        await Pass(k, 10000);
        Assert.Equal(n, k.Reads("wifi"));
        // a closed panel that hears it does not start reading
        await k.Svc.WatchAsync(false, "the panel closed");
        k.P.Raise("qs", "{\"reason\":\"the Wi-Fi listener stopped\"}");
        await Pass(k, 10000);
        Assert.Equal(n, k.Reads("wifi"));
    });
}
