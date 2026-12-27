using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Wallpapers;
using Xunit;

namespace Mantle.Core.Tests.Features.Wallpapers;

public class WallpaperAddTests
{
    static WallpaperAdded One(WallKit k, string? path) => Assert.Single(new WallpaperAdder(k.Lib, k.Log.Add).Add(new[] { path }));

    static void Refused(WallKit k, string? path, string why)
    {
        string[] before = WallKit.Tree(k.LibDir).Where(p => Path.GetFileName(p) != ".adding").ToArray();
        var r = One(k, path);
        Assert.False(r.Ok);
        Assert.Equal(why, r.Reason);
        Assert.Null(r.Id);
        Assert.Equal(0, k.Lib.Count);
        // Nothing of a refused one stays: at most the empty folder zips are unpacked in.
        Assert.Equal(before, WallKit.Tree(k.LibDir).Where(p => Path.GetFileName(p) != ".adding"));
    }

    [Fact]
    public void Every_refusal_before_the_disk_is_touched()
    {
        using var k = new WallKit();
        k.Lib.Load();
        foreach (var p in new[] { null, "", "C:\\a\0b", "C:\\" + new string('a', 1100) }) Refused(k, p, "that is not a file path");
        foreach (var p in new[] { @"\\pc\share\a.mp4", "//pc/share/a.mp4", @"\\?\C:\a.mp4" }) Refused(k, p, "files on a network share cannot be added; copy them to this PC first");
        foreach (var p in new[] { "a.mp4", @"..\a.mp4", @"C:a.mp4", "file:///C:/a.mp4", @"\a.mp4" }) Refused(k, p, "that is not a full path to a file on this PC");
        Refused(k, k.LibDir, "it is already inside Mantle's wallpaper folder");
        Refused(k, Path.Combine(k.LibDir.ToUpperInvariant(), "x", "a.jpg"), "it is already inside Mantle's wallpaper folder");
        Refused(k, k.Dir.Path, "that folder holds Mantle's own wallpaper folder, so it cannot be added");
    }

    [Fact]
    public void Every_refusal_after_looking_at_it()
    {
        using var k = new WallKit();
        k.Lib.Load();
        const string types = "is not a wallpaper Mantle can play: add a video (mp4, webm), a gif, a picture (jpg, png, webp), or a folder or .zip holding an HTML wallpaper";
        Refused(k, k.Dir.File("none.mp4"), "it does not exist (moved or deleted?)");
        Refused(k, k.Put("a.exe"), "\".exe\" " + types);
        Refused(k, k.Put("noext"), "\"no extension\" " + types);
        Refused(k, k.Put("empty.jpg", Array.Empty<byte>()), "it is an empty file");
        k.Put(@"plain\readme.txt");
        Refused(k, k.Dir.File("plain"), "it has no LivelyInfo.json, no index.html and no .html page, so it is not an HTML wallpaper");
        k.Put(@"two\a.html"); k.Put(@"two\b.htm");
        Refused(k, k.Dir.File("two"), "it has 2 .html files and no index.html or LivelyInfo.json, so there is no telling which one is the wallpaper");
        k.Dir.Write(@"bad\LivelyInfo.json", "{ nope");
        Assert.StartsWith("its LivelyInfo.json could not be read: it is not valid JSON", One(k, k.Dir.File("bad")).Reason);
        k.Dir.Write(@"list\LivelyInfo.json", "[]");
        Refused(k, k.Dir.File("list"), "its LivelyInfo.json could not be read: it is not a wallpaper's record");
        k.Dir.Write(@"app\LivelyInfo.json", "{\"Type\":0,\"FileName\":\"a.exe\"}");
        Refused(k, k.Dir.File("app"), "not imported: it is a Lively \"app\" wallpaper (an external program or stream), which only Lively can run");
        Refused(k, k.Zip("evil.zip", ("index.html", "x"), ("../e.html", "x")), "unzipping failed: a file in it has a name that does not stay inside the wallpaper's own folder");
        // A record in a zip may not point at a file elsewhere on this PC.
        string outside = k.Put("outside.mp4").Replace("\\", "\\\\");
        Refused(k, k.Zip("away.zip", ("LivelyInfo.json", $"{{\"Type\":7,\"FileName\":\"{outside}\"}}")), "its file is outside its own folder, so Mantle will not copy it");
    }

    [Theory]
    [InlineData("My Clip.MP4", "video", "added as a video wallpaper", false)]
    [InlineData("Loop.gif", "gif", "added as a GIF wallpaper", true)]
    [InlineData("Photo one.jpeg", "picture", "added as a picture wallpaper", true)]
    public void A_file_is_copied_in_with_its_name_as_the_title(string name, string type, string words, bool thumb)
    {
        using var k = new WallKit();
        k.Lib.Load();
        string src = k.Put(@"in\" + name);
        var r = One(k, src);
        Assert.True(r.Ok, r.Reason);
        Assert.Equal(words, r.Reason);
        var i = k.Lib.Get(r.Id)!;
        Assert.Equal((Path.GetFileNameWithoutExtension(name), type, name, "added", src), (i.Title, i.Type, i.Entry, i.OriginFrom, i.OriginPath));
        Assert.Equal(WallKit.Jpeg, File.ReadAllBytes(k.Lib.EntryPath(i)!));
        Assert.Equal(thumb, k.Lib.ThumbPath(i) != null);
        Assert.True(File.Exists(src));
        Assert.Equal(r.Id, (string)k.OnDisk()["items"]![0]!["id"]!);
        Assert.Equal("2026-03-04T12:00:00.000Z", i.AddedAt);
        Assert.Equal(new[] { "add: 1 added, 0 not added" }, k.Log);
    }

    [Fact]
    public void Web_wallpapers_come_from_a_folder_a_zip_and_a_folder_in_a_zip()
    {
        using var k = new WallKit();
        k.Lib.Load();
        k.Put(@"in\Rain\index.html"); k.Put(@"in\Rain\js\a.js"); k.Put(@"in\Rain\preview.png");
        var a = One(k, k.Dir.File(@"in\Rain") + "\\");
        Assert.Equal((true, "added as a web wallpaper", "Rain"), (a.Ok, a.Reason, a.Title));
        Assert.True(File.Exists(Path.Combine(k.LibDir, a.Id!, "js", "a.js")));
        Assert.EndsWith("preview.png", k.Lib.ThumbPath(k.Lib.Get(a.Id)!));
        var b = One(k, k.Zip(@"in\Waves.zip", ("deep/er/page.html", "x")));
        Assert.Equal((true, "added as a web wallpaper (it has no thumbnail picture)", "Waves"), (b.Ok, b.Reason, b.Title));
        Assert.Equal("page.html", k.Lib.Get(b.Id)!.Entry);
        var c = One(k, k.Zip(@"in\lively.zip", ("LivelyInfo.json", "{\"Title\":\"Sea\",\"Type\":1,\"FileName\":\"main.html\",\"Author\":\"Someone\",\"Thumbnail\":\"t.jpg\"}"), ("main.html", "x"), ("t.jpg", "x")));
        Assert.True(c.Ok, c.Reason);
        var sea = k.Lib.Get(c.Id)!;
        Assert.Equal(("Sea", "web", "main.html", "Someone", "t.jpg"), (sea.Title, sea.Type, sea.Entry, sea.Author, sea.Thumb));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(k.LibDir, ".adding")));
    }

    [Fact]
    public void A_batch_says_each_keeps_the_good_ones_and_stops_when_asked()
    {
        using var k = new WallKit();
        k.Lib.Load();
        string good = k.Put("a.jpg");
        var said = new List<WallpaperAdded>();
        var r = new WallpaperAdder(k.Lib).Add(new[] { k.Dir.File("no.jpg"), good, good }, said.Add, () => said.Count == 2);
        Assert.Equal(new[] { false, true }, r.Select(x => x.Ok));
        Assert.Equal(r, said);
        Assert.Equal(1, k.Lib.Count);
        var many = new WallpaperAdder(k.Lib).Add(Enumerable.Repeat<string?>("x", 101).ToArray());
        Assert.Equal(101, many.Count);
        Assert.Equal("only 100 can be added at once; the first 100 were added", many[0].Reason);
    }

    [Fact]
    public void One_that_cannot_be_saved_says_so()
    {
        using var k = new WallKit();
        k.Lib.Load();
        string pic = k.Put("a.jpg");
        Directory.CreateDirectory(k.Lib.File);   // library.json cannot be written: a folder has its name
        var r = One(k, pic);
        Assert.Contains("this change was not saved", r.Reason);
    }
}
