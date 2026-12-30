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
using Player = Mantle.Core.Features.Wallpapers.Wallpapers;

namespace Mantle.Core.Tests.Features.Wallpapers;

public class WallpapersTests
{
    static Player Make(WallKit k, WriteGate? gate = null, bool test = false) => new(new WallpapersOptions {
        Dir = k.LibDir, Files = gate == null ? k.Safe : new SafeFile(gate), PresetsDir = Path.Combine(WallKit.RepoRoot(), "assets", "backgrounds"), LivelyRoot = k.Lively,
        OwnPid = 7, Log = k.Log.Add, Now = () => k.Clock, Later = k.Later, Sleep = _ => { }, Test = test,
    });

    static (WallKit K, Player W) Three()
    {
        var k = new WallKit();
        k.Seed(("a", "video", "a.mp4"), ("b", "picture", "b.jpg"), ("c", "web", "index.html"));
        var w = Make(k);
        Assert.False(w.Start());
        return (k, w);
    }

    [Fact]
    public void Before_and_with_nothing_in_it_the_desktop_says_why()
    {
        using var k = new WallKit();
        var w = Make(k);
        Assert.Equal((false, "the wallpaper library has not loaded yet"), (w.Desktop().Ok, w.Desktop().Reason));
        Assert.True(w.Start());   // never imported: an import should follow
        Assert.Equal((true, true, "the wallpaper library is empty, so the desktop shows Windows' own wallpaper: add one in the Wallpapers window"), (w.Desktop().Ok, w.Desktop().None, w.Desktop().Reason));
        Assert.Equal("no wallpaper is chosen, so there is nothing to pause", w.State().RulesReason);
        Assert.Null(w.Current().Item);
        Assert.Null(w.CurrentCard());
        Assert.Contains("built-in wallpapers: 23", k.Log);
    }

    [Fact]
    public void Set_puts_his_or_a_built_in_one_on_the_desktop()
    {
        var (k, w) = Three();
        using var _ = k;
        var told = new List<DeskWallpaper>();
        w.DesktopChanged += told.Add;
        Assert.Equal((true, "b", "Title b"), (w.Set("b").Ok, w.Desktop().Item!.Id, w.Desktop().Item!.Title));
        Assert.Equal("b", (string)k.OnDisk()["selected"]!);
        var p = w.Set("builtin:stone");
        Assert.True(p.Ok, p.Reason);
        var still = w.Desktop().Item!;   // a built-in photo fills the screen as it is, and is told nothing
        Assert.Equal((WallpaperLook.Plain, "cover", false, 0, false, false), (still.Look, still.Look.Fit, still.Look.HasFilter, still.Props?.Count ?? 0, still.SysInfo, still.Input));
        Assert.Equal((true, "picture", true), (w.Desktop().Item!.Preset, w.Desktop().Item!.Type, File.Exists(w.Desktop().Item!.File)));
        Assert.Equal(new[] { "b", "builtin:stone" }, told.Select(d => d.Item!.Id));
        Assert.Contains("set to b (picture)", k.Log);
        Assert.Equal("\"Gone one\" cannot be used: it is no longer one of Mantle's built-in wallpapers. Pick another one", w.Set("builtin:gone-one").Reason);
        Assert.Equal("there is no wallpaper \"zz\" in the library (it may have just been removed)", w.Set("zz").Reason);
        Assert.Equal("that needs a \"id\"", w.Set("").Reason);
        File.Delete(k.Dir.File(@"library\a\a.mp4"));
        Assert.StartsWith("\"Title a\" cannot play: ", w.Set("a").Reason);
        Assert.Equal("builtin:stone", w.Library.Selected);
        Assert.Equal("Forest", w.Presets.Find(w.Shuffle("Forest", 0.5).Id)!.Category);
    }

    [Fact]
    public void State_words_follow_the_desktop_and_the_pause()
    {
        var (k, w) = Three();
        using var _ = k;
        Assert.Equal((true, "\"Title a\" is loading", "the pause rules are being checked once a second"), (w.State().Ok, w.State().Reason, w.State().RulesReason));
        w.Status("a", "playing");
        Assert.Equal("\"Title a\" is playing", w.State().Reason);
        w.Pause.Front(FrontCheck.NotRunning);
        Assert.False(w.State().RulesOk);
        w.SetPaused(true);
        Assert.Equal("\"Title a\" is paused: you paused it", w.State().Reason);
        // Held: nothing asks for the window in front, so neither "once a second" nor the old trouble is said.
        Assert.Equal((true, "it is held, so the window in front is not being checked"), (w.State().RulesOk, w.State().RulesReason));
        Assert.True((bool)k.OnDisk()["userPaused"]!);
        w.SetPaused(false);
        w.Status("a", "error", @"it broke at C:\Users\someone\a.mp4");
        Assert.Equal((false, "\"Title a\" did not play: it broke at <path>"), (w.State().Ok, w.State().Reason));
        Assert.Equal((true, "error"), (w.Current().Item!.Ok, w.Current().Item!.State));
        for (int i = 0; i < 7; i++) w.Status("a", "note", "n" + i);
        Assert.Equal(new[] { "n2", "n3", "n4", "n5", "n6" }, w.Cards()[0].Runtime!.Notes);
        Assert.Equal("\"zzz\" is not a wallpaper state", w.Status("a", "zzz").Reason);
        Assert.False(w.Status("zz", "playing").Ok);
        Assert.DoesNotContain(k.Log, l => l.Contains("Title") || l.Contains("someone"));
    }

    [Fact]
    public void Rest_is_told_to_the_desktop_and_to_look_sync()
    {
        var (k, w) = Three();
        using var _ = k;
        var told = new List<PauseDecision>();
        w.PauseChanged += told.Add;
        Assert.Null(w.RestingWhy);
        w.Pause.Rest("a game runs");
        Assert.Equal("Mantle is resting while a game runs", w.RestingWhy);
        Assert.True(w.Desktop().Unload);
        w.Pause.Rest(null);
        Assert.Equal(new[] { true, false }, told.Select(t => t.Unload));
    }

    [Fact]
    public void A_web_wallpaper_plays_and_its_still_is_there_for_when_it_cannot()
    {
        var (k, w) = Three();
        using var _ = k;
        w.Set("c");
        var d = w.Desktop();
        Assert.Equal((true, ""), (d.Ok, d.Reason));
        Assert.Equal(("web", null), (d.Item!.Type, d.Item.StillFile));
        Assert.True(w.SetThumb("c", WallKit.Jpeg).Ok);
        Assert.EndsWith("mantle-thumb.jpg", w.Desktop().Item!.StillFile);
        Assert.Null(w.Current().Item!.File);   // look sync is never given a page
        Assert.Equal("web", w.Current().Item!.Type);
    }

    [Fact]
    public void Settings_reach_the_desktop_at_once_and_the_disk_when_he_lets_go()
    {
        var (k, w) = Three();
        using var _ = k;
        k.Dir.Write(@"library\c\LivelyProperties.json", """{ "size": { "type": "slider", "text": "Size", "value": 5, "min": 1, "max": 10 }, "img": { "type": "folderDropdown", "text": "P", "value": "a.png", "folder": "pics" } }""");
        k.Put(@"library\c\pics\a.png"); k.Put(@"library\c\pics\b.png");
        DeskWallpaper? desk = null;
        w.DesktopChanged += d => desk = d;
        Assert.True(w.SetProp("a", "speed", 2, save: false).Ok);
        Assert.Equal(2, desk!.Item!.Look.Rate);
        Assert.Null(k.OnDisk()["items"]![0]!["values"]);
        Assert.True(w.SetProp("a", "speed", 3).Ok);
        Assert.Equal(3, (double)k.OnDisk()["items"]![0]!["values"]!["speed"]!);
        Assert.True(w.ResetProps("a").Ok);
        Assert.Equal(1, desk.Item!.Look.Rate);
        Assert.Equal("\"Title a\" has no property called \"nope\"", w.SetProp("a", "nope", 1).Reason);
        Assert.Equal("\"Speed\" needs a number", w.SetProp("a", "speed", "x").Reason);
        Assert.StartsWith("\"Stone summit\" is one of Mantle's built-in wallpapers", w.SetProp("builtin:stone", "scaler", 1).Reason);

        w.Set("c");
        var props = new List<string>();
        w.PropChanged += (id, name, v) => props.Add($"{id} {name} {v!.ToJsonString()}");
        w.SetProp("c", "size", 99); w.SetProp("c", "img", "b.png");
        Assert.Equal(new[] { "c size 10", "c img \"pics/b.png\"" }, props);
        Assert.Equal(new[] { "a.png", "b.png" }, w.Props("c").Options["img"]);
    }

    [Fact]
    public void Thumbnails_are_checked_and_a_video_with_none_says_it_cannot_play()
    {
        var (k, w) = Three();
        using var _ = k;
        Assert.True(w.Cards()[0].NeedsThumb);
        Assert.Equal("the thumbnail did not arrive as a JPEG", w.SetThumb("a", new byte[] { 1, 2, 3, 4 }).Reason);
        Assert.Equal("that thumbnail is too big", w.SetThumb("a", new byte[Player.MaxThumb + 1]).Reason);
        w.ThumbFailed("a", @"no codec for C:\x\a.mp4");
        Assert.Equal("\"Title a\" can't play: Mantle can't play this video: no codec for <path>", w.Desktop().Reason);
        Assert.False(w.Cards()[0].NeedsThumb);
        Assert.True(w.SetThumb("a", WallKit.Jpeg).Ok);   // a picture after all: it can play
        Assert.True(w.Desktop().Ok);
        w.ThumbFailed("a", "again");
        Assert.True(w.Desktop().Ok);
        Assert.Empty(Directory.GetFiles(k.Dir.File(@"library\a"), "*.tmp"));
    }

    [Fact]
    public void Remove_and_undo_move_the_desktop_and_back()
    {
        var (k, w) = Three();
        using var _ = k;
        var told = new List<string?>();
        w.DesktopChanged += d => told.Add(d.Item?.Id);
        Assert.Equal((true, "Title a"), (w.Remove("a").Ok, w.Undo("a").Title));
        Assert.Equal(new[] { "b", "a" }, told);
        Assert.Contains("built-in", w.Remove("builtin:stone").Reason);
        w.Remove("a");
        k.Fire(WallpaperRemoval.UndoTime);
        Assert.Equal((false, "it is too late to undo that: the wallpaper has already been deleted"), (w.Undo("a").Ok, w.Undo("a").Reason));
    }

    [Fact]
    public void Cards_carry_what_the_picker_shows_and_events_come_in_bunches()
    {
        var (k, w) = Three();
        using var _ = k;
        k.Fire(TimeSpan.FromMilliseconds(60));   // what Start left waiting
        int pushed = 0;
        w.LibraryChanged += () => pushed++;
        w.Status("a", "playing"); w.Status("a", "ready");
        k.Fire(TimeSpan.FromMilliseconds(60));
        int first = pushed;
        w.Status("a", "loading"); w.Status("a", "playing"); w.SetPaused(true);
        k.Fire(TimeSpan.FromMilliseconds(60));
        Assert.Equal(first + 1, pushed);
        var cards = w.Cards();
        Assert.Equal(new[] { "Video", "Picture", "Web" }, cards.Select(c => c.TypeLabel));
        Assert.Equal(new[] { true, false, false }, cards.Select(c => c.Selected));
        Assert.Equal(new[] { true, true, false }, cards.Select(c => c.HasProps));
        Assert.Equal("2026-03-01", Player.LocalDay("2026-03-01T12:00:00Z"));
        Assert.Equal("on an unknown day", Player.LocalDay("x"));
        Assert.Equal(23, w.PresetCards().Count);
        Assert.Equal(("Built in", "Mountains"), (w.PresetCards()[0].Origin, w.PresetCards()[0].Category));
        k.Lib.Load();
        k.SeedJson(new JsonObject { ["version"] = 1, ["selected"] = "builtin:gone-one", ["items"] = new JsonArray(), ["lively"] = new JsonObject { ["importedAt"] = "2026-01-01T00:00:00.000Z" } });
        var w2 = Make(k);
        w2.Start();
        Assert.Equal(("Gone one", false), (w2.CurrentCard()!.Title, w2.CurrentCard()!.Health.Ok));
        Assert.StartsWith("\"Gone one\" can't play: ", w2.Desktop().Reason);
    }

    [Fact]
    public void A_photo_page_is_only_opened_outside_tests()
    {
        using var k = new WallKit();
        var (url, why) = Make(k).CreditPage("builtin:stone");
        Assert.StartsWith("https://", url);
        Assert.Equal((null, "Test run, nothing opened: Mantle would open " + url), Make(k, test: true).CreditPage("builtin:stone"));
        Assert.Equal("only a built-in wallpaper has a photo page", Make(k).CreditPage("a").Reason);
        Assert.Equal("", why);
    }

    [Fact]
    public async Task Two_imports_at_once_run_one_and_the_flag_is_let_go()
    {
        using var k = new WallKit();
        k.LivelyItem("aaa", """{ "Title": "Sea", "Type": 11, "FileName": "s.jpg" }""", "s.jpg");
        k.LivelyItem("bbb", """{ "Title": "Sky", "Type": 11, "FileName": "s.jpg" }""", "s.jpg");
        var w = Make(k);
        w.Start();
        using var inside = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        var first = Task.Run(() => w.Import(stop: () => { inside.Set(); go.Wait(); return false; }));
        inside.Wait();
        Assert.Equal((0, 0), w.Importing);
        Assert.StartsWith("copying your Lively library into Mantle (0 of ", w.Desktop().Reason);
        Assert.Equal((false, "an import is already running"), (w.Import().Ok, w.Import().Reason));
        go.Set();
        Assert.True((await first).Ok);
        Assert.Null(w.Importing);
        Assert.Equal("aaa", w.Desktop().Item!.Id);
        Assert.True(w.Import().Ok);
        Assert.DoesNotContain(k.Log, l => l.Contains("Sea") || l.Contains("s.jpg") || l.Contains(k.Dir.Path));
    }

    [Fact]
    public void A_closed_gate_writes_nothing_and_every_answer_says_so()
    {
        using var k = new WallKit();
        k.Seed(("a", "video", "a.mp4"), ("b", "picture", "b.jpg"));
        k.LivelyItem("aaa", """{ "Title": "Sea", "Type": 11, "FileName": "s.jpg" }""", "s.jpg");
        string pic = k.Put("new.jpg");
        var before = WallKit.Tree(k.Dir.Path).ToDictionary(p => p, p => File.Exists(p) ? Convert.ToHexString(File.ReadAllBytes(p)) : "");
        var w = Make(k, WriteGate.Never("a run that may not write"));
        w.Start();
        Assert.NotEqual("", w.Set("b").Reason);
        Assert.NotEqual("", w.SetPaused(true).Reason);
        Assert.NotEqual("", w.SetProp("a", "speed", 2).Reason);
        Assert.False(w.SetThumb("a", WallKit.Jpeg).Ok);
        Assert.False(w.Add(new[] { pic })[0].Ok);
        Assert.False(w.Remove("a").Ok);
        Assert.False(w.Import().Ok);
        Assert.Equal(before, WallKit.Tree(k.Dir.Path).ToDictionary(p => p, p => File.Exists(p) ? Convert.ToHexString(File.ReadAllBytes(p)) : ""));
    }

    [Fact]
    public void While_the_library_file_is_busy_nothing_is_changed()
    {
        using var k = new WallKit();
        k.Seed(("a", "video", "a.mp4"), ("b", "picture", "b.jpg"));
        string pic = k.Put("new.jpg"), before = File.ReadAllText(k.Lib.File);
        var w = Make(k);
        using (File.Open(k.Lib.File, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.False(w.Start());
        Assert.False(w.Add(new[] { pic })[0].Ok);
        Assert.False(w.Remove("a").Ok);
        Assert.False(w.Import().Ok);
        Assert.Equal(before, File.ReadAllText(k.Lib.File));
        Assert.True(File.Exists(k.Dir.File(@"library\a\a.mp4")));
    }

    [Fact]
    public void With_nothing_picked_the_desktop_names_the_window_to_pick_one_in()
    {
        var (k, w) = Three();
        using var _ = k;
        var none = k.OnDisk();
        none["selected"] = null;
        k.SeedJson(none);
        var w2 = Make(k);
        w2.Start();
        Assert.Equal((true, true, "no wallpaper is chosen, so the desktop shows Windows' own wallpaper: pick one in the Wallpapers window"), (w2.Desktop().Ok, w2.Desktop().None, w2.Desktop().Reason));
        Assert.Null(w2.Desktop().Item);
    }

    [Fact]
    public void A_new_load_forgets_the_notes_and_a_reason_has_an_end()
    {
        var (k, w) = Three();
        using var _ = k;
        w.Status("c", "note", "a page's own trouble");
        w.Status("c", "playing");
        Assert.Equal(new[] { "a page's own trouble" }, w.Cards()[2].Runtime!.Notes);
        w.Status("c", "loading");
        Assert.Empty(w.Cards()[2].Runtime!.Notes);
        w.Status("c", "note", new string('x', 900));
        Assert.Equal(500, w.Cards()[2].Runtime!.Notes.Single().Length);
        w.Status("c", "error", new string('y', 900));
        Assert.Equal(500, w.Cards()[2].Runtime!.Reason.Length);
        Assert.True(w.Status("builtin:stone", "ready").Ok, "a built-in photo may speak too");
    }

    [Fact]
    public void A_picked_one_that_cannot_play_is_named_with_why_and_nothing_to_draw()
    {
        var (k, w) = Three();
        using var _ = k;
        File.Delete(Path.Combine(k.LibDir, "a", "a.mp4"));
        var w2 = Make(k);
        w2.Start();
        Assert.False(w2.Desktop().Ok);
        Assert.StartsWith("\"Title a\" can't play: ", w2.Desktop().Reason);
    }

    [Fact]
    public void His_pause_is_still_held_after_a_restart()
    {
        var (k, w) = Three();
        using var _ = k;
        w.SetPaused(true);
        var again = Make(k);
        again.Start();
        Assert.Equal((true, false, "you paused it"), (again.Desktop().Paused, again.Desktop().Unload, again.Desktop().PauseReason));
        again.SetPaused(false);
        var third = Make(k);
        third.Start();
        Assert.False(third.Desktop().Paused);
    }

    [Fact]
    public void The_window_is_given_the_rules_as_they_are_applied_here()
    {
        var (k, w) = Three();
        using var _ = k;
        string Line(Mantle.Core.Features.Wallpapers.Window.WallpaperListing l, string label) => l.Rules.Single(r => r.Label == label).Value;
        var card = new Mantle.Core.Features.Wallpapers.Window.LibraryShelf(w, true, () => true).Read();
        var cpu = new Mantle.Core.Features.Wallpapers.Window.LibraryShelf(w, true, () => false).Read();
        Assert.Equal(("on the graphics card", "on the processor"), (Line(card, "Video decoding"), Line(cpu, "Video decoding")));
        Assert.Equal((false, "muted", "cursor position"), (card.RulesFromLively, Line(card, "Sound"), Line(card, "Mouse to web wallpapers")));
        // Nobody has to tell it: left alone it asks Windows, so the line is never "not known yet".
        Assert.NotEqual("not known yet", Line(new Mantle.Core.Features.Wallpapers.Window.LibraryShelf(w, true).Read(), "Video decoding"));
    }

    [Fact]
    public void Nothing_that_plays_a_wallpaper_can_be_heard()
    {
        string dir = Path.Combine(WallKit.RepoRoot(), "native", "src", "Mantle.App", "Features", "Wallpapers");
        var players = Directory.GetFiles(dir, "*.cs").SelectMany(File.ReadAllLines).Where(l => l.Contains("new MediaPlayer ") || l.Contains("new MediaPlayer(")).ToArray();
        Assert.NotEmpty(players);
        Assert.All(players, l => Assert.Contains("IsMuted = true", l));
        Assert.Contains("c.IsMuted = true;", File.ReadAllText(Path.Combine(dir, "WebWall.cs")).Split("void Fence(")[1]);
        Assert.DoesNotContain(Directory.GetFiles(dir, "*.cs").SelectMany(File.ReadAllLines), l => l.Contains("IsMuted = false") || l.Contains(".Volume ="));
    }
}
