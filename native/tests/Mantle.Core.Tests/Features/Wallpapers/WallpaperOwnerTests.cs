using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using Mantle.Core.Data;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Platform;
using Mantle.Core.State;
using Mantle.Core.Tests.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.Wallpapers;

/// The one owner of the library (WallpaperOwner) and the question which window is in front (FrontWatch).
public class WallpaperOwnerTests
{
    const string Desk = """{"hwnd":"5","pid":9,"exe":"C:\\Windows\\explorer.exe","title":"","rect":[0,0,1920,1080],"fullscreen":false}""";
    const string Full = """{"hwnd":"6","pid":10,"exe":"C:\\g\\film.exe","title":"x","rect":[0,0,1920,1080],"fullscreen":true}""";

    sealed class Kit : IDisposable
    {
        public readonly WallKit K = new();
        public readonly FakePlatform P = new();
        public readonly ManualScheduler H = new();
        public readonly List<WallpaperPiece> Said = new();
        public int Told;
        public WallpaperOwner O;

        public Kit(string? off = null, WriteGate? gate = null, string? presets = null, Action<Action>? worker = null, bool lively = false, string? livelySettings = null)
        {
            K.Seed(("a", "video", "a.mp4"), ("b", "picture", "b.jpg"));
            P.Answer("foreground", Desk);
            if (livelySettings != null) K.Dir.Write(@"lively\Settings.json", livelySettings);   // read once, when the library is made
            O = new WallpaperOwner(new WallpaperOwnerOptions {
                Platform = P, Host = H, State = Said.Add, Log = K.Log.Add, Off = off, WorkArea = () => (0, 0, 1920, 1040), Worker = worker ?? (a => a()),
                Library = new WallpapersOptions { Dir = K.LibDir, Files = gate == null ? K.Safe : new SafeFile(gate), OwnPid = 7, Log = K.Log.Add, Sleep = _ => { },
                    PresetsDir = presets ?? Path.Combine(WallKit.RepoRoot(), "assets", "backgrounds"), LivelyRoot = lively ? K.Lively : null },
            });
            O.Changed += () => Told++;
        }
        public int Asked => P.Calls.Count(c => c.Verb == "foreground");
        public void Dispose() { O.Dispose(); K.Dispose(); }
    }

    [Fact]
    public void It_loads_shows_the_pick_and_keeps_the_piece()
    {
        using var t = new Kit();
        t.P.Start();
        t.O.Start();
        t.H.Advance(100);
        Assert.True(t.O.Walls!.Set("b").Ok);
        t.H.Advance(100);
        var (desk, pick) = t.O.Now;
        Assert.Equal(("b", WallpaperKinds.Picture), (desk.Item!.Id, desk.Item.Type));
        t.O.Played("b", "ready", "");
        t.H.Advance(100);
        Assert.Equal((true, "b", "Title b"), (t.Said[^1].Ok, t.Said[^1].Id, t.Said[^1].Title));
        Assert.True(t.O.Walls.Set("b").Ok);   // the same one again is a new pick: a failed one gets another go
        Assert.Equal(pick + 1, t.O.Now.Pick);
    }

    [Fact]
    public void The_folder_of_a_wallpaper_is_the_one_its_files_are_in()
    {
        using var t = new Kit();
        t.K.Seed(("a", "video", "a.mp4"), ("w", "web", "index.html"));
        t.O.Start();
        t.H.Advance(100);
        string folder = t.O.FolderOf("w")!;
        Assert.Equal(Path.Combine(t.K.LibDir, "w"), folder);
        Assert.True(File.Exists(Path.Combine(folder, "index.html")), "the page is not in the folder the library names");
        Assert.True(t.O.Walls!.Set("w").Ok);
        t.H.Advance(100);
        Assert.StartsWith(folder + Path.DirectorySeparatorChar, t.O.Now.Desk.Item!.File!);

        using var off = new Kit(off: "wallpapers are off in this run");
        Assert.Null(off.O.FolderOf("w"));
    }

    [Fact]
    public void A_pause_changes_the_desk_and_is_not_a_new_pick()
    {
        using var t = new Kit();
        t.P.Start();
        t.O.Start();
        t.O.Walls!.Set("a");
        t.H.Advance(10);
        int pick = t.O.Now.Pick;
        t.O.Locked(true);
        Assert.Equal((true, pick), (t.O.Now.Desk.Paused, t.O.Now.Pick));
        t.O.Locked(false);
        t.H.Advance(10);
        Assert.False(t.O.Now.Desk.Paused);
        t.O.Battery(new JsonObject { ["ok"] = true, ["present"] = true, ["ac"] = false });
        Assert.Equal(t.O.Walls.Pause.Now.Paused, t.O.Now.Desk.Paused);
        Assert.True(t.O.Rest("a game runs"));                          // Mantle resting lets it go
        Assert.True(t.O.Now.Desk.Unload);
        Assert.Equal(pick, t.O.Now.Pick);
        Assert.NotNull(t.O.Now.Desk.Item);   // what to put back is kept
        t.O.Rest(null);
        Assert.False(t.O.Now.Desk.Unload);
    }

    [Fact]
    public void A_web_pages_setting_is_the_desk_and_its_button_is_only_pressed()
    {
        using var t = new Kit();
        t.K.Seed(("w", "web", "index.html"));
        t.K.Dir.Write(@"library\w\LivelyProperties.json", """{"size":{"type":"slider","value":1,"min":0,"max":10,"step":1,"text":"Size"},"go":{"type":"button","value":"Go","text":"Go"}}""");
        t.P.Start(); t.O.Start(); t.H.Advance(100);
        t.O.Walls!.Set("w");
        t.H.Advance(100);
        var pressed = new List<string>();
        t.O.Pressed += (id, name, v) => pressed.Add($"{id} {name} {v!.ToJsonString()}");
        int told = t.Told, pick = t.O.Now.Pick;
        Assert.True(t.O.Walls.SetProp("w", "size", 7).Ok);
        Assert.Equal((told + 1, pick, "7"), (t.Told, t.O.Now.Pick, t.O.Now.Desk.Item!.Props!.Single(p => p.Key == "size").Value!.ToJsonString()));
        Assert.True(t.O.Walls.SetProp("w", "go", true).Ok);
        Assert.Equal(("w go true", told + 1), (pressed.Single(), t.Told));
        t.O.Walls.Set("w");
    }

    [Fact]
    public void Off_starts_nothing_and_says_why()
    {
        using var t = new Kit(off: "wallpapers are off in this run");
        t.O.Start();
        t.H.Advance(5000);
        Assert.Null(t.O.Walls);
        Assert.Equal((true, "wallpapers are off in this run"), (t.Said.Single().Ok, t.Said.Single().Reason));
        Assert.Equal(0, t.P.Subscribers + t.Asked);
        Assert.False(t.O.Rest("x"));
    }

    [Fact]
    public void A_library_that_cannot_be_made_leaves_the_desktop_as_it_is_with_the_reason()
    {
        using var k = new WallKit();
        var said = new List<WallpaperPiece>();
        var h = new ManualScheduler();
        using var o = new WallpaperOwner(new WallpaperOwnerOptions { Platform = new FakePlatform(), Host = h, State = said.Add, Log = k.Log.Add,
            Library = new WallpapersOptions { Dir = null!, Files = k.Safe, PresetsDir = k.LibDir } });
        o.Start();
        h.Advance(100);
        Assert.Null(o.Walls);
        Assert.StartsWith("wallpapers are off: the library could not be", o.Reason);
        Assert.False(said[^1].Ok);
        Assert.Equal(o.Reason, said[^1].Reason);
        Assert.False(o.Now.Desk.Ok);
        Assert.Equal(o.Reason, o.RunAsync(_ => "", why => why).Result);
    }

    [Fact]
    public void The_slow_work_is_done_elsewhere_one_thing_at_a_time()
    {
        var jobs = new Queue<Action>();
        using var t = new Kit(worker: jobs.Enqueue);
        t.O.Start();
        Assert.False(t.O.Walls!.Library.Loaded);   // nothing was read on the caller's thread
        var set = t.O.RunAsync(w => w.Set("a"));
        while (jobs.Count > 0) jobs.Dequeue()();
        Assert.True(set.Result.Ok);
        Assert.Equal("a", t.O.Now.Desk.Item!.Id);
        var broken = t.O.RunAsync<string>(_ => throw new SaidIOException("no"), why => why);
        jobs.Dequeue()();
        Assert.Equal("that did not work: no", broken.Result);
    }

    [Fact]
    public void Without_a_worker_of_its_own_it_uses_the_pool()
    {
        using var k = new WallKit();
        k.Seed(("a", "video", "a.mp4"));
        using var o = new WallpaperOwner(new WallpaperOwnerOptions { Platform = new FakePlatform(), Host = new ManualScheduler(), State = _ => { }, Log = _ => { },
            Library = new WallpapersOptions { Dir = k.LibDir, Files = k.Safe, PresetsDir = k.LibDir } });
        int me = Environment.CurrentManagedThreadId, on = me, runs = 0, most = 0;
        o.Start();
        var all = Enumerable.Range(0, 8).Select(_ => o.RunAsync(_ => { on = Environment.CurrentManagedThreadId; most = Math.Max(most, Interlocked.Increment(ref runs)); Thread.Sleep(2); Interlocked.Decrement(ref runs); return true; })).ToArray();
        Assert.True(System.Threading.Tasks.Task.WaitAll(all, 10000));
        Assert.Equal(1, most);
        Assert.True(o.Walls!.Library.Loaded);
    }

    [Fact]
    public void A_closed_gate_changes_nothing_on_disk()
    {
        using var t = new Kit(gate: WriteGate.Scratch(Path.Combine(Path.GetTempPath(), "mantle-not-this-one")), lively: true);
        var before = WallKit.Tree(t.K.LibDir);
        string json = File.ReadAllText(Path.Combine(t.K.LibDir, "library.json"));
        t.O.Start();
        t.O.Walls!.Set("b");
        t.H.Advance(60_000);
        Assert.Equal(before, WallKit.Tree(t.K.LibDir));
        Assert.Equal(json, File.ReadAllText(Path.Combine(t.K.LibDir, "library.json")));
    }

    // ---- which window is in front ----

    [Fact]
    public void It_asks_once_a_second_only_while_that_can_matter()
    {
        using var t = new Kit();
        t.P.Start();
        var none = t.K.OnDisk();
        none["selected"] = null;
        t.K.SeedJson(none);
        t.O.Start();
        t.H.Advance(5000);
        Assert.Equal(0, t.Asked);   // no pick, nothing to pause
        t.O.Walls!.Set("a");
        t.H.Advance(10);
        int first = t.Asked;
        Assert.True(first >= 1);
        t.H.Advance(5000);
        Assert.InRange(t.Asked - first, 5, 5);
        t.O.Rest("a test");
        t.H.Advance(0);
        int resting = t.Asked;
        t.H.Advance(60_000);
        Assert.Equal(resting, t.Asked);   // in a rest nothing at all runs
        t.O.Rest(null);
        t.H.Advance(10);
        Assert.Equal(resting + 1, t.Asked);   // and at once when it is over
    }

    [Fact]
    public void A_full_screen_window_pauses_it_at_once_and_its_going_lets_it_play()
    {
        using var t = new Kit();
        t.P.Start();
        t.O.Start();
        t.O.Walls!.Set("a");
        t.H.Advance(10);
        Assert.False(t.O.Now.Desk.Paused);
        t.P.Answer("foreground", Full);
        t.P.Raise("edgeclip", "{}");
        Assert.True(t.O.Now.Desk.Paused, "not heard at once");
        t.P.Answer("foreground", Desk);
        t.H.Advance(1000);
        Assert.False(t.O.Now.Desk.Paused);
    }

    [Fact]
    public void One_question_at_a_time_and_none_after_it_is_gone()
    {
        using var t = new Kit();
        t.P.Start();
        t.O.Start();
        var go = t.P.Hold("foreground");
        t.O.Walls!.Set("a");
        t.H.Advance(5000);
        t.P.Raise("edgeclip", "{}");
        Assert.Equal(1, t.Asked);
        t.O.Dispose();
        go();
        t.H.Advance(5000);
        Assert.Equal(1, t.Asked);
        Assert.Equal(0, t.P.Subscribers);
    }

    [Theory]
    [InlineData("""{"hwnd":"5","pid":9,"exe":"e","title":"t","rect":[1,2,3,4],"fullscreen":true}""", FrontCheck.Answered)]
    [InlineData("""{"hwnd":"5"}""", FrontCheck.OldHelper)]
    [InlineData("""{"hwnd":5,"fullscreen":false}""", FrontCheck.Answered)]
    [InlineData("null", FrontCheck.OldHelper)]
    public void The_helpers_answer_is_read(string json, FrontCheck what)
    {
        using var d = System.Text.Json.JsonDocument.Parse(json);
        var (w, front) = FrontWatch.Read(PlatformReply.Success(d.RootElement));
        Assert.Equal(what, w);
        if (front != null) Assert.Equal(5, front.Hwnd);
        if (front is { Pid: 9 }) Assert.Equal(("e", "t", true, (1, 2, 3, 4)), (front.Exe, front.Title, front.FullScreen, front.Rect));
    }

    [Fact]
    public void A_helper_that_does_not_answer_is_told_apart()
    {
        Assert.Equal(FrontCheck.Late, FrontWatch.Read(PlatformReply.Fail(PlatformOutcome.TimedOut, "x")).What);
        Assert.Equal(FrontCheck.Failed, FrontWatch.Read(PlatformReply.Fail(PlatformOutcome.Failed, "x")).What);
        using var t = new Kit();
        t.O.Start();
        t.O.Walls!.Set("a");
        t.H.Advance(3000);
        Assert.Equal("", t.O.Walls.Pause.Trouble);   // still starting: nothing to say
        t.P.SetStatus(PlatformState.Down, "the sidecar stopped");
        t.H.Advance(1000);
        Assert.NotEqual("", t.O.Walls.Pause.Trouble);
        t.P.Start();
        t.H.Advance(1000);
        Assert.Equal("", t.O.Walls.Pause.Trouble);
    }

    [Theory]
    [InlineData("""{"ok":true,"present":true,"ac":false}""", true)]
    [InlineData("""{"ok":true,"present":true,"ac":true}""", false)]
    [InlineData("""{"ok":true,"present":false}""", false)]
    [InlineData("""{"ok":false,"reason":"x"}""", null)]
    [InlineData("""{"ok":true}""", null)]
    [InlineData("null", null)]
    public void On_battery_is_read_from_the_bars_own_reading(string json, bool? on) => Assert.Equal(on, FrontWatch.OnBattery(JsonNode.Parse(json) as JsonObject));

    [Fact]
    public void Lock_sleep_and_the_battery_pause_the_desk_and_each_end_asks_again_at_once()
    {
        using var t = new Kit(lively: true, livelySettings: """{ "AppFullscreenPause": 0, "BatteryPause": 0, "RemoteDesktopPause": 0 }""");
        t.P.Start(); t.O.Start(); t.O.Walls!.Set("a"); t.H.Advance(10);
        (string Word, Action<bool> Set)[] all = {
            ("the screen is locked", t.O.Locked), ("the PC is going to sleep", t.O.Asleep),
            ("the PC is on battery (your Lively rule)", on => t.O.Battery(new JsonObject { ["ok"] = true, ["present"] = true, ["ac"] = !on })),
        };
        foreach (var (word, set) in all) {
            set(true);
            Assert.Equal((true, false, word), (t.O.Now.Desk.Paused, t.O.Now.Desk.Unload, t.O.Now.Desk.PauseReason));
            t.H.Advance(10);
            int asked = t.Asked;
            set(false);
            t.H.Advance(1);
            Assert.Equal((asked + 1, false), (t.Asked, t.O.Now.Desk.Paused));
        }
    }

    [Fact]
    public void Who_asks_later_gets_the_wallpaper_of_the_moment_and_every_kind_of_change_is_told()
    {
        using var t = new Kit();
        t.P.Start(); t.O.Start(); t.H.Advance(100);
        int Told(Action a) { int was = t.Told; a(); t.H.Advance(10); return t.Told - was; }
        Assert.True(Told(() => t.O.Walls!.Set("b")) >= 1, "a pick");
        Assert.True(Told(() => t.O.Walls!.SetPaused(true)) >= 1, "a pause");
        Assert.True(Told(() => t.O.Walls!.SetPaused(false)) >= 1, "its end");
        Assert.True(Told(() => t.O.Walls!.SetProp("b", "scaler", 1)) >= 1, "a look");
        var (desk, _) = t.O.Now;   // what a desktop layer that is made again is given
        Assert.Equal((true, "b", "fill"), (desk.Ok, desk.Item!.Id, desk.Item.Look.Fit));
    }

    /// The one Lively was showing is copied first and is on the desktop while the rest are still being copied.
    [Fact]
    public void The_first_start_brings_Livelys_library_over_with_its_own_pick_on_the_desktop_early()
    {
        using var t = new Kit(lively: true);
        t.K.SeedJson(new JsonObject { ["version"] = 1, ["selected"] = null, ["items"] = new JsonArray(), ["removed"] = new JsonArray(), ["lively"] = new JsonObject { ["importedAt"] = null }, ["userPaused"] = false });
        foreach (var id in new[] { "aaa", "bbb", "ccc" }) t.K.LivelyItem(id, $$"""{ "Title": "{{id}}", "Type": 11, "FileName": "{{id}}.jpg" }""", id + ".jpg");
        t.K.Dir.Write(@"lively\WallpaperLayout.json", new JsonArray(new JsonObject { ["LivelyInfoPath"] = t.K.Dir.File(@"lively\Library\wallpapers\bbb") }).ToJsonString());
        var seen = new List<(int?, string?)>();
        t.O.Changed += () => seen.Add((t.O.Walls?.Importing?.Done, t.O.Now.Desk.Item?.Id));
        t.O.Start();
        t.H.Advance(100);
        Assert.Contains((1, "bbb"), seen);
        Assert.Null(t.O.Walls!.Importing);
        Assert.Equal((3, "bbb"), (t.O.Walls.Cards().Count, t.O.Now.Desk.Item!.Id));
        Assert.NotNull((string?)t.K.OnDisk()["lively"]!["importedAt"]);
    }
}
