using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Data;
using Mantle.Core.Features.Wallpapers;
using Xunit;

namespace Mantle.Core.Tests.Features.Wallpapers;

public class WallpaperLibraryTests
{
    [Fact]
    public void Keys_it_does_not_know_stay_in_the_file_through_every_change()
    {
        using var k = new WallKit();
        k.Seed(("m1", "picture", "a.jpg"), ("m2", "video", "b.mp4"));
        var o = k.OnDisk();
        o["future"] = new JsonObject { ["x"] = 1 };
        o["items"]![0]!["rating"] = 5;
        k.SeedJson(o);
        k.Lib.Load();
        Assert.Equal("", k.Lib.LoadError);
        Assert.Null(k.Lib.SetError("m1", "bad"));
        Assert.Null(k.Lib.Change(d => d["selected"] = "m2"));
        o = k.OnDisk();
        Assert.Equal(1, (int)o["future"]!["x"]!);
        Assert.Equal(5, (int)o["items"]![0]!["rating"]!);
        Assert.Equal("bad", (string)o["items"]![0]!["error"]!);
        Assert.Equal("m2", (string)o["selected"]!);
        Assert.Equal("bad", k.Lib.Health(k.Lib.Get("m1")).Reason);
        // What is handed out is a copy.
        k.Lib.Get("m1")!.Json["title"] = "changed";
        Assert.Equal("Title m1", k.Lib.Get("m1")!.Title);
    }

    [Theory]
    [InlineData("{ not json", "it is not valid JSON")]
    [InlineData("{\"version\":1}", "it has no items list")]
    [InlineData("[]", "it has no items list")]
    public void A_damaged_file_is_moved_aside_and_said(string text, string why)
    {
        using var k = new WallKit();
        k.Dir.Write(@"library\library.json", text);
        k.Lib.Load();
        string aside = "library.json.broken-" + k.Clock.ToUnixTimeMilliseconds();
        Assert.Contains(why, k.Lib.LoadError);
        Assert.EndsWith($"it was moved aside to {aside} and the library rebuilt", k.Lib.LoadError);
        Assert.Equal(text, File.ReadAllText(Path.Combine(k.LibDir, aside)));
        Assert.Equal(0, k.Lib.Count);
        Assert.Null(k.Lib.Save());
        Assert.True(File.Exists(k.Lib.File));
    }

    [Fact]
    public void A_busy_file_is_left_alone_and_nothing_is_added_removed_or_saved()
    {
        using var k = new WallKit();
        k.Seed(("m1", "picture", "a.jpg"));
        string before = File.ReadAllText(k.Lib.File), pic = k.Put("new.png");
        using (File.Open(k.Lib.File, FileMode.Open, FileAccess.Read, FileShare.None)) k.Lib.Load();
        Assert.Contains("another app is using it", k.Lib.LoadError);
        Assert.EndsWith("so it was left as it is and nothing is saved over it", k.Lib.LoadError);
        Assert.Equal(k.Lib.LoadError, k.Lib.Save());
        string[] tree = WallKit.Tree(k.LibDir);
        Assert.StartsWith("it was not added: library.json could not be read", new WallpaperAdder(k.Lib).Add(new[] { pic })[0].Reason);
        Assert.StartsWith("it was not removed: library.json could not be read", new WallpaperRemoval(k.Lib).Remove("m1"));
        k.LivelyItem("one", "{\"Title\":\"One\",\"Type\":7,\"FileName\":\"a.mp4\"}", "a.mp4");
        Assert.StartsWith("nothing was imported: library.json could not be read", new LivelyLibrary(k.Lively).Import(k.Lib).Reason);
        Assert.Equal(tree, WallKit.Tree(k.LibDir));
        Assert.Equal(before, File.ReadAllText(k.Lib.File));
        k.Lib.Load();   // free again
        Assert.Equal("", k.Lib.LoadError);
        Assert.Equal(1, k.Lib.Count);
        Assert.Null(k.Lib.Save());
    }

    [Fact]
    public void Damaged_records_and_a_second_one_with_the_same_id_are_left_out_and_a_lost_pick_is_cleared()
    {
        using var k = new WallKit();
        k.SeedJson(JsonNode.Parse("{\"selected\":\"gone\",\"items\":[{\"id\":\"a\"},5,null,{\"id\":\"..\"},{\"id\":\"A\"},{\"id\":\"b\"}]}")!);
        k.Lib.Load();
        Assert.Equal(new[] { "a", "b" }, k.Lib.Items.Select(i => i.Id));
        Assert.Equal("4 wallpaper records were damaged in library.json and left out", k.Lib.LoadError);
        Assert.Null(k.Lib.Selected);
        k.SeedJson(JsonNode.Parse("{\"selected\":\"builtin:stone\",\"items\":[5]}")!);
        k.Lib.Load();
        Assert.Equal("1 wallpaper record was damaged in library.json and left out", k.Lib.LoadError);
        Assert.Equal("builtin:stone", k.Lib.Selected);
    }

    [Fact]
    public void Health_says_what_is_wrong_and_never_leaves_the_folder()
    {
        using var k = new WallKit();
        k.Seed(("ok", "picture", "a.jpg"), ("lost", "picture", "a.jpg"), ("nodir", "video", "a.mp4"), ("out", "picture", "a.jpg"), ("odd", "picture", "a.jpg"));
        File.Delete(k.Dir.File(@"library\lost\a.jpg"));
        Directory.Delete(k.Dir.File(@"library\nodir"), true);
        var o = k.OnDisk();
        o["items"]![3]!["entry"] = "../ok/a.jpg"; o["items"]![3]!["thumb"] = "../ok/a.jpg";
        o["items"]![4]!["type"] = null;
        k.SeedJson(o);
        k.Lib.Load();
        string Why(string id) => k.Lib.Health(k.Lib.Get(id)).Reason;
        Assert.True(k.Lib.Health(k.Lib.Get("ok")).Ok);
        Assert.Equal("its file \"a.jpg\" is missing from Mantle's wallpaper folder. Remove it, then add it again", Why("lost"));
        Assert.Equal("its files were deleted from Mantle's wallpaper folder. Remove it, then add it again", Why("nodir"));
        Assert.Equal("its file is outside its own folder, so Mantle will not play it", Why("out"));
        Assert.Null(k.Lib.ThumbPath(k.Lib.Get("out")!));
        Assert.Equal("Mantle cannot play this kind of wallpaper", Why("odd"));
        Assert.Equal("no such wallpaper in the library", Why("nobody"));
    }

    [Fact]
    public void New_ids_meet_nothing_on_the_disk_and_leftovers_go_at_the_start()
    {
        using var k = new WallKit();
        k.Lib.Load();
        string id = k.Lib.NewId();
        Assert.Matches("^m[0-9a-z]+[0-9a-f]{6}$", id);
        Assert.NotEqual(id, k.Lib.NewId());
        k.Put(@"library\.removed\old-1\a.jpg");
        Assert.Null(k.Lib.PurgeLeftovers());
        Assert.False(Directory.Exists(k.Lib.RemovedRoot));
    }

    [Theory]
    [InlineData("abc-1_x", true)]
    [InlineData("", false)]
    [InlineData("..", false)]
    [InlineData(".removed", false)]
    [InlineData("a.", false)]
    [InlineData("a/b", false)]
    [InlineData("a\\b", false)]
    [InlineData("a:b", false)]
    [InlineData("a\n", false)]
    public void Only_a_plain_id_may_name_a_folder(string id, bool ok) => Assert.Equal(ok, WallpaperIds.Safe(id));

    [Theory]
    [InlineData("a.txt", true)]
    [InlineData("sub/a.txt", true)]
    [InlineData("..\\a.txt", false)]
    [InlineData("C:\\a.txt", false)]
    [InlineData("\\\\pc\\share\\a", false)]
    [InlineData("/a.txt", false)]
    [InlineData("", false)]
    public void A_name_in_a_record_stays_inside_its_folder(string rel, bool ok) => Assert.Equal(ok, WallpaperPaths.Resolve(@"C:\lib\one", rel) != null);

    [Fact]
    public void Comments_are_read_past_and_the_log_scrub_takes_paths_out()
    {
        Assert.Equal(1, (int)JsonNode.Parse(JsonWithComments.Strip("{ /* a */ \"x\": 1, // b\n \"u\": \"https://x.test/*no*/\" }"))!["x"]!);
        Assert.Contains("https://x.test/*no*/", JsonWithComments.Strip("{\"u\":\"https://x.test/*no*/\"}"));
        Assert.DoesNotContain("secret", WallpaperPaths.Scrub(@"could not open C:\Users\someone\secret.mp4"));
        Assert.DoesNotContain("secret", WallpaperPaths.Scrub("failed file:///C:/x/secret.mp4 now"));
    }
}
