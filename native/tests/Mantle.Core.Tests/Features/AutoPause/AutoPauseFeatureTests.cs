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
/// [Feature("autopause")] over the host test kit (lib/features/autopause.js and autopause.test.js): the module, statusOf's
/// words, the attribution (_autopause-attrib.js), the --test ports, the switch, the stop/rest/off hand-back, coexistence,
/// and AUTO-098 on the link. A --test rig with NO ports: nothing binds, every Spotify command is a dry run.
/// Written, not run (no SDK on the laptop).
/// </summary>
public class AutoPauseFeatureTests
{
    const string Sp = "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify";
    const string Loud = "{\"ok\":true,\"warming\":false,\"sessions\":[{\"pid\":500,\"sys\":false,\"active\":true,\"peak\":0.5,\"chain\":[{\"pid\":500,\"exe\":\"chrome.exe\",\"pkg\":null}]}]}";
    static readonly AutoPauseCoexist.Verdict Free = new(false, "absent", null, null, "");
    static readonly AutoPauseCoexist.Verdict Helper = new(true, "enabled", null, null, AutoPauseCoexist.InChargeWords);

    sealed class Unsub : IDisposable { readonly Action _a; public Unsub(Action a) { _a = a; } public void Dispose() => _a(); }

    sealed class Kit
    {
        public Rig R = null!;
        public ManualTime T = null!;
        public AutoPauseFeature F = null!;
        public JsonObject Media = M(S(Sp, "playing", "Spotify"));
        public Action<JsonObject>? OnMedia;
        public Func<Task<AutoPauseCoexist.Verdict>> Check = () => Task.FromResult(Free);
        public readonly List<int> Binds = new();
        /// The link's network: none (every ask refused, nothing binds, no ports) unless a test gives a made-up one before the start.
        public LinkGet? Get;
        public AutoPauseBind? Bind;
        public IReadOnlyList<int> Ports = Array.Empty<int>();
        public HostClock Clock = null!;
        public void Ms(double ms) { for (double t = 0; t < ms; t += 50) T.AdvanceMs(Math.Min(50, ms - t)); }
        public List<JsonObject> Controls => R.Platform.Calls.Where(c => c.Verb == "media").Select(c => JsonNode.Parse(c.ArgsJson)!.AsObject()).ToList();
        public void Play(params JsonObject[] s) { Media = M(s); OnMedia?.Invoke(Media); }
    }

    static JsonObject S(string aumid, string status, string name) => new() { ["aumid"] = aumid, ["status"] = status, ["app"] = new JsonObject { ["name"] = name } };
    static JsonObject M(params JsonObject[] s) => new() { ["ok"] = true, ["sessions"] = new JsonArray(s.Select(x => (JsonNode?)x.DeepClone()).ToArray()) };
    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    static bool Bool(JsonNode? n) => n is JsonValue v && v.TryGetValue(out bool b) && b;

    static void T(Func<Kit, Task> body, Action<Kit>? before = null, int? quiet = null) => HostLoop.Run(async (loop, time) =>
    {
        var k = new Kit { T = time, R = new Rig(time), Clock = new HostClock(time, loop) };
        k.R.Platform.Start();
        k.R.Platform.Answer("media", "{\"ok\":true,\"dryRun\":true}");
        k.R.Platform.Answer("autopause.peaks", Loud);
        before?.Invoke(k);
        var h = new AutoPauseFeature.Host(Clock: k.Clock, Check: () => k.Check(),
            Get: k.Get ?? ((port, route, ms, c) => Task.FromResult(LinkReply.Failed("ECONNREFUSED"))),
            Bind: k.Bind ?? ((p, _) => { k.Binds.Add(p); return null; }), Ports: k.Ports, StartQuietMs: quiet,
            NowPlaying: new AutoPauseFeature.Media(() => k.Media, fn => { k.OnMedia = fn; return new Unsub(() => k.OnMedia = null); }));
        var a = typeof(AutoPauseFeature).GetCustomAttribute<FeatureAttribute>()!;
        k.R.Host.Load(new[] { FeatureDescriptor.Of(a, () => k.F = new AutoPauseFeature(h), AutoPauseFeature.Options) });
        await k.R.Host.Installed;
        try { await body(k); }
        // a failure carries the host's last log lines (a cloud run keeps only the test message)
        catch (Exception e) { throw new Xunit.Sdk.XunitException(e.Message + " || host log: " + string.Join(" / ", k.R.Lines.TakeLast(25))); }
        finally { await k.R.Host.StopAllAsync("the test ended"); }
    });

    static async Task<JsonElement> Call(Kit k, string name, string args = "{}")
    {
        var r = await k.R.Bus.CallAsync(name, JsonNode.Parse(args) as JsonObject);
        Assert.True(r.Ok, name + ": " + r.Error);
        return r.Result;
    }

    /// Spotify playing, then a browser video with sound: one tick later Spotify is held paused (a dry run).
    static void Hold(Kit k)
    {
        k.Ms(300);   // Spotify alone first: the adoption at take-charge takes nothing
        k.Play(S(Sp, "playing", "Spotify"), S("Chrome", "playing", "Google Chrome"));
        k.Ms(1000);
        Assert.Contains(k.Controls, c => Str(c["action"]) == "pause");
    }

    // ---- the module (AUTO-001, AUTO-002)

    [Fact]
    public void The_module_is_Electrons_autopause_on_by_default_resting_with_the_apps_choice()
    {
        var a = typeof(AutoPauseFeature).GetCustomAttribute<FeatureAttribute>()!;
        Assert.Equal(("autopause", "Spotify auto-pause", true, true, 0), (a.Name, a.Label, a.DefaultOn, a.Rest, a.Chords.Length));
        var o = Assert.Single(AutoPauseFeature.Options);
        Assert.Equal(("apps", "Pause Spotify while", FeatureOptionKind.Choice, (object?)"media"), (o.Key, o.Label, o.Kind, o.Default));
        Assert.Equal(new[] { "media:Another app plays video or sound", "any:Any other app makes a sound" }, o.Choices.Select(c => c.Value + ":" + c.Label));
        Assert.StartsWith("Like a lesson or video app", o.Help);
    }

    // ---- the words (AUTO-013..024)

    static EngineSnapshot Snap(bool wePaused = false, params HoldView[] holds) => Snap2(wePaused, "", false, 0, holds);
    static EngineSnapshot Snap2(bool wePaused, string err, bool supp, long suppMs, params HoldView[] holds) =>
        new(holds, wePaused, 0, supp, suppMs, err, "", Array.Empty<TrackView>());
    static HoldView H(string label, string kind = "media", bool native = true) => new("k:" + label + kind + native, native, label, kind, 0, 0, false, true);
    static string W(AutoPauseFeature.StatusInput x) => Str(AutoPauseFeature.StatusOf(x)["words"])!;
    static AutoPauseFeature.StatusInput On(EngineSnapshot? s = null, string mode = "media", string why = "", (string, bool)? via = null) => new(true, false, "", mode, why, s ?? Snap(), via);

    [Fact]
    public void Every_state_has_its_plain_words_and_card()
    {
        var off = AutoPauseFeature.StatusOf(new(false, false, "", "media", "", Snap()));
        Assert.Equal(("off", "Off", "", "media"), (Str(off["state"]), Str(off["words"]), Str(off["card"]), Str(off["apps"])));
        var sb = AutoPauseFeature.StatusOf(new(true, true, AutoPauseCoexist.InChargeWords, "media", "", Snap()));
        Assert.Equal(("standby", AutoPauseCoexist.InChargeWords, ""), (Str(sb["state"]), Str(sb["words"]), Str(sb["card"])));
        Assert.Equal("On: Spotify pauses while another app plays video or sound", W(On()));
        Assert.Equal("On: Spotify pauses while any other app makes a sound", W(On(mode: "any")));
        Assert.Equal("On: Spotify pauses while another app plays video or sound", W(On(mode: "anything else")));   // AUTO-003
        Assert.Equal("On: Spotify pauses while another app plays video or sound. App sound levels can\u2019t be read right now (no answer), so Mantle goes by what apps report", W(On(why: "no answer")));
        Assert.Equal("On: Spotify pauses while another app plays video or sound. Quartz is also running and controls Spotify for both", W(On(via: ("quartz", false))));
    }

    [Fact]
    public void Hold_words_name_the_app_the_browser_or_the_count()
    {
        Assert.Equal("Paused while Zoom plays", W(On(Snap(true, H("Zoom")))));
        Assert.Equal("Paused while Edge plays a video", W(On(Snap(true, H("Edge", "browser")))));
        Assert.Equal("Paused while another app plays", W(On(Snap(true, H("")))));
        Assert.Equal("Paused while your browser plays a video", W(On(Snap(true, H("", "browser")))));
        Assert.Equal("Paused while a video plays in your browser", W(On(Snap(true, H("x", "http", native: false)))));
        Assert.Equal("Paused while 2 apps play", W(On(Snap(true, H("Zoom"), H("Teams")))));
        var notUs = AutoPauseFeature.StatusOf(On(Snap(false, H("Zoom"))));
        Assert.Equal(("holding", "Holding Spotify while Zoom plays", ""), (Str(notUs["state"]), Str(notUs["words"]), Str(notUs["card"])));
        var us = AutoPauseFeature.StatusOf(On(Snap(true, H("Zoom"))));
        Assert.Equal("Paused while Zoom plays", Str(us["card"]));
        var client = AutoPauseFeature.StatusOf(On(Snap(false, H("Zoom")), via: ("quartz", true)));
        Assert.Equal(("Paused while Zoom plays (Quartz pauses it)", "Paused while Zoom plays"), (Str(client["words"]), Str(client["card"])));
        Assert.Equal("", Str(AutoPauseFeature.StatusOf(On(Snap(false, H("Zoom")), via: ("quartz", false)))["card"]));
    }

    [Fact]
    public void Backoff_and_error_say_what_happened_and_no_state_carries_jargon()
    {
        var b = AutoPauseFeature.StatusOf(On(Snap2(true, "", true, 270000, H("Zoom"))));
        Assert.Equal(("backoff", "You started Spotify again, so auto-pause leaves it alone for 5 min", "Auto-pause is leaving Spotify alone for now"), (Str(b["state"]), Str(b["words"]), Str(b["card"])));
        Assert.Contains("for 1 min", W(On(Snap2(true, "", true, 1000, H("Zoom")))));
        var e = AutoPauseFeature.StatusOf(On(Snap2(true, "Spotify is not open", false, 0, H("Zoom"))));
        Assert.Equal(("error", "Spotify could not be paused: Spotify is not open", "Couldn\u2019t pause Spotify"), (Str(e["state"]), Str(e["words"]), Str(e["card"])));
        Assert.Equal("idle", Str(AutoPauseFeature.StatusOf(On(Snap2(false, "old", false, 0)))["state"]));   // an error with nothing held is not shown
        var all = new[] { On(), On(mode: "any"), On(why: "no answer"), On(Snap(true, H(""))), On(Snap(false, H("", "browser"))),
            On(Snap2(true, "", true, 0, H("a"))), On(Snap2(true, "x", false, 0, H("a"))), On(via: ("", false)) };
        foreach (var x in all)
            foreach (var bad in new[] { "undefined", "null", "NaN", "sidecar", "aumid", "dryRun", "[object" })
                Assert.DoesNotContain(bad, W(x), StringComparison.OrdinalIgnoreCase);
    }

    // ---- attribution (AUTO-040..052)

    static JsonObject Row(long pid, double peak, string exe, string? pkg = null, bool sys = false, params (long, string)[] up)
    {
        var chain = new JsonArray(new JsonObject { ["pid"] = pid, ["exe"] = exe, ["pkg"] = pkg });
        foreach (var (p, e) in up) chain.Add((JsonNode)new JsonObject { ["pid"] = p, ["exe"] = e });
        return new JsonObject { ["pid"] = pid, ["sys"] = sys, ["peak"] = peak, ["chain"] = chain };
    }
    static JsonObject Peaks(params JsonObject[] rows) => new() { ["ok"] = true, ["sessions"] = new JsonArray(rows.Select(r => (JsonNode?)r).ToArray()) };
    static readonly HashSet<long> Mine = new() { 9 };

    [Fact]
    public void One_source_per_aumid_matched_by_package_exe_table_or_name()
    {
        var media = M(S("Chrome", "paused", "Chrome"), S("Chrome", "playing", "Chrome"), S("Microsoft.Lesson_8wekyb3d8bbwe!App", "playing", "Lesson"),
            S("C:\\Apps\\vlc.exe", "playing", "VLC"), S("PotPlayerMini64", "playing", "PotPlayer"), S("ab", "playing", "Short"));
        var peaks = Peaks(Row(1, 0.2, "chrome.exe"), Row(2, 0.4, "msedgewebview2.exe", "microsoft.lesson_8wekyb3d8bbwe", false, (3, "lesson.exe")),
            Row(4, 0.3, "vlc.exe"), Row(5, 0.1, "potplayermini64.exe"));
        var r = AutoPauseAttrib.Sources(media, peaks, "media", Mine);
        var by = r.Sources.ToDictionary(s => s.Key);
        Assert.Equal(5, r.Sources.Count);                              // two Chrome sessions = one source (AUTO-040)
        Assert.Equal(("playing", "browser", 0.2), (by["smtc:Chrome"].Status, by["smtc:Chrome"].Kind, by["smtc:Chrome"].Peak));
        Assert.Equal(0.4, by["smtc:Microsoft.Lesson_8wekyb3d8bbwe!App"].Peak);   // package family anywhere in the chain (AUTO-041)
        Assert.Equal(0.3, by["smtc:C:\\Apps\\vlc.exe"].Peak);                     // .exe AUMID (AUTO-042)
        Assert.Equal(0.1, by["smtc:PotPlayerMini64"].Peak);                       // by name (AUTO-044)
        Assert.Equal(-1, by["smtc:ab"].Peak);                                     // under 4 chars matches nothing
        Assert.True(AutoPauseAttrib.MatcherFor("308046B0AF4A39CB")(new AutoPauseAttrib.ChainEntry(1, "firefox.exe", null)));   // the table (AUTO-043)
        Assert.False(AutoPauseAttrib.MatcherFor("MicrosoftEdgeWebView2Thing")(new AutoPauseAttrib.ChainEntry(1, "msedgewebview2.exe", null)));   // AUTO-045
        Assert.Equal(-1, AutoPauseAttrib.Sources(media, null, "media", Mine).Sources[0].Peak);   // unreadable meter: -1, never 0 (AUTO-046)
    }

    [Fact]
    public void Any_mode_adds_apps_by_exe_and_media_mode_never_does()
    {
        var peaks = Peaks(Row(7, 0.05, "zoom.exe"), Row(8, 0.09, "zoom.exe"), Row(10, 0.2, "", null));
        var any = AutoPauseAttrib.Sources(M(), peaks, "any", Mine);
        var z = Assert.Single(any.Sources);
        Assert.Equal(("app:zoom.exe", "app", "Zoom", 0.09), (z.Key, z.Kind, z.Label, z.Peak));   // AUTO-048
        Assert.Empty(AutoPauseAttrib.Sources(M(), peaks, "media", Mine).Sources);               // AUTO-049
        Assert.Equal("An app", AutoPauseAttrib.AppLabel(""));
        var named = AutoPauseAttrib.Sources(M(new JsonObject { ["aumid"] = "Foo.Player", ["status"] = "playing" }), null, "media", Mine);
        Assert.Equal("An app", named.Sources[0].Label);                                         // AUTO-050
    }

    [Fact]
    public void SAFETY_Spotify_system_sounds_and_Mantle_itself_never_count()
    {
        var media = M(S(Sp, "playing", "Spotify"), S(Mantle.Core.Features.Media.MediaService.MantleAumid, "playing", "Mantle"),
            S(Mantle.Core.Features.Media.MediaService.MantleAumid.ToUpperInvariant(), "playing", "Mantle test"), S("Mantlelike.Player", "playing", "M"));
        var peaks = Peaks(Row(20, 0.9, "spotify.exe"), Row(21, 0.9, "x.exe", null, true), Row(22, 0.9, "mantlelikeplayer.exe", null, false, (9, "mantle.exe")),
            Row(23, 0.9, "helper.exe", null, false, (24, "Spotify.exe")));
        var r = AutoPauseAttrib.Sources(media, peaks, "any", Mine);
        Assert.Equal((true, Sp, "playing"), (r.Spotify.Found, r.Spotify.Aumid, r.Spotify.State));   // AUTO-053
        Assert.Empty(r.Sources);   // Spotify's tree, sys, Mantle's pids, Mantle's AUMID (every case), a session only Mantle's audio ties to
    }

    // ---- --test ports (AUTO-109)

    [Fact]
    public void A_test_run_never_uses_the_real_ports()
    {
        Assert.Equal(AutoPauseLink.Ports, AutoPauseFeature.PortsFor(false, "48787"));
        Assert.Equal(new[] { 48787 }, AutoPauseFeature.PortsFor(true, "48787"));
        foreach (var bad in new[] { null, "", "1024", "80", "8787.5", "-9000", "x", "70000" })
            Assert.Empty(AutoPauseFeature.PortsFor(true, bad));
    }

    // ---- the feature over the rig

    [Fact]
    public void Installed_it_publishes_its_status_and_answers_status_with_detail_and_test() => T(async k =>
    {
        k.Ms(100);
        Assert.True(k.R.Bus.Has("autopause.status") && k.R.Bus.Has("autopause.switch"));
        Assert.True(k.R.Events.HasReplay("autopause.status"));
        var st = await Call(k, "autopause.status");
        Assert.Equal("idle", st.GetProperty("state").GetString());
        Assert.Equal("host", st.GetProperty("role").GetString());       // no ports: Mantle decides alone
        Assert.True(st.GetProperty("test").GetBoolean());
        Assert.Equal(JsonValueKind.Array, st.GetProperty("detail").GetProperty("holds").ValueKind);
        Assert.Empty(k.Binds);                                           // AUTO-109: nothing bound in --test without a port
    });

    [Fact]
    public void Its_status_carries_every_field_of_what_the_engine_knows_AUTO_012() => T(async k =>
    {
        Hold(k);
        var d = (await Call(k, "autopause.status")).GetProperty("detail");
        Assert.Equal(new[] { "episodeRepauses", "holds", "lastAction", "lastError", "suppressed", "suppressedForMs", "tracks", "wePaused" },
            d.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal((true, 0, false, 0.0, ""), (d.GetProperty("wePaused").GetBoolean(), d.GetProperty("episodeRepauses").GetInt32(),
            d.GetProperty("suppressed").GetBoolean(), d.GetProperty("suppressedForMs").GetDouble(), d.GetProperty("lastError").GetString()));
        Assert.NotEqual("", d.GetProperty("lastAction").GetString());
        var hold = Assert.Single(d.GetProperty("holds").EnumerateArray());
        Assert.Equal(("Google Chrome", "browser", true), (hold.GetProperty("label").GetString(), hold.GetProperty("kind").GetString(), hold.GetProperty("native").GetBoolean()));
        var track = Assert.Single(d.GetProperty("tracks").EnumerateArray());
        Assert.Equal((true, "playing"), (track.GetProperty("held").GetBoolean(), track.GetProperty("status").GetString()));
    });

    [Fact]
    public void A_video_with_sound_pauses_Spotify_as_a_dry_run_and_the_words_say_so() => T(async k =>
    {
        Hold(k);
        Assert.All(k.Controls, c => Assert.True(Bool(c["dryRun"])));                 // --test: dry runs only
        Assert.Contains(k.R.Platform.Calls, c => c.Verb == "autopause.peaks");       // AUTO-030
        var st = await Call(k, "autopause.status");
        Assert.Equal(("holding", "Paused while Google Chrome plays a video"), (st.GetProperty("state").GetString(), st.GetProperty("words").GetString()));
    });

    [Fact]
    public void Spotify_alone_needs_no_meter_read() => T(k =>
    {
        k.Ms(2000);
        Assert.DoesNotContain(k.R.Platform.Calls, c => c.Verb == "autopause.peaks");   // AUTO-029
        return Task.CompletedTask;
    });

    [Fact]
    public void Switch_refuses_a_non_boolean_and_off_hands_Spotify_back_before_answering() => T(async k =>
    {
        var bad = await Call(k, "autopause.switch", "{\"on\":\"yes\"}");
        Assert.Equal((false, "on must be true or false", true), (bad.GetProperty("ok").GetBoolean(), bad.GetProperty("reason").GetString(), bad.GetProperty("on").GetBoolean()));
        Hold(k);
        var off = await Call(k, "autopause.switch", "{\"on\":false}");
        Assert.Equal((true, false, "off", "Off"), (off.GetProperty("ok").GetBoolean(), off.GetProperty("on").GetBoolean(), off.GetProperty("state").GetString(), off.GetProperty("words").GetString()));
        Assert.Equal("play", Str(k.Controls.Last()["action"]));                      // AUTO-006/080: the hand-back went out first
    });

    [Fact]
    public void SAFETY_stopping_the_feature_resumes_what_Mantle_paused_and_hands_back_every_hold() => T(async k =>
    {
        Hold(k);
        await k.R.Host.StopAllAsync("Mantle is quitting");
        Assert.Equal("play", Str(k.Controls.Last()["action"]));
        Assert.All(k.Controls, c => Assert.True(Bool(c["dryRun"])));
        Assert.Contains(k.R.Lines, l => l.Contains("every hold was handed back", StringComparison.Ordinal));
        Assert.Null(k.OnMedia);                                                       // the NOW PLAYING watch is dropped
    });

    [Fact]
    public void SAFETY_a_coexistence_check_that_throws_stands_by_with_words_and_never_touches_Spotify() => T(async k =>
    {
        k.Ms(3000);
        var st = await Call(k, "autopause.status");
        Assert.Equal(("standby", AutoPauseCoexist.ThrewWords), (st.GetProperty("state").GetString(), st.GetProperty("words").GetString()));
        k.Play(S(Sp, "playing", "Spotify"), S("Chrome", "playing", "Google Chrome"));
        k.Ms(2000);
        Assert.Empty(k.Controls);
        Assert.DoesNotContain(k.R.Platform.Calls, c => c.Verb == "autopause.peaks");
    }, before: k => k.Check = () => throw new InvalidOperationException("the task folder is locked"));

    [Fact]
    public void When_the_helper_comes_back_Mantle_hands_back_first_then_stands_by_and_takes_charge_again_when_it_goes() => T(async k =>
    {
        Hold(k);
        k.Check = () => Task.FromResult(Helper);
        k.Ms(AutoPauseFeature.CoexistMsDefault + 100);                                // AUTO-088: every 15 s
        Assert.Equal("play", Str(k.Controls.Last()["action"]));                      // AUTO-089: handed back
        var st = await Call(k, "autopause.status");
        Assert.Equal(("standby", "off"), (st.GetProperty("state").GetString(), st.GetProperty("role").GetString()));
        int n = k.Controls.Count;
        k.Ms(2000);
        Assert.Equal(n, k.Controls.Count);                                            // never touched while standing by
        k.Check = () => Task.FromResult(Free);
        k.Ms(AutoPauseFeature.CoexistMsDefault + 100);                                // AUTO-090: in charge again, with adoption
        Assert.Contains(k.R.Lines, l => l.Contains("in charge: the standalone helper is off", StringComparison.Ordinal));
        Assert.Equal(n, k.Controls.Count);                                            // what already played is adopted, not paused
    });

    // ---- AUTO-098 (the link)

    [Fact]
    public void A_host_whose_may_host_turns_false_retires_and_hands_Spotify_back() => HostLoop.Run(async (loop, time) =>
    {
        var sp = new FakeSpotify(); var net = new FakeNet(); var c = Ap.Clock(loop, time);
        bool may = true;
        var a = new LinkApp("mantle", Ap.Ports, sp, net, c, may: () => may);
        await a.Link.Start();
        Assert.Equal("host", a.Link.Role);
        await a.Hold(true);
        Assert.Equal("paused", sp.State);
        may = false;
        await a.Link.Sync();
        await a.Engine.Idle();
        Assert.NotEqual("host", a.Link.Role);
        Assert.Equal("playing", sp.State);
        Assert.False(a.Host.Running);
        await a.Link.Stop("the test ended");
    });

    // ---- the settings, the meter and the loop (AUTO-002..005, 011, 026..032, 078, 082, 130, 131)

    static int Meter(Kit k) => k.R.Platform.Calls.Count(c => c.Verb == "autopause.peaks");
    static int Said(Kit k, string part) => k.R.Lines.Count(l => l.Contains(part, StringComparison.Ordinal));
    static int Pushes(Kit k) => k.R.Events.Published.Count(p => p.Name == "autopause.status");

    [Fact]
    public void The_help_says_what_any_sound_also_counts_AUTO_002() =>
        Assert.Equal("Like a lesson or video app, or a YouTube video. \"Any sound\" also counts calls, games and notification sounds",
            Assert.Single(AutoPauseFeature.Options).Help);

    [Fact]
    public void A_new_choice_counts_at_once_and_the_status_goes_out_only_when_it_changed_AUTO_004_011() => T(async k =>
    {
        k.Ms(500);
        int before = Pushes(k);
        k.Ms(3000);
        Assert.Equal(before, Pushes(k));                                              // twelve ticks, nothing new to say
        await k.R.Host.SetOptionAsync("autopause", "apps", JsonSerializer.SerializeToElement("any"), "Settings");
        Assert.Equal(1, Said(k, "counting: any"));
        Assert.Equal(before + 1, Pushes(k));
        var st = await Call(k, "autopause.status");
        Assert.Equal(("any", "any", "On: Spotify pauses while any other app makes a sound"),
            (st.GetProperty("mode").GetString(), st.GetProperty("apps").GetString(), st.GetProperty("words").GetString()));
        k.Ms(500);
        Assert.True(Meter(k) > 0);                                                    // "any" listens even with Spotify alone, with no restart
    });

    [Fact]
    public void What_already_plays_is_left_alone_until_auto_pause_is_switched_on_by_hand_AUTO_005_078() => T(async k =>
    {
        k.Ms(5000);
        Assert.Empty(k.Controls);                                                     // it played before Mantle did: adopted
        await Call(k, "autopause.switch", "{\"on\":false}");
        k.Ms(1000);
        var on = await Call(k, "autopause.switch", "{\"on\":true}");
        Assert.Equal((true, true), (on.GetProperty("ok").GetBoolean(), on.GetProperty("on").GetBoolean()));
        Assert.NotEqual("off", on.GetProperty("state").GetString());
        k.Ms(500);
        Assert.Equal("pause", Str(Assert.Single(k.Controls)["action"]));             // switched on mid-video: he means now
    }, before: k => k.Media = M(S(Sp, "playing", "Spotify"), S("Chrome", "playing", "Google Chrome")));

    [Fact]
    public void The_first_5_seconds_are_quiet_then_the_meter_is_read_every_250_ms_AUTO_027_028_030() => T(k =>
    {
        k.Ms(4900);
        Assert.Equal(0, Meter(k));
        k.Ms(1100);                                                                   // 5.0 s to 6.0 s
        Assert.InRange(Meter(k), 4, 5);
        int n = Meter(k);
        k.Ms(5000);
        Assert.InRange(Meter(k) - n, 19, 21);
        Assert.All(k.R.Platform.Calls.Where(c => c.Verb == "autopause.peaks"), c =>
        {
            Assert.Equal(250, JsonNode.Parse(c.ArgsJson)!["everyMs"]!.GetValue<int>());
            Assert.Equal(TimeSpan.FromMilliseconds(1500), c.Timeout);
        });
        return Task.CompletedTask;
    }, before: k => k.Media = M(S(Sp, "playing", "Spotify"), S("Chrome", "playing", "Google Chrome")), quiet: AutoPauseFeature.StartQuietMsDefault);

    [Fact]
    public void A_slow_meter_never_gets_a_second_question_while_the_first_is_open_AUTO_027() => T(k =>
    {
        k.Ms(300);
        var answer = k.R.Platform.Hold("autopause.peaks");
        k.Play(S(Sp, "playing", "Spotify"), S("Chrome", "playing", "Google Chrome"));
        k.Ms(500);
        k.Play(S(Sp, "playing", "Spotify"), S("Chrome", "paused", "Google Chrome"));   // a wake-up while it is still open
        k.Ms(1000);
        Assert.Equal(1, Meter(k));
        answer();
        k.Ms(1000);
        Assert.True(Meter(k) > 2);
        return Task.CompletedTask;
    });

    [Fact]
    public void Nothing_runs_until_Spotify_plays_and_the_media_watch_wakes_it_AUTO_026() => T(k =>
    {
        k.Ms(5000);
        Assert.Equal((0, 0), (Meter(k), k.Controls.Count));
        k.Play(S(Sp, "playing", "Spotify"), S("Chrome", "paused", "Google Chrome"));
        k.Ms(500);
        int n = Meter(k);
        Assert.True(n > 0);
        k.Play(S(Sp, "paused", "Spotify"), S("Chrome", "paused", "Google Chrome"));    // Spotify stops: so does Mantle
        k.Ms(300);
        n = Meter(k);
        k.Ms(5000);
        Assert.Equal(n, Meter(k));
        return Task.CompletedTask;
    }, before: k => k.Media = M(S(Sp, "paused", "Spotify"), S("Chrome", "playing", "Google Chrome")));

    [Fact]
    public void A_meter_that_never_warms_up_is_said_after_8_asks_and_said_again_when_it_works_AUTO_031_032() => T(async k =>
    {
        const string unread = "app sound levels unreadable; judging by media status only", again = "app sound levels readable again";
        k.Ms(300);
        k.R.Platform.Answer("autopause.peaks", "{\"ok\":true,\"warming\":true,\"sessions\":[]}");
        k.Play(S(Sp, "playing", "Spotify"), S("Chrome", "paused", "Google Chrome"));
        while (Meter(k) < 8) k.Ms(50);
        Assert.Equal((0, 0), (Said(k, unread), k.Controls.Count));
        k.Ms(300);
        Assert.Equal(1, Said(k, unread));
        Assert.Contains("(the sound meter did not start)", (await Call(k, "autopause.status")).GetProperty("words").GetString());
        k.Ms(6000);
        Assert.Equal((1, 0), (Said(k, unread), Said(k, again)));                      // once per change, not once per tick
        k.R.Platform.Answer("autopause.peaks", Loud);
        k.Ms(1000);
        Assert.Equal((1, 1), (Said(k, unread), Said(k, again)));
        Assert.DoesNotContain("sound levels", (await Call(k, "autopause.status")).GetProperty("words").GetString());
    });

    [Fact]
    public void With_no_meter_at_all_a_video_that_says_it_plays_still_pauses_Spotify_AUTO_032() => T(async k =>
    {
        k.Ms(300);
        k.R.Platform.Handle("autopause.peaks", _ => Mantle.Core.Platform.PlatformReply.Fail(Mantle.Core.Platform.PlatformOutcome.Failed, "made-up fault"));
        k.Play(S(Sp, "playing", "Spotify"), S("Chrome", "playing", "Google Chrome"));
        k.Ms(1000);
        Assert.Contains("(made-up fault)", (await Call(k, "autopause.status")).GetProperty("words").GetString());
        Assert.Empty(k.Controls);
        k.Ms(8500);                                                                   // its word alone needs 8 s
        Assert.Equal("pause", Str(Assert.Single(k.Controls)["action"]));
        Assert.Equal(1, Said(k, "app sound levels unreadable; judging by media status only"));
    });

    [Fact]
    public void For_a_game_it_hands_Spotify_back_and_stops_listening_AUTO_082() => T(async k =>
    {
        Hold(k);
        await k.R.Host.RestAllAsync("a game");
        Assert.Equal("play", Str(k.Controls.Last()["action"]));
        Assert.Equal(1, Said(k, "resting for a game; every hold was handed back"));
        var was = (Meter(k), k.Controls.Count);
        k.Play(S(Sp, "playing", "Spotify"), S("Chrome", "playing", "Google Chrome"));
        k.Ms(5000);
        Assert.Equal(was, (Meter(k), k.Controls.Count));
    });

    [Fact]
    public void Its_log_says_it_is_a_test_and_never_names_an_app_or_a_program_AUTO_130_131() => T(async k =>
    {
        Assert.Equal(1, Said(k, "installed (test: Spotify is never paused or played, only said)"));
        k.Ms(300);
        k.Play(S(Sp, "playing", "Spotify"), S("Chrome", "playing", "Made-up Lesson"));
        k.Ms(1000);
        Assert.Equal("Paused while Made-up Lesson plays a video", (await Call(k, "autopause.status")).GetProperty("words").GetString());   // on screen, yes
        k.Play(S(Sp, "playing", "Spotify"));
        k.Ms(1000);
        Assert.Equal(1, Said(k, "test: would pause Spotify (nothing sent)"));
        foreach (var bad in new[] { "Made-up", "Lesson", "chrome", ".exe", "SpotifyAB" })
            Assert.DoesNotContain(k.R.Lines, l => l.Contains(bad, StringComparison.OrdinalIgnoreCase));
    });

    // ---- who is playing, rule by rule (AUTO-042..047, 050)

    static bool Ties(string aumid, string exe) => AutoPauseAttrib.MatcherFor(aumid)(new AutoPauseAttrib.ChainEntry(1, exe, null));

    [Fact]
    public void An_exe_a_table_and_a_name_tie_a_session_to_its_program_AUTO_042_043_044_045()
    {
        Assert.True(Ties("D:\\Made Up\\Player.EXE", "pLAYER.exe"));
        Assert.True(Ties("made/up/player.exe", "player.exe"));
        Assert.False(Ties("player.exe", "myplayer.exe"));                             // an exe is the whole name, not a part of it
        foreach (var (a, e) in new[] { ("308046B0AF4A39CB", "firefox.exe"), ("MSEdge", "msedge.exe"), ("Chrome", "chrome.exe"), ("Brave", "brave.exe") })
        {
            Assert.True(Ties(a, e), a);
            Assert.False(Ties(a, "other.exe"), a);
        }
        Assert.True(Ties("Vendor.MadeUpPlayer.1", "madeupplayer.exe"));               // the AUMID holds the stem
        Assert.True(Ties("Lesson", "lessonplayer64.exe"));                            // the stem holds the AUMID
        Assert.False(Ties("Vendor.Abc.1", "abc.exe"));                                // a stem under 4 characters ties to nothing
        Assert.False(Ties("abc", "abcdef.exe"));                                      // nor does an AUMID under 4
        foreach (var e in new[] { "msedgewebview2", "applicationframehost", "runtimebroker", "svchost", "explorer", "conhost" })
            Assert.False(Ties("Vendor." + e, e + ".exe"), e);
    }

    [Fact]
    public void A_source_has_its_loudest_sound_its_kind_and_its_place_AUTO_046_047_050()
    {
        AutoPauseSource One(string aumid, JsonObject? peaks, JsonObject? timeline = null)
        {
            var s = S(aumid, "playing", "Made up");
            if (timeline != null) s["timeline"] = timeline;
            return Assert.Single(AutoPauseAttrib.Sources(M(s), peaks, "media", Mine).Sources);
        }
        Assert.Equal(0.7, One("Chrome", Peaks(Row(1, 0.2, "chrome.exe"), Row(2, 0.7, "chrome.exe"), Row(3, 0.4, "chrome.exe"), Row(4, 0.9, "other.exe"))).Peak);
        Assert.Equal(-1, One("Chrome", Peaks(Row(4, 0.9, "other.exe"))).Peak);
        Assert.Equal(-1, One("Chrome", null).Peak);
        foreach (var a in new[] { "Chrome", "MSEdge", "Opera.Stable", "308046B0AF4A39CB", "Firefox", "Brave", "Vivaldi.1", "Chromium", "Quartz" })
            Assert.Equal("browser", One(a, null).Kind);
        Assert.Equal("media", One("MadeUpPlayer", null).Kind);
        foreach (var e in new[] { "chrome", "msedge", "opera", "opera_gx", "brave", "firefox", "vivaldi", "arc", "chromium", "iexplore", "waterfox", "librewolf", "thorium", "floorp", "zen" })
            Assert.Equal("browser", One("MadeUpPlayer", Peaks(Row(1, 0.2, "madeupplayer.exe", null, false, (2, e + ".exe")))).Kind);
        Assert.Equal("media", One("MadeUpPlayer", Peaks(Row(1, 0.2, "madeupplayer.exe", null, false, (2, "other.exe")))).Kind);
        Assert.Equal("Made up", One("Chrome", null).Label);
        Assert.Equal(61000d, One("Chrome", null, new JsonObject { ["positionMs"] = 61000 }).PositionMs);
        Assert.Null(One("Chrome", null, new JsonObject { ["available"] = false, ["positionMs"] = 61000 }).PositionMs);
        Assert.Null(One("Chrome", null).PositionMs);
    }

    // ---- the hands on Spotify over a fake helper (AUTO-053..056): nothing here is a real Spotify

    [Fact]
    public void Spotifys_playing_session_is_the_one_and_a_command_is_believed_for_2_seconds_AUTO_053_054_056() => HostLoop.Run(async (loop, time) =>
    {
        var p = new Mantle.Core.Tests.Platform.FakePlatform(); p.Start(); p.Answer("media", "{\"ok\":true}");
        long now = 1000;
        var sp = new AutoPauseSpotify(p, () => true, false, () => now, _ => { });
        Assert.Equal("none", sp.State());
        sp.FromMedia(M(S("Spotify.exe", "paused", "a"), S(Sp, "playing", "b"), S("Other.Spotify", "stopped", "c")));
        Assert.Equal((Sp, "playing"), (sp.Aumid, sp.State()));
        Assert.True((await sp.Pause()).Ok);
        var c = Assert.Single(p.Calls);
        Assert.Equal(("media", TimeSpan.FromSeconds(3)), (c.Verb, c.Timeout));
        var args = JsonNode.Parse(c.ArgsJson)!.AsObject();
        Assert.Equal(("control", "pause", Sp, false), (Str(args["op"]), Str(args["action"]), Str(args["aumid"]), Bool(args["dryRun"])));
        now += 1999;
        Assert.Equal("paused", sp.State());                                           // Windows still says playing
        now += 1;
        Assert.Equal("playing", sp.State());                                          // 2 s are over: what Windows says counts again
        sp.FromMedia(M(S("Spotify.exe", "stopped", "a")));
        Assert.Equal("stopped", sp.State());
        sp.FromMedia(M(S("Chrome", "playing", "x")));
        Assert.Equal("none", sp.State());
    });

    [Fact]
    public void A_command_that_cannot_go_through_says_why_AUTO_055() => HostLoop.Run(async (loop, time) =>
    {
        var p = new Mantle.Core.Tests.Platform.FakePlatform(); p.Start();
        var sp = new AutoPauseSpotify(p, () => true, false, () => 0, _ => { });
        var closed = await sp.Pause();
        Assert.Equal((false, "Spotify is not open"), (closed.Ok, closed.Reason));
        Assert.Empty(p.Calls);
        sp.FromMedia(M(S(Sp, "playing", "Spotify")));
        p.Handle("media", _ => new Mantle.Core.Platform.PlatformReply(Mantle.Core.Platform.PlatformOutcome.Failed, default, ""));
        Assert.Equal("Windows did not answer", (await sp.Pause()).Reason);
        p.Answer("media", "{\"ok\":false,\"reason\":\"made-up reason\"}");
        Assert.Equal("made-up reason", (await sp.Play()).Reason);
        Assert.Equal("playing", sp.State());                                          // a refused command changes nothing
    });

    // ---- the switch, the option and the stop as a person meets them (AUTO-001, 003, 008..010, 025, 081, 083, 088, 093, 099)

    static void Private(object o, string field, object? value) => o.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(o, value);
    static object? Private(object o, string field) => o.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(o);
    static async Task<(bool Ok, bool On, string? Reason)> Turn(Kit k, bool on)
    {
        var r = await Call(k, "autopause.switch", on ? "{\"on\":true}" : "{\"on\":false}");
        return (r.GetProperty("ok").GetBoolean(), r.GetProperty("on").GetBoolean(), r.TryGetProperty("reason", out var w) ? w.GetString() : null);
    }

    [Fact]
    public void Switched_off_it_is_still_off_after_a_restart_AUTO_001()
    {
        MemoryStores? left = null;
        T(async k =>
        {
            Assert.Equal("idle", (await Call(k, "autopause.status")).GetProperty("state").GetString());   // a new PC: on by itself
            Assert.Equal((true, false, null), await Turn(k, false));
            left = k.R.Stores;
        });
        T(async k =>
        {
            Assert.Equal("off", (await Call(k, "autopause.status")).GetProperty("state").GetString());
            k.Ms(300);
            k.Play(S(Sp, "playing", "Spotify"), S("Chrome", "playing", "Google Chrome"));
            k.Ms(3000);
            Assert.Empty(k.Controls);                                                   // off really is off: Spotify is left alone
        }, before: k => { foreach (var kv in left!.All) k.R.Stores.All[kv.Key] = kv.Value; });
    }

    [Fact]
    public void An_odd_stored_choice_counts_as_media_AUTO_003()
    {
        foreach (var (stored, mode) in new (JsonNode, string)[] { ("ANY", "media"), ("all", "media"), ("", "media"), (1, "media"), (true, "media"), ("any", "any") })
            T(async k =>
            {
                var st = await Call(k, "autopause.status");
                Assert.Equal((mode, mode), (st.GetProperty("apps").GetString(), st.GetProperty("mode").GetString()));
                Assert.Equal(mode == "any" ? "On: Spotify pauses while any other app makes a sound" : "On: Spotify pauses while another app plays video or sound", st.GetProperty("words").GetString());
            }, before: k => k.R.Stores.Get("features\\autopause.json").Put("apps", stored.DeepClone()));
    }

    /// The feature's own context with nothing changed but the feature list it is given (null = a host without one).
    public interface IWithHost : IFeatureContext, IFeatureHostAccess { }
    public class CtxProxy : DispatchProxy
    {
        public IFeatureContext Real = null!;
        public IFeatureDirectory? List;
        protected override object? Invoke(MethodInfo? m, object?[]? args) =>
            m!.Name == "get_Features" ? List : m.Invoke(Real, args);
    }
    sealed class Directory : IFeatureDirectory
    {
        public Func<bool, FeatureAnswer> Set = null!;
        public IReadOnlyList<FeatureInfo> List() => Array.Empty<FeatureInfo>();
        public FeatureAnswer SetEnabled(string name, bool on) { Assert.Equal("autopause", name); return Set(on); }
        public ValueTask<FeatureAnswer> SetOptionAsync(string name, string key, JsonElement value) => throw new NotSupportedException();
        public ValueTask<FeatureAnswer> RestartAsync(string name) => throw new NotSupportedException();
        public IDisposable OnChange(Action<string, string> handler) => new Unsub(() => { });
    }

    [Fact]
    public void A_switch_that_is_refused_or_throws_says_why_and_stays_on_AUTO_008_009_010() => T(async k =>
    {
        var real = (IFeatureContext)Private(k.F, "_ctx")!;
        var plain = DispatchProxy.Create<IFeatureContext, CtxProxy>();
        ((CtxProxy)(object)plain).Real = real;
        Private(k.F, "_ctx", plain);                                                    // a host with no feature list at all
        Assert.Equal((false, true, "this Mantle can only switch it in Settings (Win+I)"), await Turn(k, false));

        var with = DispatchProxy.Create<IWithHost, CtxProxy>();
        var list = new Directory();
        ((CtxProxy)(object)with).Real = real; ((CtxProxy)(object)with).List = list;
        Private(k.F, "_ctx", with);
        const string put = "Spotify auto-pause was stopped when Mantle put Windows back; it comes back when Mantle restarts";
        list.Set = _ => new FeatureAnswer(false, put);
        Assert.Equal((false, true, put), await Turn(k, false));
        list.Set = _ => new FeatureAnswer(false, null);
        Assert.Equal((false, true, "the switch did not move"), await Turn(k, false));
        list.Set = _ => new FeatureAnswer(false, "");
        Assert.Equal((false, true, "the switch did not move"), await Turn(k, false));
        list.Set = _ => throw new Mantle.Core.Platform.SaidException("made-up: the settings file is locked");
        Assert.Equal((false, true, "made-up: the settings file is locked"), await Turn(k, false));

        Private(k.F, "_ctx", real);
        Assert.Equal("idle", (await Call(k, "autopause.status")).GetProperty("state").GetString());
        Assert.Equal((true, false, null), await Turn(k, false));                        // the real switch still moves
    });

    [Fact]
    public void Nothing_but_another_apps_sound_or_media_session_ever_pauses_AUTO_025() => T(k =>
    {
        k.R.Platform.Answer("autopause.peaks", "{\"ok\":true,\"warming\":false,\"sessions\":[]}");   // no other app makes a sound
        k.Ms(300);
        var heard = (List<(string Ev, Action<Mantle.Core.Platform.PlatformEvent> Fn)>)Private(k.R.Platform, "_events")!;
        Assert.Equal(new[] { "chord", "key", "switcher" }, heard.Select(h => h.Ev).OrderBy(v => v, StringComparer.Ordinal));   // the host's own three: the feature itself listens to no unplug, lock, call or device
        foreach (var ev in new[] { "devices", "audio", "qs", "session", "lock", "power", "display", "focus" }) k.R.Platform.Raise(ev, "{\"locked\":true,\"present\":false}");
        k.Ms(20000);
        Assert.Empty(k.Controls);
        k.Play(S(Sp, "playing", "Spotify"), S("Chrome", "paused", "Google Chrome"));    // a session that is not playing is no trigger either
        k.Ms(5000);
        Assert.Empty(k.Controls);
        k.R.Platform.Answer("autopause.peaks", Loud);
        k.Play(S(Sp, "playing", "Spotify"), S("Chrome", "playing", "Google Chrome"));
        k.Ms(1000);
        Assert.Contains(k.Controls, c => Str(c["action"]) == "pause");                  // and the one real trigger works in the same run
        Assert.Equal(new[] { "autopause.peaks", "media" }, k.R.Platform.Calls.Select(c => c.Verb).Distinct().OrderBy(v => v, StringComparer.Ordinal));
        return Task.CompletedTask;
    });

    [Fact]
    public void Stopping_leaves_the_link_first_so_the_app_that_takes_over_keeps_the_pause_AUTO_081()
    {
        var net = new FakeNet(); var other = new FakeSpotify();
        T(async k =>
        {
            k.Ms(1000);
            Assert.Equal("host", (await Call(k, "autopause.status")).GetProperty("role").GetString());
            var q = new LinkApp("quartz", Ap.Ports, other, net, k.Clock);
            await q.Link.Start();
            Assert.Equal("client", q.Link.Role);
            Hold(k);
            await q.Hold(true);                                                         // a video in the browser too
            k.Ms(500);
            other.State = "paused";                                                     // the one Spotify, as the other app sees it once it hosts
            await k.R.Host.StopAllAsync("Mantle quits");
            k.Ms(AutoPauseLink.ReelectMs + 1000);
            Assert.DoesNotContain(k.Controls, c => Str(c["action"]) == "play");         // hand-back first would have started Spotify under the video
            Assert.Equal(("host", true), (q.Link.Role, q.Engine.Snapshot(k.Clock.NowMs).WePaused));
            await q.Hold(false);
            Assert.Equal("quartz:1", Ap.J(other.Plays));                                // and it is the one that starts Spotify again
            await q.Link.Stop("done");
        }, before: k => { k.Ports = Ap.Ports; k.Get = net.GetFor("mantle"); k.Bind = net.BindFor("mantle"); });
    }

    [Fact]
    public void A_look_or_a_hand_back_that_throws_is_logged_and_the_feature_goes_on_AUTO_083() => T(async k =>
    {
        k.Ms(300);
        var pids = Private(k.F, "_pids");
        Private(k.F, "_pids", null);                                                    // every look with a sound in it now throws
        k.Play(S(Sp, "playing", "Spotify"), S("Chrome", "playing", "Google Chrome"));
        k.Ms(1000);
        Assert.True(k.R.Logged("a tick threw: "));
        Assert.Empty(k.Controls);
        Private(k.F, "_pids", pids);
        k.Ms(1000);
        Assert.Contains(k.Controls, c => Str(c["action"]) == "pause");                  // the next look works by itself

        var tracks = (System.Collections.IDictionary)Private(Private(k.F, "_engine")!, "_tracks")!;
        tracks["made-up"] = null;                                                       // the hand-back now throws
        Assert.Equal((true, false, null), await Turn(k, false));
        k.Ms(500);
        Assert.True(k.R.Logged("handing Spotify back threw: "));
        tracks.Remove("made-up");
        Assert.Equal("off", (await Call(k, "autopause.status")).GetProperty("state").GetString());
        Assert.Equal((true, true, null), await Turn(k, true));
        k.Ms(1000);
        Assert.Equal("holding", (await Call(k, "autopause.status")).GetProperty("state").GetString());   // still doing its job
    });

    [Fact]
    public void The_helper_is_looked_for_every_15_s_and_at_once_when_switched_on_AUTO_088()
    {
        int looks = 0;
        T(async k =>
        {
            Assert.Equal(1, looks);
            await Turn(k, false);
            Assert.Equal(1, looks);
            await Turn(k, true);
            Assert.Equal(2, looks);                                                     // no wait for the next round
            k.Ms(14900); Assert.Equal(2, looks);
            k.Ms(150); Assert.Equal(3, looks);
            k.Ms(15000); Assert.Equal(4, looks);
        }, before: k => k.Check = () => { looks++; return Task.FromResult(Free); });
    }

    [Fact]
    public void While_the_helper_is_in_charge_Mantle_asks_and_answers_nobody_AUTO_093()
    {
        var net = new FakeNet();
        async Task<bool> Answers(Kit k) { var r = await net.GetFor("someone")(Ap.Ports[0], "/ping", 600, default); k.Ms(50); return r.Code == 200; }
        T(async k =>
        {
            k.Ms(16000);
            Assert.DoesNotContain(net.Routes, r => r.StartsWith("mantle ", StringComparison.Ordinal));
            Assert.False(await Answers(k));
            k.Check = () => Task.FromResult(Free);
            k.Ms(15000);
            Assert.Equal(Ap.Ports.Select(p => $"mantle {p}/ping"), net.Routes.Where(r => r.StartsWith("mantle ", StringComparison.Ordinal)));   // all four asked once, nobody there
            Assert.True(await Answers(k));
            k.Check = () => Task.FromResult(Helper);
            k.Ms(15000);
            Assert.False(await Answers(k));                                             // the port is free again
            Assert.Equal("standby", (await Call(k, "autopause.status")).GetProperty("state").GetString());
        }, before: k => { k.Ports = Ap.Ports; k.Get = net.GetFor("mantle"); k.Bind = net.BindFor("mantle"); k.Check = () => Task.FromResult(Helper); });
    }

    [Fact]
    public void Two_apps_playing_reach_the_host_as_one_hold_and_Mantle_leaves_Spotify_alone_AUTO_099()
    {
        var net = new FakeNet(); var sp = new FakeSpotify();
        const string two = "{\"ok\":true,\"warming\":false,\"sessions\":[{\"pid\":500,\"sys\":false,\"active\":true,\"peak\":0.5,\"chain\":[{\"pid\":500,\"exe\":\"one.exe\",\"pkg\":null}]}," +
            "{\"pid\":600,\"sys\":false,\"active\":true,\"peak\":0.5,\"chain\":[{\"pid\":600,\"exe\":\"two.exe\",\"pkg\":null}]}]}";
        const string none = "{\"ok\":true,\"warming\":false,\"sessions\":[]}";
        T(async k =>
        {
            var q = new LinkApp("quartz", Ap.Ports, sp, net, k.Clock);
            await q.Link.Start();
            k.Check = () => Task.FromResult(Free);
            k.Ms(15000 + 5000);
            Assert.Equal("client", (await Call(k, "autopause.status")).GetProperty("role").GetString());
            k.R.Platform.Answer("autopause.peaks", two);
            k.Ms(5000);
            var st = await Call(k, "autopause.status");
            Assert.Equal(2, st.GetProperty("detail").GetProperty("holds").GetArrayLength());
            Assert.Equal("Paused while 2 apps play (Quartz pauses it)", st.GetProperty("words").GetString());
            string[] Sent(string what) => net.Routes.Where(r => r.StartsWith("mantle ", StringComparison.Ordinal) && r.Contains(what)).ToArray();
            Assert.Equal(new[] { $"mantle {Ap.Ports[0]}/pause?src=mantle&can=host" }, Sent("/pause"));
            Assert.Equal(("paused", "quartz:1"), (sp.State, Ap.J(sp.Pauses)));
            k.R.Platform.Answer("autopause.peaks", none);
            k.Ms(10000);
            Assert.Single(Sent("/resume?src=mantle"));
            Assert.Equal(("playing", "quartz:1"), (sp.State, Ap.J(sp.Plays)));
            Assert.Empty(k.Controls);                                                   // Mantle itself never touched Spotify
            await q.Link.Stop("done");
        }, before: k =>
        {
            k.Ports = Ap.Ports; k.Get = net.GetFor("mantle"); k.Bind = net.BindFor("mantle"); k.Check = () => Task.FromResult(Helper);
            k.R.Platform.Answer("autopause.peaks", none);
            k.R.Stores.Get("features\\autopause.json").Put("apps", "any");
        });
    }
}
