using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Mantle.Core.Data;
using Mantle.Core.Features.Wallpapers;
using Xunit;
using Player = Mantle.Core.Features.Wallpapers.Wallpapers;

namespace Mantle.Core.Tests.Features.Wallpapers;

/// What is kept in the library's folder, what comes over from Lively, and what the built-in photos and look sync are told.
public class WallpaperKeptTests
{
    static readonly string Photos = Path.Combine(WallKit.RepoRoot(), "assets", "backgrounds");
    static Player Make(WallKit k, string? presets = null, Action<string>? log = null) => new(new WallpapersOptions {
        Dir = k.LibDir, Files = k.Safe, PresetsDir = presets ?? Photos, LivelyRoot = k.Lively, OwnPid = 7, Log = log ?? k.Log.Add, Now = () => k.Clock, Later = k.Later, Sleep = _ => { },
    });
    static string[] Keys(JsonNode? o) => ((JsonObject)o!).Select(p => p.Key).OrderBy(x => x, StringComparer.Ordinal).ToArray();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateHardLinkW(string made, string of, IntPtr none);

    // ---- the library's file ----

    [Fact]
    public void The_library_file_and_its_records_have_the_shape_Electron_Mantle_reads()
    {
        using var k = new WallKit();
        k.LivelyItem("aaa", """{ "Title": "Sea", "Type": 7, "FileName": "s.mp4", "Desc": "d", "Author": "w", "Arguments": "--x" }""", "s.mp4");
        string pic = k.Put("new.jpg");
        var w = Make(k);
        Assert.True(w.Start());
        w.Import();
        Assert.True(w.Add(new[] { pic })[0].Ok);
        w.SetPaused(true);
        var d = k.OnDisk();
        Assert.Equal(new[] { "items", "lively", "removed", "selected", "userPaused", "version" }, Keys(d));
        Assert.Equal((1, "aaa", true), ((int)d["version"]!, (string)d["selected"]!, (bool)d["userPaused"]!));
        var items = d["items"]!.AsArray();
        Assert.Equal(2, items.Count);
        foreach (var i in items) Assert.Equal(new[] { "addedAt", "args", "author", "desc", "entry", "id", "origin", "preview", "thumb", "title", "type", "values" }, Keys(i));
        Assert.Equal(("lively", "aaa", k.Dir.File(@"lively\Library\wallpapers\aaa")), ((string)items[0]!["origin"]!["from"]!, (string)items[0]!["origin"]!["livelyId"]!, (string)items[0]!["origin"]!["path"]!));
        Assert.Equal(("added", pic), ((string)items[1]!["origin"]!["from"]!, (string)items[1]!["origin"]!["path"]!));
        // Each has its own folder beside the file.
        Assert.All(items, i => Assert.True(File.Exists(Path.Combine(k.LibDir, (string)i!["id"]!, (string)i["entry"]!))));
        Assert.True(w.ThumbFailed("aaa", "no decoder").Ok);
        Assert.Contains("no decoder", (string)k.OnDisk()["items"]![0]!["error"]!);
    }

    /// A second name for the same file on the disk keeps the old words only if the new ones came in a new file put in its place.
    [Fact]
    public void The_library_file_is_replaced_whole_never_written_over()
    {
        using var k = new WallKit();
        k.Seed(("a", "video", "a.mp4"), ("b", "picture", "b.jpg"));
        k.Lib.Load();
        string other = k.Dir.File("second-name.json"), before = File.ReadAllText(k.Lib.File);
        Assert.True(CreateHardLinkW(other, k.Lib.File, IntPtr.Zero));
        Assert.Null(k.Lib.Change(d => d["selected"] = "b"));
        Assert.Equal("b", (string)k.OnDisk()["selected"]!);
        Assert.Equal(before, File.ReadAllText(other));
        Assert.Equal(new[] { "library.json" }, Directory.GetFiles(k.LibDir).Select(Path.GetFileName));
    }

    [Fact]
    public void Wallpapers_keep_nothing_among_Mantles_settings()
    {
        Assert.DoesNotContain(SettingsKeys.All, r => r.Key.StartsWith("wallpaper", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(new[] { "selected" }, SettingsKeys.In(@"wallpapers\library.json").Select(r => r.Key));
    }

    // ---- adding ----

    [Fact]
    public void Every_kind_of_file_it_knows_is_added_and_kept_one_by_one()
    {
        using var k = new WallKit();
        k.Lib.Load();
        var kinds = new (string Type, string Exts)[] { ("video", "mp4 m4v webm ogv mov mkv"), ("gif", "gif"), ("picture", "jpg jpeg png webp bmp avif") }
            .SelectMany(t => t.Exts.Split(' ').Select(e => (Ext: e, t.Type))).ToArray();
        var kept = new List<int>();
        var r = new WallpaperAdder(k.Lib).Add(kinds.Select(t => (string?)k.Put($@"in\one.{t.Ext}")).ToArray(), _ => kept.Add(k.OnDisk()["items"]!.AsArray().Count));
        Assert.All(r, x => Assert.True(x.Ok, x.Reason));
        Assert.Equal(kinds.Select(t => t.Type), r.Select(x => k.Lib.Get(x.Id)!.Type));
        Assert.Equal(Enumerable.Range(1, kinds.Length), kept);   // an app that ends in the middle keeps what it had
    }

    [Theory]
    [InlineData("thumbnail.jpg", true)] [InlineData("Lively_T.png", true)] [InlineData("preview.webp", true)] [InlineData("thumb.gif", true)] [InlineData("thumb.jpeg", true)]
    [InlineData("picture.jpg", false)] [InlineData("preview.mp4", false)] [InlineData("thumbs.png", false)]
    public void A_pages_small_picture_is_found_by_its_name(string file, bool found)
    {
        using var k = new WallKit();
        k.Lib.Load();
        k.Put(@"in\Rain\index.html"); k.Put(@"in\Rain\" + file);
        var r = new WallpaperAdder(k.Lib).Add(new[] { k.Dir.File(@"in\Rain") })[0];
        Assert.Equal((true, "added as a web wallpaper" + (found ? "" : " (it has no thumbnail picture)")), (r.Ok, r.Reason));
        Assert.Equal(found ? file : null, Path.GetFileName(k.Lib.ThumbPath(k.Lib.Get(r.Id)!)));
    }

    [Fact]
    public void Why_a_video_cannot_be_played_is_kept_and_has_an_end()
    {
        using var k = new WallKit();
        k.Seed(("a", "video", "a.mp4"));
        var w = Make(k);
        w.Start();
        Assert.True(w.ThumbFailed("a", new string('x', 900)).Ok);
        string words = "Mantle can't play this video: " + new string('x', 300);
        Assert.Equal((false, words), (w.Cards()[0].Health.Ok, w.Cards()[0].Health.Reason));
        var again = Make(k);
        again.Start();
        Assert.Equal(words, again.Cards()[0].Health.Reason);
    }

    // ---- the cards ----

    [Fact]
    public void A_card_says_where_it_came_from()
    {
        using var k = new WallKit();
        k.LivelyItem("aaa", """{ "Title": "Sea", "Type": 1, "FileName": "i.html", "Desc": "Slow waves", "Author": "A. Person", "Arguments": "--system-information" }""", "i.html", "LivelyProperties.json");
        k.Dir.Write(@"lively\Library\wallpapers\aaa\LivelyProperties.json", """{ "speed": { "type": "slider", "value": 1, "min": 0, "max": 4 } }""");
        k.Clock = new DateTimeOffset(2026, 3, 5, 0, 30, 0, TimeSpan.Zero);   // another day than here, west of Greenwich
        var w = Make(k);
        w.Start();
        w.Import();
        string id = w.Add(new[] { k.Put("Lake.png") })[0].Id!;
        var c = w.Cards();
        Assert.Equal(("Imported from Lively", "Web", "Slow waves", "A. Person", true, true, true), (c[0].Origin, c[0].TypeLabel, c[0].Desc, c[0].Author, c[0].HasProps, c[0].SysInfo, c[0].Selected));
        string day = k.Clock.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Assert.Equal((id, "Added " + day, "Picture", "Lake", true, false, false), (c[1].Id, c[1].Origin, c[1].TypeLabel, c[1].Title, c[1].HasProps, c[1].SysInfo, c[1].Selected));
        Assert.Equal(Path.Combine(k.LibDir, id, "Lake.png"), c[1].Thumb);
    }

    [Fact]
    public void Four_hundred_wallpapers_are_listed_in_under_a_second()
    {
        using var k = new WallKit();
        k.Seed(Enumerable.Range(0, 420).Select(i => i % 10 == 0 ? ($"w{i}", "web", "index.html") : i % 2 == 0 ? ($"v{i}", "video", "v.mp4") : ($"p{i}", "picture", "p.jpg")).ToArray());
        for (int i = 0; i < 420; i += 20) k.Dir.Write($@"library\w{i}\LivelyProperties.json", """{ "speed": { "type": "slider", "value": 1, "min": 0, "max": 4 } }""");
        var w = Make(k);
        w.Start();
        var best = TimeSpan.MaxValue;
        for (int i = 0; i < 3; i++) {   // the best of three: another program may be busy
            var t = Stopwatch.StartNew();
            var c = w.Cards();
            if (t.Elapsed < best) best = t.Elapsed;
            Assert.Equal((420, 399), (c.Count, c.Count(x => x.HasProps)));   // all but the 21 pages without a settings file
        }
        Assert.True(best < TimeSpan.FromSeconds(1), $"listing took {best.TotalMilliseconds:0} ms");
    }

    // ---- look sync ----

    [Fact]
    public void Look_sync_is_told_the_pick_its_file_and_how_it_is()
    {
        using var k = new WallKit();
        k.Seed(("a", "picture", "a.jpg"), ("w", "web", "index.html"));
        var w = Make(k);
        Assert.Equal((null, "the wallpaper library has not loaded yet"), w.Current());
        w.Start();
        string file = Path.Combine(k.LibDir, "a", "a.jpg");
        Assert.Equal((new WallpaperCurrent("a", "Title a", "picture", file, file, null, true, ""), ""), w.Current());
        w.Status("a", "error", "it is damaged");
        Assert.Equal(("error", "it is damaged"), (w.Current().Item!.State, w.Current().Item!.Reason));
        w.Set("w");
        Assert.Equal(new WallpaperCurrent("w", "Title w", "web", null, null, null, true, ""), w.Current().Item);   // a page has no picture to share
        w.Set("builtin:stone");
        var p = w.Current().Item!;
        Assert.Equal(("builtin:stone", "Stone summit", "builtin", true), (p.Id, p.Title, p.Type, p.Ok));
        Assert.Equal((Path.Combine(Photos, "stone.jpg"), true), (p.File, File.Exists(p.Thumb)));
    }

    // ---- Lively ----

    [Theory]
    [InlineData(7, "video")] [InlineData(8, "gif")] [InlineData(11, "picture")] [InlineData(1, "web")] [InlineData(2, "web")]
    [InlineData(0, "app")] [InlineData(3, "url")] [InlineData(4, "bizhawk")] [InlineData(5, "unity")] [InlineData(6, "godot")] [InlineData(9, "unityaudio")] [InlineData(10, "videostream")]
    public void Of_Livelys_kinds_five_are_copied_and_seven_are_named(int type, string name)
    {
        using var k = new WallKit();
        k.LivelyItem("one", $$"""{ "Type": {{type}}, "FileName": "x.bin" }""", "x.bin");
        k.Lib.Load();
        var line = new LivelyLibrary(k.Lively).Import(k.Lib).Lines.Single();
        if (type is 1 or 2 or 7 or 8 or 11) Assert.Equal((true, name), (line.Ok, k.Lib.Get("one")!.Type));
        else Assert.Equal((false, $"not imported: it is a Lively \"{name}\" wallpaper (an external program or stream), which only Lively can run"), (line.Ok, line.Reason));
    }

    [Fact]
    public void Livelys_files_are_read_the_way_it_writes_them_and_an_odd_folder_name_gets_a_lasting_id()
    {
        using var k = new WallKit();
        const string odd = "Mój las 2";
        k.Put($@"lively\Library\SaveData\wptmp\{odd}\s.mp4");
        k.Dir.Write($@"lively\Library\SaveData\wptmp\{odd}\LivelyInfo.json", "\uFEFF{ // its record\n \"Title\": \"Woods\", /* 7 = video */ \"Type\": 7, \"FileName\": \"s.mp4\", }");
        k.LivelyItem("ABC.def", """{ "Type": 1, "FileName": "i.html" }""", "i.html");
        k.Lib.Load();
        var r = new LivelyLibrary(k.Lively).Import(k.Lib);
        Assert.True(r.Ok, string.Join("; ", r.Lines.Select(l => l.Reason)));
        Assert.Equal("abc.def", r.Lines[1].Id);
        Assert.Matches("^l[0-9a-f]{12}$", r.Lines[0].Id);
        Assert.Equal("Woods", k.Lib.Get(r.Lines[0].Id)!.Title);
        // Asked again after a restart, it is the same one, not a second.
        var later = new WallpaperLibrary(k.LibDir, k.Files, () => k.Clock, WallpaperPresets.IsId);
        later.Load();
        Assert.All(new LivelyLibrary(k.Lively).Import(later).Lines, l => Assert.Equal("already in the library; left as it is", l.Reason));
        Assert.Equal(2, later.Count);
    }

    [Fact]
    public void With_nothing_picked_in_Lively_the_first_that_can_play_is_picked_and_each_copy_is_kept()
    {
        using var k = new WallKit();
        k.Seed(("a", "video", "a.mp4"));
        var d = k.OnDisk();
        d["selected"] = null;
        k.SeedJson(d);
        File.Delete(k.Dir.File(@"library\a\a.mp4"));
        k.LivelyItem("bbb", """{ "Type": 11, "FileName": "b.jpg" }""", "b.jpg");
        k.LivelyItem("ccc", """{ "Type": 11, "FileName": "c.jpg" }""", "c.jpg");
        k.Lib.Load();
        var kept = new List<int>();
        Assert.True(new LivelyLibrary(k.Lively).Import(k.Lib, each: (_, _, _) => kept.Add(k.OnDisk()["items"]!.AsArray().Count)).Ok);
        Assert.Equal(new[] { 2, 3 }, kept);
        Assert.Equal("bbb", (string)k.OnDisk()["selected"]!);
    }

    [Fact]
    public void An_import_that_breaks_is_kept_with_its_reason_and_tried_again_at_the_next_start()
    {
        using var k = new WallKit();
        k.LivelyItem("aaa", """{ "Type": 11, "FileName": "a.jpg" }""", "a.jpg");
        var w = Make(k, log: s => { if (s.StartsWith("  1/")) throw new InvalidOperationException("made up"); });
        Assert.True(w.Start());
        var r = w.Import();
        Assert.False(r.Ok);
        Assert.StartsWith("the import failed: ", r.Reason);
        Assert.Equal(r.Reason, (string)k.OnDisk()["lively"]!["report"]!["reason"]!);
        var next = Make(k);
        Assert.True(next.Start(), "the next start does not ask for the import again");
        Assert.True(next.Import().Ok);
        Assert.False(Make(k).Start(), "a finished import is asked for again");
    }

    /// Lively keeps running if he leaves it: Mantle only reads its files.
    [Fact]
    public void Nothing_here_looks_for_or_ends_another_program()
    {
        string src = Path.Combine(WallKit.RepoRoot(), "native", "src");
        var files = new[] { @"Mantle.Core\Features\Wallpapers", @"Mantle.App\Features\Wallpapers", @"Mantle.App\Surfaces\Wallpapers" }
            .SelectMany(d => Directory.GetFiles(Path.Combine(src, d), "*.cs", SearchOption.AllDirectories)).ToArray();
        Assert.True(files.Length > 20);
        foreach (var f in files) {
            string code = File.ReadAllText(f);
            foreach (var bad in new[] { "GetProcessesByName", "GetProcesses(", ".Kill(", "TerminateProcess", "livelywpf", "Lively.exe" })
                Assert.False(code.Contains(bad, StringComparison.OrdinalIgnoreCase), $"{Path.GetFileName(f)} has {bad}");
        }
    }

    // ---- the built-in photos ----

    [Fact]
    public void Every_photographer_is_credited_and_the_ten_kinds_are_in_order()
    {
        var p = WallpaperPresets.Load(Photos);
        Assert.Equal(10, p.Categories.Count);
        Assert.Equal(p.Items.Select(i => i.Category).Distinct(), p.Categories);
        string credits = File.ReadAllText(Path.Combine(Photos, "CREDITS.md"));
        Assert.All(p.Items, i => Assert.Contains(i.Credit, credits));
    }

    [Fact]
    public void A_line_of_the_list_is_cut_to_length_and_what_is_not_a_photo_says_so()
    {
        using var k = new WallKit();
        string dir = k.Dir.File("bg");
        k.Put(@"bg\one.jpg");
        Directory.CreateDirectory(Path.Combine(dir, "two.jpg"));
        k.Dir.Write(@"bg\catalog.json", new JsonArray(
            new JsonObject { ["file"] = "one.jpg", ["title"] = new string('t', 200), ["category"] = new string('c', 90), ["credit"] = new string('p', 200), ["url"] = "http://plain.test/" },
            new JsonObject { ["file"] = "two.jpg", ["title"] = "Two" }).ToJsonString());
        var one = WallpaperPresets.Load(dir).Items[0];
        Assert.Equal((120, 40, 120, ""), (one.Title.Length, one.Category.Length, one.Credit.Length, one.CreditUrl));
        var w = Make(k, dir);
        w.Start();
        Assert.Equal("\"Two\" cannot play: its photo \"two.jpg\" is not a file", w.Set("builtin:two").Reason);
        Assert.Equal((null, "\"Two\" has no photo page in Mantle's list"), w.CreditPage("builtin:two"));
    }

    [Fact]
    public void A_built_in_pick_survives_a_restart_and_is_never_copied_removed_or_changed()
    {
        using var k = new WallKit();
        k.Seed(("a", "picture", "a.jpg"));
        var w = Make(k);
        w.Start();
        string[] before = WallKit.Tree(k.LibDir);
        Assert.True(w.Set("builtin:stone").Ok);
        const string no = "\"Stone summit\" is one of Mantle's built-in wallpapers: it cannot be removed or changed, only picked";
        Assert.Equal((no, no), (w.Remove("builtin:stone").Reason, w.SetProp("builtin:stone", "speed", 2).Reason));
        Assert.Equal(before, WallKit.Tree(k.LibDir));
        var again = Make(k);
        again.Start();
        var d = again.Desktop();
        Assert.Equal((true, "builtin:stone", Path.Combine(Photos, "stone.jpg"), true), (d.Ok, d.Item!.Id, d.Item.File, d.Item.Look == WallpaperLook.Plain));
        Assert.Equal(new[] { "a" }, again.Cards().Select(c => c.Id));
    }

    [Fact]
    public void A_start_without_the_photos_says_so_in_the_log()
    {
        using var k = new WallKit();
        var w = Make(k, k.Dir.File("nothing-here"));
        w.Start();
        Assert.Contains(k.Log, l => l.StartsWith("built-in wallpapers unavailable: the list of built-in wallpapers (catalog.json) is missing from this copy of Mantle"));
        k.Log.Clear();
        Make(k).Start();
        Assert.Contains("built-in wallpapers: 23", k.Log);
    }
}
