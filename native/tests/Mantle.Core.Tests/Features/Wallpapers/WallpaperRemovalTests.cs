using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Wallpapers;
using Xunit;

namespace Mantle.Core.Tests.Features.Wallpapers;

public class WallpaperRemovalTests
{
    static (WallKit K, WallpaperRemoval R) Make()
    {
        var k = new WallKit();
        k.Seed(("a", "picture", "a.jpg"), ("b", "video", "b.mp4"), ("c", "picture", "c.jpg"));
        k.Lib.Load();
        return (k, new WallpaperRemoval(k.Lib, k.Log.Add, k.Later));
    }

    [Fact]
    public void Removing_the_one_on_the_desktop_moves_the_desktop_off_it_first()
    {
        var (k, r) = Make();
        using var _ = k;
        string? pickThen = null;
        bool stillThere = false;
        Assert.Null(r.Remove("a", () => { pickThen = k.Lib.Selected; stillThere = File.Exists(k.Dir.File(@"library\a\a.jpg")); }));
        Assert.Equal("b", pickThen);
        Assert.True(stillThere);
        Assert.False(Directory.Exists(k.Dir.File(@"library\a")));
        Assert.Equal(new[] { "b", "c" }, k.OnDisk()["items"]!.AsArray().Select(i => (string)i!["id"]!));
        Assert.True(r.CanUndo("a"));
        Assert.Equal(new[] { "removed a" }, k.Log);
        // Another one: the desktop is left alone.
        Assert.Null(r.Remove("c", () => Assert.Fail("the desktop does not show it")));
    }

    [Fact]
    public void Undo_puts_it_back_in_its_place_with_its_files_and_the_pick()
    {
        var (k, r) = Make();
        using var _ = k;
        r.Remove("a");
        Assert.Null(r.UndoRemove("a"));
        Assert.Equal(new[] { "a", "b", "c" }, k.Lib.Items.Select(i => i.Id));
        Assert.Equal("a", k.Lib.Selected);
        Assert.True(k.Lib.Health(k.Lib.Get("a")).Ok);
        Assert.False(r.CanUndo("a"));
        Assert.Equal("it is too late to undo that: the wallpaper has already been deleted", r.UndoRemove("a"));
        k.Fire(WallpaperRemoval.UndoTime);   // the old timer finds nothing to delete
        Assert.True(File.Exists(k.Dir.File(@"library\a\a.jpg")));
    }

    [Fact]
    public void After_twenty_seconds_it_is_deleted()
    {
        var (k, r) = Make();
        using var _ = k;
        Assert.Equal(TimeSpan.FromSeconds(20), WallpaperRemoval.UndoTime);
        r.Remove("b");
        Assert.Single(Directory.GetDirectories(k.Lib.RemovedRoot));
        k.Fire(WallpaperRemoval.UndoTime);
        Assert.Empty(Directory.GetDirectories(k.Lib.RemovedRoot));
        Assert.False(r.CanUndo("b"));
        Assert.Equal("it is too late to undo that: the wallpaper has already been deleted", r.UndoRemove("b"));
    }

    [Fact]
    public void One_removed_twice_goes_by_its_second_timer_only()
    {
        var (k, r) = Make();
        using var _ = k;
        r.Remove("b"); r.UndoRemove("b"); r.Remove("b");
        Assert.Equal(2, k.Timers.Count);
        var first = k.Timers[0]; k.Timers.RemoveAt(0);
        first.Run();
        Assert.True(r.CanUndo("b"));
        Assert.Null(r.UndoRemove("b"));
    }

    [Fact]
    public void Files_that_stay_open_put_everything_back_and_say_so()
    {
        var (k, r) = Make();
        using var _ = k;
        int moved = 0;
        using (File.Open(k.Dir.File(@"library\a\a.jpg"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal("Windows kept its files open, so they could not be moved. Close anything using it and try again", r.Remove("a", () => moved++));
        Assert.Equal(2, moved);   // off it, and back
        Assert.Equal("a", k.Lib.Selected);
        Assert.Equal(new[] { "a", "b", "c" }, k.Lib.Items.Select(i => i.Id));
        Assert.False(r.CanUndo("a"));
        Assert.Empty(k.Timers);
    }

    [Fact]
    public void One_from_Lively_is_remembered_as_removed_until_it_is_put_back()
    {
        var (k, r) = Make();
        using var _ = k;
        var o = k.OnDisk();
        o["items"]![1]!["origin"] = new JsonObject { ["from"] = "lively", ["livelyId"] = "b" };
        k.SeedJson(o);
        k.Lib.Load();
        r.Remove("b"); r.Remove("c");
        Assert.Equal(new[] { "b" }, k.OnDisk()["removed"]!.AsArray().Select(x => (string)x!));
        r.UndoRemove("b");
        Assert.Empty(k.OnDisk()["removed"]!.AsArray());
    }

    [Fact]
    public void Its_own_timers_are_let_go_of_when_they_have_fired()
    {
        var t = new OnceTimers();
        using var ran = new System.Threading.CountdownEvent(20);
        for (int i = 0; i < 20; i++) t.After(TimeSpan.FromMilliseconds(1), () => ran.Signal());
        Assert.True(ran.Wait(5000));
        Assert.True(System.Threading.SpinWait.SpinUntil(() => t.Waiting == 0, 5000));
        t.After(TimeSpan.FromHours(1), () => { });
        Assert.Equal(1, t.Waiting);
    }

    [Fact]
    public void One_that_is_not_there_is_said()
    {
        var (k, r) = Make();
        using var _ = k;
        Assert.Equal("there is no wallpaper \"zz\" in the library (it may have just been removed)", r.Remove("zz"));
    }
}
