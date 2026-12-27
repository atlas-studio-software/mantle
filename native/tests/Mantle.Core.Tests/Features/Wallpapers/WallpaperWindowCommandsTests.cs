using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Features.Wallpapers.Window;
using Mantle.Core.Lifecycle;
using Mantle.Core.Look;
using Xunit;
using Player = Mantle.Core.Features.Wallpapers.Wallpapers;

namespace Mantle.Core.Tests.Features.Wallpapers;

/// <summary>What the desktop's menu, the tray, the launcher and Settings send the Wallpapers window, over the real library in a scratch folder.</summary>
public class WallpaperWindowCommandsTests
{
    sealed class Surfaces : ISurfaceControl
    {
        public readonly List<string> Asked = new();
        public SurfaceAnswer Answer = new(true, "wallpapers", true, "shown");
        public Task<SurfaceAnswer> RunAsync(string verb, string name, string why, SurfaceAsk ask = SurfaceAsk.Other) { Asked.Add(verb + "|" + name + "|" + why); return Task.FromResult(Answer); }
        public Task<IReadOnlyList<SurfaceInfo>> ListAsync() => Task.FromResult<IReadOnlyList<SurfaceInfo>>([]);
    }

    sealed class Rig : IDisposable
    {
        public readonly WallKit K = new();
        public readonly Surfaces S = new();
        public readonly CommandBus Bus = new();
        public WindowsFollow? Follow;
        public LibraryShelf? Shelf;
        public readonly WallpaperWindowCommands C;
        public string Place => Path.Combine(K.Dir.Path, WallpaperWindowCommands.PlaceFile);
        public Rig()
        {
            K.Seed(("a", "picture", "a.jpg"), ("v", "video", "v.mp4"));
            C = new(S, () => Shelf, () => "the wallpaper library is switched off", K.Safe, K.Dir.Path, () => Follow) { Browser = u => { Pages.Add(u); return NoBrowser; } };
            Catalogs.Register(Bus, C);
        }
        public readonly List<string> Pages = new();
        public string? NoBrowser;
        public void Load(bool test = false)
        {
            var w = new Player(new WallpapersOptions { Dir = K.LibDir, Files = K.Safe, PresetsDir = Path.Combine(WallKit.RepoRoot(), "assets", "backgrounds"), LivelyRoot = K.Lively, OwnPid = 1, Log = K.Log.Add, Test = test });
            w.Start();
            Shelf = new LibraryShelf(w, test: test);
        }
        public async Task<CommandResult> Ask(string name, string args = "{}") => await Bus.CallAsync(name, (JsonObject)JsonNode.Parse(args)!, "desktop");
        public void Dispose() => K.Dispose();
    }

    [Fact]
    public async Task Open_shows_the_one_window_and_a_refusal_comes_back_in_words()
    {
        using var r = new Rig();
        Assert.True((await r.Ask("wallpaper.open", """{"via":"the tray"}""")).Ok);
        Assert.True((await r.Ask("wallpaper.open")).Ok);
        Assert.Equal(["show|wallpapers|the tray", "show|wallpapers|desktop"], r.S.Asked);
        r.S.Answer = new(false, "wallpapers", false, "Mantle rests while a game runs");
        var no = await r.Ask("wallpaper.open");
        Assert.Equal((false, "Mantle rests while a game runs"), (no.Ok, no.Error));
    }

    [Fact]
    public async Task The_windows_own_buttons_answer_only_while_it_is_open()
    {
        using var r = new Rig();
        Assert.Equal("the Wallpapers window is not open", (await r.Ask("wallpaper.window", """{"action":"close"}""")).Error);
        var pressed = new List<string>();
        r.C.Buttons = pressed.Add;
        foreach (var a in new[] { "minimize", "maximize", "close" }) Assert.True((await r.Ask("wallpaper.window", "{\"action\":\"" + a + "\"}")).Ok);
        Assert.Equal(["minimize", "maximize", "close"], pressed);
        Assert.Equal("the Wallpapers window has no \"explode\" control", (await r.Ask("wallpaper.window", """{"action":"explode"}""")).Error);
        r.C.Buttons = null;
        Assert.Equal(WallpaperWindowCommands.NotOpen, (await r.Ask("wallpaper.window", """{"action":"close"}""")).Error);
    }

    [Fact]
    public async Task It_keeps_its_place_and_a_broken_file_is_no_place()
    {
        using var r = new Rig();
        Assert.Equal(JsonValueKind.Undefined, (await r.Ask("wallpaper.place")).Result.ValueKind);
        Assert.True((await r.Ask("wallpaper.place", """{"x":-40.4,"y":20,"w":1100,"h":720.6}""")).Ok);
        var at = (await r.Ask("wallpaper.place")).Result;
        Assert.Equal([-40, 20, 1100, 721], new[] { "x", "y", "w", "h" }.Select(k => at.GetProperty(k).GetInt32()));
        Assert.Equal(WallpaperWindowCommands.BadPlace, (await r.Ask("wallpaper.place", """{"x":1,"y":2,"w":"wide"}""")).Error);
        Assert.Equal(-40, (await r.Ask("wallpaper.place")).Result.GetProperty("x").GetInt32());   // a bad one changes nothing
        foreach (var bad in new[] { "{", "[]", """{"x":1}""", """{"x":1,"y":1,"w":1e99,"h":1}""" })
        {
            File.WriteAllText(r.Place, bad);
            var none = await r.Ask("wallpaper.place");
            Assert.Equal((true, JsonValueKind.Undefined), (none.Ok, none.Result.ValueKind));
        }
    }

    [Fact]
    public async Task Settings_reads_the_library_and_how_Windows_follows_it()
    {
        using var r = new Rig();
        Assert.Equal("the wallpaper library is switched off", (await r.Ask("wallpaper.list")).Error);
        r.Load();
        var l = (await r.Ask("wallpaper.list")).Result;
        Assert.Equal(["a", "v"], l.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()).Order());
        Assert.Equal("a", l.GetProperty("current").GetProperty("id").GetString());
        Assert.True(l.GetProperty("current").GetProperty("selected").GetBoolean());
        Assert.Equal(JsonValueKind.Null, l.GetProperty("windows").ValueKind);
        // nothing was tried yet; then a run that may not change Windows says so, for both
        r.Follow = new WindowsFollow(null, () => "Test run", () => true, () => { }, _ => { });
        Assert.Equal(JsonValueKind.Null, (await r.Ask("wallpaper.list")).Result.GetProperty("windows").GetProperty("wallpaper").ValueKind);
        await r.Follow.After(new("p", "picture", "A photo", @"X:\made-up\p.jpg"), new DesktopOutcome("published", 1, null, @"X:\made-up\still.jpg"));
        var w = (await r.Ask("wallpaper.list")).Result.GetProperty("windows");
        Assert.Equal(("Test run: Windows' wallpaper is left alone", "Test run: the lock screen is left alone"), (w.GetProperty("wallpaper").GetProperty("text").GetString(), w.GetProperty("lock").GetProperty("text").GetString()));
    }

    [Fact]
    public async Task The_gallery_lists_the_built_in_photos_and_sets_one_or_shuffles_within_a_chip()
    {
        using var r = new Rig();
        foreach (var c in new[] { "wallpaper.set", "wallpaper.shuffle", "wallpaper.creditOpen" })
            Assert.Equal("the wallpaper library is switched off", (await r.Ask(c, """{"id":"builtin:x"}""")).Error);
        r.Load();
        async Task<JsonElement[]> Photos() => (await r.Ask("wallpaper.list")).Result.GetProperty("presets").GetProperty("items").EnumerateArray().ToArray();
        var all = await Photos();
        Assert.Equal(23, all.Length);
        Assert.All(all, p =>
        {
            Assert.StartsWith("builtin:", p.GetProperty("id").GetString());
            Assert.True(File.Exists(p.GetProperty("thumb").GetString()));
            Assert.True(p.GetProperty("health").GetProperty("ok").GetBoolean());
            Assert.NotEqual("", p.GetProperty("category").GetString());
        });
        string id = all[3].GetProperty("id").GetString()!;
        var set = await r.Ask("wallpaper.set", "{\"id\":\"" + id + "\"}");
        Assert.Equal((true, id), (set.Ok, set.Result.GetProperty("id").GetString()));
        Assert.Equal(id, (await r.Ask("wallpaper.list")).Result.GetProperty("current").GetProperty("id").GetString());
        Assert.Equal([id], (await Photos()).Where(p => p.GetProperty("selected").GetBoolean()).Select(p => p.GetProperty("id").GetString()));

        string chip = all.GroupBy(p => p.GetProperty("category").GetString()!).First(g => g.Count() > 1).Key;
        for (int i = 0; i < 6; i++)
        {
            var next = (await r.Ask("wallpaper.shuffle", "{\"category\":\"" + chip + "\"}")).Result.GetProperty("id").GetString();
            Assert.Equal(chip, all.Single(p => p.GetProperty("id").GetString() == next).GetProperty("category").GetString());
        }
        Assert.True((await r.Ask("wallpaper.shuffle", """{"category":"All"}""")).Ok);
        string? before = (await r.Ask("wallpaper.list")).Result.GetProperty("current").GetProperty("id").GetString();
        Assert.False((await r.Ask("wallpaper.shuffle", """{"category":"Not a chip"}""")).Ok);
        Assert.False((await r.Ask("wallpaper.set", """{"id":"builtin:not-one"}""")).Ok);
        Assert.False((await r.Ask("wallpaper.set")).Ok);
        Assert.Equal(before, (await r.Ask("wallpaper.list")).Result.GetProperty("current").GetProperty("id").GetString());
    }

    [Fact]
    public async Task A_photos_page_comes_from_Mantles_list_and_a_test_run_opens_nothing()
    {
        using var r = new Rig();
        r.Load();
        var p = (await r.Ask("wallpaper.list")).Result.GetProperty("presets").GetProperty("items")[0];
        string ask = "{\"id\":\"" + p.GetProperty("id").GetString() + "\",\"url\":\"https://example.invalid/\"}";
        Assert.True((await r.Ask("wallpaper.creditOpen", ask)).Ok);
        Assert.Equal([p.GetProperty("creditUrl").GetString()], r.Pages);
        r.NoBrowser = "Windows did not open the browser";
        Assert.Equal(r.NoBrowser, (await r.Ask("wallpaper.creditOpen", ask)).Error);
        Assert.Equal("only a built-in wallpaper has a photo page", (await r.Ask("wallpaper.creditOpen", """{"id":"a"}""")).Error);
        r.Pages.Clear();
        r.Load(test: true);
        var dry = await r.Ask("wallpaper.creditOpen", ask);
        Assert.True(dry.Ok && dry.Result.GetProperty("dryRun").GetBoolean());
        Assert.Contains("nothing opened", dry.Result.GetProperty("reason").GetString());
        Assert.Empty(r.Pages);
    }

    [Fact]
    public void The_file_boxs_answer_is_one_path_or_a_folder_with_names()
    {
        Assert.Equal([@"X:\made-up\one.jpg"], WallpaperPicks.Several("X:\\made-up\\one.jpg\0\0left over"));
        Assert.Equal([@"X:\made-up\one.jpg", @"X:\made-up\two three.mp4"], WallpaperPicks.Several("X:\\made-up\0one.jpg\0two three.mp4\0\0"));
        Assert.Empty(WallpaperPicks.Several("\0\0"));
        string[] parts = WallpaperPicks.Filter.Split('\0');
        Assert.Equal(5, parts.Length);   // two names with their patterns, and the end
        Assert.All(parts[1].Split(';'), p => Assert.True(p == "*.zip" || WallpaperKinds.FromFile("X" + p[1..]) != null, p));
    }

    [Fact]
    public void A_file_box_that_did_not_open_says_so_in_the_window()
    {
        var k = WindowKit.Usual();
        k.W.AddFailed("Windows' file box did not open");
        Assert.Equal("Nothing was added: Windows' file box did not open.", k.S.Notice!.Words);
        WindowKit.Words(k.W);
    }
}
