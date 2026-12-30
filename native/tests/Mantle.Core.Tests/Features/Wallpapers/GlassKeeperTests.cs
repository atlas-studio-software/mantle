using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Look;
using Xunit;

namespace Mantle.Core.Tests.Features.Wallpapers;

/// <summary>Which picture lies under the dark glass (WALL-291, 303, 306 to 310): one for every layer, made only when the record has none.</summary>
public class GlassKeeperTests
{
    sealed class Rig
    {
        public readonly List<string> Asked = new(), Log = new(), Changed = new();
        public readonly List<Action> Pool = new();
        public readonly List<(TimeSpan Wait, Action Run)> Timers = new();
        public Func<DesktopPick, DesktopShot> Still = p => new(true, new byte[] { 1, 2, 3 }, 8, 4, null);
        public long Now = 5000;
        public int Dropped;
        public readonly GlassKeeper Keeper;

        public Rig()
        {
            Keeper = new(new GlassKeeperOptions {
                Still = p => { Asked.Add(p.Id); return Still(p); }, Pool = Pool.Add, Post = a => a(),
                Later = (t, a) => Timers.Add((t, a)), Clock = () => Now, Log = Log.Add,
            });
            Keeper.Changed += Changed.Add;
            Keeper.Dropped += () => Dropped++;
        }

        public void Work() { var all = Pool.ToArray(); Pool.Clear(); foreach (var a in all) a(); }
        public void Fire(TimeSpan wait) { foreach (var t in Timers.Where(t => t.Wait == wait).ToArray()) { Timers.Remove(t); Now += (long)wait.TotalMilliseconds; t.Run(); } }
        public GlassGot Got() { var t = Keeper.Want(); Assert.True(t.IsCompleted, "still waiting"); return t.Result; }
    }

    static GlassWall Wall(string id, string variant = "", bool ok = true, bool starting = false, string? resting = null)
        => new(new DesktopPick(id, "video", "Secret title", "x.mp4") { Variant = variant }, ok, starting, resting, $"{id}|{(ok ? 1 : 0)}|{resting}");

    [Fact]
    public void With_nothing_picked_the_glass_uses_the_record_and_nothing_is_made()
    {
        var r = new Rig();
        r.Keeper.Up(this);
        Assert.True(r.Got().Shared);
        r.Keeper.Moved(null, new("windows", "a|1"), false, "the record moved");
        Assert.True(r.Got().Shared);
        Assert.False(r.Keeper.Own);
        Assert.Empty(r.Pool);
        Assert.Empty(r.Asked);
    }

    [Fact]
    public void The_shared_still_is_used_when_it_is_of_the_wallpaper_that_plays()
    {
        var r = new Rig();
        r.Keeper.Up(this);
        r.Keeper.Moved(Wall("a"), new("a", "a|1"), false, "start");
        Assert.True(r.Got().Shared);
        Assert.False(r.Keeper.Own);
        Assert.Empty(r.Pool);
    }

    [Fact]
    public void Another_wallpapers_record_is_not_used_and_the_library_is_asked_once_for_every_layer()
    {
        var r = new Rig();
        r.Keeper.Moved(Wall("a"), new("b", "b|1"), false, "start");
        Assert.Empty(r.Pool);                     // nothing dark is open
        object[] layers = { new(), new(), new() };
        var tasks = layers.Select(l => { r.Keeper.Up(l); r.Keeper.Up(l); return r.Keeper.Want(); }).ToArray();
        Assert.Single(r.Pool);
        r.Work();
        Assert.All(tasks, t => Assert.True(t.IsCompletedSuccessfully));
        Assert.All(tasks, t => Assert.Same(tasks[0].Result, t.Result));
        Assert.False(tasks[0].Result.Shared);
        Assert.Equal(3, tasks[0].Result.Jpeg!.Length);
        Assert.Same(tasks[0].Result, r.Got());    // and later nobody asks again
        Assert.True(r.Keeper.Own);
        Assert.Single(r.Asked);
        Assert.Empty(r.Changed);                  // each layer had its answer from its own question
        Assert.Equal(new GlassReport(3, "library", 1, 1, 0, 0, ""), r.Keeper.Report);
    }

    [Fact]
    public void A_newer_wallpaper_wins_and_the_old_picture_stays_until_it_is_there()
    {
        var r = new Rig();
        r.Keeper.Up(this);
        r.Keeper.Moved(Wall("a"), null, false, "start");
        r.Work();
        var a = r.Got();
        r.Still = p => new(true, new byte[p.Id == "b" ? 5 : 7], 8, 4, null);
        r.Keeper.Moved(Wall("b"), null, false, "b");
        Assert.Empty(r.Changed);
        r.Keeper.Moved(Wall("c"), null, false, "c");
        r.Work();                                  // both drawings land; b's is too late
        Assert.Equal(new[] { "c" }, r.Changed);
        Assert.Equal(7, r.Got().Jpeg!.Length);
        Assert.NotEqual(a.Key, r.Got().Key);
    }

    [Fact]
    public void Another_fit_is_another_picture_and_the_record_that_still_shows_the_old_one_is_not_used()
    {
        var r = new Rig();
        r.Keeper.Up(this);
        r.Keeper.Moved(Wall("a"), new("a", "a|1"), false, "start");
        Assert.True(r.Got().Shared);
        r.Keeper.Moved(Wall("a", "contain"), new("a", "a|1"), false, "fit");
        r.Work();
        Assert.False(r.Got().Shared);
        Assert.Equal(new[] { "fit" }, r.Changed);
        r.Keeper.Moved(Wall("a", "contain"), new("a", "a|2"), false, "the record moved");
        Assert.False(r.Got().Shared);              // it has its picture: no second change of the same thing
        Assert.Single(r.Asked);
    }

    [Fact]
    public void A_run_that_shares_gives_the_record_three_seconds_first()
    {
        var r = new Rig();
        r.Keeper.Up(this);
        r.Keeper.Moved(Wall("a"), new("a", "a|1"), true, "start");
        r.Keeper.Want();
        r.Keeper.Moved(Wall("b"), new("a", "a|1"), true, "picked");
        var want = r.Keeper.Want();
        Assert.False(want.IsCompleted);
        Assert.Empty(r.Pool);
        r.Keeper.Moved(Wall("b"), new("b", "b|2"), true, "the record moved");
        Assert.True(want.IsCompleted && want.Result.Shared);
        r.Fire(GlassKeeper.Share);                 // too late to matter
        Assert.Empty(r.Pool);

        r.Keeper.Moved(Wall("c"), new("b", "b|2"), true, "picked");
        r.Fire(GlassKeeper.Share);                 // it never came
        Assert.Single(r.Pool);
        r.Work();
        Assert.Equal("library", r.Keeper.Report.From);
    }

    [Fact]
    public void A_wallpaper_that_is_starting_says_so_and_is_asked_when_it_plays()
    {
        var r = new Rig();
        r.Keeper.Up(this);
        r.Keeper.Moved(Wall("a", ok: false, starting: true), null, false, "start");
        Assert.Null(r.Got().Jpeg);
        Assert.Equal(GlassKeeper.Loading, r.Keeper.Why);
        Assert.Empty(r.Pool);
        r.Changed.Clear();
        r.Keeper.Moved(Wall("a"), null, false, "it plays");
        r.Work();
        Assert.NotNull(r.Got().Jpeg);
        Assert.Null(r.Keeper.Why);
        Assert.Equal(new[] { "it plays" }, r.Changed);
    }

    [Fact]
    public void In_a_game_nothing_is_made_and_the_picture_there_was_stays()
    {
        var r = new Rig();
        r.Keeper.Up(this);
        r.Keeper.Moved(Wall("a"), null, false, "start");
        r.Work();
        var a = r.Got();
        r.Keeper.Moved(Wall("a", resting: "a game is open"), null, false, "game");
        Assert.Equal(a, r.Got());
        Assert.Empty(r.Changed);

        var cold = new Rig();
        cold.Keeper.Up(this);
        cold.Keeper.Moved(Wall("a", resting: "a game is open"), null, false, "game");
        Assert.Contains("a game is open", cold.Got().Why);
        Assert.Empty(cold.Pool);
        cold.Now += 5000;
        cold.Got();
        Assert.Empty(cold.Pool);
    }

    [Fact]
    public void A_refusal_has_its_reason_without_title_or_path_and_is_asked_again_after_a_second()
    {
        var r = new Rig { Still = _ => DesktopShot.Fail(@"could not open ""Secret title"" at C:\Films\Secret title.mp4") };
        r.Keeper.Up(this);
        r.Keeper.Moved(Wall("a"), null, false, "start");
        r.Work();
        var g = r.Got();
        Assert.Null(g.Jpeg);
        Assert.Contains("could not open the wallpaper", g.Why);
        Assert.DoesNotContain("Secret", string.Join("\n", r.Log) + g.Why);
        Assert.DoesNotContain("Films", string.Join("\n", r.Log) + g.Why);
        r.Got();
        Assert.Single(r.Asked);
        r.Still = _ => throw new InvalidOperationException("Secret title");
        r.Now += 1000;
        r.Keeper.Want();
        r.Work();
        Assert.Equal(2, r.Asked.Count);
        Assert.Contains("asking for the wallpaper picture failed (something went wrong in Mantle)", r.Keeper.Why);
        Assert.DoesNotContain("Secret", r.Keeper.Why);
        r.Still = _ => new(true, new byte[] { 1 }, 8, 4, null);
        r.Now += 1000;
        r.Keeper.Want();
        r.Work();
        Assert.Null(r.Keeper.Why);
        Assert.NotEmpty(r.Changed);                // the layers that showed the plain face take it
    }

    [Fact]
    public void A_shared_still_that_will_not_open_is_replaced_by_the_librarys()
    {
        var r = new Rig();
        r.Keeper.Up(this);
        r.Keeper.SharedFailed();                   // nothing picked: there is no other one
        Assert.Empty(r.Pool);
        r.Keeper.Moved(Wall("a"), new("a", "a|1"), true, "start");
        Assert.True(r.Got().Shared);
        r.Keeper.SharedFailed();
        r.Keeper.SharedFailed();
        Assert.Single(r.Pool);
        r.Work();
        Assert.False(r.Got().Shared);
        Assert.Single(r.Changed);
    }

    [Fact]
    public void Ten_seconds_after_the_last_dark_layer_the_picture_is_let_go()
    {
        var r = new Rig();
        object one = new(), two = new();
        r.Keeper.Up(one); r.Keeper.Up(two);
        r.Keeper.Moved(Wall("a"), null, false, "start");
        r.Work();
        r.Keeper.Down(one);
        Assert.DoesNotContain(r.Timers, t => t.Wait == GlassKeeper.Keep);
        r.Keeper.Down(two);
        r.Keeper.Down(two);
        r.Keeper.Up(one);                          // open again in time: it is still there
        r.Fire(GlassKeeper.Keep);
        Assert.Equal(0, r.Dropped);
        Assert.NotNull(r.Got().Jpeg);
        r.Keeper.Down(one);
        r.Fire(GlassKeeper.Keep);
        Assert.Equal(1, r.Dropped);
        Assert.Equal(new GlassReport(0, "nothing asked", 1, 1, 1, 0, ""), r.Keeper.Report);
        r.Keeper.Moved(Wall("b"), null, false, "b");   // nothing dark is open: nobody looks
        Assert.Empty(r.Pool);
        r.Keeper.Up(one);
        var t = r.Keeper.Want();
        r.Work();
        Assert.NotNull(t.Result.Jpeg);
        Assert.Equal(new[] { "a", "b" }, r.Asked);
    }

    /// Light = the layer goes down (DesktopUnder.Up with dark false): WALL-303, 305, 307.
    [Fact]
    public void A_flip_to_light_asks_nothing_and_a_flip_back_asks_afresh_for_the_wallpaper_of_now()
    {
        var r = new Rig { Still = p => new(true, new byte[p.Id == "a" ? 5 : 7], 8, 4, null) };
        r.Keeper.Up(this);
        r.Keeper.Moved(Wall("a"), null, false, "start");
        r.Keeper.Want();                           // a's drawing is still being made
        r.Keeper.Down(this);                       // light
        r.Keeper.Moved(Wall("b"), null, false, "b");
        r.Work();                                  // a's picture lands late
        Assert.Equal(new[] { "a" }, r.Asked);      // and nobody asked for b
        r.Keeper.Up(this);                         // dark
        var t = r.Keeper.Want();
        r.Work();
        Assert.Equal(new[] { "a", "b" }, r.Asked);
        Assert.Equal(7, t.Result.Jpeg!.Length);    // never a's
    }

    [Fact]
    public void Light_while_the_record_has_its_time_and_dark_again_still_gives_a_picture()
    {
        var r = new Rig();
        r.Keeper.Up(this);
        r.Keeper.Moved(Wall("a"), null, true, "start");   // this run writes the record: it gets three seconds first
        r.Keeper.Want();
        r.Keeper.Down(this);
        r.Fire(GlassKeeper.Share);                 // its time is up while nothing dark is open
        r.Keeper.Up(this);
        r.Keeper.Want();
        r.Work();
        Assert.Equal(new[] { "a" }, r.Asked);
        Assert.NotNull(r.Got().Jpeg);
    }

    [Fact]
    public void Letting_go_answers_who_still_waits_and_a_late_picture_is_not_kept()
    {
        var r = new Rig();
        r.Keeper.Up(this);
        r.Keeper.Moved(Wall("a"), null, false, "start");
        var t = r.Keeper.Want();
        r.Keeper.Down(this);
        r.Fire(GlassKeeper.Keep);
        Assert.True(t.IsCompleted);
        Assert.Null(t.Result.Jpeg);
        r.Work();
        Assert.Equal("nothing asked", r.Keeper.Report.From);
        Assert.Null(r.Keeper.Key);
    }

    [Fact]
    public void The_wall_is_read_from_the_library()
    {
        using var k = new WallKit();
        k.Seed(("p", "picture", "p.jpg"), ("v", "video", "v.mp4"));
        var w = new Mantle.Core.Features.Wallpapers.Wallpapers(new WallpapersOptions { Dir = k.LibDir, Files = k.Safe, PresetsDir = k.Dir.File("none"), LivelyRoot = k.Lively, Log = k.Log.Add, Later = k.Later, Sleep = _ => { } });
        w.Start();
        var s = new WallpaperSource(w, new NoStills());
        w.Set("p");
        var a = GlassWall.Of(w, s)!;
        Assert.Equal("p", a.Pick.Id);
        Assert.False(a.Starting);
        w.SetProp("p", "scaler", 2);
        Assert.NotEqual(a.Key, GlassWall.Of(w, s)!.Key);
        w.Set("v");
        Assert.True(GlassWall.Of(w, s)!.Starting);
        w.Status("v", "playing");
        Assert.False(GlassWall.Of(w, s)!.Starting);
        Assert.True(GlassWall.Of(w, s)!.Ok);
    }

    sealed class NoStills : IWallpaperStills
    {
        public DesktopShot FromFile(string file, WallpaperLook look) => DesktopShot.Fail("none");
        public DesktopShot FromDesktop() => DesktopShot.Fail("none");
    }
}
