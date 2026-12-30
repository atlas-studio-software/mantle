using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Data;
using Mantle.Core.Features.Wallpapers;
using Xunit;

namespace Mantle.Core.Tests.Features.Wallpapers;

public class LivelyLibraryTests
{
    static LivelyLibrary Of(WallKit k) => new(k.Lively);
    static LivelyLine Line(LivelyReport r, string id) => r.Lines.First(l => l.Id == id);

    [Fact]
    public void The_rules_come_from_his_settings()
    {
        using var k = new WallKit();
        var none = Of(k);
        var d = none.ReadRules();
        Assert.Equal(WallpaperRules.Defaults, d);
        Assert.Equal(("pause", "ignore", "ignore", "pause", "ignore", "foreground", 1d, false), (d.Fullscreen, d.Focus, d.Battery, d.Remote, d.PowerSave, d.Algorithm, d.InputForward, d.FromLively));
        Assert.StartsWith("Lively Wallpaper is not installed", none.SettingsReason);
        k.Dir.Write(@"lively\Settings.json", "[]");
        var l = Of(k);
        Assert.Equal(WallpaperRules.Defaults, l.ReadRules());
        Assert.StartsWith("Lively's Settings.json could not be read: ", l.SettingsReason);
        k.Dir.Write(@"lively\Settings.json", """{ "AppFullscreenPause": 1, "AppFocusPause": 0, "BatteryPause": 2, "RemoteDesktopPause": 1, "PowerSaveModePause": 0, "ProcessMonitorAlgorithm": 3, "InputForward": 0, "AudioVolumeGlobal": 35, "AudioOnlyOnDesktop": true }""");
        k.Dir.Write(@"lively\AppRules.json", """[{ "AppName": "player", "Rule": 2 }, { "AppName": "", "Rule": 1 }, { "AppName": "odd", "Rule": 9 }]""");
        var r = l.ReadRules();
        Assert.Equal("", l.SettingsReason);
        Assert.Equal(("ignore", "pause", "kill", "ignore", "pause", "grid", true, 0d, 35d, true),
            (r.Fullscreen, r.Focus, r.Battery, r.Remote, r.PowerSave, r.Algorithm, r.FromLively, r.InputForward, r.SoundVolume!.Value, r.SoundOnlyOnDesktop));
        Assert.Equal(new[] { "player:kill", "odd:pause" }, r.Apps.Select(a => a.Key + ":" + a.Value));
    }

    static void Three(WallKit k)
    {
        k.LivelyItem("aaa", """{ "Title": "sea-waves-moewalls-com", "Type": 7, "FileName": "sea.mp4", "Desc": "d", "Author": "w" }""", "sea.mp4");
        k.LivelyItem("bbb", """{ "Title": "Night", "Type": 11, "FileName": "n.png", "Thumbnail": "t.jpg" }""", "n.png", "t.jpg");
        k.LivelyItem("ccc", """{ "Title": "Rain", "Type": 1, "FileName": "index.html", "Arguments": "--system-information" }""", "index.html", @"js\a.js");
        k.Dir.Write(@"lively\WallpaperLayout.json", new JsonArray(new JsonObject { ["LivelyInfoPath"] = k.Dir.File(@"lively\Library\wallpapers\bbb") }).ToJsonString());
        k.Dir.Write(@"lively\Library\SaveData\wpdata\aaa\1\LivelyProperties.json", """{ "speed": { "value": 2 }, "odd": 1 }""");
    }

    [Fact]
    public void An_import_copies_all_with_the_one_on_the_desktop_first()
    {
        using var k = new WallKit();
        Three(k);
        string[] theirs = WallKit.Tree(k.Lively);
        k.Lib.Load();
        var steps = new List<string>();
        var r = Of(k).Import(k.Lib, each: (n, of, l) => steps.Add($"{n}/{of} {l.Id}"));
        Assert.True(r.Ok, r.Reason);
        Assert.Equal("3 of 3 in the library", r.Reason);
        Assert.Equal(new[] { "1/3 bbb", "2/3 aaa", "3/3 ccc" }, steps);
        Assert.Equal("bbb", k.Lib.Selected);
        Assert.Equal("copied", Line(r, "bbb").Reason);
        Assert.Equal("copied; no thumbnail yet, one is made from the video when the Wallpapers window opens", Line(r, "aaa").Reason);
        var sea = k.Lib.Get("aaa")!;
        Assert.Equal(("Sea waves", "video", "sea.mp4", "lively", "w"), (sea.Title, sea.Type, sea.Entry, sea.OriginFrom, sea.Author));
        Assert.Equal("{\"speed\":2}", k.OnDisk()["items"]![1]!["values"]!.ToJsonString());
        Assert.True(File.Exists(k.Dir.File(@"library\ccc\js\a.js")));
        Assert.True(LivelyLibrary.Imported(k.Lib));
        Assert.Equal(r.Reason, LivelyLibrary.LastReport(k.Lib)!.Reason);
        Assert.Equal(r.Lines, LivelyLibrary.LastReport(k.Lib)!.Lines);
        Assert.Equal(theirs, WallKit.Tree(k.Lively));   // Lively's own folder is only read
    }

    [Fact]
    public void A_second_import_leaves_his_alone_and_brings_back_only_when_asked()
    {
        using var k = new WallKit();
        Three(k);
        k.Lib.Load();
        Of(k).Import(k.Lib);
        k.Lib.Change(_ => k.Lib.Live("bbb")!["title"] = "Mine now");
        new WallpaperRemoval(k.Lib, null, k.Later).Remove("ccc");
        var r = Of(k).Import(k.Lib);
        Assert.Equal("already in the library; left as it is", Line(r, "bbb").Reason);
        Assert.Equal("Mine now", k.Lib.Get("bbb")!.Title);
        Assert.Equal((true, true, "you removed it from Mantle, so it was not copied again"), (Line(r, "ccc").Ok, Line(r, "ccc").Skipped, Line(r, "ccc").Reason));
        Assert.Equal("2 of 3 in the library", r.Reason);
        Assert.True(Of(k).Import(k.Lib, force: true).Ok);
        Assert.NotNull(k.Lib.Get("ccc"));
        Assert.Empty(k.OnDisk()["removed"]!.AsArray());
    }

    [Fact]
    public void What_cannot_be_copied_is_said_one_by_one()
    {
        using var k = new WallKit();
        k.LivelyItem("app", """{ "Type": 0, "FileName": "a.exe" }""", "a.exe");
        k.LivelyItem("lines", """{ "Type": 10, "FileName": "x" }""");
        k.LivelyItem("untyped", """{ "FileName": "x" }""");
        k.LivelyItem("up", """{ "Type": 1, "FileName": "../app/a.exe" }""");
        k.LivelyItem("net", """{ "Type": 7, "FileName": "\\\\pc\\share\\a.mp4" }""");
        k.LivelyItem("dev", """{ "Type": 7, "FileName": "\\\\?\\C:\\a.mp4" }""");
        k.LivelyItem("gone", """{ "Type": 7, "FileName": "a.mp4" }""");
        k.LivelyItem("away", new JsonObject { ["Type"] = 7, ["FileName"] = k.Dir.File("nowhere.mp4") }.ToJsonString());
        k.LivelyItem("bad", "{ nope");
        Directory.CreateDirectory(k.Dir.File(@"lively\Library\wallpapers\empty"));
        k.Lib.Load();
        var r = Of(k).Import(k.Lib);
        Assert.Equal((false, "10 of 10 could not be imported"), (r.Ok, r.Reason));
        Assert.StartsWith("not imported: it is a Lively \"app\" wallpaper", Line(r, "app").Reason);
        Assert.EndsWith("which only Lively can run", Line(r, "lines").Reason);
        Assert.Contains("type unknown", Line(r, "untyped").Reason);
        Assert.Equal("its page is outside its own folder, so Mantle will not copy it", Line(r, "up").Reason);
        foreach (var id in new[] { "net", "dev" }) Assert.Equal("its file is outside its own folder, so Mantle will not copy it", Line(r, id).Reason);
        Assert.StartsWith("its file \"a.mp4\" is missing from ", Line(r, "gone").Reason);
        Assert.EndsWith("nowhere.mp4 no longer exists", Line(r, "away").Reason);
        Assert.StartsWith("its LivelyInfo.json could not be read: it is not valid JSON", Line(r, "bad").Reason);
        Assert.Equal("the folder has no LivelyInfo.json, so Lively itself could not have loaded it", Line(r, "empty").Reason);
        Assert.Equal(0, k.Lib.Count);
        Assert.Empty(Directory.GetDirectories(k.LibDir));
    }

    [Fact]
    public void A_file_elsewhere_on_this_pc_is_copied_in_and_a_link_is_not()
    {
        using var k = new WallKit();
        string mine = k.Put(@"videos\clip.mp4");
        k.LivelyItem("away", new JsonObject { ["Title"] = "Clip", ["Type"] = 7, ["FileName"] = mine }.ToJsonString());
        string dir = k.LivelyItem("linked", """{ "Type": 7, "FileName": "in/clip.mp4" }""");
        WallKit.Junction(Path.Combine(dir, "in"), k.Dir.File("videos"));
        k.Lib.Load();
        var r = Of(k).Import(k.Lib);
        Assert.True(Line(r, "away").Ok);
        Assert.Equal("clip.mp4", k.Lib.Get("away")!.Entry);
        Assert.True(File.Exists(mine));
        Assert.False(Line(r, "linked").Ok);
        Assert.False(Directory.Exists(k.Dir.File(@"library\linked")));
    }

    [Fact]
    public void Stopping_keeps_what_came_and_asks_again_next_time()
    {
        using var k = new WallKit();
        Three(k);
        k.Lib.Load();
        int n = 0;
        var r = Of(k).Import(k.Lib, stop: () => n >= 1, each: (d, _, _) => n = d);
        Assert.Equal((false, "the import was stopped after 1 of 3", 1), (r.Ok, r.Reason, k.Lib.Count));
        Assert.False(LivelyLibrary.Imported(k.Lib));
        Assert.Equal("Lively Wallpaper is not installed for this user, so there was nothing to import", new LivelyLibrary(null).Import(k.Lib).Reason);
    }

    [Theory]
    [InlineData("sea-waves-moewalls-com", "Sea waves")]
    [InlineData("red_car-1920x1080", "Red car")]
    [InlineData("red-car-ezgif.com-resize", "Red car")]
    [InlineData("My own - title", "My own - title")]
    [InlineData("plain", "plain")]
    [InlineData("---", "---")]
    [InlineData("", "")]
    public void Download_names_become_titles(string raw, string title) => Assert.Equal(title, LivelyLibrary.TidyTitle(raw));
}
