using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features;
using Mantle.Core.Features.Settings;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

// Round 3a (SETM, Core half): Mantle Settings' read and write road for every feature's switch and options, ported for
// function from Electron master 6f5735bb lib/features/settings.js (:552-800) over lib/features.js trySetEnabled
// (:383-393) and setOption (:439-455). No window is drawn here.
public class SettingsFeatureTests
{
    sealed class K
    {
        public Rig R = null!;
        public readonly List<JsonObject> Shown = new();
        public readonly List<(string Name, string? Args)> Calls = new();
        public readonly List<string> Opened = new();
        public readonly List<string> Hidden = new();
        public readonly List<(string Title, string? Start)> Picks = new();
        public SettingsFeature.FolderPick Pick;
    }

    static readonly FeatureOption Dir = new("dir", "Save to", FeatureOptionKind.Folder, null);
    static readonly FeatureOption Delay = new("delay", "Delay", FeatureOptionKind.Number, 5.0) { Min = 1, Max = 30, Unit = "s" };

    /// A host with four stand-ins named as native's real features (autopause, topbar, corners, gamemode), one that does not
    /// load ("Bad": not a plain lower-case name), and Mantle Settings itself.
    static void T(Func<K, Task> body, bool window = true, bool test = true, bool switcher = false) => HostLoop.Run(async (_, time) =>
    {
        var k = new K { R = new Rig(time, test) };
        if (!test) { k.R.HookTakesAll(); k.R.Platform.Start(); }
        var h = new SettingsFeature.Host(
            Show: window ? nav => { k.Shown.Add(nav); return null; } : null,
            Call: switcher ? (name, args) => { k.Calls.Add((name, args?.ToJsonString())); return new ValueTask<CommandResult>(CommandResult.Success(SettingsModel.Parse(
                "{\"ok\":true,\"reason\":null,\"altTab\":true,\"winKeys\":false,\"altTabLive\":true,\"winKeysLive\":false,\"altTabReason\":\"\",\"winKeysReason\":\"switched off\"}"))); } : null,
            OpenWindows: uri => { k.Opened.Add(uri); return null; },
            Clock: new HostClock(time),
            Hide: window ? why => { k.Hidden.Add(why); return null; } : null,
            PickFolder: window ? (title, start) => { k.Picks.Add((title, start)); return Task.FromResult(k.Pick); } : null);
        k.R.Host.Load(new[]
        {
            k.R.D("autopause", label: "Spotify auto-pause", rest: true),
            k.R.D("topbar", label: "Top menu bar", chords: new[] { "Win+Alt+T" }, rest: true),
            k.R.D("corners", label: "Hot corners", options: new[] { Delay, Dir }, rest: true),
            k.R.D("gamemode", label: "Game mode (quick settings)"),
            k.R.D("Bad"),
            SettingsFeature.Descriptor(h),
        });
        await k.R.Host.Installed;
        await body(k);
    });

    static async Task<JsonElement> Call(K k, string verb, JsonObject? args = null)
    {
        var r = await k.R.Bus.CallAsync("settings." + verb, args, "settings page");
        Assert.True(r.Ok, $"settings.{verb} failed: {r.Error}");
        return r.Result;
    }

    static JsonElement Feature(JsonElement mantle, string name) =>
        mantle.GetProperty("features").EnumerateArray().Single(f => f.GetProperty("name").GetString() == name);

    [Fact]
    public void Mantle_reads_every_feature_switch_option_and_shortcut() => T(async k =>
    {
        var m = await Call(k, "mantle");
        Assert.True(m.GetProperty("ok").GetBoolean());
        foreach (var n in new[] { "autopause", "topbar", "corners", "gamemode", "settings" })
        {
            var f = Feature(m, n);
            Assert.True(f.GetProperty("enabled").GetBoolean(), $"{n} is not on");
            foreach (var key in new[] { "name", "label", "enabled", "ok", "reason", "resting", "running", "stopped", "loaded", "chords", "keys", "keysReason", "broken", "options" })
                Assert.True(f.TryGetProperty(key, out _), $"{n} has no \"{key}\"");
        }
        Assert.False(Feature(m, "Bad").GetProperty("loaded").GetBoolean());
        var delay = Feature(m, "corners").GetProperty("options")[0];
        Assert.Equal("delay", delay.GetProperty("key").GetString());
        Assert.Equal(5, delay.GetProperty("value").GetDouble());
        var top = m.GetProperty("shortcuts").EnumerateArray().Single(s => s.GetProperty("keys").GetString() == "Win+Alt+T");
        Assert.Equal("Hide or show the top bar", top.GetProperty("what").GetString());
        Assert.Equal("topbar", top.GetProperty("toggle").GetProperty("feature").GetString());
        Assert.False(m.GetProperty("switcher").GetProperty("ok").GetBoolean());
        Assert.Equal(SettingsFeature.NoSwitcher, m.GetProperty("switcher").GetProperty("reason").GetString());
        Assert.False(m.GetProperty("keepReady").GetProperty("ok").GetBoolean());
    });

    [Fact]
    public void Enable_switches_autopause_topbar_corners_and_gamemode_through_the_host_and_saves_each() => T(async k =>
    {
        foreach (var n in new[] { "autopause", "topbar", "corners", "gamemode" })
        {
            var off = await Call(k, "enable", new JsonObject { ["feature"] = n, ["on"] = false });
            Assert.True(off.GetProperty("ok").GetBoolean(), $"{n}: {off.GetProperty("reason")}");
            Assert.False(off.GetProperty("feature").GetProperty("enabled").GetBoolean());
            Assert.True(k.R.Stores.Get("features.json").TryGet(n, out var saved) && saved.ValueKind == JsonValueKind.False, $"{n} was not saved off");
            Assert.True(k.R.Logged($"{n}: turned off by {SettingsFeature.Label}"));
            var on = await Call(k, "enable", new JsonObject { ["feature"] = n, ["on"] = true });
            Assert.True(on.GetProperty("ok").GetBoolean());
            Assert.True(k.R.Stores.Get("features.json").TryGet(n, out var back) && back.ValueKind == JsonValueKind.True);
        }
        Assert.DoesNotContain(k.R.Host.Wanted().Chords, c => c != "Win+Alt+T" && c != SettingsModel.Chord);   // round 3a: Settings takes Win+I
        await Call(k, "enable", new JsonObject { ["feature"] = "topbar", ["on"] = false });
        Assert.DoesNotContain("Win+Alt+T", k.R.Host.Wanted().Chords);   // off hands its chord back to Windows
    });

    [Fact]
    public void Enable_refuses_in_words_and_answers_the_record() => T(async k =>
    {
        var nope = await Call(k, "enable", new JsonObject { ["feature"] = "nope", ["on"] = true });
        Assert.False(nope.GetProperty("ok").GetBoolean());
        Assert.Equal("Mantle has no feature called \"nope\"", nope.GetProperty("reason").GetString());
        Assert.Equal(JsonValueKind.Null, nope.GetProperty("feature").ValueKind);

        var empty = await Call(k, "enable", new JsonObject { ["on"] = true });
        Assert.Equal("Mantle has no feature called \"\"", empty.GetProperty("reason").GetString());

        var notBool = await Call(k, "enable", new JsonObject { ["feature"] = "corners", ["on"] = "yes" });
        Assert.False(notBool.GetProperty("ok").GetBoolean());
        Assert.Equal(SettingsFeature.OnMustBeBool, notBool.GetProperty("reason").GetString());
        Assert.True(notBool.GetProperty("feature").GetProperty("enabled").GetBoolean());
        Assert.False(k.R.Stores.Get("features.json").TryGet("corners", out _));   // nothing was written

        var bad = await Call(k, "enable", new JsonObject { ["feature"] = "Bad", ["on"] = false });
        Assert.False(bad.GetProperty("ok").GetBoolean());
        Assert.Contains("did not load, so it cannot be switched", bad.GetProperty("reason").GetString());
    });

    [Fact]
    public void Option_writes_through_the_host_refuses_a_bad_value_and_no_value_is_a_reset() => T(async k =>
    {
        var set = await Call(k, "option", new JsonObject { ["feature"] = "corners", ["key"] = "delay", ["value"] = 10 });
        Assert.True(set.GetProperty("ok").GetBoolean(), set.GetProperty("reason").ToString());
        Assert.Equal(10, set.GetProperty("option").GetProperty("value").GetDouble());
        Assert.True(k.R.Stores.Get("features\\corners.json").TryGet("delay", out var v) && v.GetDouble() == 10);
        Assert.True(k.R.Logged($"corners: option delay set to 10 by {SettingsFeature.Label}"));

        var low = await Call(k, "option", new JsonObject { ["feature"] = "corners", ["key"] = "delay", ["value"] = 0 });
        Assert.False(low.GetProperty("ok").GetBoolean());
        Assert.Equal("Delay: must be at least 1 s", low.GetProperty("reason").GetString());
        Assert.Equal(10, low.GetProperty("option").GetProperty("value").GetDouble());   // the read-back value wins (SETM-044)

        var reset = await Call(k, "option", new JsonObject { ["feature"] = "corners", ["key"] = "delay" });
        Assert.True(reset.GetProperty("ok").GetBoolean());
        Assert.True(reset.GetProperty("option").GetProperty("isDefault").GetBoolean());

        var none = await Call(k, "option", new JsonObject { ["feature"] = "corners", ["key"] = "speed", ["value"] = 1 });
        Assert.Equal("Hot corners has no option called \"speed\"", none.GetProperty("reason").GetString());
    });

    [Fact]
    public void The_folder_dialog_saves_the_pick_and_says_why_when_it_did_not_open() => T(async k =>
    {
        async Task<JsonElement> Pick(string feature = "corners", string key = "dir") => await Call(k, "pickFolder", new JsonObject { ["feature"] = feature, ["key"] = key });
        static string? Why(JsonElement r) => r.GetProperty("reason").GetString();
        string to = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetTempPath());
        Assert.Equal("Hot corners has no folder option called \"delay\"", Why(await Pick(key: "delay")));
        Assert.Equal("\"nope\" has no folder option called \"dir\"", Why(await Pick("nope")));
        Assert.Equal(SettingsFeature.NotOpen, Why(await Pick()));
        Assert.Empty(k.Picks);

        await Call(k, "open");
        var none = await Pick();                                          // cancelled
        Assert.True(none.GetProperty("ok").GetBoolean() && none.GetProperty("cancelled").GetBoolean());
        Assert.False(k.R.Stores.Get("features\\corners.json").TryGet("dir", out _));
        k.Pick = new(null, "error 5");
        var no = await Pick();
        Assert.False(no.GetProperty("ok").GetBoolean());
        Assert.Equal("the folder dialog did not open (error 5)", Why(no));

        k.Pick = new(to, null);
        var yes = await Pick();
        Assert.True(yes.GetProperty("ok").GetBoolean(), Why(yes));
        Assert.False(yes.GetProperty("cancelled").GetBoolean());
        Assert.Equal(to, yes.GetProperty("option").GetProperty("value").GetString());
        Assert.True(k.R.Stores.Get("features\\corners.json").TryGet("dir", out var v) && v.GetString() == to);
        await Pick();
        Assert.Equal(("Save to", to), k.Picks[^1]);                        // titled with its name, starting where it is now
    });

    [Fact]
    public void A_burst_of_changes_is_one_redraw_push_120_ms_later_and_only_while_a_window_is_up() => T(async k =>
    {
        int Pushes() => k.R.Events.Published.Count(p => p.Name == SettingsFeature.ChangedEvent);
        await Call(k, "enable", new JsonObject { ["feature"] = "corners", ["on"] = false });
        k.R.Time.AdvanceMs(500);
        Assert.Equal(0, Pushes());   // no window: nothing to redraw

        await Call(k, "open");
        k.R.Host.TrySetEnabled("corners", true, "the tray menu");     // the tray, not Settings, still redraws it
        await Call(k, "enable", new JsonObject { ["feature"] = "gamemode", ["on"] = false });
        await Call(k, "option", new JsonObject { ["feature"] = "corners", ["key"] = "delay", ["value"] = 3 });
        k.R.Time.AdvanceMs(SettingsModel.ChangeMs - 1);
        Assert.Equal(0, Pushes());
        k.R.Time.AdvanceMs(1);
        Assert.Equal(1, Pushes());
        var what = (JsonElement)k.R.Events.Published.Last(p => p.Name == SettingsFeature.ChangedEvent).Payload!;
        Assert.Contains(what.GetProperty("what").GetString(), new[] { "enabled", "option", "state" });
        Assert.Equal(1, Pushes());
    });

    [Fact]
    public void Open_goes_where_asked_a_bare_open_starts_at_home_and_an_open_window_keeps_its_place() => T(async k =>
    {
        await Call(k, "open", new JsonObject { ["section"] = "mantle", ["row"] = "corners.delay", ["via"] = "the launcher" });
        Assert.Equal("mantle", k.Shown[^1]["section"]!.GetValue<string>());
        Assert.Equal("corners.delay", k.Shown[^1]["row"]!.GetValue<string>());
        Assert.True(k.R.Logged("settings: opened (the launcher) at mantle"));
        await Call(k, "open");   // Win+I with the window up: to the front where the user left it
        Assert.Equal("mantle", k.Shown[^1]["section"]!.GetValue<string>());
        await Call(k, "open", new JsonObject { ["section"] = "Not A Section" });   // not a section: not a place
        Assert.Equal("mantle", k.Shown[^1]["section"]!.GetValue<string>());
        Assert.True(k.R.Bus.Has("settings.hello"));
        var hello = await Call(k, "hello");
        Assert.Equal("mantle", hello.GetProperty("section").GetString());
        Assert.True(hello.GetProperty("test").GetBoolean());

        k.R.Host.TrySetEnabled("settings", false, "the tray menu");
        var off = await k.R.Bus.CallAsync("settings.open");
        Assert.False(off.Ok);
        Assert.Equal(SettingsFeature.OffWords, off.Error);
    });

    [Fact]
    public void Without_a_window_open_is_refused_in_words_and_the_feature_says_why() => T(async k =>
    {
        var r = await k.R.Bus.CallAsync("settings.open", new JsonObject { ["section"] = "about" });
        Assert.False(r.Ok);
        Assert.Equal(SettingsFeature.NoSurface, r.Error);
        Assert.False(k.R.Hub.Piece("settings").Ok);
        Assert.Equal(SettingsFeature.NoSurface, k.R.Hub.Piece("settings").Reason);
    }, window: false);

    [Fact]
    public void OpenWindows_takes_only_ms_settings_pages_and_a_test_run_opens_nothing() => T(async k =>
    {
        var dry = await Call(k, "openWindows", new JsonObject { ["uri"] = "ms-settings:display" });
        Assert.True(dry.GetProperty("dryRun").GetBoolean());
        Assert.Empty(k.Opened);
        var bad = await Call(k, "openWindows", new JsonObject { ["uri"] = "https://example.com" });
        Assert.False(bad.GetProperty("ok").GetBoolean());
        Assert.Equal("that is not a Windows Settings page (ms-settings:...)", bad.GetProperty("reason").GetString());
    });

    [Fact]
    public void OpenWindows_in_a_live_run_opens_the_page() => T(async k =>
    {
        var r = await Call(k, "openWindows");
        Assert.True(r.GetProperty("ok").GetBoolean());
        Assert.Equal(new[] { "ms-settings:" }, k.Opened);
    }, test: false);

    [Fact]
    public void The_switcher_rows_and_switch_go_through_the_switchers_own_commands() => T(async k =>
    {
        var m = await Call(k, "mantle");
        Assert.True(m.GetProperty("switcher").GetProperty("ok").GetBoolean());
        var keys = m.GetProperty("shortcuts").EnumerateArray().Select(s => s.GetProperty("keys").GetString()).ToArray();
        Assert.Contains("Alt+Tab", keys);
        Assert.Contains("Win+N", keys);
        var winA = m.GetProperty("shortcuts").EnumerateArray().Single(s => s.GetProperty("keys").GetString() == "Win+A");
        Assert.False(winA.GetProperty("on").GetBoolean());
        Assert.Equal("switched off", winA.GetProperty("why").GetString());
        await Call(k, "switcher", new JsonObject { ["altTab"] = false, ["winKeys"] = "no" });
        Assert.Equal(("switcher.set", "{\"altTab\":false}"), k.Calls[^1]);
    }, switcher: true);

    // ---- round 3a, App half: Win+I and the island's close roads ----

    [Fact]
    public void Win_I_toggles_the_island_open_at_home_and_closed_again() => T(async k =>
    {
        Assert.Contains(SettingsModel.Chord, k.R.Host.Wanted().Chords);   // healthy with an island: Win+I is Mantle's
        var d = k.R.Host.FireChord(SettingsModel.Chord, "a test");
        Assert.True(d.Delivered, d.Reason);
        Assert.Single(k.Shown);
        Assert.Equal("home", k.Shown[0]["section"]!.GetValue<string>());
        k.R.Host.FireChord(SettingsModel.Chord, "a test");
        Assert.Equal(new[] { SettingsModel.Chord }, k.Hidden);
        Assert.True(k.R.Logged("settings: closed (Win+I)"));
        k.R.Host.FireChord(SettingsModel.Chord, "a test");   // closed: the next one opens it again
        Assert.Equal(2, k.Shown.Count);
        await Task.CompletedTask;
    });

    [Fact]
    public void Closed_by_the_island_itself_means_the_next_Win_I_opens_it() => T(async k =>
    {
        await Call(k, "open", new JsonObject { ["section"] = "mantle", ["row"] = "corners", ["via"] = "a link" });
        Assert.Equal("corners", k.Shown[^1]["row"]!.GetValue<string>());
        await Call(k, "closed");                              // Esc, a click outside or Close
        k.R.Host.FireChord(SettingsModel.Chord, "a test");
        Assert.Empty(k.Hidden);                               // it was not closed twice
        Assert.Equal(2, k.Shown.Count);
        Assert.Equal("home", k.Shown[^1]["section"]!.GetValue<string>());   // a bare open with nothing up starts at Home (settings.js:420)
    });

    [Fact]
    public void Switching_it_off_closes_the_island_and_a_closed_one_is_left_alone() => T(async k =>
    {
        k.R.Host.TrySetEnabled("settings", false, "the tray menu");
        Assert.Empty(k.Hidden);                               // nothing was up
        k.R.Host.TrySetEnabled("settings", true, "the tray menu");
        await Call(k, "open");
        k.R.Host.TrySetEnabled("settings", false, "the tray menu");
        Assert.Equal(new[] { "switched off" }, k.Hidden);
        Assert.DoesNotContain(SettingsModel.Chord, k.R.Host.Wanted().Chords);   // off: Win+I is Windows' again
    });

    [Fact]
    public void A_game_rest_closes_the_island() => T(async k =>
    {
        await Call(k, "open");
        await k.R.Host.RestAllAsync("VALORANT runs");
        Assert.Equal(new[] { "a game started" }, k.Hidden);
    });

    [Fact]
    public void Without_an_island_Win_I_stays_Windows_own() => T(async k =>
    {
        Assert.DoesNotContain(SettingsModel.Chord, k.R.Host.Wanted().Chords);
        await Task.CompletedTask;
    }, window: false);

    [Fact]
    public void The_catalog_carries_Mantle_Settings_with_Win_I() => HostLoop.Run((_, _) =>
    {
        var d = Catalogs.Features.Single(x => x.Name == SettingsFeature.Name);
        Assert.Equal(SettingsFeature.Label, d.Label);
        Assert.Equal(new[] { SettingsModel.Chord }, d.Chords);
        Assert.True(d.Rest);
        Assert.True(d.DefaultOn);
        return Task.CompletedTask;
    });

    // ---- the pure model ----

    [Fact]
    public void Nav_keeps_only_plain_places_and_cuts_the_query() => HostLoop.Run((_, _) =>
    {
        var n = SettingsModel.Nav(SettingsModel.Parse("{\"section\":\"mantle\",\"page\":\"Bad Page\",\"row\":\"corners.delay\",\"query\":\"" + new string('q', 150) + "\"}"), 7);
        Assert.Equal("mantle", n["section"]!.GetValue<string>());
        Assert.Null(n["page"]);
        Assert.Equal("corners.delay", n["row"]!.GetValue<string>());
        Assert.Equal(100, n["query"]!.GetValue<string>().Length);
        Assert.Equal(7, n["seq"]!.GetValue<int>());
        Assert.Null(SettingsModel.Nav(SettingsModel.Parse("{\"section\":\"lab\"}"), 1)["section"]);
        Assert.Equal("lab", SettingsModel.Nav(SettingsModel.Parse("{\"section\":\"lab\"}"), 1, id => id == "lab")["section"]!.GetValue<string>());
        Assert.False(SettingsModel.Asked(SettingsModel.Nav(default, 1)));
        Assert.Equal(("ms-settings:", (string?)null), SettingsModel.WindowsUri(default));
        return Task.CompletedTask;
    });
}
