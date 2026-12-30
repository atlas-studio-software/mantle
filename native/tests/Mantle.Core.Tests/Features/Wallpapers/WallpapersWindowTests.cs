using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Features.Wallpapers.Window;
using Xunit;
using K = Mantle.Core.Features.Wallpapers.Window.WallpaperKey;
using P = Mantle.Core.Features.Wallpapers.Window.WallpaperPlace;

namespace Mantle.Core.Tests.Features.Wallpapers;

/// <summary>The Wallpapers window without a window: the cases of ui/wallpapers/wallpapers.test.js that are not about the page, and native's own.</summary>
public class WallpapersWindowTests
{
    static string[] Ids(WindowKit k) => k.S.Tiles.Select(t => t.Id).ToArray();
    static string Told(WindowKit k) { WindowKit.Words(k.W); return k.S.Notice?.Words ?? ""; }

    // ---- opening ----

    [Fact]
    public void Six_waiting_cards_are_shown_until_the_library_is_read()
    {
        var k = WindowKit.Usual(); k.Held = true;
        Assert.Equal((6, "Loading the library…", 0), (k.S.Waiting, k.S.Subtitle, k.S.Tiles.Count));
        k.Base = k.Base with { Loaded = false };
        k.Flush();
        Assert.Equal(6, k.S.Waiting);
        k.Base = k.Base with { Loaded = true };
        k.Push(); k.Flush();
        Assert.Equal((0, 3), (k.S.Waiting, k.S.Tiles.Count));
    }

    [Fact]
    public void Every_wallpaper_is_a_card_and_only_the_current_one_has_the_tick()
    {
        var k = WindowKit.Usual();
        Assert.Equal(new[] { "a", "b", "c" }, Ids(k));
        Assert.Equal("a", k.S.Tiles.Single(t => t.Tick).Id);
        Assert.Equal("a", k.S.Tiles.Single(t => t.TabStop).Id);
        Assert.Equal(("On your desktop, playing", "Title a, on your desktop"), (k.Tile("a").Line, k.Tile("a").Name));
        Assert.Equal(("Added 2026-03-01", "Picture", "Title b"), (k.Tile("b").Line, k.Tile("b").Chip, k.Tile("b").Name));
        Assert.Contains("Double-click or press Enter", k.Tile("b").Tip);
        Assert.Equal("Your wallpapers", k.S.GridName);
        Assert.Equal("3 in your library · on your desktop: Title a", k.S.Subtitle);
        WindowKit.Words(k.W);
    }

    [Fact]
    public void The_details_start_with_the_one_on_the_desktop_and_follow_a_pick()
    {
        var k = WindowKit.Usual(); k.Selected = "b";
        Assert.Equal(("b", "On your desktop", false), (k.S.Details.Id, k.S.Details.Set!.Text, k.S.Details.Set.Enabled));
        k.W.Pick("c");
        Assert.Equal(("c", "GIF · Added 2026-03-01", "Set as wallpaper", true), (k.S.Details.Id, k.S.Details.Meta, k.S.Details.Set!.Text, k.S.Details.Set.Enabled));
        Assert.Null(k.S.Details.Pause);
        Assert.Equal("c", k.S.Tiles.Single(t => t.Focused).Id);
        k.W.Pick("nothing");
        Assert.Equal("c", k.W.Focused);
        Assert.Empty(k.Calls);
    }

    [Theory]
    [InlineData("a", WallpaperView.Library)]
    [InlineData("builtin:Wave", WallpaperView.BuiltIn)]
    public void It_opens_on_the_view_that_has_the_one_on_the_desktop(string on, WallpaperView view)
    {
        var k = WindowKit.Usual(); k.Selected = on;
        Assert.Equal((view, on), (k.W.View, k.W.Focused));
        Assert.Equal(new[] { "Your library 3", "Built-in 4" }, k.S.Tabs.Select(t => t.Text));
        Assert.Equal(view, k.S.Tabs.Single(t => t.On).View);
    }

    [Fact]
    public void Its_place_is_centred_and_never_bigger_than_the_display()
    {
        Assert.Equal(new GlassRect(410, 180, 1100, 720), WallpapersWindow.Place(new(0, 0, 1920, 1080)));
        Assert.Equal(new GlassRect(1920 + 40, 40, 1000, 520), WallpapersWindow.Place(new(1920, 0, 1080, 600)));
        Assert.Equal(new GlassRect(0, 0, 700, 400), WallpapersWindow.Place(new(0, 0, 700, 400)));
    }

    // ---- setting ----

    [Fact]
    public void Enter_or_the_button_puts_it_on_the_desktop_and_the_tick_moves()
    {
        var k = WindowKit.Usual();
        k.W.Set("b");
        Assert.Equal(("b", null), (k.S.Tiles.Single(t => t.Tick).Id, k.S.Notice));     // it worked: the tick says so
        Assert.Equal("On your desktop", k.Tile("b").Line);      // a still picture does not "play"
        k.W.Key(K.End, P.Grid); k.W.Key(K.Enter, P.Grid);
        k.W.Set("c");                                           // it is there already
        Assert.Equal(new[] { "set b", "set c" }, k.Calls);
    }

    [Fact]
    public void A_second_press_while_the_first_is_working_does_nothing()
    {
        var k = WindowKit.Usual(); k.Open(); k.Held = true;
        k.W.Set("b"); k.W.Set("b"); k.W.Remove("c"); k.W.Remove("c"); k.W.TogglePause(); k.W.TogglePause();
        Assert.False(k.S.Details.Pause!.Enabled);
        k.Flush();
        Assert.Equal(new[] { "set b", "remove c", "pause True" }, k.Calls);
        k.W.Switch(WallpaperView.BuiltIn);
        k.W.Shuffle(); k.W.Shuffle();
        Assert.False(k.S.Shuffle!.Enabled);
        k.Flush();
        Assert.True(k.S.Shuffle!.Enabled);
        Assert.Single(k.Calls, c => c.StartsWith("shuffle"));
    }

    [Fact]
    public void A_broken_card_says_why_and_Enter_explains_without_trying()
    {
        var k = WindowKit.Usual();
        k.Edit("b", c => c with { Health = WallpaperHealth.No("the video file is gone from its folder") });
        Assert.Equal(("The video file is gone from its folder", true), (k.Tile("b").Line, k.Tile("b").Bad));
        Assert.EndsWith(", The video file is gone from its folder", k.Tile("b").Name);
        k.W.Pick("b");
        Assert.False(k.S.Details.Set!.Enabled);
        Assert.True(k.S.Details.Remove!.Enabled);
        k.W.Key(K.Enter, P.Grid);
        Assert.Equal("Can't use \"Title b\": the video file is gone from its folder.", Told(k));
        Assert.True(k.S.Notice!.Bad);
        Assert.Empty(k.Calls);
    }

    [Fact]
    public void A_refusal_or_an_accident_is_told_in_plain_words()
    {
        var k = WindowKit.Usual();
        k.Refuse["set"] = "\"Title b\" cannot be used: its file is empty";
        k.W.Set("b");
        Assert.Equal("Could not set \"Title b\": its file is empty.", Told(k));
        const string broke = " something went wrong inside Mantle. Try again; if it keeps happening, restart Mantle.";
        foreach (string s in new[] { "set", "remove", "pause", "shuffle", "add", "import" }) k.Refuse[s] = "";
        k.W.Set("b"); Assert.Equal("Could not set \"Title b\":" + broke, Told(k));
        k.W.Set("b"); Assert.Equal(3, k.Calls.Count);           // it can be tried again
        k.W.Remove("b"); Assert.Equal("Could not remove \"Title b\":" + broke, Told(k));
        k.W.TogglePause(); Assert.Equal("Could not pause it:" + broke, Told(k));
        k.W.Shuffle(); Assert.Equal("Could not shuffle:" + broke, Told(k));
        k.W.Add(new[] { "x" }); Assert.Equal("Adding failed:" + broke, Told(k));
        k.W.Import(false); Assert.Equal("The import failed:" + broke, Told(k));
        Assert.DoesNotContain("adding", k.S.Subtitle);
        Assert.True(k.S.Lively!.CopyNew!.Enabled);
        Assert.All(k.Log, l => Assert.Equal("the Wallpapers window: InvalidOperationException", l));
        Assert.Equal(7, k.Log.Count);
    }

    [Fact]
    public void Pause_becomes_Play_and_back()
    {
        var k = WindowKit.Usual();
        Assert.Equal(new WallpaperButton("Pause", "Stop the wallpaper moving until you press Play", true), k.S.Details.Pause);
        k.W.TogglePause();
        Assert.Equal(("Play", "On your desktop, paused"), (k.S.Details.Pause!.Text, k.S.Details.Line));
        Assert.Contains("paused: Title a", k.S.Subtitle);
        k.W.TogglePause();
        Assert.Equal(new[] { "pause True", "pause False" }, k.Calls);
        Assert.Equal("Pause", k.S.Details.Pause!.Text);
        k.Refuse["pause"] = "nothing is playing";
        k.W.TogglePause();
        Assert.Equal("Could not pause it: nothing is playing.", Told(k));
    }

    // ---- keys ----

    [Fact]
    public void The_arrows_Home_and_End_move_the_keyboard_and_the_details_follow()
    {
        var k = WindowKit.Usual(); k.Own.AddRange(new[] { WindowKit.Card("d"), WindowKit.Card("e") });
        foreach (var (key, columns, to) in new[] { (K.Right, 3, "b"), (K.Down, 3, "e"), (K.Down, 3, "e"), (K.Up, 3, "b"), (K.Left, 3, "a"), (K.Left, 3, "a"), (K.End, 3, "e"), (K.Home, 3, "a"), (K.Down, 0, "b") }) {
            Assert.True(k.W.Key(key, P.Grid, columns));
            Assert.Equal((to, to), (k.W.Focused, k.S.Details.Id));
            Assert.Equal(to, k.S.Tiles.Single(t => t.TabStop).Id);
        }
        Assert.Equal(new[] { "b", "e", "b", "a", "e", "a", "b" }, k.GoTo.Select(g => g.Card));
        Assert.Empty(k.Calls);
    }

    [Fact]
    public void Left_and_Right_on_the_tabs_change_the_view_and_the_keyboard_stays_on_them()
    {
        var k = WindowKit.Usual();
        Assert.True(k.W.Key(K.Right, P.Tabs));
        Assert.Equal((WallpaperView.BuiltIn, new WallpaperGoTo(null, WallpaperView.BuiltIn)), (k.W.View, k.GoTo.Last()));
        k.W.Key(K.Left, P.Tabs);
        Assert.Equal((WallpaperView.Library, "a"), (k.W.View, k.W.Focused));
        Assert.False(k.W.Key(K.Down, P.Tabs));
        Assert.False(k.W.Key(K.Enter, P.Tabs));
    }

    [Fact]
    public void Keys_are_left_alone_where_they_mean_something_else()
    {
        var k = WindowKit.Usual();
        foreach (var key in Enum.GetValues<K>().Where(x => x != K.Escape)) foreach (var at in new[] { P.Typing, P.Elsewhere }) Assert.False(k.W.Key(key, at));
        Assert.False(k.W.Key(K.Escape, P.Typing));
        Assert.Equal((0, 0), (k.Calls.Count, k.Closed));
        k.Own.Clear(); k.Push();
        Assert.False(k.W.Key(K.Enter, P.Grid));
    }

    [Fact]
    public void Escape_takes_the_notice_away_first_and_then_closes()
    {
        var k = WindowKit.Usual();
        k.W.Drop(Array.Empty<string?>(), files: false);
        Assert.Equal("Nothing was added: only files and folders can be dropped here.", Told(k));
        Assert.True(k.W.Key(K.Escape, P.Grid));
        Assert.Equal((null, 0), (k.S.Notice, k.Closed));
        k.W.Key(K.Escape, P.Elsewhere);
        Assert.Equal(1, k.Closed);
    }

    /// The line that asks for a pick is only there while cards are up and none is picked, and that never happens.
    [Fact]
    public void With_cards_up_one_is_always_picked_so_the_side_never_has_to_ask_for_one()
    {
        var k = WindowKit.Usual();
        void Picked(string when) => Assert.True(k.W.Focused != null && k.S.Details is { Id: not null, Hint: "" }, when);
        Picked("opened");
        k.W.Switch(WallpaperView.BuiltIn); Picked("the other tab");
        k.W.PickChip("Sea"); Picked("a category");
        k.W.Switch(WallpaperView.Library); Picked("back");
        k.W.Pick("b"); k.W.Key(K.Delete, P.Grid); Picked("the picked one removed");
    }

    // ---- remove and undo ----

    [Fact]
    public void Delete_removes_at_once_and_the_keyboard_goes_to_the_next_card()
    {
        var k = WindowKit.Usual();
        k.W.Pick("b"); k.W.Key(K.Delete, P.Grid);
        Assert.Equal(new[] { "a", "c" }, Ids(k));
        Assert.Equal(("c", "c"), (k.W.Focused, k.GoTo.Last().Card));
        Assert.Equal(("Removed \"Title b\".", "Undo (20 s)", "Undo"), (k.S.Notice!.Strong, k.S.Notice.Undo!.Text, k.S.Notice.Undo.Name));
        k.W.Key(K.Delete, P.Grid);              // the last one: back to the one before
        Assert.Equal("a", k.W.Focused);
        k.W.Key(K.Delete, P.Grid);
        Assert.Equal((null, "No wallpapers yet"), (k.W.Focused, k.S.Empty!.Title));
        Assert.Equal("", k.S.Details.Hint);
        WindowKit.Words(k.W);
    }

    [Fact]
    public void A_key_held_down_moves_on_but_removes_and_sets_only_one()
    {
        var k = WindowKit.Usual();
        k.W.Pick("a");
        Assert.True(k.W.Key(K.Right, P.Grid, 3, held: true));
        Assert.Equal("b", k.W.Focused);
        k.W.Key(K.Delete, P.Grid);
        Assert.True(k.W.Key(K.Delete, P.Grid, 1, held: true));      // the next card has the keys now: Undo brings only one back
        Assert.Equal(new[] { "a", "c" }, Ids(k));
        string on = k.S.Subtitle;
        Assert.True(k.W.Key(K.Enter, P.Grid, 1, held: true));
        Assert.Equal(on, k.S.Subtitle);
    }

    [Fact]
    public void The_Remove_button_moves_the_details_on_but_not_the_keyboard()
    {
        var k = WindowKit.Usual();
        k.W.Pick("b"); k.W.Remove("b");
        Assert.Equal("c", k.W.Focused);
        Assert.Empty(k.GoTo);
        k.W.Pick("a"); k.W.Remove("c");         // not the one he is on
        Assert.Equal("a", k.W.Focused);
    }

    [Fact]
    public void Undo_counts_down_and_leaves_when_it_is_too_late()
    {
        var k = WindowKit.Usual();
        k.W.Remove("b");
        k.Wait(1); Assert.Equal(19, k.S.Notice!.Undo!.SecondsLeft);
        k.Wait(18.5); Assert.Equal(1, k.S.Notice!.Undo!.SecondsLeft);
        k.Wait(1); Assert.Null(k.S.Notice);
        Assert.Empty(k.Timers);
        k.W.Undo();
        Assert.Equal(new[] { "remove b" }, k.Calls);
    }

    [Fact]
    public void Undo_brings_it_back_in_its_place_with_the_keyboard_on_it()
    {
        var k = WindowKit.Usual();
        k.W.Remove("b");
        k.Held = true;
        k.W.Undo(); k.W.Undo();
        Assert.False(k.S.Notice!.Undo!.Enabled);
        k.Wait(30);                             // pressed in time: it does not vanish while it works
        Assert.NotNull(k.S.Notice);
        k.Flush();
        Assert.Equal(new[] { "a", "b", "c" }, Ids(k));
        Assert.Equal(("b", "b", null), (k.W.Focused, k.GoTo.Last().Card, k.S.Notice));
        Assert.Equal(new[] { "remove b", "undo b" }, k.Calls);
    }

    [Fact]
    public void Other_news_stops_the_countdown_and_a_failed_undo_says_so()
    {
        var k = WindowKit.Usual();
        k.W.Remove("b");
        k.W.Drop(Array.Empty<string?>(), files: true);
        k.Wait(40);
        Assert.StartsWith("Nothing was added: Mantle could not read where", Told(k));
        k.Refuse["undo"] = "it can no longer be undone";
        k.W.Remove("c"); k.W.Undo();
        Assert.Equal("Could not undo: it can no longer be undone.", Told(k));
        k.Refuse["undo"] = "";
        k.W.Remove("a"); k.W.Undo();
        Assert.StartsWith("Could not undo: something went wrong", Told(k));
    }

    [Fact]
    public void A_removal_that_failed_leaves_the_card()
    {
        var k = WindowKit.Usual();
        k.Refuse["remove"] = "\"Title b\" is being copied right now";
        k.W.Remove("b");
        Assert.Equal("Could not remove \"Title b\": it is being copied right now.", Told(k));
        Assert.Equal(3, k.S.Tiles.Count);
        Assert.Null(k.S.Notice!.Undo);
    }

    // ---- built-in photos ----

    static WindowKit Photos() { var k = WindowKit.Usual(); k.W.Switch(WallpaperView.BuiltIn); return k; }

    [Fact]
    public void The_built_in_view_has_its_photos_chips_and_credit()
    {
        var k = Photos();
        Assert.Equal(new[] { "Peak", "Wave", "Ridge", "Bay" }, k.S.Tiles.Select(t => t.Title));
        Assert.Equal(new[] { "All", "Mountains", "Sea" }, k.S.Chips.Select(c => c.Name));
        Assert.Equal("Photos from Unsplash, free under the Unsplash License. Pick one to use it; its photographer is credited here.", k.S.Credit!.Text);
        Assert.Equal(("Photo", "Mountains", "Peak, built-in photo"), (k.S.Tiles[0].Chip, k.S.Tiles[0].Line, k.S.Tiles[0].Name));
        Assert.Contains("Photo by A. Person on Unsplash", k.S.Tiles[0].Tip);
        k.W.PickChip("Sea");
        Assert.Equal((new[] { "Wave", "Bay" }, "Built-in wallpapers, Sea", "Use a random Sea photo"), (k.S.Tiles.Select(t => t.Title).ToArray(), k.S.GridName, k.S.Shuffle!.Tip), Same);
        Assert.Equal("builtin:Wave", k.Scrolled.Last());
        k.W.PickChip("nothing like it");
        Assert.Equal("Sea", k.S.Chips.Single(c => c.On).Name);
        k.Base = k.Base with { Categories = new[] { "Mountains" } }; k.Push();     // a chip that is gone
        Assert.Equal((4, "All"), (k.S.Tiles.Count, k.S.Chips.Single(c => c.On).Name));
        k.W.Switch(WallpaperView.Library);
        Assert.Equal((0, null, null), (k.S.Chips.Count, k.S.Shuffle, k.S.Credit));
        WindowKit.Words(k.W);
    }
    static bool Same((string[], string, string) a, (string[], string, string) b) => a.Item1.SequenceEqual(b.Item1) && a.Item2 == b.Item2 && a.Item3 == b.Item3;

    [Fact]
    public void A_view_or_a_chip_goes_to_the_one_on_the_desktop_or_else_to_the_first()
    {
        var k = Photos();
        Assert.Equal(("builtin:Peak", "builtin:Peak"), (k.W.Focused, k.S.Details.Id));
        k.W.Switch(WallpaperView.Library); k.W.Pick("c");
        k.W.Switch(WallpaperView.BuiltIn); k.W.Switch(WallpaperView.Library);
        Assert.Equal(("a", "a"), (k.W.Focused, k.S.Details.Id));
        k.W.Switch(WallpaperView.BuiltIn); k.W.Set("builtin:Bay");
        k.W.PickChip("Mountains"); Assert.Equal("builtin:Peak", k.W.Focused);
        k.W.PickChip("Sea"); Assert.Equal(("builtin:Bay", "builtin:Bay"), (k.W.Focused, k.S.Details.Id));
        k.W.Pick("builtin:Wave"); k.W.PickChip("All");
        Assert.Equal("builtin:Wave", k.W.Focused);              // still there, so nothing moves under him
        k.W.Switch(WallpaperView.Library);
        Assert.Equal("a", k.W.Focused);                         // the desktop's is in the other view: the first
    }

    [Fact]
    public void Shuffle_keeps_to_the_chip_and_the_tick_credit_and_head_follow()
    {
        var k = Photos();
        k.W.PickChip("Mountains"); k.W.Shuffle();
        Assert.Equal("shuffle Mountains", k.Calls.Single());
        Assert.Equal(("builtin:Ridge", "builtin:Ridge"), (k.S.Tiles.Single(t => t.Tick).Id, k.W.Focused));
        Assert.Equal(("Ridge · Photo by A. Person on Unsplash", "builtin:Ridge"), (k.S.Credit!.Text, k.S.Credit.Id));
        Assert.Contains("on your desktop: Ridge (built in)", k.S.Subtitle);
        k.W.PickChip("All"); k.W.Shuffle();
        Assert.Equal(("shuffle any", "Bay · Photographer not listed", null), (k.Calls.Last(), k.S.Credit!.Text, k.S.Credit.Id));
        k.Refuse["shuffle"] = "there is only one photo here";
        k.W.Shuffle();
        Assert.Equal("Could not shuffle: there is only one photo here.", Told(k));
    }

    [Fact]
    public void A_built_in_photo_has_no_Remove_Pause_or_settings()
    {
        var k = Photos();
        k.W.Set("builtin:Peak");
        var d = k.S.Details;
        Assert.Equal(("Built-in photo · Mountains", null, null, null), (d.Meta, d.Remove, d.Pause, k.W.Editor));
        Assert.Equal(("Photo by A. Person on Unsplash", "Open the photo's page: https://example.com/Peak"), (d.Credit!.Text, d.Credit.Tip));
        k.W.Key(K.Delete, P.Grid);
        Assert.Equal("\"Peak\" is built in: it ships with Mantle, so it cannot be removed. It only shows on your desktop while you pick it.", Told(k));
        Assert.DoesNotContain(k.Calls, c => c.StartsWith("remove"));
    }

    [Fact]
    public void The_credit_opens_the_photos_page_and_a_test_run_only_says_so()
    {
        var k = Photos();
        k.W.OpenCredit("builtin:Peak");
        Assert.Equal("https://example.com/x", k.Opened.Single());
        k.W.PageFailed("no browser is set");
        Assert.Equal("Could not open the photo's page: no browser is set.", Told(k));
        k.Base = k.Base with { Test = true }; k.Push();
        k.W.OpenCredit("builtin:Peak");
        Assert.Single(k.Opened);
        Assert.Equal("Test run, nothing opened: Mantle would open https://example.com/x.", Told(k));
        Assert.EndsWith("test run", k.S.Subtitle);
    }

    [Fact]
    public void Built_in_photos_that_cannot_be_read_say_why()
    {
        var k = WindowKit.Usual(); k.Photos.Clear();
        k.Base = k.Base with { BuiltInOk = false, BuiltInReason = "the photo list is missing", Categories = Array.Empty<string>() };
        k.W.Switch(WallpaperView.BuiltIn);
        Assert.Equal(("Built-in !", "Can't read them: the photo list is missing."), (k.S.Tabs[1].Text, k.S.Tabs[1].Tip));
        Assert.Equal(("The built-in wallpapers could not be read", "The photo list is missing. Your own library is not affected."), (k.S.Empty!.Title, k.S.Empty.Text));
        Assert.Equal((0, null, null), (k.S.Chips.Count, k.S.Shuffle, k.S.Credit));
        k.W.Shuffle();
        Assert.Empty(k.Calls);
        k.Base = k.Base with { BuiltInOk = true, BuiltInNote = "2 entries of the photo list were left out" };
        k.Push();
        Assert.Equal(("2 entries of the photo list were left out.", "No built-in wallpapers"), (k.S.ViewNote, k.S.Empty!.Title));
        WindowKit.Words(k.W);
    }

    [Fact]
    public void A_missing_photo_or_small_picture_is_told_on_its_card()
    {
        var k = Photos();
        k.Edit("builtin:Peak", c => c with { Health = WallpaperHealth.No("its photo is missing from Mantle's folder"), Thumb = null });
        k.Edit("builtin:Wave", c => c with { ThumbNote = "Its small picture is missing, so the whole photo is shown." });
        k.Push();
        Assert.Equal((true, "Its photo is missing from Mantle's folder", "No thumbnail picture"), (k.Tile("builtin:Peak").Bad, k.Tile("builtin:Peak").Line, k.Tile("builtin:Peak").Placeholder));
        k.W.Pick("builtin:Wave");
        Assert.Contains("Its small picture is missing", k.S.Details.Notes.Single());
        k.Photos.RemoveAt(0);
        k.Gone.Add(WindowKit.Photo("Old", "Sea") with { Health = WallpaperHealth.No("it is not in this version of Mantle"), Selected = true });
        k.Selected = "builtin:Old"; k.Push();
        Assert.Contains("\"Old\" can't be shown on your desktop: it is not in this version of Mantle.", k.S.Warnings);
        Assert.Contains("can't play: Old (built in)", k.S.Subtitle);
    }

    // ---- empty and broken libraries ----

    [Fact]
    public void An_empty_library_offers_to_add_and_leads_to_the_photos()
    {
        var k = WindowKit.Usual(); k.Own.Clear(); k.Selected = null;
        Assert.Equal(new WallpaperEmpty("No wallpapers yet", "Add a video, GIF or picture, or drop files on this window.", "Add wallpapers…", "Or pick one of the built-in photos"), k.S.Empty);
        k.W.EmptyLink();
        Assert.Equal(new WallpaperGoTo("builtin:Peak", WallpaperView.BuiltIn), k.GoTo.Last());
        k.W.Switch(WallpaperView.Library);
        k.Base = k.Base with { Importing = (1, 4) }; k.Push();
        Assert.Equal("1 of 4 so far. They appear here as they arrive.", k.S.Empty!.Text);
        Assert.Contains("copying from Lively 1/4", k.S.Subtitle);
        k.Photos.Clear(); k.Base = k.Base with { Importing = null }; k.Push();
        Assert.Null(k.S.Empty!.Link);
    }

    [Fact]
    public void Trouble_with_the_library_file_stays_on_screen_until_it_is_over()
    {
        var k = WindowKit.Usual();
        k.Base = k.Base with { SaveError = "this change was not saved: another app is using it" }; k.Push();
        k.W.DismissNotice();
        Assert.Equal("This change was not saved: another app is using it. What you see now is forgotten when Mantle restarts.", k.S.Warnings.Single());
        k.Base = k.Base with { LoadError = "the library was damaged", SaveError = "the library was damaged" }; k.Push();
        Assert.Equal("The library was damaged.", k.S.Warnings.Single());
        k.Base = k.Base with { LoadError = "", SaveError = "" }; k.Push();
        Assert.Empty(k.S.Warnings);
    }

    [Fact]
    public void A_reading_that_fails_is_told_and_the_next_one_clears_it()
    {
        var k = WindowKit.Usual(); k.Refuse["read"] = "";
        Assert.Equal((0, "The library could not be read"), (k.S.Waiting, k.S.Empty!.Title));
        WindowKit.Words(k.W);
        k.Refuse.Clear(); k.Push();
        Assert.Equal(3, k.S.Tiles.Count);
        k.Refuse["read"] = ""; k.Push();
        Assert.Equal((3, "What is shown here may be out of date: something went wrong inside Mantle."), (k.S.Tiles.Count, k.S.Warnings.Single()));
    }

    [Fact]
    public void Every_word_is_there_for_the_states_a_card_can_be_in()
    {
        var k = WindowKit.Usual();
        k.Own.Add(WindowKit.Card("w", "web") with { SysInfo = true, Author = "A. Person", Desc = "About it" });
        k.Edit("a", c => c with { Runtime = new("loading", "", Array.Empty<string>()) });
        Assert.Equal("On your desktop, loading", k.Tile("a").Line);
        k.Edit("a", c => c with { Runtime = new("error", "the video is damaged", Array.Empty<string>()) }); k.Push();
        Assert.Equal(("Did not play: the video is damaged", true), (k.Tile("a").Line, k.S.Details.Bad));
        Assert.Contains("can't play: Title a", k.S.Subtitle);
        k.Edit("a", c => c with { Runtime = new("ready", "it has no sound", new[] { "a line from the page" }) }); k.Push();
        Assert.Equal(("It has no sound.", "a line from the page"), (k.S.Details.Trouble, k.S.Details.PageNotes.Single()));
        k.W.Pick("w");
        Assert.Equal(("Web · Added 2026-03-01 · by A. Person", 1), (k.S.Details.Meta, k.S.Details.Notes.Count));
        Assert.StartsWith("Its GPU and network charts read 0: Mantle feeds it CPU and memory only", k.S.Details.Notes[0]);
        k.Selected = "w"; k.Edit("w", c => c with { Runtime = new("loading", "", Array.Empty<string>()) }); k.Push();
        Assert.Equal("On your desktop, loading", k.Tile("w").Line);
        k.Edit("w", c => c with { Runtime = new("ready", "", new[] { "a line from the page" }) }); k.Push();
        Assert.Equal(("On your desktop", "a line from the page"), (k.Tile("w").Line, k.S.Details.PageNotes.Single()));
        k.Edit("w", c => c with { Runtime = new("error", "its page could not be opened", Array.Empty<string>()) }); k.Push();
        Assert.True(k.Tile("w").Bad);
        WindowKit.Words(k.W);
    }

    // ---- words and looks no other test reads ----

    [Fact]
    public void Each_button_and_tab_says_what_it_does()
    {
        var k = WindowKit.Usual(); k.Selected = "a";
        Assert.Equal("Helm's photos, free under the Unsplash License", k.S.Tabs[1].Tip);
        var d = k.S.Details;
        Assert.Equal(("Stop the wallpaper moving until you press Play", "Delete (you can undo it)"), (d.Pause!.Tip, d.Remove!.Tip));
        k.W.TogglePause();
        Assert.Equal(("Play", "Play the wallpaper again"), (k.S.Details.Pause!.Text, k.S.Details.Pause.Tip));
        k.W.Pick("b");
        Assert.Equal(("Set as wallpaper", "Enter"), (k.S.Details.Set!.Text, k.S.Details.Set.Tip));
        Assert.Equal("Also copies wallpapers you removed from Mantle", k.S.Lively!.Restore!.Tip);
        var f = WindowKit.Usual(); f.Refuse["read"] = "";
        Assert.Equal("Something went wrong inside Mantle. Close this window and open it again; if that does not help, restart Mantle.", f.S.Empty!.Text);
    }

    /// The window's own files, as they are compiled: what it may be painted with. Its colours, corners and rings are made in code.
    [Fact]
    public void It_is_painted_with_the_themes_brushes_and_the_accent_marks_the_picked_one_and_the_main_button()
    {
        string dir = Path.Combine(WallKit.RepoRoot(), "native", "src", "Mantle.App", "Surfaces");
        var all = Directory.GetFiles(Path.Combine(dir, "Wallpapers"), "Wallpapers*.cs").SelectMany(File.ReadAllLines).Where(l => !l.TrimStart().StartsWith("//")).ToArray();
        string[] With(string p) => all.Where(l => Regex.IsMatch(l, p)).Select(l => l.Trim()).ToArray();
        // every brush asked for by name is one of the theme's
        var names = all.SelectMany(l => Regex.Matches(l, @"_ui\.B\(""(\w*)""").Select(m => m.Groups[1].Value)).Distinct().ToArray();
        Assert.True(names.Length >= 6, "the scan found next to nothing");
        Assert.All(names.Where(n => n != ""), n => Assert.StartsWith("Lv", n));   // "" is the see-through one
        // WALL-015: filled with the accent are the tick and the main button (as it is made, and as it can be pressed or not), nothing else
        Assert.Single(With(@"Background = _ui\.B\(OwnedInk\.AccentKey\)"));
        Assert.Equal(2, With(@"\.Fills\(.*AccentKey").Length);
        Assert.Empty(With(@"(Background = _ui\.B|Fills)\(""LvBarWarn"));
        Assert.Empty(With("GradientBrush|DropShadow|ThemeShadow"));
        // WALL-043: the card in the details has the grey wash, a hovered one the faint wash; pressed is the shared button's own
        Assert.Single(With(@"b\.Fills\(c\.Focused \? ""LvBarFillOn"" : """", c\.Focused \? ""LvBarFillOn"" : ""LvBarFillHover""\)"));
        // WALL-016: one thing fades, and not for a person who asked for less movement
        Assert.Contains("if (!LevitateMotion.Reduced())", Assert.Single(With("BrushTransition|Storyboard|KeyFrame|ImplicitAnimation|ThemeTransition")));
        // WALL-046: the picture of a card that cannot play is dimmed
        Assert.Single(With(@"Photo\.Opacity = c\.Bad \? \.45 : 1;"));
        // WALL-017: the app's own font and the usual pointer everywhere
        Assert.Empty(With("ProtectedCursor|InputSystemCursor|FontFamily"));
        // WALL-018: the ring of the keyboard, on every button of the window
        string button = File.ReadAllText(Path.Combine(dir, "TaskManagerWindow", "TaskUi.cs")).Split("class TaskButton : ContentControl")[1];
        Assert.Contains("UseSystemFocusVisuals = true; FocusVisualPrimaryThickness = new Thickness(2)", button);
        Assert.Contains("FocusVisualPrimaryBrush = ui.B(OwnedInk.AccentKey)", button);
        Assert.Contains("_down ? \"LvBarFillPressed\"", button);
        Assert.Empty(With(@"new (Button|HyperlinkButton|ToggleButton)\b"));
    }

    // ---- adding ----

    [Fact]
    public void Adding_says_what_came_in_and_what_did_not()
    {
        var k = WindowKit.Usual();
        k.Adding = p => { k.Own.Add(WindowKit.Card("n")); return new WallpaperAdded[] { new(@"X:\in\n.mp4", true, "", "n", "Title n"), new(@"X:\in\bad.exe", false, "\".exe\" is not a kind Mantle can use") }; };
        k.Open(); k.Held = true;
        k.W.Add(new[] { @"X:\in\n.mp4", @"X:\in\bad.exe" });
        Assert.Contains("adding 2", k.S.Subtitle);
        k.Flush();
        Assert.Equal(("n", "n"), (k.W.Focused, k.Scrolled.Last()));
        Assert.Equal(("Added 1:", "Title n. 1 could not be added:", "bad.exe: \".exe\" is not a kind Mantle can use", true),
            (k.S.Notice!.Strong, k.S.Notice.Text, k.S.Notice.Lines.Single(), k.S.Notice.Bad));
        Assert.DoesNotContain("adding", k.S.Subtitle);
        k.Held = false;
        k.Adding = _ => new WallpaperAdded[] { new(@"X:\in\bad.exe", false, "it is an empty file"), new("", false, "this change was not saved: the disk is full") };
        k.W.Add(new[] { @"X:\in\bad.exe" });
        Assert.Equal("1 could not be added: bad.exe: it is an empty file This change was not saved: the disk is full.", Told(k));
        k.W.DismissNotice(); k.W.Add(Array.Empty<string>());
        Assert.Null(k.S.Notice);
    }

    [Fact]
    public void Several_folders_chosen_at_once_are_added_in_one_go_and_each_is_answered_for()
    {
        var k = WindowKit.Usual();
        var asked = new List<string?[]>();
        k.Adding = p =>
        {
            asked.Add(p.ToArray());
            k.Own.Add(WindowKit.Card("rain", "web")); k.Own.Add(WindowKit.Card("snow", "web"));
            return new WallpaperAdded[] { new(@"X:\in\Rain", true, "", "rain", "Title rain"), new(@"X:\in\Snow", true, "", "snow", "Title snow"), new(@"X:\in\Empty", false, "it has no page") };
        };
        k.W.Add(new[] { @"X:\in\Rain", @"X:\in\Snow", @"X:\in\Empty" });
        Assert.Equal(new[] { @"X:\in\Rain", @"X:\in\Snow", @"X:\in\Empty" }, asked.Single());
        Assert.Equal(5, k.S.Tiles.Count);
        Assert.Equal("Added 2: Title rain, Title snow. 1 could not be added: Empty: it has no page", Told(k));
    }

    [Fact]
    public void Dragging_files_over_it_shows_where_they_go()
    {
        var k = WindowKit.Usual();
        k.W.DragEnter(files: false); Assert.False(k.S.Dropping);
        k.W.DragEnter(true); k.W.DragEnter(true); k.W.DragLeave();
        Assert.True(k.S.Dropping);
        k.W.DragLeave(); Assert.False(k.S.Dropping);
        k.W.DragLeave(); k.W.DragEnter(true);
        k.W.Drop(new[] { "x" }, files: true);
        Assert.False(k.S.Dropping);
        Assert.Equal("add 1", k.Calls.Single());
    }

    [Fact]
    public void A_drop_with_nothing_to_add_says_why()
    {
        foreach (var (files, why) in new[] { (true, "Mantle could not read where the dropped files are on disk. Drop files or folders from File Explorer."), (false, "only files and folders can be dropped here.") }) {
            var k = WindowKit.Usual();
            k.W.DragEnter(true);
            k.W.Drop(Array.Empty<string>(), files);
            Assert.False(k.S.Dropping);
            Assert.Empty(k.Calls);
            Assert.Equal(("Nothing was added:", why, true), (k.S.Notice!.Strong, k.S.Notice.Text, k.S.Notice.Bad));
        }
    }

    /// The side is never left empty: the hint in it is only for a view that has cards and no focus, and there is none.
    [Fact]
    public void Something_is_always_in_the_details_while_there_is_a_card()
    {
        var k = WindowKit.Usual();
        void Has() { Assert.NotNull(k.W.Focused); Assert.Equal("", k.S.Details.Hint); Assert.NotEqual("", k.S.Details.Title); }
        Has();
        k.W.Switch(WallpaperView.BuiltIn); Has();
        k.W.Switch(WallpaperView.Library); Has();
        k.W.Key(K.Delete, P.Grid); Has();
    }

    [Fact]
    public void An_older_reading_never_replaces_a_newer_one()
    {
        var k = WindowKit.Usual();
        var slow = new Queue<Action>(); var ui = new Queue<Action>(); bool late = false;
        var w = new WallpapersWindow(k, new WallpaperLanes(a => a(), a => a(), a => { if (late) ui.Enqueue(a); else a(); }, (_, _) => { }));
        late = true;
        w.Add(new[] { "x" });                   // read before the removal …
        late = false;
        k.Own.RemoveAt(2); k.Push();
        Assert.Equal(2, w.Show.Tiles.Count);
        foreach (var a in ui) a();              // … and back after it
        Assert.Equal(2, w.Show.Tiles.Count);
        Assert.DoesNotContain("adding", w.Show.Subtitle);
    }

    // ---- Lively, pauses ----

    [Fact]
    public void The_import_shows_its_progress_and_its_report()
    {
        var k = WindowKit.Usual();
        Assert.Equal("Nothing imported yet.", k.S.Lively!.Text);
        k.Held = true;
        k.W.Import(false); k.W.Import(true);
        Assert.Equal(("Copying from Lively…", false, false), (k.S.Lively!.Text, k.S.Lively.CopyNew!.Enabled, k.S.Lively.Restore!.Enabled));
        k.Base = k.Base with { Report = new("2026-03-04T12:00:00Z", true, "1 of 3 in the library", new LivelyLine[] { new("x", "X", true, ""), new("y", "Y", false, "its video is missing"), new("z", "Z", false, "", true) }, null) };
        k.Flush(); k.Held = false;
        Assert.Equal(new[] { "import False" }, k.Calls);
        Assert.Equal("From Lively: 2 of 2 in the library.", Told(k));
        Assert.Matches(@"^Last import 2026-03-0\d \d\d:\d\d: 1 of 3 in the library\.$", k.S.Lively!.Text);
        Assert.Equal(new[] { ("X", "ok", false), ("Y", "not imported: its video is missing", true), ("Z", "removed, not copied", true) }, k.S.Lively.Lines.Select(x => (x.Title, x.Text, x.Bad)));
        k.W.Import(true);
        Assert.Equal("From Lively: 2 of 2 in the library, including any you had removed.", Told(k));
        k.Report = new("", false, "", Array.Empty<LivelyLine>(), null);
        k.W.Import(true);                       // no reason at all is no crash
        Assert.True(k.S.Notice!.Bad);
        k.Base = k.Base with { LivelyInstalled = false }; k.Push();
        Assert.EndsWith("Lively is no longer installed; every wallpaper above is Mantle's own copy.", k.S.Lively!.Text);
        k.W.Import(false);
        Assert.Equal((3, null, null), (k.Calls.Count, k.S.Lively.CopyNew, k.S.Lively.Restore));
        k.Base = k.Base with { Report = null }; k.Push();
        Assert.Equal("Lively is not installed, so there is nothing to import.", k.S.Lively!.Text);
    }

    [Fact]
    public void The_closed_sections_open_and_say_what_the_desktop_does()
    {
        var k = WindowKit.Usual();
        Assert.Equal((false, false, "Nothing reported yet."), (k.S.Pauses!.Open, k.S.Lively!.Open, k.S.Pauses.Now));
        k.W.TogglePauses(); k.W.ToggleLively();
        k.Base = k.Base with { RulesFromLively = true, LivelySettings = "the file is damaged", State = k.Base.State with { Reason = "paused: a full-screen app is in front", RulesOk = false, RulesReason = "the battery could not be read" },
            Rules = new WallpaperRuleLine[] { new("On battery", "Pause", true, "") } };
        k.Push();
        Assert.Equal((true, true, "Paused: a full-screen app is in front.", 3, "On battery"), (k.S.Pauses!.Open, k.S.Lively!.Open, k.S.Pauses.Now, k.S.Pauses.Notes.Count, k.S.Pauses.Rules.Single().Label));
        Assert.Contains("Lively's settings could not be read (the file is damaged), so these are Lively's defaults.", k.S.Pauses.Notes);
        k.W.TogglePauses();
        Assert.False(k.S.Pauses!.Open);
        Assert.Equal(@"Mantle's library: X:\made-up\wallpapers", k.S.Lively!.Where);
    }

    // ---- small pictures of videos ----

    static WindowKit Undrawn()
    {
        var k = WindowKit.Usual();
        foreach (string id in new[] { "a", "c" }) k.Edit(id, c => c with { NeedsThumb = true, Thumb = null });
        return k;
    }

    [Fact]
    public void Videos_get_their_pictures_one_at_a_time()
    {
        var k = Undrawn(); k.Open(thumbs: true);
        Assert.Equal(@"draw a X:\made-up\a.mp4", k.Calls.Single());
        Assert.Equal(("Making a thumbnail…", "Making a thumbnail…"), (k.Tile("a").Placeholder, k.Tile("c").Line));
        k.W.ThumbDone("c", new byte[1]);        // not the one that was asked for
        k.W.ThumbDone("a", new byte[7]);
        Assert.Equal(new[] { "thumb a 7", @"draw c X:\made-up\c.mp4" }, k.Calls.Skip(1));
        k.W.ThumbFailed("c", WallpaperThumbTrouble.Damaged);
        Assert.Equal("nothumb c: the video is damaged, or Windows has nothing that can decode it", k.Calls.Last());
        Assert.True(k.Tile("c").Bad);
        k.Wait(20);
        Assert.Equal(4 + 0, k.Calls.Count);     // a limit that was met says nothing
        WindowKit.Words(k.W);
    }

    [Fact]
    public void A_video_that_gives_no_picture_in_15_seconds_is_given_up_once()
    {
        var k = Undrawn(); k.Refuse["nothumb"] = "no"; k.Open(thumbs: true);
        k.Wait(14.9); Assert.Single(k.Calls);
        k.Wait(0.2);
        Assert.Equal("nothumb a: it did not produce a frame within 15 seconds", k.Calls[1]);
        k.W.ThumbDone("a", new byte[1]);        // too late
        k.Wait(16); k.Push(); k.Wait(60);
        Assert.Equal(4, k.Calls.Count);         // a and c once each, never again in this window
        Assert.Equal("No thumbnail", k.Tile("a").Placeholder);
        Assert.DoesNotContain(k.S.Tiles, t => t.Line.Contains("Making"));      // nothing is being made any more
    }

    [Fact]
    public void The_frame_and_the_part_of_it_that_are_drawn()
    {
        Assert.Equal((0, 0.5, 1), (WallpaperThumbJob.At(TimeSpan.Zero).TotalSeconds, WallpaperThumbJob.At(TimeSpan.FromSeconds(5)).TotalSeconds, WallpaperThumbJob.At(TimeSpan.FromMinutes(3)).TotalSeconds));
        Assert.Equal(new GlassRect(0, 0, 1920, 1080), WallpaperThumbJob.Crop(1920, 1080));
        Assert.Equal(new GlassRect(240, 0, 1920, 1080), WallpaperThumbJob.Crop(2400, 1080));
        Assert.Equal(new GlassRect(0, 656, 1080, 608), WallpaperThumbJob.Crop(1080, 1920));
        Assert.Equal((1, 1), (WallpaperThumbJob.Crop(1, 1).W, WallpaperThumbJob.Crop(1, 1).H));
    }

    // ---- closing, lanes ----

    [Fact]
    public void A_closed_window_draws_and_moves_nothing()
    {
        var k = WindowKit.Usual(); k.Open(); k.Held = true;
        int drawn = 0; k.W.Changed += () => drawn++;
        k.W.Set("b"); k.W.Remove("c"); int before = drawn;
        k.W.Dispose(); k.W.Dispose(); k.Push(); k.Flush(); k.Wait(60);
        Assert.Equal((before, new[] { "set b", "remove c" }.Length), (drawn, k.Calls.Count));   // what he asked for is still done
        Assert.Empty(k.GoTo);
    }

    [Fact]
    public async System.Threading.Tasks.Task A_real_lane_keeps_its_order_and_survives_an_exception()
    {
        var lane = new WallpaperLanes.OneAtATime(); var seen = new List<int>();
        var done = new System.Threading.Tasks.TaskCompletionSource();
        for (int i = 0; i < 50; i++) { int n = i; lane.Run(() => { if (n == 10) throw new InvalidOperationException(); seen.Add(n); }); }
        lane.Run(done.SetResult);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(Enumerable.Range(0, 50).Where(n => n != 10), seen);
    }
}
