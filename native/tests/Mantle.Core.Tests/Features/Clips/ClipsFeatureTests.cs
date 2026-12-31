using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features;
using Mantle.Core.Features.Clips;
using Mantle.Core.Features.Run;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.Clips;

// lane rec-1221: the clips feature through its real commands, on a fake sidecar, a fake Captures folder and fake windows.
// No key is ever pressed: record.keys only reaches FakePlatform.
public sealed class ClipsFeatureTests
{
    const string Dir = @"C:\clips-test\Captures";
    const string App = "{\"hwnd\":\"42\",\"exe\":\"notepad.exe\",\"title\":\"Secret plan\",\"quns\":5}";
    const string Game = "{\"hwnd\":\"43\",\"exe\":\"cs2.exe\",\"title\":\"Counter\",\"quns\":5,\"game\":\"cs2.exe\"}";
    const string Full = "{\"hwnd\":\"44\",\"exe\":\"someapp.exe\",\"title\":\"Full\",\"quns\":3}";

    sealed class FakeFiles : IClipsFiles
    {
        public readonly Dictionary<string, ClipsFile> All = new(StringComparer.OrdinalIgnoreCase);
        public Exception? ListFails, WatchFails, CutFails;
        public Action? Changed, Cutting;
        public Action<string>? Lost;
        public int Watches, Lists, Infos;

        sealed class Off : IDisposable { public required Action Do; public void Dispose() => Do(); }

        public void Put(string name, long size, long mtime, long? birth = null) => All[name] = new ClipsFile(name, size, mtime, birth ?? mtime);
        /// Holds every listing until the test lets it go (a slow folder).
        public ManualResetEventSlim? ListGate;
        public IReadOnlyList<ClipsFile> List(string dir) { Interlocked.Increment(ref Lists); ListGate?.Wait(10_000); return ListFails != null ? throw ListFails : All.Values.ToArray(); }
        public ClipsFile? Stat(string path) => All.GetValueOrDefault(Path.GetFileName(path));
        public ClipsMp4Info Info(string path) { Infos++; return new ClipsMp4Info(65_000, 1920, 1080, null); }
        public ClipsMp4Cut Cut(string src, string dst, long a, long b, CancellationToken stop)
        {
            Cutting?.Invoke();
            if (CutFails != null) throw CutFails;
            Put(Path.GetFileName(dst), 10, 1);
            return new ClipsMp4Cut(a, b, 10, 1);
        }
        public IDisposable? Watch(string dir, Action changed, Action<string> lost)
        {
            if (WatchFails != null) throw WatchFails;
            Watches++; Changed = changed; Lost = lost;
            return new Off { Do = () => { Watches--; Changed = null; } };
        }
    }

    sealed class FakeSurface : IClipsSurface
    {
        public readonly List<string> Did = new();
        public string? PanelFails, GalleryFails;
        public Action Closed = () => { };
        public void Attach(Action galleryClosed) => Closed = galleryClosed;
        public ClipsShown ShowPanel(int height) { Did.Add("show " + height); return PanelFails == null ? new(true, Did.Count == 1) : new(false, false, PanelFails); }
        public void ResizePanel(int height) => Did.Add("size " + height);
        public void HidePanel(string why) => Did.Add("hide");
        public void DropPanel(string why) => Did.Add("drop: " + why);
        public ClipsShown OpenGallery() { Did.Add("gallery"); return GalleryFails == null ? new(true) : new(false, false, GalleryFails); }
        public ClipsWindowReply GalleryWindow(string op) { Did.Add("win " + op); return new(true, op == "max"); }
        public (int X, int Y)? GalleryCentre() => (700, 500);
    }

    sealed class Kit
    {
        public required Rig R;
        public required FakeFiles Files;
        public required FakeSurface Surface;
        public required TestDir Data;
        public readonly List<string> Opened = new();
        public string? OpenFails;
        public ClipsFeature F = null!;
        public ClipsEngine E => F.Engine;
        public long Now => R.Time.GetUtcNow().ToUnixTimeMilliseconds();

        public ValueTask<CommandResult> Do(string cmd, JsonObject? args = null) => R.Bus.CallAsync("clips." + cmd, args);
        public int Count(string verb) => R.Platform.Calls.Count(c => c.Verb == verb);
        public JsonElement Args(string verb) => JsonDocument.Parse(R.Platform.Calls.Last(c => c.Verb == verb).ArgsJson).RootElement;
        public JsonElement[] Sent(string ev) => R.Events.Published.Where(e => e.Name == "clips." + ev).Select(e => (JsonElement)e.Payload!).ToArray();

        /// Ends the pool work that a timer started.
        public async Task Until(Func<bool> done, string what)
        {
            for (int i = 0; i < 1500; i++) { if (done()) return; await Task.Delay(1); }
            Assert.Fail("never happened: " + what);
        }

        /// Listings run on pool threads: waits until none has started for 20 looks in a row, and says how many there were.
        public async Task<int> ListsSettled()
        {
            for (int quiet = 0, n = Files.Lists; ; ) {
                await Task.Delay(1);
                if (Files.Lists != n) { n = Files.Lists; quiet = 0; }
                else if (++quiet == 20) return n;
            }
        }

        public async Task Tick(int ms = 1000)
        {
            int before = Files.Lists;
            R.Time.AdvanceMs(ms);
            for (int i = 0; i < 25; i++) await Task.Delay(1);
            Assert.True(Files.Lists >= before);
        }
    }

    static void T(Func<Kit, Task> body, bool test = true, bool fake = true, bool surface = true, bool folder = true, string? gaming = null,
        Func<ClipsFeature.Host, string, ClipsFeature.Host>? with = null) => HostLoop.Run(async (_, time) => {
        using var data = new TestDir("clips");
        var r = new Rig(time, test).HookTakesAll();
        var k = new Kit { R = r, Files = new FakeFiles(), Surface = new FakeSurface(), Data = data };
        r.Platform.Start();
        r.Platform.Answer("record.target", App);
        r.Platform.Answer("record.keys", "{\"sent\":false,\"dryRun\":true,\"would\":\"Win+Alt+R\"}");
        r.Platform.Answer("gaming.get", gaming ?? "{\"folder\":{\"path\":\"D:\\\\clips-elsewhere\",\"exists\":true},\"mic\":{\"on\":false}}");
        r.Platform.Answer("gaming.set", "{}");
        var h = new ClipsFeature.Host(HostClock.Inline(time), surface ? k.Surface : null, data.Path, folder ? Dir : null, k.Files, fake, u => { k.Opened.Add(u); return k.OpenFails; });
        if (with != null) h = with(h, data.Path);
        r.Host.Load(new[] { FeatureDescriptor.Of(typeof(ClipsFeature).GetCustomAttribute<FeatureAttribute>()!, () => k.F = new ClipsFeature(h), ClipsFeature.Options) });
        await r.Host.Installed;
        await body(k);
        Assert.False(r.Logged("Secret plan"), "a window title was logged");
    });

    static JsonElement P(JsonElement o, string path) => path.Split('.').Aggregate(o, (a, k) => a.GetProperty(k));

    static async Task Record(Kit k, string name = "Notes 2026-11-07 12-00-00.mp4")
    {
        CommandResult c = await k.Do("record");
        Assert.True(c.Ok, c.Error);
        k.Files.Put(name, 100, k.Now);
        k.R.Time.AdvanceMs(1000);
        await k.Until(() => k.E.Recording, "the recording started");
    }

    // ---- what it is ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void Label_default_chord_and_rest_match_electron()
    {
        var a = typeof(ClipsFeature).GetCustomAttribute<FeatureAttribute>()!;
        Assert.Equal(("clips", "Clips and Record (Win+G)", true, false), (a.Name, a.Label, a.DefaultOn, a.Rest));
        Assert.Equal(new[] { "Win+G" }, a.Chords);
        FeatureOption o = Assert.Single(ClipsFeature.Options);
        Assert.Equal(("winG", true), (o.Key, (bool)o.Default!));
        Assert.Equal("Win+G opens Mantle's Record panel (Windows' Game Bar otherwise)", o.Label);
    }

    [Fact]
    public void Installed_and_unused_it_does_nothing() => T(async k => {
        int calls = k.R.Platform.Calls.Count;
        k.R.Time.AdvanceMs(600_000);
        await Task.Delay(5);
        Assert.Equal(calls, k.R.Platform.Calls.Count);
        Assert.Equal(0, k.Files.Lists);
        Assert.False(k.E.Polling || k.E.Watching || k.E.PanelShown);
        Assert.Empty(k.Surface.Did);
    });

    // ---- Win+G ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void WinG_opens_the_panel_over_an_app_and_a_windowed_game() => T(async k => {
        k.R.Platform.Raise("chord", "{\"chord\":\"Win+G\"}");
        await k.Until(() => k.E.PanelShown, "the panel");
        JsonElement s = k.Sent("state")[0];
        Assert.True(P(s, "open").GetBoolean());
        Assert.True(P(s, "plan.can").GetBoolean());
        await k.Do("close");
        k.R.Platform.Answer("record.target", Game);
        CommandResult r = await k.Do("panel");
        Assert.Equal("panel", P(r.Result, "to").GetString());
        Assert.False(P(k.Sent("state").Last(x => x.TryGetProperty("open", out _)), "plan.can").GetBoolean());
        Assert.Equal(0, k.Count("record.keys"));
    });

    [Fact]
    public void With_the_panel_itself_in_front_the_app_to_record_stays_and_Record_refuses_until_the_app_is_back() => T(async k => {
        const string Itself = "{\"hwnd\":\"77\",\"exe\":\"mantle.exe\",\"title\":\"Mantle Record\",\"mantle\":true,\"quns\":5}";
        await k.Do("panel");
        string app = P((await k.Do("state")).Result, "app").GetString()!;
        Assert.NotEqual("", app);
        k.R.Platform.Answer("record.target", Itself);          // a click on the card gave it the keyboard
        void Same(JsonElement s) { Assert.Equal(app, P(s, "app").GetString()); Assert.True(P(s, "plan.can").GetBoolean()); }
        Same((await k.Do("state")).Result);                    // what M asks after it
        await k.Do("panel");                                   // Win+G once more
        Same((await k.Do("state")).Result);
        CommandResult r = await k.Do("record");                // the front did not go back
        Assert.False(r.Ok);
        Assert.StartsWith("Mantle's own window is in front", r.Error);
        Assert.Equal(0, k.Count("record.keys"));
        Same((await k.Do("state")).Result);
        k.R.Platform.Answer("record.target", App);
        Assert.True((await k.Do("record")).Ok);
        Assert.Equal(1, k.Count("record.keys"));
    });

    [Fact]
    public void A_second_press_keeps_the_panel_and_numbers_the_open() => T(async k => {
        int a = P((await k.Do("panel")).Result, "seq").GetInt32(), b = P((await k.Do("panel")).Result, "seq").GetInt32();
        Assert.Equal(a + 1, b);
        Assert.True(k.E.PanelShown);
        Assert.True(P((await k.Do("painted", new JsonObject { ["seq"] = a })).Result, "stale").GetBoolean());
        Assert.True((await k.Do("painted", new JsonObject { ["seq"] = b, ["how"] = "raf" })).Result.TryGetProperty("ms", out _));
    });

    [Fact]
    public void Exclusive_full_screen_gets_the_Game_Bar_and_keeps_WinG_until_it_ends() => T(async k => {
        k.R.Platform.Answer("record.target", Full);
        CommandResult r = await k.Do("panel");
        Assert.Equal("gamebar", P(r.Result, "to").GetString());
        Assert.Equal(new[] { "ms-gamebar://launch/activate" }, k.Opened);
        Assert.Equal("an exclusive full-screen app is in front", k.E.AwayWhy);
        Assert.DoesNotContain("Win+G", k.R.Host.Wanted().Chords);
        Assert.True(k.R.Logged("Win+G: an exclusive full-screen game is in front, where no window can show over it, so Win+G opened Windows' Game Bar"));
        Assert.False(k.E.PanelShown);
        k.R.Platform.Raise("windows");
        await Task.Delay(5);
        Assert.Equal(ClipsEngine.Exclusive, k.E.AwayWhy);
        k.R.Platform.Answer("record.target", App);
        k.R.Platform.Raise("windows");
        await k.Until(() => k.E.AwayWhy == null, "Win+G back at a window change");
        Assert.True(k.R.Logged("Win+G: Mantle's again (the exclusive full-screen app is gone; seen by a window change after 0 s)"));
        Assert.Contains("Win+G", k.R.Host.Wanted().Chords);
    }, test: false);

    [Fact]
    public void The_backstop_takes_WinG_back_and_then_stops_looking() => T(async k => {
        k.R.Platform.Answer("record.target", Full);
        await k.Do("panel");
        k.R.Platform.Answer("record.target", App);
        k.R.Time.AdvanceMs(ClipsEngine.AwayPollMs);
        await k.Until(() => k.E.AwayWhy == null, "Win+G back by the backstop");
        Assert.True(k.R.Logged("Win+G: would open ms-gamebar://launch/activate (test: not opened)"));
        Assert.True(k.R.Logged("seen by the backstop after 5 s"));
        int n = k.Count("record.target");
        k.R.Time.AdvanceMs(60_000);
        await Task.Delay(5);
        Assert.Equal(n, k.Count("record.target"));
        Assert.Empty(k.Opened);                      // a test Mantle only says what it would open
    });

    [Fact]
    public void The_end_of_rest_takes_WinG_back() => T(async k => {
        k.R.Platform.Answer("record.target", Full);
        await k.Do("panel");
        k.E.OnRest(true, "a game");
        Assert.Equal(ClipsEngine.Exclusive, k.E.AwayWhy);
        int n = k.Count("record.target");
        k.R.Time.AdvanceMs(60_000);
        await Task.Delay(5);
        Assert.Equal(n, k.Count("record.target"));   // no backstop while resting
        k.E.OnRest(false, null);
        Assert.Null(k.E.AwayWhy);
    });

    [Fact]
    public void A_Game_Bar_that_does_not_open_says_why() => T(async k => {
        k.OpenFails = "Windows refused it (error 2)";
        k.R.Platform.Answer("record.target", Full);
        CommandResult r = await k.Do("panel");
        Assert.Equal("Windows did not open the Game Bar (Windows refused it (error 2))", r.Error);
        Assert.True(k.R.Logged(r.Error!));
    }, test: false);

    [Fact]
    public void The_setting_hands_WinG_back_and_takes_it_again() => T(async k => {
        k.E.SetWinG(false);
        Assert.Equal("the Win+G setting is off", k.E.AwayWhy);
        Assert.DoesNotContain("Win+G", k.R.Host.Wanted().Chords);
        Assert.Equal("gamebar", P((await k.Do("panel")).Result, "to").GetString());
        k.E.SetWinG(true);
        Assert.Null(k.E.AwayWhy);
        Assert.Contains("Win+G", k.R.Host.Wanted().Chords);
    });

    /// CLIPS-002: turning the setting off and on while an exclusive full-screen app has Win+G does not take it from that app.
    [Fact]
    public void The_setting_does_not_take_WinG_from_an_exclusive_full_screen_app() => T(async k => {
        k.R.Platform.Answer("record.target", Full);
        await k.Do("panel");
        Assert.Equal(ClipsEngine.Exclusive, k.E.AwayWhy);
        k.E.SetWinG(false);
        Assert.Equal(ClipsEngine.OffSetting, k.E.AwayWhy);
        k.E.SetWinG(true);
        Assert.Equal(ClipsEngine.Exclusive, k.E.AwayWhy);
        Assert.DoesNotContain("Win+G", k.R.Host.Wanted().Chords);
        k.R.Platform.Answer("record.target", App);
        k.R.Platform.Raise("windows");
        await k.Until(() => k.E.AwayWhy == null, "Win+G back once that app is gone");
        Assert.Contains("Win+G", k.R.Host.Wanted().Chords);
    });

    /// CLIPS-010: the log says what Mantle rested for when the panel opened, and a panel already up stays through the start of a rest.
    [Fact]
    public void A_panel_opened_in_a_rest_says_so_in_the_log_and_one_already_up_stays() => T(async k => {
        await k.Do("panel");
        k.E.OnRest(true, "game.exe runs");
        Assert.True(k.E.PanelShown);
        Assert.DoesNotContain("hide", k.Surface.Did);
        Assert.False(P(k.Sent("state").Last(), "plan.can").GetBoolean());
        await k.Do("close");
        Assert.False(k.R.Logged("(game.exe runs)"));
        await k.Do("panel");
        Assert.True(k.E.PanelShown);
        Assert.True(k.R.Logged("(game.exe runs)"));
    });

    [Fact]
    public void Without_windows_to_draw_WinG_stays_Windows_own() => T(async k => {
        Assert.Equal(ClipsEngine.NoSurface, k.E.AwayWhy);
        Assert.Equal("gamebar", P((await k.Do("panel")).Result, "to").GetString());
        Assert.False((await k.Do("open")).Ok);
    }, surface: false);

    [Fact]
    public void A_panel_that_cannot_open_falls_back_to_the_Game_Bar() => T(async k => {
        k.Surface.PanelFails = "no window";
        CommandResult r = await k.Do("panel");
        Assert.Equal("gamebar", P(r.Result, "to").GetString());
        Assert.Contains("no window", P(r.Result, "why").GetString());
        Assert.False(k.E.PanelShown);
    });

    [Fact]
    public void A_hidden_panel_is_dropped_after_90_s_and_not_while_shown() => T(async k => {
        await k.Do("panel");
        k.R.Time.AdvanceMs(200_000);
        Assert.DoesNotContain(k.Surface.Did, d => d.StartsWith("drop"));
        await k.Do("close", new JsonObject { ["why"] = "Esc" });
        Assert.Equal("Esc", P(k.Sent("hide").Single(), "why").GetString());
        k.R.Time.AdvanceMs(89_000);
        Assert.DoesNotContain(k.Surface.Did, d => d.StartsWith("drop"));
        k.R.Time.AdvanceMs(1_000);
        Assert.Contains("drop: unused for 90 s", k.Surface.Did);
    });

    /// CLIPS-015: the press after the window was let go opens the panel again.
    [Fact]
    public void A_dropped_panel_opens_again_on_the_next_WinG() => T(async k => {
        await k.Do("panel");
        await k.Do("close");
        k.R.Time.AdvanceMs(90_000);
        Assert.Contains("drop: unused for 90 s", k.Surface.Did);
        await k.Do("panel");
        Assert.True(k.E.PanelShown);
        Assert.StartsWith("show", k.Surface.Did.Last());
        Assert.Equal(2, k.Surface.Did.Count(d => d.StartsWith("show")));
        k.R.Time.AdvanceMs(200_000);
        Assert.Single(k.Surface.Did, d => d.StartsWith("drop"));
    });

    /// CLIPS-067: with no word from Windows about the folder it is Videos\Captures, and one that is not there yet is an empty list.
    [Fact]
    public void A_folder_Windows_does_not_name_is_Videos_Captures() => T(async k => {
        Assert.Equal(0, P((await k.Do("list")).Result, "items").GetArrayLength());
        Assert.Equal(1, k.Count("gaming.get"));
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Captures"), k.E.Folder);
    }, test: false, folder: false, gaming: "{}");

    [Fact]
    public void A_folder_that_is_not_there_yet_is_empty_and_not_watched()
    {
        using var dir = new TestDir("clips-none");
        string none = Path.Combine(dir.Path, "Captures");
        var files = new DiskClipsFiles();
        Assert.Empty(files.List(none));
        Assert.Null(files.Watch(none, () => { }, _ => { }));
        Assert.False(Directory.Exists(none), "looking made the folder");
    }

    [Fact]
    public void The_panel_takes_the_cards_height_within_bounds() => T(async k => {
        await k.Do("panel");
        Assert.True((await k.Do("size", new JsonObject { ["h"] = 300.4 })).Ok);
        Assert.Contains("size " + (300 + 2 * ClipsCore.Margin), k.Surface.Did);
        foreach (int bad in new[] { 40, 900 }) Assert.False((await k.Do("size", new JsonObject { ["h"] = bad })).Ok);
        Assert.False((await k.Do("size")).Ok);
    });

    // ---- record -------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Record_starts_shows_stops_and_the_clip_is_listed() => T(async k => {
        await k.Do("panel");
        await Record(k);
        Assert.Equal("42", P(k.Args("record.keys"), "hwnd").GetString());
        Assert.Equal("mantle", P(k.Sent("state").Last(), "rec.by").GetString());
        Assert.True(P((await k.Do("list")).Result, "items").EnumerateArray().Single().GetProperty("growing").GetBoolean());
        Assert.Equal(0, k.Files.Infos);                                   // a clip still being written has no index
        CommandResult stop = await k.Do("record");
        Assert.True(P(stop.Result, "stopping").GetBoolean());
        Assert.Equal(2, k.Count("record.keys"));
        k.R.Time.AdvanceMs(ClipsEngine.EndQuietMs + 1000);
        await k.Until(() => !k.E.Recording, "the recording ended");
        await k.Until(() => !k.E.Polling, "the poll stopped");
        Assert.True(k.R.Logged("record: the recording ended (0:00)"));
        JsonElement item = P((await k.Do("list")).Result, "items").EnumerateArray().Single();
        Assert.False(P(item, "growing").GetBoolean());
        Assert.Equal(65_000, P(item, "durationMs").GetInt64());
        // the panel stood all along: its last clip is the new one, without another Win+G
        string name = P(item, "name").GetString()!;
        await k.Until(() => k.Sent("state").Any(s => s.TryGetProperty("last", out JsonElement l) && l.ValueKind == JsonValueKind.Object
            && l.GetProperty("name").GetString() == name && !P(s, "rec.on").GetBoolean()), "the panel was told its new last clip");
    });

    [Fact]
    public void Record_twice_presses_once() => T(async k => {
        await k.Do("record");
        CommandResult again = await k.Do("record");
        Assert.Equal("waiting for Windows to start", P(again.Result, "why").GetString());
        Assert.Equal(1, k.Count("record.keys"));
    });

    [Fact]
    public void An_update_waits_from_the_press_on_until_the_recording_ends_or_never_began() => T(async k => {
        Assert.False(ClipsFeature.Recording);
        await k.Do("record");
        Assert.True(ClipsFeature.Recording);                       // Windows has not made the file yet
        k.E.Switch(false);
        Assert.Null(ClipsFeature.Recording);                       // nothing looks at it any more: not known, and never a yes for ever
        k.E.Switch(true);
        Assert.True(ClipsFeature.Recording);
        for (int i = 0; i < 16; i++) await k.Tick();
        await k.Until(() => !k.E.Polling, "the wait ended");
        Assert.False(ClipsFeature.Recording);
    });

    [Fact]
    public void An_update_waits_for_a_trim() => T(async k => {
        k.Files.Put("a.mp4", 5, 1000);
        bool? during = null;
        k.Files.Cutting = () => during = k.E.Busy;
        Assert.True((await k.Do("trim", Part("a.mp4"))).Ok);
        Assert.True(during);
        Assert.False(ClipsFeature.Recording);
    });

    [Fact]
    public void No_file_in_15_s_is_said_on_the_panel_and_clears_on_the_next_open() => T(async k => {
        await k.Do("panel");
        await k.Do("record");
        for (int i = 0; i < 16; i++) await k.Tick();
        await k.Until(() => !k.E.Polling, "the wait ended");
        Assert.Equal("Windows did not start a recording within 15 s (Game Bar may be off in Settings > Gaming, or this app cannot be recorded)", P(k.Sent("state").Last(), "rec.why").GetString());
        await k.Do("panel");
        Assert.Equal(JsonValueKind.Null, P(k.Sent("state").Last(), "rec.why").ValueKind);
    });

    [Fact]
    public void An_old_video_is_not_taken_for_the_new_recording() => T(async k => {
        k.Files.Put("Old 2026-11-07 11-59-00.mp4", 5, k.Now - 1600, k.Now - 1600);
        await k.Do("record");
        await k.Tick();
        Assert.False(k.E.Recording);
        k.Files.Put("New 2026-11-07 12-00-00.mp4", 5, k.Now);
        k.R.Time.AdvanceMs(1000);
        await k.Until(() => k.E.Recording, "the new one is found");
        Assert.True(k.R.Logged("record: Windows is recording (started)"));
    });

    [Theory]
    [InlineData(Game)]
    [InlineData(Full)]
    [InlineData("{\"hwnd\":\"1\",\"exe\":\"valorant-win64-shipping.exe\",\"quns\":5}")]
    [InlineData("{\"hwnd\":\"1\",\"exe\":\"explorer.exe\",\"desktop\":true,\"quns\":5}")]
    [InlineData("{\"hwnd\":\"1\",\"exe\":\"mantle.exe\",\"mantle\":true,\"quns\":5}")]
    public void Never_a_key_for_a_game_the_desktop_or_Mantle(string target) => T(async k => {
        k.R.Platform.Answer("record.target", target);
        CommandResult r = await k.Do("record");
        Assert.False(r.Ok);
        Assert.False(string.IsNullOrWhiteSpace(r.Error));
        Assert.Equal(0, k.Count("record.keys"));
        Assert.False(k.E.Polling);
    });

    [Fact]
    public void Never_a_key_while_Mantle_rests_for_a_game() => T(async k => {
        k.E.OnRest(true, "a game");
        Assert.False((await k.Do("record")).Ok);
        Assert.Equal(0, k.Count("record.keys"));
    });

    [Fact]
    public void Never_a_key_when_the_window_in_front_cannot_be_read() => T(async k => {
        k.R.Platform.Handle("record.target", _ => PlatformReply.Fail(PlatformOutcome.Failed, "no"));
        Assert.Contains("could not read which window", (await k.Do("record")).Error);
        Assert.Equal(0, k.Count("record.keys"));
    });

    [Fact]
    public void The_helpers_own_refusal_is_the_reply() => T(async k => {
        k.R.Platform.Handle("record.keys", _ => PlatformReply.Fail(PlatformOutcome.Failed, "a game is in front (x.exe): Mantle never sends keys to a game; press Win+Alt+R yourself"));
        CommandResult r = await k.Do("record");
        Assert.StartsWith("a game is in front", r.Error);
        Assert.False(k.E.Polling);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_test_Mantle_always_asks_for_a_dry_run(bool fake) => T(async k => {
        CommandResult r = await k.Do("record");
        Assert.True(r.Ok);
        Assert.True(P(k.Args("record.keys"), "dryRun").GetBoolean());
        Assert.Equal(fake, k.E.Polling);
        if (!fake) Assert.Equal("Win+Alt+R", P(r.Result, "would").GetString());
    }, fake: fake);

    [Fact]
    public void A_recording_started_in_Windows_is_found_on_open() => T(async k => {
        k.Files.Put("Other 2026-11-07 11-59-58.mp4", 100, k.Now - 500, k.Now - 2000);
        await k.Do("panel");
        await k.Until(() => k.R.Time.PendingTimers > 0, "the second look is due");
        // a file that is being written grows between any two looks, whenever they come
        long size = 100, born = k.Now - 2000;
        await k.Until(() => { if (!k.E.Recording) { k.Files.Put("Other 2026-11-07 11-59-58.mp4", ++size, k.Now, born); k.R.Time.AdvanceMs(100); } return k.E.Recording; }, "the recording was found");
        Assert.Equal("windows", P(k.Sent("state").Last(s => P(s, "rec.on").GetBoolean()), "rec.by").GetString());
    });

    [Fact]
    public void A_folder_that_stops_reading_is_said_while_recording() => T(async k => {
        await k.Do("panel");
        await k.Do("record");
        k.Files.ListFails = new UnauthorizedAccessException("C:\\secret\\path");
        await k.Tick();
        await k.Until(() => P(k.Sent("state").Last(), "rec.why").ValueKind == JsonValueKind.String, "the reason");
        Assert.Equal("could not read the Captures folder (Windows denied access)", P(k.Sent("state").Last(), "rec.why").GetString());
    });

    [Fact]
    public void Resting_stops_the_look_and_the_end_of_rest_finds_the_ended_recording() => T(async k => {
        await Record(k);
        await k.Until(() => k.R.Time.PendingTimers > 0, "the next look");
        k.E.OnRest(true, "a game");
        int n = k.Files.Lists;
        k.R.Time.AdvanceMs(60_000);
        await Task.Delay(10);
        Assert.False(k.E.Polling);
        Assert.Equal(n, k.Files.Lists);
        k.E.OnRest(false, null);
        k.R.Time.AdvanceMs(1000);
        await k.Until(() => !k.E.Recording, "the end was noticed");
    });

    [Fact]
    public void The_microphone_is_Windows_own_setting() => T(async k => {
        await k.Until(() => k.Count("gaming.get") > 0, "read once");
        Assert.False(P((await k.Do("state")).Result, "mic").GetBoolean());
        CommandResult r = await k.Do("mic", new JsonObject { ["on"] = true });
        Assert.True(P(r.Result, "mic").GetBoolean());
        Assert.Equal(("mic", true, false), (P(k.Args("gaming.set"), "key").GetString(), P(k.Args("gaming.set"), "value").GetBoolean(), P(k.Args("gaming.set"), "dryRun").GetBoolean()));
        k.R.Platform.Handle("gaming.set", _ => PlatformReply.Fail(PlatformOutcome.Failed, "Windows refused the setting"));
        CommandResult bad = await k.Do("mic", new JsonObject { ["on"] = false });
        Assert.Equal("Windows refused the setting", bad.Error);
        Assert.True(P(bad.Result, "mic").GetBoolean());                   // the switch goes back to what is true
        Assert.False((await k.Do("mic")).Ok);
    }, test: false);

    // ---- the gallery ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_folder_is_the_one_Windows_uses() => T(async k => {
        await k.Until(() => k.E.Folder.EndsWith("clips-elsewhere", StringComparison.Ordinal), "Windows' folder");
        Assert.Equal(k.E.Folder, P((await k.Do("list")).Result, "folder").GetString());
    }, test: false, folder: false);

    [Fact]
    public void The_list_has_items_days_and_counts() => T(async k => {
        k.Files.Put("Notes 2026-11-07 11-00-00.mp4", 5_000_000, k.Now - 3_600_000);
        k.Files.Put("Notes 11_6_2026 9_05_00 AM.png", 2000, k.Now - 90_000_000);
        k.Files.Put("readme.txt", 1, k.Now);
        JsonElement r = (await k.Do("list")).Result;
        Assert.Equal((2, 1, 1), (P(r, "counts.all").GetInt32(), P(r, "counts.video").GetInt32(), P(r, "counts.image").GetInt32()));
        Assert.Equal(new[] { "Today", "Yesterday" }, P(r, "groups").EnumerateArray().Select(g => P(g, "label").GetString()));
        JsonElement v = P(r, "items")[0];
        Assert.Equal(("Notes", "video", 65_000L, 1920), (P(v, "title").GetString(), P(v, "kind").GetString(), P(v, "durationMs").GetInt64(), P(v, "width").GetInt32()));
        Assert.StartsWith("file:///", P(v, "url").GetString());
        JsonElement only = (await k.Do("list", new JsonObject { ["filter"] = "image" })).Result;
        Assert.Single(P(only, "items").EnumerateArray());
        Assert.Equal(2, P(only, "counts.all").GetInt32());
    });

    [Fact]
    public void Lengths_are_read_once_and_forgotten_with_the_clip() => T(async k => {
        k.Files.Put("Notes 2026-11-07 11-00-00.mp4", 5, 1000);
        await k.Do("list");
        await k.Do("list");
        Assert.Equal(1, k.Files.Infos);
        string meta = Path.Combine(k.Data.Path, "clips-thumbs", "meta.json");
        Assert.Single(ClipsMetaFile.Read(meta));
        k.Files.All.Clear();
        await k.Do("list");
        Assert.Empty(ClipsMetaFile.Read(meta));
    });

    [Fact]
    public void A_folder_that_cannot_be_read_says_why() => T(async k => {
        k.Files.ListFails = new UnauthorizedAccessException("C:\\secret\\path");
        CommandResult r = await k.Do("list");
        Assert.Equal("could not read the Captures folder (Windows denied access)", r.Error);
        Assert.Equal(r.Error, P(r.Result, "why").GetString());
    });

    [Fact]
    public void The_folder_is_watched_only_while_the_gallery_is_open_and_not_resting() => T(async k => {
        await k.Do("list");
        Assert.Equal(0, k.Files.Watches);
        CommandResult open = await k.Do("open", new JsonObject { ["name"] = "a.mp4" });
        Assert.True(P(open.Result, "made").GetBoolean());
        Assert.Equal("a.mp4", P(k.Sent("focus").Single(), "name").GetString());
        Assert.False(P((await k.Do("open")).Result, "made").GetBoolean());
        Assert.Equal(1, k.Files.Watches);
        k.Files.Changed!(); k.R.Time.AdvanceMs(300); k.Files.Changed!(); k.R.Time.AdvanceMs(300);
        Assert.Empty(k.Sent("changed"));
        k.R.Time.AdvanceMs(100);
        Assert.Single(k.Sent("changed"));
        k.E.OnRest(true, "a game");
        Assert.Equal(0, k.Files.Watches);
        k.E.OnRest(false, null);
        Assert.Equal((1, 2), (k.Files.Watches, k.Sent("changed").Length));
        k.Surface.Closed();
        Assert.Equal(0, k.Files.Watches);
        Assert.True(k.R.Logged("clips: the gallery closed (its window and page are gone)"));
    });

    [Fact]
    public void A_folder_that_is_never_quiet_still_reaches_the_page_every_few_seconds() => T(async k => {
        await k.Do("open");
        int had = k.Sent("changed").Length;
        for (int i = 0; i < 100; i++) { k.Files.Changed!(); k.R.Time.AdvanceMs(100); }      // a recording being written for 10 s
        Assert.InRange(k.Sent("changed").Length - had, 3, 4);
        k.R.Time.AdvanceMs(1000);
        int then = k.Sent("changed").Length;
        k.R.Time.AdvanceMs(10_000);
        Assert.Equal(then, k.Sent("changed").Length);      // quiet: nothing more
    });

    [Fact]
    public void A_lost_watch_is_said_and_tried_again_at_the_next_list() => T(async k => {
        await k.Do("open");
        k.Files.WatchFails = new IOException("x");
        k.Files.Lost!("the folder is no longer there");
        Assert.Single(k.Sent("changed"));
        Assert.False(string.IsNullOrEmpty(P((await k.Do("list")).Result, "watchWhy").GetString()));
        k.Files.WatchFails = null;
        JsonElement r = (await k.Do("list")).Result;
        Assert.True(P(r, "watching").GetBoolean());
        Assert.Equal(JsonValueKind.Null, P(r, "watchWhy").ValueKind);
    });

    [Fact]
    public void Open_from_the_panel_hides_it_and_a_failed_window_says_why() => T(async k => {
        await k.Do("panel");
        await k.Do("open", new JsonObject { ["from"] = "panel" });
        Assert.False(k.E.PanelShown);
        k.Surface.GalleryFails = "out of memory";
        Assert.Equal("the Clips window could not open (out of memory)", (await k.Do("open")).Error);
    });

    /// CLIPS-061: the launcher's Clips row and the open:clips command come through here.
    [Fact]
    public void The_launcher_opens_the_gallery_or_hears_why_not() => T(async k => {
        var open = LaunchSeams.Real.OpenWindow;
        Assert.Equal(WindowState.Opened, open("clips", "the launcher").State);
        Assert.Equal(1, k.Surface.Did.Count(d => d == "gallery"));
        k.Surface.GalleryFails = "out of memory";
        var no = open("clips", "the launcher");
        Assert.Equal(WindowState.Failed, no.State);
        Assert.Contains("the Clips window could not open (out of memory)", no.ToString());
        k.R.Host.SetEnabled("clips", false, "the test");
        await k.Until(() => { k.R.Time.AdvanceMs(50); return open("clips", "the launcher").State == WindowState.Off; }, "the row says Clips is off");
    });

    /// CLIPS-010: a rest leaves Clips alive (its row says Rest = false), with the panel opening and Record a hint.
    [Fact]
    public void Clips_does_not_rest_and_the_panel_opens_during_one() => T(async k => {
        Assert.False(typeof(ClipsFeature).GetCustomAttribute<FeatureAttribute>()!.Rest);
        k.E.OnRest(true, "game.exe runs");
        Assert.True((await k.Do("panel")).Ok);
        Assert.Equal(0, k.Files.Watches);
    });

    [Fact]
    public void Window_buttons() => T(async k => {
        Assert.Equal("the Clips window is not open", (await k.Do("win", new JsonObject { ["op"] = "max" })).Error);
        await k.Do("open");
        Assert.True(P((await k.Do("win", new JsonObject { ["op"] = "max" })).Result, "maximized").GetBoolean());
        Assert.Equal("unknown window op \"spin\"", (await k.Do("win", new JsonObject { ["op"] = "spin" })).Error);
    }, test: false);

    [Fact]
    public void Thumbnails_are_made_once_and_failures_have_reasons() => T(async k => {
        k.Files.Put("a.mp4", 5, 1000);
        k.Files.Put("b.mp4", 5, 1000);
        k.R.Platform.Handle("files.thumbs", a => PlatformReply.Success(JsonDocument.Parse(a.GetRawText().Contains("a.mp4")
            ? "{\"results\":[{\"png\":\"AQID\",\"w\":1,\"h\":1}]}" : "{\"results\":[{\"why\":\"no picture in it\"}]}").RootElement));
        var ask = () => new JsonObject { ["names"] = new JsonArray((JsonNode?)"a.mp4", (JsonNode?)"b.mp4", (JsonNode?)"gone.mp4", (JsonNode?)"..\\x.mp4") };
        JsonElement r = (await k.Do("thumbs", ask())).Result;
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(P(r, "thumbs").GetProperty("a.mp4").GetString()!));
        Assert.Equal("no picture in it", P(r, "whys").GetProperty("b.mp4").GetString());
        Assert.Equal("the file is no longer there", P(r, "whys").GetProperty("gone.mp4").GetString());
        Assert.Equal("that is not a file in the Captures folder", P(r, "whys").GetProperty("..\\x.mp4").GetString());
        int n = k.Count("files.thumbs");
        await k.Do("thumbs", new JsonObject { ["names"] = new JsonArray((JsonNode?)"a.mp4") });
        Assert.Equal(n, k.Count("files.thumbs"));
    });

    static JsonObject Part(string name, double a = 1000, double b = 3000) => new() { ["name"] = name, ["startMs"] = a, ["endMs"] = b };

    [Fact]
    public void Trim_writes_a_copy() => T(async k => {
        k.Files.Put("a.mp4", 5, 1000);
        CommandResult r = await k.Do("trim", Part("a.mp4"));
        Assert.True(r.Ok, r.Error);
        Assert.True(P(r.Result, "lossless").GetBoolean());
        string made = P(r.Result, "name").GetString()!;
        Assert.NotEqual("a.mp4", made);
        Assert.True(k.Files.All.ContainsKey(made));
        Assert.Equal(5, k.Files.All["a.mp4"].Size);
        Assert.False((await k.Do("trim", Part("a.mp4", 3000, 3000))).Ok);
        Assert.Equal("that is not a file in the Captures folder", (await k.Do("trim", Part("..\\a.mp4"))).Error);
    });

    [Fact]
    public void Trim_of_a_real_file_is_lossless() => HostLoop.Run(async (_, time) => {
        using var d = new TestDir("clips-real");
        Directory.CreateDirectory(d.File("cap"));
        ClipsMovie.Write(d.File(@"cap\Clip.mp4"), new ClipsMovie.Opts());
        Directory.CreateDirectory(d.File(@"cap\Folder.mp4"));                    // a folder is no clip, whatever it is called
        var r = new Rig(time).HookTakesAll();
        r.Platform.Start();
        var h = new ClipsFeature.Host(HostClock.Inline(time), new FakeSurface(), d.File("data"), d.File("cap"));
        r.Host.Load(new[] { FeatureDescriptor.Of(typeof(ClipsFeature).GetCustomAttribute<FeatureAttribute>()!, () => new ClipsFeature(h), ClipsFeature.Options) });
        await r.Host.Installed;
        JsonElement item = P((await r.Bus.CallAsync("clips.list")).Result, "items")[0];
        Assert.Equal((8000L, 1280, 720), (P(item, "durationMs").GetInt64(), P(item, "width").GetInt32(), P(item, "height").GetInt32()));
        CommandResult t = await r.Bus.CallAsync("clips.trim", Part("Clip.mp4", 2000, 5000));
        Assert.True(t.Ok, t.Error);
        Assert.True(P(t.Result, "lossless").GetBoolean());
        Assert.Equal(2, P((await r.Bus.CallAsync("clips.list")).Result, "counts.video").GetInt32());

        // a trim that died half way does not block the same trim, and what it left is not written over
        string left = d.File(@"cap\Clip (0m01s-0m04s).mp4.part");
        File.WriteAllText(left, "half");
        t = await r.Bus.CallAsync("clips.trim", Part("Clip.mp4", 1000, 4000));
        Assert.True(t.Ok, t.Error);
        Assert.Equal("Clip (0m01s-0m04s) 2.mp4", P(t.Result, "name").GetString());
        Assert.True(File.Exists(d.File(@"cap\Clip (0m01s-0m04s) 2.mp4")));
        Assert.Equal("half", File.ReadAllText(left));
    });

    [Fact]
    public void A_clip_that_cannot_be_cut_is_re_encoded_with_progress() => T(async k => {
        k.Files.Put("a.mp4", 5, 1000);
        k.Files.CutFails = new ClipsMp4Exception("this file is fragmented");
        k.R.Platform.Handle("clips.reencode", a => {
            string job = a.GetProperty("job").GetString()!;
            k.R.Platform.Raise("clips.encoding", "{\"job\":\"someone else\",\"pct\":99}");
            k.R.Platform.Raise("clips.encoding", $"{{\"job\":\"{job}\",\"pct\":40}}");
            k.R.Platform.Raise("clips.encoded", $"{{\"job\":\"{job}\",\"ok\":true}}");       // before the reply: still heard
            return PlatformReply.Success(default);
        });
        CommandResult r = await k.Do("trim", Part("a.mp4"));
        Assert.True(r.Ok, r.Error);
        Assert.True(P(r.Result, "reencoded").GetBoolean());
        Assert.Equal("this file is fragmented", P(r.Result, "why").GetString());
        Assert.Equal(new[] { 0.0, 40.0 }, k.Sent("encoding").Select(e => P(e, "pct").GetDouble()));
    });

    [Fact]
    public void A_re_encode_always_ends_with_a_reason() => T(async k => {
        k.Files.Put("a.mp4", 5, 1000);
        k.Files.CutFails = new ClipsMp4Exception("this file is fragmented");
        k.R.Platform.Answer("clips.reencode", "{}");
        Task<CommandResult> t = k.Do("trim", Part("a.mp4")).AsTask();
        await k.Until(() => k.Count("clips.reencode") == 1, "asked");
        await Task.Delay(5);
        k.R.Time.AdvanceMs(ClipsEngine.EncodeWaitMs);
        Assert.Equal("this file is fragmented, and Windows could not re-encode it either (the encoder said nothing for 30 min); nothing was changed", (await t).Error);
        t = k.Do("trim", Part("a.mp4")).AsTask();
        await k.Until(() => k.Count("clips.reencode") == 2, "asked again");
        await Task.Delay(5);
        k.R.Platform.SetStatus(PlatformState.Down, "gone");
        Assert.Contains("Mantle's helper stopped", (await t).Error);
    });

    [Fact]
    public void A_damaged_clip_is_not_re_encoded() => T(async k => {
        k.Files.Put("a.mp4", 5, 1000);
        k.Files.CutFails = new ClipsMp4Exception(ClipsMp4.Damaged);
        Assert.Equal(ClipsMp4.Damaged + "; nothing was changed", (await k.Do("trim", Part("a.mp4"))).Error);
        Assert.Equal(0, k.Count("clips.reencode"));
    });

    [Fact]
    public void Copy_and_share_hand_Windows_the_file() => T(async k => {
        k.R.Platform.Answer("files.clip.set", "{}");
        k.R.Platform.Answer("clips.share", "{}");
        Assert.True((await k.Do("copy", new JsonObject { ["name"] = "a.mp4" })).Ok);
        Assert.Equal(Path.Combine(Dir, "a.mp4"), P(k.Args("files.clip.set"), "paths")[0].GetString());
        Assert.True((await k.Do("share", new JsonObject { ["name"] = "a.mp4" })).Ok);
        Assert.Equal((700, 500), (P(k.Args("clips.share"), "x").GetInt32(), P(k.Args("clips.share"), "y").GetInt32()));
        k.R.Platform.Handle("files.clip.set", _ => PlatformReply.Fail(PlatformOutcome.Failed, "the clipboard is busy"));
        Assert.Equal("the clipboard is busy", (await k.Do("copy", new JsonObject { ["name"] = "a.mp4" })).Error);
        Assert.False((await k.Do("copy", new JsonObject { ["name"] = @"C:\x\a.mp4" })).Ok);
    });

    /// The sidecar's file operations: reply at once, then the event that ends the job.
    static void Ops(Kit k, string verb, Func<string> body) => k.R.Platform.Handle(verb, a => {
        k.R.Platform.Raise("files.opdone", $"{{\"job\":\"{a.GetProperty("job").GetString()}\",{body()}}}");
        return PlatformReply.Success(default);
    });

    [Fact]
    public void Delete_goes_to_the_Recycle_Bin_and_Undo_brings_it_back() => T(async k => {
        Ops(k, "files.op", () => "\"ok\":true,\"results\":[{\"ok\":true,\"key\":\"bin-1\"}]");
        bool back = false;
        Ops(k, "files.recycle.restore", () => back ? "\"ok\":true,\"results\":[{\"ok\":true}]" : "\"ok\":false,\"results\":[{\"ok\":false,\"why\":\"a file with that name is there\"}]");
        CommandResult r = await k.Do("delete", new JsonObject { ["name"] = "a.mp4" });
        Assert.True(r.Ok, r.Error);
        Assert.Equal("recycle", P(k.Args("files.op"), "op").GetString());
        var token = new Func<JsonObject>(() => new JsonObject { ["token"] = P(r.Result, "undo").GetString() });
        Assert.Equal("a file with that name is there", (await k.Do("undo", token())).Error);
        back = true;
        Assert.True((await k.Do("undo", token())).Ok);                    // a failed Undo may be tried again
        Assert.Equal("bin-1", P(k.Args("files.recycle.restore"), "keys")[0].GetString());
        Assert.Equal("there is nothing to undo", (await k.Do("undo", token())).Error);
    });

    static ClipsFeature.Host WithBin(ClipsFeature.Host h, string data)
    {
        Directory.CreateDirectory(Path.Combine(data, "captures"));
        File.WriteAllText(Path.Combine(data, "captures", "a.mp4"), "a clip");
        return h with { Folder = Path.Combine(data, "captures"), TestBin = Path.Combine(data, "bin") };
    }

    [Fact]
    public void A_test_run_with_its_own_bin_never_asks_for_the_Recycle_Bin() => T(async k => {
        string clip = Path.Combine(k.Data.Path, "captures", "a.mp4"), binned = Path.Combine(k.Data.Path, "bin", "a.mp4");
        CommandResult r = await k.Do("delete", new JsonObject { ["name"] = "a.mp4" });
        Assert.True(r.Ok, r.Error);
        Assert.True(File.Exists(binned) && !File.Exists(clip), "the clip is not in the test's bin");
        Assert.True((await k.Do("undo", new JsonObject { ["token"] = P(r.Result, "undo").GetString() })).Ok);
        Assert.Equal("a clip", File.ReadAllText(clip));
        Assert.Equal(0, k.Count("files.op") + k.Count("files.recycle.restore"));
    }, with: WithBin);

    [Theory]
    [InlineData(@"C:\made-up\Temp\run\captures", @"C:\made-up\Temp\run\bin", @"C:\made-up\Temp\run\captures", @"C:\made-up\Temp\run\bin")]
    [InlineData(@"C:\made-up\Temp\run", null, @"C:\made-up\Temp\run", @"C:\made-up\Temp\run\.bin")]
    [InlineData(null, null, Empty, Empty + @"\.bin")]
    [InlineData(@"C:\made-up\Videos\Captures", @"C:\made-up\Videos\bin", Empty, Empty + @"\.bin")]             // his own captures
    [InlineData(@"C:\made-up\Temp\..\Videos\Captures", null, Empty, Empty + @"\.bin")]                       // the same by a way round
    [InlineData(@"C:\made-up\Temporary\captures", null, Empty, Empty + @"\.bin")]                             // only starts like it
    [InlineData(@"C:\made-up\Temp", null, Empty, Empty + @"\.bin")]                                           // the temp folder itself
    [InlineData(@"captures", @"bin", Empty, Empty + @"\.bin")]
    [InlineData(@"C:captures", @"\bin", Empty, Empty + @"\.bin")]
    public void A_test_Mantle_only_reads_and_empties_folders_under_the_temp_folder(string? folder, string? bin, string wantFolder, string wantBin)
    {
        Assert.Equal((wantFolder, wantBin), ClipsFeature.TestPlaces(folder, bin, @"C:\made-up\Temp\"));
        Assert.Equal((wantFolder, wantBin), ClipsFeature.TestPlaces(folder, bin, @"C:\made-up\Temp"));
    }

    const string Empty = @"C:\made-up\Temp\mantle-clips-test-empty";

    [Fact]
    public void A_test_Mantle_on_the_real_disk_lists_nothing_from_a_folder_outside_the_temp_folder_and_says_so() => T(async k => {
        CommandResult r = await k.Do("list");
        Assert.True(r.Ok || r.Error == ClipsEngine.Unreadable, r.Error);
        Assert.True(k.R.Logged("is not under the temp folder, so it is not read"));
        Assert.False(k.R.Logged("made-up"), "the folder's path was logged");
        Assert.Equal(0, k.Count("files.op"));
    }, with: (h, _) => h with { Files = null, Folder = @"Q:\made-up\Captures", TestBin = null });

    [Fact]
    public void A_test_Mantle_tells_a_test_what_its_windows_did() => T(async k => {
        int seq = P((await k.Do("panel")).Result, "seq").GetInt32();
        k.R.Time.AdvanceMs(40);
        await k.Do("painted", new JsonObject { ["seq"] = seq });
        JsonElement d = (await k.Do("debug")).Result;
        Assert.Equal((1, 1, true), (P(d, "opens").GetInt32(), P(d, "made").GetInt32(), P(d, "panel").GetBoolean()));
        Assert.True(P(d, "openMs").GetInt64() >= 40);
        await k.Do("panel");
        d = (await k.Do("debug")).Result;
        Assert.Equal((2, 1), (P(d, "opens").GetInt32(), P(d, "made").GetInt32()));       // the same window again
    });

    [Fact]
    public void A_test_Mantles_panel_closes_by_itself_after_the_time_it_was_given_60_s_at_most() => T(async k => {
        await k.Do("panel", new JsonObject { ["holdMs"] = 1500 });
        k.R.Time.AdvanceMs(1499);
        Assert.True(k.E.PanelShown);
        k.R.Time.AdvanceMs(1);
        Assert.False(k.E.PanelShown);
        await k.Do("panel", new JsonObject { ["holdMs"] = 500_000 });
        k.R.Time.AdvanceMs(59_999);
        Assert.True(k.E.PanelShown);
        k.R.Time.AdvanceMs(1);
        Assert.False(k.E.PanelShown);
    });

    [Fact]
    public void A_live_runs_panel_ignores_holdMs() => T(async k => {
        await k.Do("panel", new JsonObject { ["holdMs"] = 1500 });
        k.R.Time.AdvanceMs(60_000);
        Assert.True(k.E.PanelShown);
    }, test: false);

    [Fact]
    public void A_live_run_ignores_the_test_bin() => T(async k => {
        Ops(k, "files.op", () => "\"ok\":true,\"results\":[{\"ok\":true,\"key\":\"bin-1\"}]");
        Assert.True((await k.Do("delete", new JsonObject { ["name"] = "a.mp4" })).Ok);
        Assert.Equal(1, k.Count("files.op"));
        Assert.False(Directory.Exists(Path.Combine(k.Data.Path, "bin")));
    }, test: false, with: WithBin);

    [Fact]
    public void A_delete_that_fails_or_is_never_answered_says_so() => T(async k => {
        Ops(k, "files.op", () => "\"ok\":false,\"results\":[{\"ok\":false,\"why\":\"another program is using it\"}]");
        Assert.Equal("another program is using it", (await k.Do("delete", new JsonObject { ["name"] = "a.mp4" })).Error);
        k.R.Platform.Answer("files.op", "{}");
        Task<CommandResult> t = k.Do("delete", new JsonObject { ["name"] = "a.mp4" }).AsTask();
        await Task.Delay(5);
        k.R.Time.AdvanceMs(ClipsEngine.OpDoneMs);
        Assert.Equal("Windows did not say whether it went to the Recycle Bin", (await t).Error);
    });

    [Fact]
    public void The_clip_being_recorded_cannot_be_trimmed_or_deleted() => T(async k => {
        await Record(k, "Live.mp4");
        Assert.Equal("that clip is still recording", (await k.Do("trim", Part("Live.mp4"))).Error);
        Assert.Equal("that clip is still recording", (await k.Do("delete", new JsonObject { ["name"] = "live.mp4" })).Error);
        Assert.Equal(0, k.Count("files.op"));
    });

    [Fact]
    public void Open_folder_says_when_there_is_none() => T(async k => {
        Assert.Equal("no Captures folder", (await k.Do("folder")).Error);
        Assert.Empty(k.Opened);
    }, test: false);

    // ---- the end ------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Turned_off_everything_is_let_go() => T(async k => {
        await k.Do("panel");
        await k.Do("open");
        await Record(k);
        k.R.Host.SetEnabled("clips", false, "the test");
        // the host applies a switch on its clock, a moment after it is flipped
        await k.Until(() => { k.R.Time.AdvanceMs(50); return k.Surface.Did.Contains("drop: Clips was switched off"); }, "the panel's window went");
        Assert.Contains("win close", k.Surface.Did);
        Assert.Equal(0, k.Files.Watches);
        int n = await k.ListsSettled();         // a listing that was already on its way may still land
        k.R.Time.AdvanceMs(60_000);
        Assert.Equal(n, await k.ListsSettled());
        Assert.False((await k.Do("list")).Ok);
        Assert.DoesNotContain("Win+G", k.R.Host.Wanted().Chords);
    });

    [Fact]
    public void Turned_off_while_the_panel_still_loads_the_folder_is_not_read_again() => T(async k => {
        using var gate = new ManualResetEventSlim();
        k.Files.ListGate = gate;
        await k.Do("panel");
        await k.Until(() => k.Files.Lists == 1, "the panel's first look at the folder");
        k.R.Host.SetEnabled("clips", false, "the test");
        await k.Until(() => { k.R.Time.AdvanceMs(50); return k.Surface.Did.Contains("drop: Clips was switched off"); }, "the panel's window went");
        gate.Set();
        Assert.Equal(1, await k.ListsSettled());
    });
}
