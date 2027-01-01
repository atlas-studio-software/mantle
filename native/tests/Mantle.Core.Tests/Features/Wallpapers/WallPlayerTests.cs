using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Wallpapers;
using Xunit;

namespace Mantle.Core.Tests.Features.Wallpapers;

/// What the desktop's player does, against a screen that only takes notes (ui/desktop/wall-player.test.js's cases and more).
public class WallPlayerTests
{
    sealed class Screen : IWallScreen
    {
        public readonly List<string> Did = new();
        public readonly Dictionary<int, (DeskItem Item, bool Held, bool Seen)> On = new();
        public double? At = 1;
        public int Most;
        public void Load(int n, DeskItem i, bool held) { On.Add(n, (i, held, false)); Most = Math.Max(Most, On.Count); Did.Add($"load {i.Id}{(held ? " held" : "")}"); }
        public void Look(int n, WallpaperLook l) => Did.Add($"look {On[n].Item.Id} {l.Fit} {l.Rate}");
        public void Page(int n, DeskItem i) => Did.Add($"page {On[n].Item.Id}");
        public void Hold(int n, bool held) { On[n] = On[n] with { Held = held }; Did.Add($"{(held ? "hold" : "go")} {On[n].Item.Id}"); }
        public void Reveal(int n, bool fade) { On[n] = On[n] with { Seen = true }; Did.Add($"{(fade ? "fade" : "show")} {On[n].Item.Id}"); }
        public void Drop(int n) { Did.Add($"drop {On[n].Item.Id}"); On.Remove(n); }
        public void Picture(int n) => Did.Add($"picture {On[n].Item.Id}");
        public void NoPicture(int n) => Did.Add($"no picture {On[n].Item.Id}");
        public void LetGo(int n) => Did.Add($"let go {On[n].Item.Id}");
        public void Return(int n, bool held) { On[n] = On[n] with { Held = held }; Did.Add($"return {On[n].Item.Id}{(held ? " held" : "")}"); }
        public double? Position(int n) => On[n].Item.Type == WallpaperKinds.Video ? At : null;
        public bool Making;
        public bool Starting(int n) => On.ContainsKey(n) && Making;
        public int Last => On.Keys.Max();
        public string[] Take() { var a = Did.ToArray(); Did.Clear(); return a; }
    }

    readonly Screen _s = new();
    readonly ManualScheduler _h = new();
    readonly List<string> _said = new(), _log = new();
    readonly WallPlayer _p;

    public WallPlayerTests()
    {
        _p = new WallPlayer(_s, _h.Delay, () => _h.NowMs, (id, state, why) => _said.Add($"{id} {state} {why}".TrimEnd()), _log.Add);
        _p.Resized(1920, 1080, 1);
        _p.Visible(true);
    }

    static DeskItem Item(string id, string type = "video", WallpaperLook? look = null)
        => new(id, "t", type, id + ".x", look ?? WallpaperLook.Plain, false, null, null, false, false);
    static DeskWallpaper Desk(DeskItem? i, bool paused = false, bool unload = false) => new(true, i == null, "", paused, unload, "", i);

    void Show(DeskItem i, int pick = 1) { _p.Apply(Desk(i), pick); _p.Drawn(_s.Last); _p.Faded(_s.Last); _s.Take(); }

    [Fact]
    public void A_new_one_fades_over_the_old_which_goes_only_after_that()
    {
        _p.Apply(Desk(Item("a", "picture")), 1);
        Assert.Null(_p.Showing);   // nothing is seen before its first frame
        _p.Drawn(1); _p.Faded(1);
        Assert.Equal(new[] { "load a", "fade a" }, _s.Take());
        _p.Apply(Desk(Item("b")), 2);
        Assert.Equal(new[] { "load b" }, _s.Take());
        Assert.Equal("a", _p.Showing!.Id);
        _p.Drawn(2);
        Assert.Equal(new[] { "fade b" }, _s.Take());
        _p.Faded(2);
        Assert.Equal(new[] { "drop a" }, _s.Take());
        Assert.Equal(new[] { "a loading", "a ready", "b loading", "b playing" }, _said);
    }

    void Pause(bool on, WallpaperLook? look = null) => _p.Apply(Desk(Item("a", look: look), paused: on), 1);

    /// "a" plays, is held, and is let go after its minute.
    void Away()
    {
        Show(Item("a"));
        Pause(true);
        _h.Advance(60000);
        _p.Pictured(_s.Last, null);
        Assert.Equal(new[] { "hold a", "picture a", "let go a" }, _s.Take());
        Assert.Contains("wallpaper a: let go after 60 s standing still", _log);
    }

    [Fact]
    public void A_video_that_stands_still_for_60_s_is_let_go_and_comes_back_behind_its_picture()
    {
        Show(Item("a"));
        Pause(true);
        _h.Advance(59999);
        Assert.Equal(new[] { "hold a" }, _s.Take());
        _h.Advance(1);
        Assert.Equal(new[] { "picture a" }, _s.Take());   // the player stays until the picture is on the screen
        _h.Advance(5000);
        _p.Pictured(_s.Last, null);
        Assert.Equal(new[] { "let go a" }, _s.Take());
        _h.Advance(3600000);
        Assert.Empty(_s.Take());
        Assert.Equal("a", _p.Showing!.Id);
        Pause(false);
        Assert.Equal(new[] { "return a" }, _s.Take());
        _h.Advance(400);
        Assert.Empty(_s.Take());                          // and the picture stays until the video's frame is there
        _p.Drawn(_s.Last);
        Assert.Equal(new[] { "no picture a" }, _s.Take());
        Assert.Contains("wallpaper a: playing again 400 ms after it was asked", _log);
        _h.Advance(600000);
        Assert.Empty(_s.Take());                          // a playing one is never let go
        Assert.Equal(new[] { "a loading", "a playing" }, _said);
        Pause(true);
        _h.Advance(60000);
        Assert.Equal(new[] { "hold a", "picture a" }, _s.Take());
    }

    [Fact]
    public void One_that_pauses_and_plays_every_few_seconds_is_never_let_go()
    {
        Show(Item("a"));
        for (int i = 0; i < 40; i++) { Pause(true); _h.Advance(59000); Pause(true); Pause(false); _s.At++; _h.Advance(3000); }
        Assert.DoesNotContain("picture a", _s.Take());
    }

    [Fact]
    public void A_picture_or_a_gif_is_never_let_go()
    {
        foreach (string type in new[] { "picture", "gif", "web" }) {
            Show(Item("a", type));
            _p.Apply(Desk(Item("a", type), paused: true), 1);
            _h.Advance(300000);
            Assert.DoesNotContain("picture a", _s.Take());
        }
    }

    [Fact]
    public void One_loaded_while_everything_stands_still_is_let_go_a_minute_after_its_first_frame()
    {
        Pause(true);
        _h.Advance(90000);
        Assert.Equal(new[] { "load a held" }, _s.Take());
        _p.Drawn(_s.Last);
        _h.Advance(59999);
        Assert.Equal(new[] { "show a" }, _s.Take());
        _h.Advance(1);
        Assert.Equal(new[] { "picture a" }, _s.Take());
    }

    [Fact]
    public void Without_a_picture_the_player_stays_and_it_is_tried_again_at_the_next_pause()
    {
        Show(Item("a"));
        Pause(true);
        _h.Advance(60000);
        _p.Pictured(_s.Last, "no picture of its frame (why)");
        Assert.Contains("wallpaper a: stands still, but is not let go: no picture of its frame (why)", _log);
        _h.Advance(600000);
        Assert.Equal(new[] { "hold a", "picture a" }, _s.Take());
        Pause(false);
        Pause(true);
        _h.Advance(60000);
        Assert.Equal(new[] { "go a", "hold a", "picture a" }, _s.Take());
    }

    [Fact]
    public void Played_while_its_picture_is_made_it_just_plays_on()
    {
        Show(Item("a"));
        Pause(true);
        _h.Advance(60000);
        Pause(false);
        _p.Pictured(_s.Last, null);   // too late
        Assert.Equal(new[] { "hold a", "picture a", "no picture a", "go a" }, _s.Take());
    }

    [Fact]
    public void Another_look_or_size_while_it_is_let_go_brings_the_video_back_standing_still_and_it_goes_again_after_a_minute()
    {
        Away();
        Pause(true, WallpaperLook.Plain with { Fit = "contain" });
        Assert.Equal(new[] { "look a contain 1", "return a held" }, _s.Take());
        _h.Advance(300000);            // it may take its time: the picture is there
        Assert.Empty(_s.Take());
        _p.Drawn(_s.Last);
        _h.Advance(60000);
        _p.Pictured(_s.Last, null);
        Assert.Equal(new[] { "no picture a", "picture a", "let go a" }, _s.Take());
        _p.Resized(1280, 720, 1);
        Assert.Equal(new[] { "return a held" }, _s.Take());
        _p.Drawn(_s.Last);
        _h.Advance(60000);
        _p.Resized(1920, 1080, 1);     // the picture being made has the old size
        Assert.Equal(new[] { "no picture a", "picture a", "no picture a" }, _s.Take());
        _h.Advance(60000);
        Assert.Equal(new[] { "picture a" }, _s.Take());
    }

    [Fact]
    public void Another_wallpaper_a_rest_or_the_end_while_it_is_let_go_takes_it_away()
    {
        Away();
        _p.Apply(Desk(Item("b"), paused: true), 2);
        _p.Drawn(_s.Last);
        Assert.Equal(new[] { "load b held", "show b", "show b", "drop a" }, _s.Take());
        _h.Advance(60000);
        _p.Pictured(_s.Last, null);
        _p.Apply(Desk(Item("b"), paused: true, unload: true), 2);
        Assert.Equal(new[] { "picture b", "let go b", "drop b" }, _s.Take());
        _h.Advance(600000);
        Assert.Empty(_s.Take());
        Away();
        _p.Dispose();
        Assert.Equal(new[] { "drop a" }, _s.Take());
        _h.Advance(600000);
        Assert.Empty(_s.Take());
    }

    [Fact]
    public void Paused_and_played_again_while_it_comes_back_it_opens_only_once()
    {
        Away();
        Pause(false); Pause(true); _h.Advance(30000); Pause(false);
        Assert.Equal(new[] { "return a", "hold a", "go a" }, _s.Take());
        _p.Drawn(_s.Last);
        Assert.Equal(new[] { "no picture a" }, _s.Take());
    }

    [Fact]
    public void One_that_does_not_come_back_gets_a_new_start_and_then_says_why()
    {
        Away();
        Pause(false);
        _h.Advance(20000);
        Assert.Equal(new[] { "return a", "drop a" }, _s.Take());
        _h.Advance(1500);
        Assert.Equal(new[] { "load a" }, _s.Take());
        _h.Advance(20000);
        Assert.Contains("a error " + WallPlayer.NoFrame, _said);
        Assert.Equal(0, _p.Loaded);
    }

    [Fact]
    public void Three_hundred_quick_switches_leave_one_and_never_more_than_three()
    {
        for (int k = 0; k < 300; k++) {
            _p.Apply(Desk(Item("w" + k, k % 3 == 0 ? "video" : "picture")), k);
            if (k % 2 == 0) _p.Drawn(_s.Last);
            _h.Advance(7);
        }
        _p.Drawn(_s.Last);
        _p.Faded(_s.Last);
        Assert.Equal("w299", _s.On.Values.Single().Item.Id);
        Assert.True(_s.Most <= 3, $"{_s.Most} at once");
        _s.Take(); _said.Clear();
        _h.Advance(100_000);
        Assert.Empty(_s.Take().Concat(_said));   // no timer was left behind
    }

    [Fact]
    public void Going_back_to_the_one_shown_drops_the_one_that_was_coming()
    {
        Show(Item("a"));
        _p.Apply(Desk(Item("b")), 2);
        _p.Apply(Desk(Item("a")), 3);
        Assert.Equal(new[] { "load b", "drop b" }, _s.Take());
        _p.Drawn(2);   // too late
        Assert.Equal("a", _p.Showing!.Id);
        Assert.Empty(_s.Take());
    }

    [Fact]
    public void New_settings_do_not_load_it_again()
    {
        Show(Item("a"));
        _p.Apply(Desk(Item("a", look: WallpaperLook.Plain with { Rate = 2 })), 1);
        _p.Apply(Desk(Item("a", look: WallpaperLook.Plain with { Rate = 2 })), 1);
        Assert.Equal(new[] { $"look a {WallpaperLook.Plain.Fit} 2" }, _s.Take());
    }

    [Fact]
    public void A_picture_is_decoded_again_for_another_size_or_fit_without_a_fade_or_a_word()
    {
        Show(Item("a", "picture"));
        _said.Clear();
        _p.Resized(2560, 1440, 1.25);
        Assert.Equal("a", _p.Showing!.Id);   // the old one stays until the new one is there
        _p.Drawn(2);
        Assert.Equal(new[] { "load a", "show a", "show a", "drop a" }, _s.Take());
        _p.Resized(2560, 1440, 1.25);
        Assert.Empty(_s.Take().Concat(_said));
        Show(Item("v"), 2);
        _p.Resized(1920, 1080, 1);
        Assert.Empty(_s.Take());   // a video is scaled by the graphics card
    }

    [Fact]
    public void Paused_it_stands_still_and_nothing_waits()
    {
        Show(Item("a"));
        _p.Apply(Desk(Item("a"), paused: true), 1);
        _h.Advance(59_000);   // after its minute it is let go (below)
        Assert.Equal(new[] { "hold a" }, _s.Take());
        _p.Apply(Desk(Item("a")), 1);
        _s.At = 2;
        _h.Advance(100_000);
        Assert.Equal(new[] { "go a" }, _s.Take());
    }

    [Fact]
    public void Paused_before_it_loaded_it_is_shown_still_and_its_twenty_seconds_wait()
    {
        _p.Apply(Desk(Item("a"), paused: true), 1);
        _h.Advance(100_000);
        Assert.Equal(new[] { "load a held" }, _s.Take());
        Assert.Equal(new[] { "a loading" }, _said);
        _p.Apply(Desk(Item("a")), 1);
        _h.Advance(19_000);
        Assert.Single(_s.On);
        _h.Advance(1000);
        Assert.Empty(_s.On);
        Assert.Equal("a error it did not show a single frame within 20 seconds", _said[^1]);
        _p.Apply(Desk(Item("p"), paused: true), 2);
        _p.Drawn(2);
        Assert.Equal("show p", _s.Take()[^1]);   // no fade while paused
    }

    [Fact]
    public void A_pause_in_the_middle_of_a_fade_ends_it()
    {
        Show(Item("a"));
        _p.Apply(Desk(Item("b")), 2);
        _p.Drawn(2);
        _s.Take();
        _p.Apply(Desk(Item("b"), paused: true), 2);
        Assert.Equal(new[] { "show b", "drop a", "hold b" }, _s.Take());
    }

    [Fact]
    public void Unload_lets_it_go_and_it_comes_back()
    {
        Show(Item("a"));
        _p.Apply(Desk(Item("a"), true, true), 1);
        Assert.Equal(new[] { "drop a" }, _s.Take());
        Assert.Null(_p.Showing);
        _p.Apply(Desk(Item("a")), 1);
        Assert.Equal(new[] { "load a" }, _s.Take());
        _p.Visible(false);
        Assert.Empty(_s.On);
        _h.Advance(100_000);
        _p.Visible(true);
        Assert.Single(_s.On);
    }

    [Fact]
    public void A_failure_takes_everything_away_once_with_its_reason()
    {
        Show(Item("a"));
        _p.Apply(Desk(Item("b", "picture")), 2);
        _p.Failed(2, WallDraw.PictureError);
        Assert.Empty(_s.On);
        Assert.Null(_p.Showing);
        Assert.Equal("b error " + WallDraw.PictureError, _said[^1]);
        int n = _said.Count;
        _p.Apply(Desk(Item("b", "picture"), paused: true), 2);
        _p.Apply(Desk(Item("b", "picture")), 2);
        Assert.Empty(_s.On);
        Assert.Equal(n, _said.Count);
        _p.Apply(Desk(Item("b", "picture")), 3);   // picked again: another go
        Assert.Single(_s.On);
    }

    [Fact]
    public void A_video_that_breaks_while_playing_starts_again_once_a_minute()
    {
        Show(Item("a"));
        _said.Clear();
        _p.Failed(1, WallDraw.VideoError(3));
        Assert.Empty(_s.On);
        Assert.Empty(_said);   // not said yet
        _p.Apply(Desk(Item("a"), paused: true), 1);
        _p.Apply(Desk(Item("a")), 1);
        Assert.Empty(_s.On);   // still waiting its 1.5 s
        _h.Advance(1500);
        Assert.Single(_s.On);
        _p.Drawn(2);
        _h.Advance(30_000);
        _p.Failed(2, WallDraw.VideoError(3));
        Assert.Empty(_s.On);
        Assert.Equal("a error " + WallDraw.VideoError(3), _said[^1]);
    }

    [Fact]
    public void After_a_minute_it_may_start_again_and_a_reset_card_is_the_same()
    {
        Show(Item("p", "picture"));
        for (int i = 0; i < 2; i++) {
            _p.Reset("Windows reset the graphics card");
            _h.Advance(1500);
            _p.Drawn(_s.Last);
            Assert.Equal("p", _p.Showing!.Id);
            _h.Advance(60_000);
        }
        _p.Reset("one");
        _h.Advance(1500);
        _p.Drawn(_s.Last);
        _p.Reset("Windows reset the graphics card");
        Assert.Equal("p error Windows reset the graphics card", _said[^1]);
        _p.Reset("nothing is shown");
        Assert.Empty(_s.On);
    }

    [Fact]
    public void A_retry_is_forgotten_for_another_pick_and_for_a_rest()
    {
        Show(Item("a"));
        _p.Failed(1, "x");
        _p.Apply(Desk(Item("b")), 2);
        Assert.Equal("b", _s.On.Values.Single().Item.Id);
        _p.Drawn(2);
        _p.Failed(2, "x");
        _p.Apply(Desk(Item("b"), true, true), 2);
        _h.Advance(100_000);
        Assert.Empty(_s.On);
    }

    [Fact]
    public void A_video_that_does_not_move_after_a_pause_is_started_again()
    {
        Show(Item("a"));
        _p.Apply(Desk(Item("a"), paused: true), 1);
        _p.Apply(Desk(Item("a")), 1);
        _h.Advance(5000);
        Assert.Empty(_s.On);
        _h.Advance(1500);
        Assert.Single(_s.On);
    }

    [Fact]
    public void Without_a_wallpaper_a_size_or_a_kind_it_can_play_there_is_nothing()
    {
        Show(Item("a"));
        _p.Apply(Desk(null), 2);
        Assert.Empty(_s.On);
        _p.Apply(new DeskWallpaper(false, false, "it is gone", false, false, "", null), 3);
        Assert.Empty(_s.On);
        _p.Apply(Desk(Item("w", "hologram")), 4);
        Assert.Equal((0, "w error " + WallPlayer.NoKind), (_s.On.Count, _said[^1]));
        var p = new WallPlayer(_s, _h.Delay, () => 0, (_, _, _) => { });
        p.Visible(true);
        p.Apply(Desk(Item("a")), 1);
        Assert.Empty(_s.On);
        p.Resized(10, 10, 1);
        Assert.Single(_s.On);
        p.Dispose();
        p.Apply(Desk(Item("b")), 2);
        Assert.Empty(_s.On);
    }

    // ---- web pages ----

    static DeskItem Web(string id, string? still = null) => Item(id, WallpaperKinds.Web) with { File = null, StillFile = still };

    [Fact]
    public void A_web_page_comes_like_any_other_and_its_settings_never_load_it_again()
    {
        Show(Item("a", "picture"));
        _p.Apply(Desk(Web("w")), 2);
        _p.Drawn(_s.Last); _p.Faded(_s.Last);
        Assert.Equal(new[] { "load w", "fade w", "drop a" }, _s.Take());
        Assert.Equal(new[] { "w loading", "w ready" }, _said.TakeLast(2));
        _p.Apply(Desk(Web("w") with { Look = WallpaperLook.Plain with { Fit = "contain" } }), 2);
        Assert.Equal(new[] { "page w" }, _s.Take());
        _p.Apply(Desk(Web("w"), paused: true), 2);
        Assert.Contains("hold w", _s.Take());
        _p.Apply(Desk(Web("w"), unload: true), 2);
        Assert.Empty(_s.On);   // during a game there is no web view at all
    }

    [Fact]
    public void One_that_breaks_gives_its_still_and_is_not_tried_again_until_it_is_picked()
    {
        Show(Web("w", "still.jpg"));
        _said.Clear();
        _p.Failed(_s.Last, "the page stopped");
        var on = _s.On[_s.Last].Item;
        Assert.Equal(("picture", "still.jpg", "w"), (on.Type, on.File, on.Id));
        _p.Drawn(_s.Last); _p.Faded(_s.Last);
        Assert.Equal(new[] { "w error the page stopped" }, _said);   // the still has nothing to say: the card keeps the reason
        _s.Take();
        for (int i = 0; i < 5; i++) { _p.Apply(Desk(Web("w", "still.jpg")), 1); _h.Advance(30_000); }
        Assert.DoesNotContain(_s.Take(), d => d.StartsWith("load"));
        _p.Apply(Desk(Web("w", "still.jpg")), 2);
        Assert.Equal("web", _s.On[_s.Last].Item.Type);
        _p.Drawn(_s.Last); _p.Faded(_s.Last);
        Assert.Equal(new[] { "w loading", "w ready" }, _said.TakeLast(2));
    }

    [Fact]
    public void One_that_never_paints_gives_its_still_and_without_one_Windows_own_is_seen()
    {
        _p.Apply(Desk(Web("w", "still.jpg")), 1);
        _h.Advance(21_000);
        Assert.Equal("w error the page did not finish loading within 20 seconds", _said[^1]);   // a page's own words, not a video's
        Assert.Equal("picture", _s.On.Values.Single().Item.Type);
        _p.Failed(_s.Last, "the still is broken too");
        _h.Advance(120_000);
        Assert.Empty(_s.On);
        Assert.Equal(2, _said.Count);   // loading, and why not: nothing more
        _p.Apply(Desk(Web("w", "still.jpg")), 1);
        Assert.Empty(_s.On);
        _p.Apply(Desk(Web("x")), 2);
        _p.Failed(_s.Last, "no page");
        Assert.Empty(_s.On);
        Assert.Equal("x error no page", _said[^1]);
    }

    [Fact]
    public void While_its_web_view_is_still_being_made_a_page_gets_twenty_seconds_more()
    {
        _s.Making = true;
        _p.Apply(Desk(Web("w")), 1);
        _h.Advance(20_000);
        Assert.Single(_s.On);
        Assert.Equal(new[] { "wallpaper w: its web view is still being made after 20 s, so it gets 20 s more" }, _log);
        _s.Making = false;
        _h.Advance(19_000);
        _p.Drawn(_s.Last); _p.Faded(_s.Last);
        _h.Advance(100_000);
        Assert.Equal("w", _p.Showing!.Id);
        Assert.Equal(new[] { "w loading", "w ready" }, _said);
        Assert.Single(_log);
    }

    [Fact]
    public void The_longer_wait_comes_once_and_then_it_fails_as_ever()
    {
        _s.Making = true;
        _p.Apply(Desk(Web("w")), 1);
        _h.Advance(39_000);
        Assert.Single(_s.On);
        _h.Advance(1000);
        Assert.Empty(_s.On);
        Assert.Equal(new[] { "w loading", "w error " + WallPlayer.NoPage }, _said);
        Assert.Single(_log);
        // picked again and held on the way: still only one longer wait for each go
        _p.Apply(Desk(Web("w")), 2);
        _h.Advance(20_000);
        _p.Apply(Desk(Web("w"), paused: true), 2);
        _p.Apply(Desk(Web("w")), 2);
        _h.Advance(20_000);
        Assert.Empty(_s.On);
        Assert.Equal(2, _log.Count);
    }

    [Fact]
    public void A_page_that_was_asked_for_and_every_other_kind_get_no_longer_wait()
    {
        _p.Apply(Desk(Web("w")), 1);
        _h.Advance(20_000);
        Assert.Equal("w error " + WallPlayer.NoPage, _said[^1]);
        _s.Making = true;   // whatever the screen says of a video
        _p.Apply(Desk(Item("v")), 2);
        _h.Advance(20_000);
        Assert.Equal("v error " + WallPlayer.NoFrame, _said[^1]);
        Assert.Empty(_s.On);
        Assert.Empty(_log);
    }

    [Fact]
    public void One_dropped_during_its_longer_wait_says_nothing_more()
    {
        _s.Making = true;
        _p.Apply(Desk(Web("w")), 1);
        _h.Advance(25_000);
        _p.Apply(Desk(null), 2);
        Assert.Empty(_s.On);
        _h.Advance(100_000);
        Assert.Equal(new[] { "w loading" }, _said);
        Assert.Single(_log);
    }

    [Fact]
    public void After_a_game_a_broken_one_gets_one_more_go()
    {
        Show(Web("w", "still.jpg"));
        _p.Failed(_s.Last, "the page stopped");
        _p.Apply(Desk(Web("w", "still.jpg"), unload: true), 1);
        Assert.Empty(_s.On);
        _p.Apply(Desk(Web("w", "still.jpg")), 1);
        Assert.Equal("web", _s.On.Values.Single().Item.Type);
    }

    // ---- the sums ----

    [Theory]
    [InlineData(3840, 2160, "cover", 1920, 1080, 0, 0, 1920, 1080)]
    [InlineData(4000, 4000, "cover", 1920, 1920, 0, 420, 1920, 1080)]
    [InlineData(960, 960, "cover", 960, 960, 0, 210, 960, 540)]        // smaller than the screen: as it is, only the part that is seen
    [InlineData(4000, 4000, "contain", 1080, 1080, 0, 0, 1080, 1080)]
    [InlineData(4000, 500, "fill", 1920, 500, 0, 0, 1920, 500)]
    [InlineData(4000, 500, "none", 4000, 500, 1040, 0, 1920, 500)]
    public void A_picture_is_decoded_no_larger_than_it_is_seen(int w, int h, string fit, int sw, int sh, int x, int y, int cw, int ch)
    {
        var p = WallDraw.Plan(w, h, 1920, 1080, 1, fit);
        Assert.Equal(new DecodePlan(sw, sh, x, y, cw, ch), p);
        Assert.True(p.W <= 1920 && p.H <= 1080 && p.X + p.W <= p.ScaleW && p.Y + p.H <= p.ScaleH);
    }

    [Fact]
    public void Odd_sizes_never_ask_for_more_than_there_is()
    {
        foreach (string fit in new[] { "none", "fill", "contain", "cover" })
            for (int i = 1; i < 400; i++) {
                var p = WallDraw.Plan(i * 13 % 5000 + 1, i * 37 % 4000 + 1, 1920, 1200, 1.25, fit);
                Assert.True(p.W > 0 && p.H > 0 && p.X >= 0 && p.Y >= 0 && p.X + p.W <= p.ScaleW && p.Y + p.H <= p.ScaleH && p.W <= 1920 && p.H <= 1200, $"{fit} {i} {p}");
            }
        Assert.Equal(default, WallDraw.Plan(0, 5, 10, 10, 1, "cover"));
    }

    static double[] Through(WallpaperLook l, double r, double g, double b)
    {
        var m = WallDraw.Matrix(l);
        double[] c = { r, g, b, 1, 1 };
        return Enumerable.Range(0, 4).Select(to => Math.Round(Enumerable.Range(0, 5).Sum(f => c[f] * m[f * 4 + to]), 3)).ToArray();
    }

    [Fact]
    public void The_colours_are_the_css_filters()
    {
        var plain = WallpaperLook.Plain;
        Assert.Equal(new[] { 0.2, 0.4, 0.6, 1 }, Through(plain, 0.2, 0.4, 0.6));
        double grey = Math.Round(0.213 * 0.2 + 0.715 * 0.4 + 0.072 * 0.6, 3);
        Assert.Equal(new[] { grey, grey, grey, 1 }, Through(plain with { Saturate = 0 }, 0.2, 0.4, 0.6));
        Assert.Equal(new[] { 0.1, 0.2, 0.3, 1 }, Through(plain with { Brightness = 0.5 }, 0.2, 0.4, 0.6));
        Assert.Equal(new[] { -0.1, 0.3, 0.7, 1 }, Through(plain with { Contrast = 2 }, 0.2, 0.4, 0.6));
        Assert.Equal(new[] { 0.5, 0.5, 0.5, 1 }, Through(plain with { HueDegrees = 90 }, 0.5, 0.5, 0.5));   // a grey has no hue
        Assert.Equal(new[] { 0.213 - 0.213, 0.213 + 0.143, 0.213 - 0.787, 1 }.Select(x => Math.Round(x, 3)), Through(plain with { HueDegrees = 90 }, 1, 0, 0));
        Assert.Equal(new[] { 0.3, 0.3, 0.3, 1 }, Through(new WallpaperLook("cover", 1, 0, 0.5, 2, 1), 0.4, 0.4, 0.4).Select(x => x + 0.4).Select((x, i) => i < 3 ? Math.Round(x, 3) : 1));   // brightness first, then contrast
    }

    [Fact]
    public void The_reasons_are_in_plain_words()
    {
        Assert.Equal("the video is damaged, or it is in a format Mantle cannot play", WallDraw.VideoError(3));
        Assert.Equal(5, Enumerable.Range(0, 5).Select(WallDraw.VideoError).Distinct().Count());
        Assert.Equal(WallDraw.VideoError(0), WallDraw.VideoError(99));
        Assert.Equal("it would not start playing (no reason given)", WallDraw.NotStarted(""));
    }

    [Fact]
    public void A_still_gets_the_same_colours_as_the_screen()
    {
        var grey = new WallpaperLook("cover", 0, 0, 1, 1, 1);
        byte[] px = { 0, 0, 255, 255, 10, 20, 30, 7 };   // red, then a dark one (b g r a)
        WallDraw.Colour(px, WallDraw.Matrix(grey));
        Assert.Equal(new byte[] { 54, 54, 54, 255 }, px[..4]);
        Assert.Equal(px[4], px[5]);
        Assert.Equal(px[5], px[6]);
        Assert.Equal(7, px[7]);

        byte[] same = { 1, 2, 3, 4 };
        WallDraw.Colour(same, WallDraw.Matrix(WallpaperLook.Plain));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, same);

        byte[] bright = { 200, 100, 0, 255 };
        WallDraw.Colour(bright, WallDraw.Matrix(new WallpaperLook("cover", 1, 0, 2, 1, 1)));
        Assert.Equal(new byte[] { 255, 200, 0, 255 }, bright);
    }
}
