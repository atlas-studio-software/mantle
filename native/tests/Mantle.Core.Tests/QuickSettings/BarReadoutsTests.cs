using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.QuickSettings;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Mantle.Core.Tests.Platform;
using Xunit;

namespace Mantle.Core.Tests.QuickSettings;

/// <summary>The status island's readouts behind the bar (main.js volumeStore, netPush, batteryPush, their watches and re-reads).</summary>
public class BarReadoutsTests
{
    const string NetUp = "{\"ok\":true,\"state\":\"connected\",\"kind\":\"wifi\",\"internet\":true,\"local\":true,\"adapter\":\"Wi-Fi\",\"adapterType\":\"wifi\",\"wifi\":{\"present\":true,\"on\":true,\"connected\":true,\"ssid\":\"Home\",\"signal\":60,\"band\":\"5 GHz\",\"reason\":null},\"reason\":null}";
    const string BatOn = "{\"ok\":true,\"present\":true,\"percent\":72,\"ac\":false,\"charging\":false,\"saver\":false,\"secondsLeft\":11520,\"minutesLeft\":192,\"lowAt\":10,\"criticalAt\":5,\"capacity\":50,\"reason\":null}";

    static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    sealed class Kit
    {
        public readonly FakePlatform P = new();
        public readonly TestEvents E = new();
        public readonly ManualScheduler S = new();
        public readonly List<string> Lines = new();
        public QsService Qs = null!;
        public BarReadouts R = null!;
        public bool Quit;

        public Kit Make(bool start = true, bool test = false, string? fixture = null)
        {
            P.Answer("volwatch", "{\"ok\":true}").Answer("net", NetUp).Answer("battery", BatOn)
                .Answer("volume", "{\"level\":40,\"muted\":false}")
                .Answer("wifi", "{\"ok\":true,\"present\":true,\"on\":true,\"connected\":true,\"ssid\":\"Home\",\"signal\":60}")
                .Answer("bluetooth", "{\"ok\":true,\"present\":true,\"on\":false}")
                .Answer("brightness", "{\"ok\":true,\"present\":true,\"level\":70}")
                .Answer("nightlight", "{\"ok\":true,\"present\":true,\"on\":false}")
                .Answer("power", "{\"ok\":true,\"present\":true,\"percent\":72,\"ac\":false,\"charging\":false}");
            Qs = new QsService(new QsOptions { Platform = P, Events = E, Host = S, Test = test, Log = Lines.Add, Fixture = fixture });
            R = new BarReadouts(new ReadoutOptions { Platform = P, Events = E, Host = S, Qs = Qs, Log = Lines.Add, Quitting = () => Quit });
            if (start) P.Start();
            return this;
        }

        public JsonObject[] Sent(string ev) => E.Published.Where(p => p.Name == ev).Select(p => ((Readout)p.Payload!).Json()!).ToArray();
        public string[] Asked(string verb) => P.Calls.Where(c => c.Verb == verb).Select(c => c.ArgsJson).ToArray();
        public bool Said(string text) => Lines.Any(l => l.Contains(text, StringComparison.Ordinal));
    }

    static void T(Func<Kit, Task> body) => HostLoop.Run(async (_, _) => await body(new Kit()));

    static async Task Settle(Kit k, double ms = 0)
    {
        for (int i = 0; i < 6; i++) await Task.Yield();
        k.S.Advance(ms);
        for (int i = 0; i < 6; i++) await Task.Yield();
    }

    static string? Why(JsonObject? r) => QsParts.Str(r?["reason"]);

    [Fact]
    public void A_volume_change_is_pushed_once_and_replayed_to_a_new_page() => T(async k => {
        k.Make();
        Assert.Equal(new[] { "{\"on\":true}" }, k.Asked("volwatch"));
        k.P.Raise("volume", "{\"level\":40,\"muted\":false,\"via\":\"watch\"}");
        k.P.Raise("volume", "{\"level\":40,\"muted\":false,\"via\":\"watch\"}");
        k.P.Raise("volume", "{\"level\":40,\"muted\":true}");
        await Settle(k);
        var sent = k.Sent("volume");
        Assert.Equal(new[] { "{\"ok\":true,\"level\":40,\"muted\":false,\"reason\":null}", "{\"ok\":true,\"level\":40,\"muted\":true,\"reason\":null}" },
            sent.Select(s => s.ToJsonString()));
        Assert.True(QsParts.IsTrue(((Readout)k.E.ReplayValue("volume")!).Json()!["muted"]));
    });

    [Fact]
    public void Nothing_read_yet_replays_no_reading() => T(async k => {
        k.Make(start: false);
        foreach (var ev in new[] { "volume", "net", "battery" }) Assert.Null(((Readout)k.E.ReplayValue(ev)!).Json());
        await Settle(k);
    });

    [Fact]
    public void A_set_reaches_the_speakers_reading_in_the_same_step() => T(async k => {
        k.Make();
        k.P.Handle("volume", a => PlatformReply.Success(J(a.TryGetProperty("set", out var v) || a.TryGetProperty("level", out v)
            ? "{\"level\":" + v.GetRawText() + ",\"muted\":false}" : "{\"level\":40,\"muted\":false}")));
        var r = await k.Qs.SetAsync("volume", J("55"));
        Assert.True(r.Ok, r.Reason);
        Assert.Equal(55, QsParts.Num(k.Sent("volume").Last()["level"]));
        Assert.Equal(55, QsParts.Num(k.R.Volume!["level"]));
    });

    [Fact]
    public void A_failed_volume_listener_is_logged_and_read_the_ordinary_way() => T(async k => {
        k.Make();
        k.P.Raise("volume", "{\"ok\":false,\"reason\":\"no audio device\"}");
        await Settle(k);
        Assert.True(k.Said("volume watch: no audio device; the glyph updates when the panel opens"));
        Assert.Contains("{}", k.Asked("volume"));
        Assert.Equal(40, QsParts.Num(k.R.Volume!["level"]));
        k.P.Raise("volume", "{\"muted\":false}");
        await Settle(k);
        Assert.Equal(VolumeView.NoLevel, Why(k.R.Volume));
        Assert.True(k.Said("mantle: volume: " + VolumeView.NoLevel));
    });

    /// Without a playback device the sidecar says so every 30 s for as long as the PC runs.
    [Fact]
    public void No_sound_device_is_said_once_and_a_device_plugged_in_is_shown_at_once_BAR_701() => T(async k => {
        const string none = "{\"ok\":false,\"reason\":\"there is no default playback device\",\"via\":\"device\"}";
        k.Make();
        k.P.Handle("volume", _ => PlatformReply.Success(J("{\"ok\":false,\"reason\":\"no playback device\"}")));
        await Settle(k);
        int Said(string s) => k.Lines.Count(l => l.Contains(s, StringComparison.Ordinal));
        int before = k.Asked("volume").Count();
        for (int i = 0; i < 20; i++) { k.P.Raise("volume", none); await Settle(k); }
        Assert.Equal((1, 1), (Said("volume watch: there is no default playback device"), k.Asked("volume").Count() - before));

        k.P.Raise("volume", none.Replace("there is no default playback device", "the playback device refused its volume control"));   // another reason
        await Settle(k);
        Assert.Equal((1, 2), (Said("volume watch: the playback device refused"), k.Asked("volume").Count() - before));

        k.P.Raise("volume", "{\"ok\":true,\"level\":35,\"muted\":false,\"via\":\"device\"}");   // plugged in: the push itself is the news
        await Settle(k);
        Assert.Equal(35, QsParts.Num(k.R.Volume!["level"]));
        Assert.Equal(2, k.Asked("volume").Count() - before);

        k.P.Raise("volume", none);   // and pulled out again: said again
        await Settle(k);
        Assert.Equal((2, 3), (Said("volume watch: there is no default playback device"), k.Asked("volume").Count() - before));
        Assert.True(QsParts.IsFalse(k.R.Volume!["ok"]));
    });

    /// A device whose listener Windows refuses can still be read: the glyph keeps following it, without a line each time.
    [Fact]
    public void A_refused_listener_is_said_once_and_the_level_is_still_read_BAR_701() => T(async k => {
        k.Make();
        int level = 40;
        k.P.Handle("volume", _ => PlatformReply.Success(J("{\"level\":" + level + ",\"muted\":false}")));
        const string refused = "{\"ok\":false,\"reason\":\"Windows refused the volume listener\"}";
        k.P.Raise("volume", refused);
        await Settle(k);
        level = 55;
        k.P.Raise("volume", refused);
        await Settle(k);
        Assert.Equal(55, QsParts.Num(k.R.Volume!["level"]));
        Assert.Single(k.Lines, l => l.Contains("volume watch: ", StringComparison.Ordinal));
    });

    [Fact]
    public void Volume_get_waits_for_the_first_push_while_the_sidecar_starts() => T(async k => {
        k.Make(start: false);
        var got = k.R.VolumeGetAsync().AsTask();
        await Settle(k, 14000);
        Assert.False(got.IsCompleted);
        Assert.Empty(k.P.Calls);
        k.P.Raise("volume", "{\"level\":31,\"muted\":false}");
        Assert.Equal(31, QsParts.Num((await got)["level"]));
        Assert.Empty(k.P.Calls);   // answered by the push, not by a read
    });

    [Fact]
    public void Volume_get_gives_up_waiting_after_15_seconds_and_reads() => T(async k => {
        k.Make(start: false);
        var got = k.R.VolumeGetAsync().AsTask();
        await Settle(k, 15001);
        var r = await got;
        Assert.True(QsParts.IsFalse(r["ok"]));
        Assert.Contains("sidecar has not been started yet", Why(r));
    });

    [Fact]
    public void Volume_set_needs_a_level_or_a_muted_flag_and_a_test_run_is_a_dry_run() => T(async k => {
        k.Make(test: true, fixture: "{\"volume\":{\"level\":62,\"muted\":false}}");
        Assert.Equal("volume.set needs a level or a muted flag", Why(await k.R.VolumeSetAsync(default, default)));
        var r = await k.R.VolumeSetAsync(J("20"), J("true"));
        Assert.Equal((20.0, true), (QsParts.Num(r["level"]) ?? -1, QsParts.IsTrue(r["muted"])));
        Assert.Empty(k.Asked("volume"));
        Assert.True(k.Said("nothing was sent"));
    });

    [Fact]
    public void The_network_payload_passes_through_and_only_a_shown_change_is_pushed() => T(async k => {
        k.Make();
        k.P.Raise("net", NetUp);
        await Settle(k);
        var one = Assert.Single(k.Sent("net"));
        Assert.Equal(JsonNode.Parse(NetUp)!.ToJsonString(), one.ToJsonString());   // whole, without the event's own keys
        k.P.Raise("net", NetUp.Replace("\"signal\":60", "\"signal\":74"));         // still three quarters
        k.P.Raise("net", NetUp.Replace("5 GHz", "6 GHz"));                         // not shown
        Assert.Single(k.Sent("net"));
        k.P.Raise("net", NetUp.Replace("\"signal\":60", "\"signal\":76"));
        k.P.Raise("net", NetUp.Replace("\"signal\":60", "\"signal\":76").Replace("Home", "Cafe"));
        Assert.Equal(3, k.Sent("net").Length);
        Assert.Equal("Cafe", QsParts.Str(((Readout)k.E.ReplayValue("net")!).Json()!["wifi"]!["ssid"]));
    });

    [Fact]
    public void The_network_is_checked_fast_only_while_quick_settings_is_watched() => T(async k => {
        k.P.Answer("qs", "{\"ok\":true}");
        k.Make();
        await k.Qs.WatchAsync(true, "the panel opened");
        await Settle(k);
        await k.Qs.WatchAsync(false, "the panel closed");
        await Settle(k);
        Assert.Equal(new[] { false, true, false }, k.Asked("net").Where(a => a.Contains("watch")).Select(a => J(a).GetProperty("fast").GetBoolean()));
    });

    [Fact]
    public void Net_get_answers_the_last_push_else_waits_or_reads_once() => T(async k => {
        k.Make(start: false);
        var got = k.R.NetGetAsync().AsTask();
        await Settle(k, 5000);
        Assert.False(got.IsCompleted);
        k.P.Raise("net", NetUp);
        Assert.Equal("connected", QsParts.Str((await got)["state"]));
        k.P.Start();
        int before = k.Asked("net").Length;
        await k.R.NetGetAsync();
        Assert.Equal(before, k.Asked("net").Length);
        var fresh = new Kit().Make();
        await fresh.R.NetGetAsync();
        var call = fresh.P.Calls.Last(c => c.Verb == "net");
        Assert.Equal(("{\"op\":\"get\"}", TimeSpan.FromSeconds(4)), (call.ArgsJson, call.Timeout));
    });

    [Fact]
    public void A_network_that_cannot_be_read_says_which_step_failed() => T(async k => {
        k.Make(start: false);
        k.P.Handle("net", _ => PlatformReply.Fail(PlatformOutcome.TimedOut, "no answer in 4 s"));
        k.P.Start();
        await Settle(k);
        Assert.Equal("the network readout is not being watched: no answer in 4 s", Why(k.R.Net));
        var fresh = new Kit().Make();
        fresh.P.Handle("net", _ => PlatformReply.Fail(PlatformOutcome.TimedOut, "no answer in 4 s"));
        Assert.Equal("the network state cannot be read: no answer in 4 s", Why(await fresh.R.NetGetAsync()));
        fresh.P.Handle("net", _ => PlatformReply.Fail(PlatformOutcome.Failed, "unknown command: net"));
        fresh.P.Start();
        await Settle(fresh);
        Assert.Equal(BarReadouts.OldNet, Why(fresh.R.Net));
    });

    [Fact]
    public void A_battery_change_is_pushed_when_a_shown_field_moves() => T(async k => {
        k.Make();
        await Settle(k);
        Assert.Equal(new[] { "{\"watch\":true}" }, k.Asked("battery"));
        Assert.Equal(JsonNode.Parse(BatOn)!.ToJsonString(), Assert.Single(k.Sent("battery")).ToJsonString());
        k.P.Raise("battery", BatOn.Replace("11520", "11500").Replace("\"capacity\":50", "\"capacity\":49"));
        Assert.Single(k.Sent("battery"));
        k.P.Raise("battery", BatOn.Replace("\"minutesLeft\":192", "\"minutesLeft\":191"));
        k.P.Raise("battery", BatOn.Replace("\"percent\":72", "\"percent\":71").Replace("{\"ok\"", "{\"via\":\"recheck\",\"ok\""));
        Assert.Equal(3, k.Sent("battery").Length);
        Assert.True(k.Said("the 30 s re-check found a change Windows did not announce: percent 72 -> 71"));
    });

    [Fact]
    public void Battery_get_answers_the_last_push_and_each_failure_says_its_step() => T(async k => {
        k.Make();
        int before = k.Asked("battery").Length;
        Assert.Equal(72, QsParts.Num((await k.R.BatteryGetAsync())["percent"]));
        Assert.Equal(before, k.Asked("battery").Length);

        var bad = new Kit();
        bad.Make(start: false);
        bad.P.Handle("battery", _ => PlatformReply.Fail(PlatformOutcome.TimedOut, "no answer"));
        bad.P.Start();
        await Settle(bad);
        Assert.Equal("the battery watch could not start: no answer", Why(bad.R.Battery));
        await Settle(bad, 60);
        bad.R.Gap("the PC woke up");
        await Settle(bad, 3000);
        Assert.Equal("the battery cannot be read: no answer", Why(bad.R.Battery));
        Assert.Equal(TimeSpan.FromSeconds(3), bad.P.Calls.Last(c => c.Verb == "battery").Timeout);
        bad.P.Handle("battery", _ => PlatformReply.Fail(PlatformOutcome.Failed, "unknown command: battery"));
        bad.P.Start();
        await Settle(bad);
        Assert.Equal(BarReadouts.OldBattery, Why(bad.R.Battery));
    });

    [Fact]
    public void A_sidecar_that_goes_down_takes_every_readouts_claim_with_it() => T(async k => {
        k.Make();
        k.P.Raise("volume", "{\"level\":40,\"muted\":false}");
        k.P.Raise("net", NetUp);
        await Settle(k);
        k.P.SetStatus(PlatformState.Down, "it stopped answering");
        Assert.Equal("the volume is not being read: it stopped answering", Why(k.R.Volume));
        Assert.Equal("the network is not being read: it stopped answering", Why(k.R.Net));
        Assert.Equal("unknown", QsParts.Str(k.R.Net!["state"]));
        Assert.Equal("the battery is not being read: it stopped answering", Why(k.R.Battery));
        Assert.All(new[] { "volume", "net", "battery" }, ev => Assert.True(QsParts.IsFalse(k.Sent(ev).Last()["ok"])));
    });

    [Fact]
    public void A_quit_and_a_machine_without_a_battery_say_nothing_new_on_the_way_down() => T(async k => {
        k.Make();
        k.P.Raise("battery", "{\"ok\":true,\"present\":false}");
        k.P.Raise("net", NetUp);
        await Settle(k);
        k.P.SetStatus(PlatformState.Down, "gone");
        Assert.False(QsParts.IsFalse(k.R.Battery!["ok"]));
        var q = new Kit().Make();
        q.P.Raise("net", NetUp);
        q.Quit = true;
        q.P.SetStatus(PlatformState.Down, "Mantle is quitting");
        Assert.True(QsParts.IsOk(q.R.Net));
    });

    [Fact]
    public void Every_start_arms_every_watch_and_a_restart_reads_again_after_2500_ms() => T(async k => {
        k.Make();
        await Settle(k, 2500);
        Assert.False(k.Said("reading the bar's readouts again"));
        Assert.Contains("{}", k.Asked("wifi"));   // the first start's own prime read, for the panel's first open
        k.P.Start();
        Assert.Equal(2, k.Asked("volwatch").Length);
        Assert.Equal(2, k.Asked("net").Count(a => a.Contains("watch")));
        Assert.Equal(2, k.Asked("battery").Count(a => a.Contains("watch")));
        await Settle(k, 2499);
        Assert.False(k.Said("reading the bar's readouts again"));
        await Settle(k, 1);
        Assert.True(k.Said("reading the bar's readouts again: the sidecar started again"));
        Assert.Contains("{\"op\":\"get\"}", k.Asked("net"));
        Assert.Contains("{}", k.Asked("battery"));
    });

    [Fact]
    public void A_wake_re_arms_the_watches_and_reads_twice() => T(async k => {
        k.Make();
        await Settle(k, 2500);
        k.R.Gap("the PC woke up");
        await Settle(k, 2000);
        k.R.Gap("the screen was unlocked");
        await Settle(k, 2999);
        Assert.Single(k.Asked("volwatch"));
        await Settle(k, 1);
        Assert.True(k.Said("again: the PC woke up and the screen was unlocked"));
        Assert.Equal(2, k.Asked("volwatch").Length);
        await Settle(k, 17000);
        Assert.True(k.Said("again: the PC woke up and the screen was unlocked, 20 s on"));
        Assert.Equal(2, k.Asked("volwatch").Length);
        Assert.Equal(2, k.Asked("net").Count(a => a.Contains("get")));
    });

    [Fact]
    public void A_fixture_run_reads_its_network_from_the_made_up_wifi() => T(async k => {
        k.Make(test: true, fixture: "{\"volume\":{\"level\":62,\"muted\":false},\"wifi\":{\"present\":true,\"on\":true,\"connected\":true,\"ssid\":\"Mantle test\",\"signal\":80}}");
        await Settle(k);
        Assert.Equal("Mantle test, Internet access", NetView.Describe(k.R.Net).Label);
        Assert.Equal(62, QsParts.Num(k.R.Volume!["level"]));
        Assert.Empty(k.Asked("net"));
        Assert.Empty(k.Asked("volwatch"));
    });

    [Fact]
    public void Dispose_lets_go_of_the_readouts_and_the_sidecar() => T(async k => {
        k.Make();
        k.R.Dispose();
        Assert.False(k.E.HasReplay("volume") || k.E.HasReplay("net") || k.E.HasReplay("battery"));
        k.E.Published.Clear();
        k.P.Raise("net", NetUp);
        Assert.Empty(k.Sent("net"));
        await Settle(k);
    });
}
