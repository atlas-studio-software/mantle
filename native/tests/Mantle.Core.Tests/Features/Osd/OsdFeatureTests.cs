using System;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Osd;
using Mantle.Core.Features.Toasts;
using Xunit;

namespace Mantle.Core.Tests.Features.Osd;

// The [Feature("osd")] half (lib/features/osd.js commands and its show/hide/faded/backstop rules) on the feature
// host's test rig: a fake sidecar, the test bus and events. The surface (Mantle.App/Surfaces/Osd) is the UI tests'.
public class OsdFeatureTests
{
    static void T(Func<Rig, Task> body, bool test = true) => HostLoop.Run(async (_, time) => await body(new Rig(time, test)));

    static FeatureDescriptor D(Rig r, Action<OsdFeature>? made = null)
    {
        var a = typeof(OsdFeature).GetCustomAttribute<FeatureAttribute>()!;
        return FeatureDescriptor.Of(a, () => { var f = new OsdFeature(new HostToastClock(new HostClock(r.Time, SynchronizationContext.Current))); made?.Invoke(f); return f; });
    }

    static Rig Sidecar(Rig r, double level = 40)
    {
        r.Platform.Start();
        r.Platform.Answer("osd.qs", "{\"qsOpen\":false}");
        r.Platform.Handle("osd.volume", a => {
            bool up = a.TryGetProperty("op", out var op) && op.GetString() == "up";
            double from = a.TryGetProperty("from", out var f) && f.TryGetProperty("level", out var l) && l.ValueKind == JsonValueKind.Number ? l.GetDouble() : level;
            double to = up ? Math.Floor(from / 2) * 2 + 2 : Math.Ceiling(from / 2) * 2 - 2;
            return Mantle.Core.Platform.PlatformReply.Success(FeatureOptions.Parse($"{{\"level\":{to},\"muted\":false,\"ms\":3,\"from\":{{\"level\":{from},\"muted\":false}}}}"));
        });
        r.Platform.Answer("hotkey", "{\"ok\":true}");
        return r;
    }

    static OsdShow[] Shows(Rig r) => r.Events.Published.Where(p => p.Name == "osd.show").Select(p => (OsdShow)p.Payload!).ToArray();
    static JsonObject? Args(string json) => JsonNode.Parse(json) as JsonObject;

    [Fact]
    public void The_module_fields_are_Electrons()
    {
        var a = typeof(OsdFeature).GetCustomAttribute<FeatureAttribute>()!;
        Assert.Equal("osd", a.Name);
        Assert.Equal("Volume and brightness pop-up", a.Label);
        Assert.True(a.DefaultOn);
        Assert.True(a.Rest);
        Assert.Equal(new[] { "VolumeUp", "VolumeDown", "VolumeMute" }, a.Chords);
        Assert.Empty(a.Observe);
    }

    [Fact]
    public void A_test_run_registers_the_surface_commands_and_testShow_and_takes_no_keys_from_Windows() => T(async r =>
    {
        Sidecar(r);
        r.Host.Load(new[] { D(r) });
        await r.Host.Installed;
        Assert.True(r.Hub.Piece("osd").Ok);
        foreach (var c in new[] { "osd.size", "osd.faded", "osd.show", "osd.mixer", "osd.state", "osd.testShow", "osd.testHide" })
            Assert.True(r.Bus.Has(c), c + " is not registered");
        await r.Host.ApplyLiveAsync("the sidecar is ready");
        Assert.DoesNotContain(r.Platform.Calls, c => c.Verb == "hotkey");   // the takeover is a --live run's only
    });

    [Fact]
    public void A_live_run_takes_the_three_volume_keys_through_the_hosts_hotkey_call_and_has_no_test_commands() => T(async r =>
    {
        Sidecar(r);
        r.Host.Load(new[] { D(r) });
        await r.Host.Installed;
        Assert.False(r.Bus.Has("osd.testShow"));
        Assert.False(r.Bus.Has("osd.testHide"));
        await r.Host.ApplyLiveAsync("the sidecar is ready");
        r.Time.AdvanceMs(100);
        var hk = r.Platform.Calls.LastOrDefault(c => c.Verb == "hotkey");
        Assert.NotNull(hk);
        foreach (var k in new[] { "VolumeUp", "VolumeDown", "VolumeMute" }) Assert.Contains(k, hk!.ArgsJson);
    }, test: false);

    [Fact]
    public void testShow_shows_a_made_up_reading_held_up_and_the_fade_race_keeps_a_newer_show() => T(async r =>
    {
        Sidecar(r);
        OsdFeature? f = null;
        r.Host.Load(new[] { D(r, x => f = x) });
        await r.Host.Installed;
        var a = await r.Bus.CallAsync("osd.testShow", Args("{\"level\":62}"));
        Assert.True(a.Ok, a.Error);
        var s = Shows(r).Last();
        Assert.Equal(("volume", 62.0, false, true, "testShow", 1), (s.Kind, s.State.Level!.Value, s.State.Muted, s.Hold, s.Via, s.Seq));
        Assert.True(f!.Shown);
        await r.Bus.CallAsync("osd.testShow", Args("{\"level\":30,\"muted\":true}"));
        Assert.Equal(2, Shows(r).Last().Seq);
        Assert.True(Shows(r).Last().State.Muted);
        // the surface's "faded" for show 1 crossed show 2 in flight: ignored, still shown
        var old = await r.Bus.CallAsync("osd.faded", Args("{\"seq\":1}"));
        Assert.Contains("a newer pop-up (2) is showing", old.Result.GetRawText());
        Assert.True(f.Shown);
        await r.Bus.CallAsync("osd.faded", Args("{\"seq\":2}"));
        Assert.False(f.Shown);
        // dead: the reason reaches the surface
        await r.Bus.CallAsync("osd.testShow", Args("{\"dead\":true}"));
        Assert.False(Shows(r).Last().State.Ok);
        Assert.Equal(OsdModel.NoDevice, Shows(r).Last().State.Reason);
        await r.Bus.CallAsync("osd.testHide");
        Assert.False(f.Shown);
        Assert.Contains(r.Events.Published, p => p.Name == "osd.hide" && ((OsdHide)p.Payload!).Why == "testHide");
    });

    [Fact]
    public void The_mixer_woken_for_a_press_during_a_game_shows_the_bars_own_reading() => T(async r =>
    {
        r.Host.Load(new[] { D(r) });                          // no sidecar yet: the feature has read no volume of its own
        await r.Host.Installed;
        await r.Host.RestAllAsync("VALORANT runs");
        Assert.False((await r.Bus.CallAsync("osd.mixer", Args("{\"state\":{\"level\":37,\"muted\":true}}"), "bar")).Ok);   // no press: the old rule
        var a = await r.Bus.CallAsync("osd.mixer", Args("{\"press\":\"bar\",\"panel\":\"osd\",\"state\":{\"level\":37,\"muted\":true}}"), "bar");
        Assert.True(a.Ok, a.Error);
        Assert.Equal((37.0, true), (Shows(r).Last().State.Level!.Value, Shows(r).Last().State.Muted));
    });

    [Fact]
    public void The_backstop_hides_a_popup_the_surface_never_said_faded() => T(async r =>
    {
        Sidecar(r);
        OsdFeature? f = null;
        r.Host.Load(new[] { D(r, x => f = x) });
        await r.Host.Installed;
        await r.Bus.CallAsync("osd.show", Args("{\"state\":{\"level\":50},\"via\":\"bar\"}"));
        Assert.Equal(("bar", 50.0), (Shows(r).Last().Via, Shows(r).Last().State.Level!.Value));
        r.Time.AdvanceMs(OsdFeature.BackstopMs - 10);
        Assert.True(f!.Shown);
        r.Time.AdvanceMs(20);
        Assert.False(f.Shown);
        Assert.Contains(r.Events.Published, p => p.Name == "osd.hide" && ((OsdHide)p.Payload!).Why.StartsWith("backstop", StringComparison.Ordinal));
    });

    [Fact]
    public void A_volume_key_in_a_test_run_is_a_dry_step_shown_on_the_popup() => T(async r =>
    {
        Sidecar(r, level: 40);
        r.Host.Load(new[] { D(r) });
        await r.Host.Installed;
        r.Host.FireChord("VolumeUp", "a test");
        for (int i = 0; i < 20 && Shows(r).Length < 1; i++) { await Task.Yield(); r.Time.AdvanceMs(5); }
        var steps = r.Platform.Calls.Where(c => c.Verb == "osd.volume").Select(c => c.ArgsJson).ToArray();
        Assert.All(steps, j => Assert.Contains("\"dry\":true", j));   // the user's volume is never touched in --test
        Assert.NotEmpty(Shows(r));
        Assert.Contains(r.Lines, l => l.Contains("your volume was not touched", StringComparison.Ordinal));
    });

    [Fact]
    public void size_is_clamped_and_logged_in_a_test_run() => T(async r =>
    {
        Sidecar(r);
        r.Host.Load(new[] { D(r) });
        await r.Host.Installed;
        var a = await r.Bus.CallAsync("osd.size", Args("{\"w\":5000,\"h\":10,\"open\":true,\"at\":\"10,20\"}"));
        Assert.Contains("\"w\":600", a.Result.GetRawText());
        Assert.Contains("\"h\":40", a.Result.GetRawText());
        Assert.Contains(r.Lines, l => l.Contains("page drew 600x40 (panel open) at 10,20", StringComparison.Ordinal));
        var st = await r.Bus.CallAsync("osd.state");
        Assert.Contains("\"size\":{\"w\":600,\"h\":40}", st.Result.GetRawText());
    });

    static async Task Settle() { for (int i = 0; i < 20; i++) await Task.Yield(); }

    [Fact]
    public void A_dead_popup_gives_the_volume_keys_back_with_the_reason_and_takes_them_again_when_it_works() => T(async r =>
    {
        Sidecar(r);
        r.Platform.Answer("osd.bright", "{\"watching\":true}");
        OsdFeature? f = null;
        r.Host.Load(new[] { D(r, x => f = x) });
        await r.Host.Installed;
        await Settle();
        await r.Bus.CallAsync("osd.ready");
        Assert.True((await r.Bus.CallAsync("osd.show")).Ok);
        r.Time.AdvanceMs(OsdPage.AnswerMs + 10);
        Assert.False(r.Hub.Piece("osd").Ok);
        Assert.Contains("stopped responding", r.Hub.Piece("osd").Reason);
        await r.Bus.CallAsync("osd.broke", Args("{\"why\":\"could not be drawn\"}"));
        r.Time.AdvanceMs(5);
        Assert.Contains(r.Events.Published, p => p.Name == "osd.remake" && ((OsdRemake)p.Payload!).Nth == 1);
        Assert.False(f!.Shown);
        var no = await r.Bus.CallAsync("osd.show");
        Assert.False(no.Ok);
        Assert.Contains("being made again", no.Error);
        await r.Bus.CallAsync("osd.ready");
        await Settle();
        Assert.True(r.Hub.Piece("osd").Ok);
        Assert.True((await r.Bus.CallAsync("osd.show")).Ok);
    });

    [Fact]
    public void A_brightness_fault_is_a_note_and_never_gives_the_volume_keys_away() => T(async r =>
    {
        Sidecar(r);
        r.Platform.Handle("osd.bright", _ => Mantle.Core.Platform.PlatformReply.Fail(Mantle.Core.Platform.PlatformOutcome.Failed, "no answer"));
        r.Host.Load(new[] { D(r) });
        await r.Host.Installed;
        await Settle();
        Assert.True(r.Hub.Piece("osd").Ok);
        Assert.Contains("Brightness keys: Windows’ own pop-up, because the watch could not start (no answer)", r.Hub.Piece("osd").Reason);
        // ... and a failed move takes only a brightness pop-up down
        await r.Bus.CallAsync("osd.testShow", Args("{\"kind\":\"volume\"}"));
        r.Platform.Raise("osd", "{\"kind\":\"brightness\",\"flyout\":\"failed\",\"reason\":\"it did not move\"}");
        await Settle();
        Assert.True(r.Hub.Piece("osd").Ok);
        Assert.DoesNotContain(r.Events.Published, p => p.Name == "osd.hide");
    });

    [Fact]
    public void A_brightness_key_shows_the_popup_and_switching_off_stops_the_watch() => T(async r =>
    {
        Sidecar(r);
        r.Platform.Answer("osd.bright", "{\"watching\":true}");
        r.Host.Load(new[] { D(r) });
        await r.Host.Installed;
        await Settle();
        r.Platform.Raise("osd", "{\"kind\":\"brightness\",\"flyout\":\"dry\",\"level\":45}");
        await Settle();
        Assert.Equal(("brightness", 45.0, false), (Shows(r).Last().Kind, Shows(r).Last().State.Level!.Value, Shows(r).Last().Expand));
        r.Host.SetEnabled("osd", false, "a test");
        await Settle();
        Assert.Contains("\"on\":false", r.Platform.Calls.Last(c => c.Verb == "osd.bright").ArgsJson);
        int n = Shows(r).Length;
        r.Platform.Raise("osd", "{\"kind\":\"brightness\",\"flyout\":\"dry\",\"level\":50}");
        await Settle();
        Assert.Equal(n, Shows(r).Length);
        r.Host.SetEnabled("osd", true, "a test");
        await Settle();
        Assert.Contains("\"on\":true", r.Platform.Calls.Last(c => c.Verb == "osd.bright").ArgsJson);
    });

    [Fact]
    public void The_bars_wheel_shows_the_reading_it_sent_and_never_opens_the_apps() => T(async r =>
    {
        Sidecar(r);
        r.Host.Load(new[] { D(r) });
        await r.Host.Installed;
        Assert.True((await r.Bus.CallAsync("osd.show", Args("{\"via\":\"wheel\",\"state\":{\"level\":48,\"muted\":false}}"), "bar")).Ok);
        var s = Shows(r).Last();
        Assert.Equal(("volume", 48.0, "wheel", false, false), (s.Kind, s.State.Level!.Value, s.Via, s.Expand, s.Hold));
    });

    [Fact]
    public void Switched_off_or_stopped_it_goes_away_refuses_with_the_reason_and_hears_nothing_late() => T(async r =>
    {
        OsdFeature? f = null;
        Sidecar(r);
        r.Host.Load(new[] { D(r, x => f = x) });
        await r.Host.Installed;
        Assert.True((await r.Bus.CallAsync("osd.show")).Ok);
        r.Host.SetEnabled("osd", false, "a test");
        await Settle();
        Assert.False(f!.Shown);
        Assert.Contains(r.Events.Published, p => p.Name == "osd.hide" && ((OsdHide)p.Payload!).Why == "switched off in the tray");
        var off = f.Show("volume", new VolumeState(true, 40, false, null), false, false, "bar");
        Assert.Equal((false, "the pop-up is switched off in the tray"), (off.Ok, off.Reason));
        r.Host.SetEnabled("osd", true, "a test");
        await Settle();
        Assert.True(f.Show("volume", new VolumeState(true, 40, false, null), false, false, "bar").Ok);

        await r.Host.StopAllAsync("quit");
        Assert.False(f.Shown);
        int shows = Shows(r).Length, said = r.Events.Published.Count(p => p.Name == "osd.level");
        r.Platform.Raise("osd", "{\"kind\":\"brightness\",\"flyout\":\"hidden\",\"level\":50}");
        r.Platform.Raise("volume", "{\"level\":12,\"muted\":false}");
        r.Time.AdvanceMs(120000);
        await Settle();
        var late = f.Show("volume", new VolumeState(true, 40, false, null), false, false, "bar");
        Assert.Equal((false, "the pop-up is stopped"), (late.Ok, late.Reason));
        Assert.Equal((shows, said), (Shows(r).Length, r.Events.Published.Count(p => p.Name == "osd.level")));
    });

    [Fact]
    public void Quitting_puts_Windows_brightness_popups_back() => T(async r =>
    {
        Sidecar(r);
        r.Platform.Answer("osd.bright", "{\"watching\":true}");
        r.Host.Load(new[] { D(r) });
        await r.Host.Installed;
        await Settle();
        await r.Host.StopAllAsync("quit");
        Assert.Contains("\"on\":false", r.Platform.Calls.Last(c => c.Verb == "osd.bright").ArgsJson);
        Assert.True(r.Logged("stop: brightness watch off"));
    });

    [Fact]
    public void The_mixer_answers_what_the_look_at_the_screen_found() => T(async r =>
    {
        Sidecar(r);
        OsdFeature? f = null;
        r.Host.Load(new[] { D(r, x => f = x) });
        await r.Host.Installed;
        await r.Bus.CallAsync("osd.ready");
        const string st = "{\"state\":{\"level\":37}}";

        var seen = r.Bus.CallAsync("osd.mixer", Args(st), "bar").AsTask();
        await r.Bus.CallAsync("osd.drawn");
        await r.Bus.CallAsync("osd.seen", Args($"{{\"seq\":{f!.Seq - 1},\"hidden\":true}}"));   // an older show's answer
        await r.Bus.CallAsync("osd.seen", Args($"{{\"seq\":{f.Seq},\"seen\":true}}"));
        Assert.True((await seen).Ok);
        Assert.True(f.Shown);
        Assert.True(Shows(r).Last().Expand);

        var hidden = r.Bus.CallAsync("osd.mixer", Args(st), "bar").AsTask();
        await r.Bus.CallAsync("osd.seen", Args($"{{\"seq\":{f.Seq},\"hidden\":true,\"why\":\"a window covers it\"}}"));
        var no = await hidden;
        Assert.False(no.Ok);
        Assert.Equal("a window covers it", no.Error);
        Assert.False(f.Shown);

        var silent = r.Bus.CallAsync("osd.mixer", Args(st), "bar").AsTask();
        await Settle();
        await r.Bus.CallAsync("osd.drawn");
        r.Time.AdvanceMs(OsdFeature.SeenMs + 10);
        Assert.True((await silent).Ok);                     // not checked is never held against it
        Assert.True(r.Logged("not checked on the screen"));
    });

    [Fact]
    public void The_tray_switch_and_a_game_each_give_the_volume_keys_back_and_take_them_again_after() => T(async r =>
    {
        Sidecar(r);
        OsdFeature? f = null;
        r.Host.Load(new[] { D(r, x => f = x) });
        await r.Host.Installed;
        string[] keys = { "VolumeUp", "VolumeDown", "VolumeMute" };
        async Task Keys(int n) { for (int i = 0; i < 50 && r.Host.Wanted().Chords.Length != n; i++) { r.Time.AdvanceMs(20); await Settle(); } }
        await Keys(3);
        Assert.Equal(keys.OrderBy(k => k), r.Host.Wanted().Chords.OrderBy(k => k));
        r.Host.SetEnabled("osd", false, "a test");
        Assert.Empty(r.Host.Wanted().Chords);
        r.Host.SetEnabled("osd", true, "a test");
        await Keys(3);
        Assert.Equal(3, r.Host.Wanted().Chords.Length);

        await r.Host.RestAllAsync("a game");
        Assert.Empty(r.Host.Wanted().Chords);
        Assert.False(f!.Shown);
        await r.Host.WakeAllAsync("the game ended");
        await Keys(3);
        Assert.Equal(3, r.Host.Wanted().Chords.Length);
    }, test: false);

    [Fact]
    public void State_reports_what_is_shown_the_level_the_health_the_page_and_the_brightness_watch() => T(async r =>
    {
        Sidecar(r);
        r.Host.Load(new[] { D(r) });
        await r.Host.Installed;
        await r.Bus.CallAsync("osd.testShow", Args("{\"level\":62}"));
        var st = (await r.Bus.CallAsync("osd.state")).Result;
        foreach (var k in new[] { "shown", "kind", "seq", "size", "vol", "healthy", "presses", "waiting", "page", "brightness", "keys" })
            Assert.True(st.TryGetProperty(k, out _), k);
        Assert.True(st.GetProperty("shown").GetBoolean());
        Assert.Equal("volume", st.GetProperty("kind").GetString());
        Assert.Equal(0, st.GetProperty("waiting").GetInt32());
        Assert.False(st.GetProperty("page").GetProperty("gaveUp").GetBoolean());
        await r.Bus.CallAsync("osd.testHide");
        Assert.False((await r.Bus.CallAsync("osd.state")).Result.GetProperty("shown").GetBoolean());
    });
}
