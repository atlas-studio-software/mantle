using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Features.Wallpapers.Window;
using Xunit;
using Player = Mantle.Core.Features.Wallpapers.Wallpapers;

namespace Mantle.Core.Tests.Features.Wallpapers;

/// <summary>The window's model over the real library in a scratch folder, and what he reads when the disk says no.</summary>
public class WallpapersWindowDiskTests
{
    sealed class Rig : IDisposable
    {
        public readonly WallKit K = new();
        public readonly Player Walls;
        public readonly WallpapersWindow W;
        public Rig(Action<WallKit>? seed = null)
        {
            if (seed != null) seed(K); else K.Seed(("a", "picture", "a.jpg"), ("b", "picture", "b.jpg"), ("v", "video", "v.mp4"));
            Walls = Start();
            W = Window(Walls);
        }
        public Player Start()
        {
            var w = new Player(new WallpapersOptions { Dir = K.LibDir, Files = K.Safe, PresetsDir = Path.Combine(WallKit.RepoRoot(), "assets", "backgrounds"), LivelyRoot = K.Lively, OwnPid = 1, Log = K.Log.Add, Later = K.Later });
            w.Start();
            return w;
        }
        public WallpapersWindow Window(Player walls) => new(new LibraryShelf(walls, test: false), new WallpaperLanes(a => a(), a => a(), a => a(), K.Later) { Now = () => K.Clock, Log = K.Log.Add });
        public string Library => Path.Combine(K.LibDir, "library.json");
        public string Told => W.Show.Notice?.Words ?? "";
        /// Everything on screen has no code in it, and the log has this line about it.
        public void CodeOnlyInTheLog(string doing)
        {
            WindowKit.Words(W);
            Assert.Contains(K.Log, l => Regex.IsMatch(l, "^" + Regex.Escape(doing) + @".*\(E[A-Z]+( \(after \d+ tries\))?\)"));
            Assert.DoesNotContain(K.Log, l => l.Contains("Title ") || l.Contains(K.Dir.Path));
        }
        public void Dispose() { W.Dispose(); K.Dispose(); }
    }

    static FileStream Hold(string file) => File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);

    [Fact]
    public void It_lists_sets_removes_and_puts_back()
    {
        using var r = new Rig();
        var (k, w) = (r.K, r.W);
        Assert.StartsWith("3 in your library · ", w.Show.Subtitle);
        Assert.Equal(("a", "a", 3), (w.Focused, w.Show.Tiles.Single(t => t.Tick).Id, w.Show.Tiles.Count));
        Assert.True(w.Show.Tabs[1].Text != "Built-in 0" && w.Show.Tabs[1].Text.StartsWith("Built-in "));
        w.Set("b");
        Assert.Equal(("b", "b"), ((string)k.OnDisk()["selected"]!, w.Show.Tiles.Single(t => t.Tick).Id));
        w.Pick("b"); w.Key(WallpaperKey.Delete, WallpaperPlace.Grid);
        Assert.False(Directory.Exists(Path.Combine(k.LibDir, "b")));
        Assert.Equal(("Removed \"Title b\".", "v"), (r.Told, w.Focused));
        w.Undo();
        Assert.Equal(("", "b", 3), (r.Told, w.Focused, w.Show.Tiles.Count));
        Assert.True(File.Exists(Path.Combine(k.LibDir, "b", "b.jpg")));
        Assert.Equal("b", (string)k.OnDisk()["selected"]!);
        WindowKit.Words(w);
        w.Switch(WallpaperView.BuiltIn); w.Shuffle();
        Assert.StartsWith("builtin:", (string)k.OnDisk()["selected"]!);
        WindowKit.Words(w);
    }

    [Fact]
    public void Files_are_added_and_a_refusal_is_in_words()
    {
        using var r = new Rig();
        r.W.Add(new[] { r.K.Put(@"in\new.jpg"), r.K.Dir.File(@"in\gone.mp4") });
        Assert.Equal(4, r.W.Show.Tiles.Count);
        Assert.Equal("gone.mp4: it does not exist (moved or deleted?)", r.W.Show.Notice!.Lines.Single());
        Assert.Equal(r.W.Focused, r.Walls.Cards().Last().Id);
        WindowKit.Words(r.W);
    }

    [Fact]
    public void A_file_that_is_open_elsewhere_cannot_be_added_and_the_code_is_only_logged()
    {
        using var r = new Rig();
        string file = r.K.Put(@"in\new.jpg");
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None)) r.W.Add(new[] { file });
        Assert.Equal("new.jpg: copying it failed: another app is using it", r.W.Show.Notice!.Lines.Single());
        r.CodeOnlyInTheLog("copying a wallpaper in failed");
    }

    [Fact]
    public void A_wallpaper_whose_files_are_open_stays_and_the_code_is_only_logged()
    {
        using var r = new Rig();
        using (Hold(Path.Combine(r.K.LibDir, "a", "a.jpg"))) r.W.Remove("a");
        Assert.Equal("Could not remove \"Title a\": Windows kept its files open, so they could not be moved. Close anything using it and try again.", r.Told);
        Assert.Equal(3, r.W.Show.Tiles.Count);
        r.CodeOnlyInTheLog("remove: a not removed");
    }

    [Fact]
    public void An_undo_whose_files_are_open_says_so_and_the_code_is_only_logged()
    {
        using var r = new Rig();
        r.W.Remove("a");
        string aside = Directory.GetDirectories(Path.Combine(r.K.LibDir, ".removed")).Single();
        using (Hold(Path.Combine(aside, "a.jpg"))) r.W.Undo();
        Assert.Equal("Could not undo: Windows kept its files open, so they could not be moved. Close anything using it and try again.", r.Told);
        r.CodeOnlyInTheLog("undo: a not put back");
    }

    [Fact]
    public void A_change_that_is_not_saved_works_now_and_is_told_until_one_is()
    {
        using var r = new Rig();
        using (Hold(r.Library)) r.W.Set("b");
        Assert.Equal("b", r.W.Show.Tiles.Single(t => t.Tick).Id);
        Assert.Equal("This change was not saved: Windows did not allow it. What you see now is forgotten when Mantle restarts.", r.W.Show.Warnings.Single());
        r.CodeOnlyInTheLog("saving library.json failed");
        r.W.Set("a");
        Assert.Empty(r.W.Show.Warnings);
    }

    [Fact]
    public void A_busy_library_file_at_the_start_is_told_and_the_code_is_only_logged()
    {
        FileStream? held = null;
        using var r = new Rig(k => { k.Seed(("a", "picture", "a.jpg")); held = File.Open(Path.Combine(k.LibDir, "library.json"), FileMode.Open, FileAccess.Read, FileShare.None); });
        using var _ = held;
        Assert.Equal("Library.json could not be read (another app is using it), so it was left as it is and nothing is saved over it.", r.W.Show.Warnings.Single());
        r.CodeOnlyInTheLog("reading library.json failed");
    }

    [Fact]
    public void A_picture_of_a_video_that_cannot_be_kept_is_only_logged()
    {
        using var r = new Rig();
        r.W.ThumbWanted += j => r.W.ThumbDone(j.Id, WallKit.Jpeg);
        string thumb = Path.Combine(r.K.LibDir, "v", "mantle-thumb.jpg");
        File.WriteAllBytes(thumb, WallKit.Jpeg);
        using (Hold(thumb)) r.W.Remove("b");          // any change reads again, and the video still wants its picture
        r.CodeOnlyInTheLog("saving a thumbnail failed");
        Assert.Equal("Removed \"Title b\".", r.Told);
    }

    [Theory]
    [InlineData("EPERM", "Windows did not allow it")]
    [InlineData("EPERM (after 5 tries)", "Windows did not allow it")]
    [InlineData("EBUSY (after 3 tries)", "another app is using it")]
    [InlineData("InvalidDataException (after 2 tries)", "Windows could not do it")]
    [InlineData("this run may not write (after the gate closed)", "this run may not write (after the gate closed)")]
    public void A_code_becomes_words_however_often_it_was_tried(string code, string words) => Assert.Equal(words, WallpaperPaths.Why(code));

    /// Kept as it is: the files are gone 20 s later whatever library.json says, so the record can outlive them.
    [Fact]
    public void One_removed_while_nothing_could_be_saved_comes_back_without_its_files_and_says_so()
    {
        using var r = new Rig();
        using (Hold(r.Library)) r.W.Remove("b");
        Assert.DoesNotContain(r.W.Show.Tiles, t => t.Id == "b");
        Assert.Contains("What you see now is forgotten when Mantle restarts.", r.W.Show.Warnings.Single());
        r.K.Fire(WallpaperRemoval.UndoTime);

        using var next = r.Window(r.Start());         // Mantle again
        var b = next.Show.Tiles.Single(t => t.Id == "b");
        Assert.Equal(("Its files were deleted from Mantle's wallpaper folder. Remove it, then add it again", true), (b.Line, b.Bad));
        next.Pick("b");
        Assert.False(next.Show.Details.Set!.Enabled);
        next.Set("b");
        Assert.Equal("Can't use \"Title b\": its files were deleted from Mantle's wallpaper folder. Remove it, then add it again.", next.Show.Notice!.Words);
        next.Remove("b");
        Assert.Equal(new[] { "a", "v" }, r.K.OnDisk()["items"]!.AsArray().Select(i => (string)i!["id"]!));
        WindowKit.Words(next);
    }
}
