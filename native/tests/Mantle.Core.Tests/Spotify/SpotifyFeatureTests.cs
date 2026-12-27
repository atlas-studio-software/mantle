using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Features.Run;
using Mantle.Core.Features.Spotify;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.Spotify;

/// <summary>
/// [Feature("spotify")] in a real feature host: its commands, its one event, its settings and its switch, over the
/// pretend Spotify. The host is a --test one, so whatever would start, restart, quit or save is a dry run too.
/// </summary>
public class SpotifyFeatureTests
{
    sealed class Kit
    {
        public required Rig R { get; init; }
        public required ManualTime T { get; init; }
        /// The pretend Spotify and its queue (the rig's own service stays unused).
        public required SpotifyRig Fake { get; init; }
        public SpotifyBus Bus { get; } = new();
        public MemoryStore Store => R.Stores.Get("features\\spotify.json");

        public async Task<JsonObject> Call(string verb, JsonObject? args = null)
        {
            var r = await T.Finish(R.Bus.CallAsync("spotify." + verb, args).AsTask());
            Assert.True(r.Ok, $"{verb}: {r.Error}");
            return Obj(r.Result);
        }

        public static JsonObject Obj(object? payload) => JsonNode.Parse(((JsonElement)payload!).GetRawText())!.AsObject();
        /// What a listener that comes late is told.
        public JsonObject Shown => Obj(R.Events.ReplayValue(SpotifyFeature.StatusEvent));
        public List<JsonObject> Pushed => R.Events.Published.Where(p => p.Name == SpotifyFeature.StatusEvent).Select(p => Obj(p.Payload)).ToList();

        public async Task Until(Func<bool> done, string what)
        {
            for (var i = 0; i < 4000 && !done(); i++)
            {
                await Task.Yield();
                T.AdvanceMs(50);
            }
            Assert.True(done(), "never happened: " + what);
        }
    }

    static void T(Func<Kit, Task> body, Action<Kit>? before = null, bool test = true) => HostLoop.Run(async (loop, time) =>
    {
        var k = new Kit { T = time, R = new Rig(time, test), Fake = new SpotifyRig(time) };
        before?.Invoke(k);
        var h = new SpotifyFeature.Host(Clock: new HostClock(time, loop), Wire: k.Fake.Wire, Proc: k.Fake.Proc, Exe: SpotifyRig.Exe,
            Art: _ => Task.FromResult<(string, byte[])?>(null), Bus: k.Bus, Media: () => null);
        var a = typeof(SpotifyFeature).GetCustomAttribute<FeatureAttribute>()!;
        k.R.Host.Load(new[] { FeatureDescriptor.Of(a, () => new SpotifyFeature(h), SpotifyFeature.Options) });
        await k.R.Host.Installed;
        try { await body(k); }
        catch (Exception e) { throw new Xunit.Sdk.XunitException(e.Message + " || host log: " + string.Join(" / ", k.R.Lines.TakeLast(25))); }
        finally { await k.R.Host.StopAllAsync("the test ended"); }
    });

    static readonly string A = SpotifyRig.Track('A'), B = SpotifyRig.Track('B');

    [Fact]
    public void Says_at_the_start_where_it_listens_and_that_a_test_only_pretends() => T(k =>
    {
        Assert.True(k.R.Logged("desktop-app bridge on 127.0.0.1:47292 (test: start/restart are dry runs)"));
        return Task.CompletedTask;
    });

    public static TheoryData<string, string, string, string> Reads => new()
    {
        { "status", "{}", "probe", "" },
        { "info", "{}", "state", "" },
        { "queue", "{}", "queue", "\"queuedMax\":" },
        { "library", "{}", "library", "\"limit\":" },
        { "search", "{\"q\":\"abcdef\"}", "search", "\"q\":\"abcdef\"" },
        { "searchAll", "{\"q\":\"abcdef\"}", "searchall", "\"q\":\"abcdef\"" },
        { "play", $"{{\"uri\":\"{B}\",\"uid\":\"id-B\"}}", "skipTo", "\"uid\":\"id-B\"" },
        { "add", $"{{\"uri\":\"{A}\"}}", "add", $"\"uris\":[\"{A}\"]" },
        { "remove", $"{{\"uri\":\"{B}\",\"uid\":\"id-B\"}}", "remove", "\"uid\":\"id-B\"" },
        { "move", $"{{\"uri\":\"{B}\",\"uid\":\"id-B\",\"dir\":\"up\"}}", "move", "\"before\":" },
        { "playUri", "{\"uri\":\"spotify:collection:tracks\"}", "playctx", "\"uri\":\"spotify:collection:tracks\"" },
        { "shuffle", "{\"on\":true}", "shuffle", "\"on\":true" },
        { "shuffle", "{}", "shuffle", "\"on\":false" },
        { "repeat", "{\"mode\":2}", "repeat", "\"mode\":2" },
    };

    [Theory]
    [MemberData(nameof(Reads))]
    public void Every_command_reaches_Spotify_with_what_the_card_sent(string verb, string args, string op, string carried) => T(async k =>
    {
        k.Fake.Queued = new() { SpotifyRig.Song('A'), SpotifyRig.Song('B') };
        await k.Call("status");   // connected: "info" only asks a Spotify that is there
        k.Fake.Wire.Ops.Clear();
        await k.Call(verb, JsonNode.Parse(args)!.AsObject());
        var sent = k.Fake.Wire.Ops.Where(x => x.Op == op).ToList();
        Assert.True(sent.Count > 0, $"{verb} never asked for {op}, only {string.Join(", ", k.Fake.Wire.Ops.Select(x => x.Op))}");
        Assert.Contains(carried, sent[^1].Arg?.ToJsonString() ?? "", StringComparison.Ordinal);
    });

    [Theory]
    [InlineData("start", "{}", "dry run: would start ")]
    [InlineData("restart", "{}", "dry run: would close Spotify by its main pid ")]
    [InlineData("quit", "{}", "dry run: would quit Spotify ")]
    [InlineData("openWindow", "{}", "dry run: would open Spotify’s window")]
    [InlineData("hideWindow", "{}", "dry run: would hide Spotify’s window")]
    [InlineData("like", "{\"on\":true}", "dry run: Liked Songs was not changed")]
    public void In_a_test_instance_whatever_would_act_only_says_so(string verb, string args, string words) => T(async k =>
    {
        var r = await k.Call(verb, JsonNode.Parse(args)!.AsObject());
        Assert.True(r.Is("ok") && r.Is("dryRun"), r.ToJsonString());
        Assert.StartsWith(words, r.S("reason")!, StringComparison.Ordinal);
        Assert.Empty(k.Fake.Proc.Did);
        Assert.DoesNotContain(k.Fake.Wire.Ops, x => x.Op is "quit" or "window" or "like");
    });

    [Fact]
    public void What_changed_is_pushed_and_a_late_listener_gets_the_newest() => T(async k =>
    {
        await k.Call("status");
        Assert.Equal("connected", k.Pushed[^1].S("state"));
        Assert.Equal("Spotify/1.2.3", k.Shown.S("version"));
        await k.Call("status");
        var n = k.Pushed.Count;
        await k.Call("status");
        Assert.Equal(n, k.Pushed.Count);   // nothing changed, nothing pushed
        k.Fake.Wire.Fault = "refused";
        await k.Call("status");
        Assert.NotEqual("connected", k.Shown.S("state"));
        Assert.False(string.IsNullOrEmpty(k.Shown.S("reason")));
        Assert.Equal(k.Shown.ToJsonString(), k.Pushed[^1].ToJsonString());
    });

    [Fact]
    public void Off_in_the_tray_every_command_says_so_and_Spotify_hears_nothing() => T(async k =>
    {
        Assert.True(k.R.Host.TrySetEnabled("spotify", false, "the tray menu").Ok);
        Assert.Equal(("off", SpotifyFeature.Off, true), (k.Pushed[^1].S("state"), k.Pushed[^1].S("reason"), k.Pushed[^1].Is("ok")));
        Assert.Equal("off", k.Shown.S("state"));
        k.Fake.Wire.Ops.Clear();
        var verbs = k.R.Bus.Names.Where(n => n.StartsWith("spotify.", StringComparison.Ordinal) && n != SpotifyOpen.Command).Select(n => n["spotify.".Length..]).ToList();
        Assert.Equal(21, verbs.Count);
        foreach (var verb in verbs)
        {
            var r = await k.Call(verb);
            Assert.Equal((verb, false, "off", SpotifyFeature.Off), (verb, r.Is("ok"), r.S("state"), r.S("reason")));
        }
        k.Bus.Launched(FakeSpotify.NewPid, "the launcher");
        Assert.True(k.R.Logged("a Spotify started from the launcher was not hidden: the Spotify queue is off"));
        await k.R.Host.RestAllAsync("VALORANT runs");
        Assert.Empty(k.Fake.Wire.Ops);
        Assert.Empty(k.Fake.Proc.Did);

        Assert.True(k.R.Host.TrySetEnabled("spotify", true, "the tray menu").Ok);
        Assert.NotEqual("off", k.Pushed[^1].S("state"));
        Assert.True((await k.Call("queue")).Is("ok"));
    });

    /// BAR-197, BAR-1006..1008: what the pins and the launcher ask before Windows opens the item.
    [Fact]
    public void A_pin_of_Spotify_is_started_by_Mantle_and_everything_else_or_an_off_switch_opens_the_normal_way() => T(async k =>
    {
        var log = new List<string>();
        Task<bool> Try(SpotifyItem item) => k.T.Finish(SpotifyOpen.TryAsync(k.R.Bus, item, "Pin A", "the pinned icon", log.Add).AsTask());
        Assert.True(await Try(new SpotifyItem(Aumid: "Spotify.exe")));
        Assert.StartsWith("mantle: launch Pin A: dry run: would start Spotify.exe ", Assert.Single(log), StringComparison.Ordinal);
        Assert.DoesNotContain(k.Fake.Proc.Did, d => d.StartsWith("launch", StringComparison.Ordinal));   // a --test run starts nothing

        log.Clear();
        Assert.False(await Try(new SpotifyItem(Aumid: "Other.exe")));
        Assert.Empty(log);
        Assert.True(k.R.Host.TrySetEnabled("spotify", false, "the tray menu").Ok);
        Assert.False(await Try(new SpotifyItem(Aumid: "Spotify.exe")));
        Assert.False(await SpotifyOpen.TryAsync(null, new SpotifyItem(Aumid: "Spotify.exe"), "Pin A", "the bar", log.Add));
    });

    /// SPOT-058: the same through a launcher row, with the live feature (its Windows is the pretend one).
    [Fact]
    public void A_launcher_row_that_is_Spotify_is_started_by_Mantle_and_announced() => T(async k =>
    {
        var heard = new List<string>();
        using var on = k.Bus.Listen((pid, from) => heard.Add($"launched {pid} {from}"), from => heard.Add("opening " + from));
        var opened = new List<string>();
        var log = new ListLog();
        var svc = new LauncherService(new IndexInputs
        {
            Roots = [], ProfileFiles = [], ReadSleep = _ => Task.FromResult(PowerRows.ParseSleepStates("")),
            ReadStore = _ => Task.FromResult(new StoreRead(true, [new StoreApp("Spotify", "Spotify.exe")], "")),
        }, test: false, log) { Seams = new LaunchSeams { Start = p => { opened.Add(p.FileName); return (1, null); } } };
        using var reg = LauncherCommands.Register(k.R.Bus, new LauncherCommands(svc));   // this gives the service the bus
        string id = (await svc.IndexAsync()).Items.Single(i => i.Aumid == "Spotify.exe").Id;
        IEnumerable<string> Launches() => k.Fake.Proc.Did.Where(d => d.StartsWith("launch ", StringComparison.Ordinal));

        var r = await k.T.Finish(svc.LaunchAsync(id, true).AsTask());
        Assert.True(r is { Ok: true, DryRun: true }, r.Reason);
        Assert.StartsWith("dry run: would start Spotify.exe ", r.Reason, StringComparison.Ordinal);
        Assert.Empty(Launches());
        Assert.Empty(heard);

        r = await k.T.Finish(svc.LaunchAsync(id).AsTask());
        Assert.Equal(new LaunchResult(true, "", false), r);
        Assert.Equal("launch " + string.Join(' ', SpotifyLauncher.Arguments), Assert.Single(Launches()));
        Assert.Equal(new[] { $"launched {FakeSpotify.NewPid} the launcher" }, heard);
        Assert.Empty(opened);   // Windows was asked for nothing
        Assert.Contains(log.Lines, l => l.StartsWith("mantle: launch a launcher row: started Spotify.exe ", StringComparison.Ordinal));
    }, test: false);

    [Fact]
    public void A_command_that_breaks_answers_in_plain_words_and_the_log_has_the_cause() => T(async k =>
    {
        k.Fake.Proc.ExistsBreaks = "a cause nobody planned for";
        var r = await k.Call("start");
        Assert.Equal((false, "error", SpotifyFeature.Broke), (r.Is("ok"), r.S("state"), r.S("reason")));
        Assert.True(k.R.Logged("start threw: InvalidOperationException: a cause nobody planned for"));
        k.Fake.Proc.ExistsBreaks = null;
        Assert.True((await k.Call("start")).Is("ok"));
    });

    [Theory]
    [InlineData("gameclose", SpotifyFeature.CloseForGames, "closeOn", SpotifyRevive.CloseToggle)]
    [InlineData("revive", SpotifyFeature.Revive, "on", SpotifyRevive.Toggle)]
    public void The_cards_game_switches_are_saved_and_the_card_follows(string verb, string key, string shown, string label) => T(async k =>
    {
        await k.Call("status");
        Assert.True(k.Shown["revive"].Is(shown));   // on until someone turns it off
        var r = await k.Call(verb, new JsonObject { ["on"] = false });
        Assert.True(r.Is("ok"));
        Assert.False(r.Is("on"));
        Assert.True(k.Store.TryGet(key, out var saved) && saved.ValueKind == JsonValueKind.False);
        Assert.False(k.Shown["revive"].Is(shown));
        Assert.False(k.Pushed[^1]["revive"].Is(shown));
        Assert.True(k.R.Logged(label + ": off (from the card)"));

        k.Store.FailWrites = "the disk is full";
        r = await k.Call(verb, new JsonObject { ["on"] = true });
        Assert.False(r.Is("ok"));
        Assert.False(r.Is("on"));                   // it still is what was saved
        Assert.Equal($"“{label}” could not be saved (the disk is full)", r.S("reason"));
    });

    [Fact]
    public void A_game_leaves_a_Spotify_alone_that_Mantle_did_not_start() => T(async k =>
    {
        k.Fake.Proc.Pids.Add(77);
        k.Fake.Plays("VALORANT.exe");
        await k.R.Host.RestAllAsync("VALORANT runs");
        await k.Until(() => k.R.Logged("Spotify was kept open for VALORANT"), "the game was heard");
        Assert.True(k.R.Logged("1 Spotify process, none started by Mantle"));
        Assert.Empty(k.Fake.Proc.Did);
        await k.R.Host.WakeAllAsync("the game closed");
    });

    [Fact]
    public void With_the_switch_off_a_game_changes_nothing() => T(async k =>
    {
        k.Fake.Plays("VALORANT.exe");
        await k.R.Host.RestAllAsync("VALORANT runs");
        await k.Until(() => k.R.Logged($"“{SpotifyRevive.CloseToggle}” is off, so Spotify is left alone"), "the switch was read");
        Assert.Empty(k.Fake.Proc.Did);
    }, before: k => k.Store.Put(SpotifyFeature.CloseForGames, JsonValue.Create(false)));

    [Fact]
    public void A_Spotify_started_from_the_launcher_is_hidden_and_shown_when_it_is_opened_there() => T(async k =>
    {
        k.Fake.Proc.Pids.Add(FakeSpotify.NewPid);
        Assert.True(k.Bus.Launched(FakeSpotify.NewPid, "the launcher"));
        Assert.Contains(k.Pushed, p => p.S("state") == "starting");
        await k.Until(() => k.Shown["window"].S("state") == "hidden", "the started Spotify was hidden");
        Assert.Equal("the launcher", k.Shown["window"].S("source"));
        k.Bus.Opening("the launcher");
        Assert.Empty(k.Fake.Proc.Did);
    });

    [Fact]
    public void A_stopped_feature_no_longer_hears_the_launcher() => T(async k =>
    {
        await k.R.Host.StopAllAsync("Mantle quits");
        Assert.False(k.Bus.Launched(FakeSpotify.NewPid, "the launcher"));
    });

    [Fact]
    public void Its_settings_are_the_three_that_Electron_has()
    {
        Assert.Equal(new[] { "closeForGames", "reviveAfterGames", "trimAboveMB" }, SpotifyFeature.Options.Select(o => o.Key));
        Assert.Equal(new object?[] { true, true, 400d }, SpotifyFeature.Options.Select(o => o.Default));
        var trim = SpotifyFeature.Options[2];
        Assert.Equal(50d, trim.Min);
        Assert.Equal(4000d, trim.Max);
        Assert.Equal("MB", trim.Unit);
        Assert.Equal(50d, trim.Step);
        Assert.Equal(new[] { "Close Spotify while I game", "Restart Spotify after games", "Trim the hidden Spotify above" }, SpotifyFeature.Options.Select(o => o.Label));
        Assert.Equal(new[]
        {
            "Only when no music is playing; it comes back hidden when the game exits",
            "A Spotify that closed while a game ran is started again, hidden, after it",
            "Its memory is handed back to Windows when the whole Spotify tree passes this",
        }, SpotifyFeature.Options.Select(o => o.Help));
    }

    [Fact]
    public void It_is_on_by_default_and_named_as_in_Electron()
    {
        var f = (FeatureAttribute)Attribute.GetCustomAttribute(typeof(SpotifyFeature), typeof(FeatureAttribute))!;
        Assert.Equal(("spotify", "Spotify queue (now-playing card)", true), (f.Name, f.Label, f.DefaultOn));
    }

    [Fact]
    public void Arguments_that_are_missing_or_the_wrong_kind_are_read_as_none() => T(async k =>
    {
        foreach (var args in new[] { null, new JsonObject(), new JsonObject { ["uri"] = 5, ["uid"] = new JsonArray(1) }, new JsonObject { ["uri"] = null } })
            Assert.Equal("That isn’t a song in Up next, so it wasn’t played", (await k.Call("play", args)).S("reason"));
    });

    /// SPOT-011: Electron takes the saved number only when it is one, and at least 50.
    [Theory]
    [InlineData("250", 250)]
    [InlineData("50", 50)]
    [InlineData("49", 400)]
    [InlineData("0", 400)]
    [InlineData("\"many\"", 400)]
    [InlineData("true", 400)]
    public void A_trim_setting_that_is_no_use_falls_back_to_400(string saved, double above) => T(async k =>
    {
        k.Fake.Proc.Pids.Add(FakeSpotify.NewPid);
        k.Bus.Launched(FakeSpotify.NewPid, "the launcher");
        await k.Until(() => k.Shown["window"].S("state") == "hidden", "the started Spotify was hidden");
        Assert.Equal(above, k.Shown["window"]!["watch"]!["aboveMB"]!.GetValue<double>());
    }, before: k => k.Store.Put(SpotifyFeature.TrimAbove, JsonNode.Parse(saved)));

    [Theory]
    [InlineData(null, null)]
    [InlineData("""{"ok":false,"reason":"not read yet","sessions":[]}""", null)]
    [InlineData("""{"ok":true}""", null)]
    [InlineData("""{"ok":true,"sessions":[]}""", false)]
    [InlineData("""{"sessions":[{"aumid":"Spotify.exe","playing":true}]}""", true)]
    [InlineData("""{"ok":true,"sessions":[{"aumid":"Spotify.exe","playing":false,"status":"paused"}]}""", false)]
    [InlineData("""{"ok":true,"sessions":[{"aumid":"x","app":{"name":"Spotify"},"status":"Playing"}]}""", true)]
    [InlineData("""{"ok":true,"sessions":[{"aumid":"Other.App","playing":true}]}""", false)]
    public void Tells_whether_Spotify_plays_and_no_reading_is_not_silence(string? read, bool? plays) =>
        Assert.Equal(plays, SpotifyFeature.MediaPlaying(read == null ? null : JsonNode.Parse(read)!.AsObject()));
}
