using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Spotify;
using Xunit;

namespace Mantle.Core.Tests.Spotify;

/// <summary>What the Spotify section of the now-playing card says and allows, straight from the host's answers.</summary>
public sealed class SpotifyCardViewTests
{
    const string Pic = "data:image/png;base64,AAAA";
    static readonly HashSet<string> None = new();
    static JsonObject J(string s) => (JsonObject)JsonNode.Parse(s)!;
    static string Track(int n) => "spotify:track:" + n.ToString("D22", System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("page threw TypeError: x is not a function", "Spotify ran into a problem. Try again in a moment")]
    [InlineData("Spotify gave no answer within 4 s", "Spotify didn’t answer in time. Try again in a moment")]
    [InlineData("ECONNRESET", "Mantle lost its connection to Spotify. Try again in a moment")]
    [InlineData("", "Spotify gave no reason")]
    [InlineData("the song is gone", "The song is gone")]
    public void A_reason_is_said_in_plain_words(string raw, string said) => Assert.Equal(said, SpotifyCardView.Plain(raw));

    [Fact]
    public void A_plain_reason_never_carries_a_port_a_flag_or_a_pid()
    {
        var t = SpotifyCardView.Plain("pid 4242 holds the debugging port (127.0.0.1:9222)");
        Assert.DoesNotContain("127.0.0.1", t);
        Assert.DoesNotContain("4242", t);
        Assert.DoesNotContain("debugging port", t);
    }

    [Fact]
    public void The_auto_pause_switch_blames_mantle_not_spotify() =>
        Assert.Equal("Mantle didn’t answer in time. Try again in a moment", SpotifyCardView.PlainOwn("timed out"));

    [Fact]
    public void A_running_spotify_with_nothing_loaded_still_has_a_session_to_draw()
    {
        var other = J("{\"aumid\":\"Player.exe\",\"title\":\"A\"}");
        Assert.Same(other, SpotifyCardView.Session(other, true, false));
        Assert.Null(SpotifyCardView.Session(null, false, false));
        var idle = SpotifyCardView.Session(null, true, false);
        Assert.True(SpotifyCardView.IsIdle(idle));
        Assert.True(SpotifyCardView.IsSpotify(idle));
        Assert.True(SpotifyCardView.IsIdle(SpotifyCardView.Session(null, false, true)));
        Assert.False(SpotifyCardView.IsSpotify(other));
    }

    [Fact]
    public void Spotifys_cover_stands_in_only_for_the_same_song()
    {
        var s = J("{\"aumid\":\"Spotify.exe\",\"title\":\"Song one\"}");
        var q = J("{\"current\":{\"name\":\"song one\",\"image\":\"" + Pic + "\"}}");
        Assert.Equal(Pic, SpotifyCardView.Cover(s, q));
        q["current"]!["name"] = "Song before";
        Assert.Null(SpotifyCardView.Cover(s, q));
        q["current"]!["name"] = "Song one";
        q["current"]!["image"] = "https://example.com/a.png";
        Assert.Null(SpotifyCardView.Cover(s, q));
        Assert.Null(SpotifyCardView.Cover(s, null));
    }

    [Theory]
    [InlineData("connected", 0, "", false)]
    [InlineData("connected", 3, "3 in queue", false)]
    [InlineData("notrunning", 0, "Not running", true)]
    [InlineData("noport", 0, "Needs a restart", true)]
    [InlineData("starting", 0, "Starting…", false)]
    [InlineData("noinstall", 0, "Not installed", true)]
    [InlineData("off", 0, "Off", true)]
    [InlineData("error", 0, "Can’t connect", true)]
    public void The_head_says_the_state_in_a_word(string state, int queued, string text, bool bad) =>
        Assert.Equal((text, bad), SpotifyCardView.Hint(state, queued, null));

    [Theory]
    [InlineData("notrunning", "start")]
    [InlineData("noport", "restart")]
    [InlineData("portbusy", "again")]
    [InlineData("internals", "again")]
    [InlineData("noinstall", "again")]
    [InlineData("error", "again")]
    public void Every_state_that_can_be_fixed_has_its_one_button(string state, string act)
    {
        var b = SpotifyCardView.App(J("{\"state\":\"" + state + "\",\"reason\":\"why\"}"), false);
        Assert.Equal(act, b.Act?.Id);
        Assert.NotEqual("", b.Head);
        Assert.NotEqual("", b.Line);
    }

    [Theory]
    [InlineData("{\"state\":\"checking\"}")]
    [InlineData("{}")]
    public void Before_the_first_answer_it_says_it_is_checking_and_offers_nothing(string app)
    {
        var b = SpotifyCardView.App(J(app), false);
        Assert.Equal(("Checking Spotify…", ""), (b.Head, b.Line));
        Assert.True(b.Dim);
        Assert.Null(b.Act);
    }

    [Fact]
    public void An_armed_restart_warns_that_the_music_stops()
    {
        var b = SpotifyCardView.App(J("{\"state\":\"noport\"}"), true);
        Assert.Equal("Click again to restart", b.Act?.Text);
        Assert.True(b.Act?.Armed);
        Assert.Contains("stops the music", b.Line);
    }

    [Fact]
    public void A_window_that_will_not_hide_counts_down_and_offers_hide_now()
    {
        var l = SpotifyCardView.Look(J("{\"state\":\"hiding\",\"retryAt\":13000,\"retryWhy\":\"it is busy\"}"), null, 10_000);
        Assert.Equal("Hiding Spotify’s window… (it is busy; trying again in 3 s)", l.Line);
        Assert.Equal(("Hide now", "hideWindow"), (l.Act, l.Verb));
        Assert.Contains("trying again now", SpotifyCardView.Look(J("{\"state\":\"hiding\",\"trying\":true,\"retryAt\":13000}"), null, 10_000).Line);
        Assert.Equal("openWindow", SpotifyCardView.Look(J("{\"state\":\"hidden\"}"), false, 0).Verb);
    }

    [Theory]
    [InlineData("{\"state\":\"hidden\"}", false, "hidden", "Running hidden", "", "openWindow")]
    [InlineData("{\"state\":\"shown\"}", true, "shown", "Window open", "", "hideWindow")]
    [InlineData("{\"state\":\"failed\",\"own\":true,\"reason\":\"Why.\"}", true, "failed", "Window open", "Why.", "hideWindow")]
    [InlineData("{\"state\":\"failed\",\"reason\":\"Why.\"}", false, "failed", "Running", "Why.", "openWindow")]
    [InlineData("{\"state\":\"failed\",\"takeOverFailed\":true,\"reason\":\"Why.\"}", false, "unwatched", "Running hidden", "Why.", "openWindow")]
    [InlineData("null", true, "none", "Window open", "", "hideWindow")]
    public void Each_state_of_the_window_has_its_words_and_its_button(string window, bool visible, string key, string line, string bad, string verb)
    {
        var l = SpotifyCardView.Look(JsonNode.Parse(window), visible, 0);
        Assert.Equal((key, line, bad, verb), (l.Key, l.Line, l.Bad, l.Verb));
    }

    static (string Text, string[] Tip) More(string window, string info = "{}", string err = "", bool loading = false)
    {
        var status = J("{\"state\":\"connected\",\"window\":" + window + "}");
        var win = status["window"];
        var (text, tip) = SpotifyCardView.MoreLine(status, win, J(info), err, loading, SpotifyCardView.Look(win, null, Now), Now);
        return (text, tip.Split('\n'));
    }
    const double Now = 10_000_000;

    [Fact]
    public void The_window_line_says_the_memory_the_trim_and_who_hid_it()
    {
        const string watch = "\"watch\":{\"state\":\"watching\",\"mb\":240,\"at\":9990000,\"aboveMB\":400,\"gapMs\":120000,\"note\":\"over 400 MB but not trimmed: a note\","
            + "\"lastTrim\":{\"ok\":true,\"at\":9820000,\"text\":\"Trimmed the hidden Spotify: 500 MB → 120 MB of RAM\"}}";
        const string info = "{\"memory\":{\"privateWsMB\":250,\"wsMB\":600,\"n\":7}}";
        var (text, tip) = More("{\"state\":\"hidden\",\"how\":\"Spotify itself, when Mantle asked\"," + watch + "}", info);
        Assert.Equal("Running hidden · 240 MB · trimmed 3 min ago", text);
        Assert.Equal(new[]
        {
            "Spotify’s memory: 250 MB of its own (Task Manager’s Memory column), 600 MB in use in all, over 7 processes",
            "Hidden by Spotify itself, when Mantle asked",
            "Memory: trimmed when over 400 MB, checked every 30 s, at most once every 2 min; never the part playing the music",
            "Trimmed the hidden Spotify: 500 MB → 120 MB of RAM (3 min ago)",
            "Over 400 MB but not trimmed: a note",
        }, tip);

        (text, tip) = More("{\"state\":\"hidden\",\"adopted\":true,\"how\":\"adopted after a Mantle restart\",\"watch\":{\"state\":\"stopped\",\"reason\":\"Spotify closed\"}}", info);
        Assert.Equal("Running hidden · 250 MB", text);      // no fresh reading of its own: what the card asked for
        Assert.Equal(new[] { "Taken over after a Mantle restart: an earlier Mantle started and hid it", "Memory watch stopped: Spotify closed" }, tip[1..]);
    }

    [Fact]
    public void The_window_line_says_what_is_still_missing()
    {
        var m = More("{\"state\":\"shown\"}", loading: true);
        Assert.Equal(("Window open · …", "Reading Spotify’s memory…"), (m.Text, m.Tip[0]));
        Assert.Equal("Mantle couldn’t read Spotify’s memory just now", More("{\"state\":\"shown\"}", "{\"memoryReason\":\"Mantle couldn’t read Spotify’s memory just now\"}").Tip[0]);
        var (text, tip) = More("{\"state\":\"hiding\",\"reason\":\"it is slow\",\"tries\":2,\"trying\":true}");
        Assert.DoesNotContain("MB", text, StringComparison.Ordinal);
        Assert.Equal("The last try: it is slow (2 tries so far)", tip[0]);
    }

    [Fact]
    public void What_a_game_did_to_Spotify_is_said_while_it_matters()
    {
        static JsonObject Did(string state, string revive) => J("{\"state\":\"" + state + "\",\"revive\":" + revive + "}");
        Assert.Equal(("Kept open: music was playing when Game started.", false),
            SpotifyCardView.GameLine(Did("connected", "{\"state\":\"kept\",\"text\":\"Kept open: music was playing when Game started.\"}"), Now));
        const string failed = "{\"state\":\"closefailed\",\"text\":\"Mantle could not close it.\",\"plan\":\"It stays open.\"}";
        Assert.Equal(("Mantle could not close it. It stays open.", true), SpotifyCardView.GameLine(Did("noport", failed), Now));
        Assert.Equal("", SpotifyCardView.GameLine(Did("connected", failed), Now).Text);
        Assert.Equal("Mantle could not close it.", SpotifyCardView.MoreProblem(Did("connected", failed), null, ""));      // told there instead, once
        const string done = "{\"state\":\"done\",\"at\":9000000,\"text\":\"Closed.\",\"plan\":\"Started again.\"}";
        Assert.Equal(("Closed. Started again.", false), SpotifyCardView.GameLine(Did("connected", done), Now));
        Assert.Equal("", SpotifyCardView.GameLine(Did("connected", done), Now + 20 * 60_000).Text);                       // old news after 20 minutes
        Assert.Equal("", SpotifyCardView.GameLine(Did("connected", "{\"state\":\"idle\"}"), Now).Text);
    }

    [Fact]
    public void The_heart_shows_only_once_spotify_said_and_never_works_on_a_local_file()
    {
        var info = J("{\"player\":{\"item\":\"" + Track(1) + "\",\"hasItem\":true,\"shuffle\":true,\"repeat\":2,\"canShuffle\":true,\"canRepeat\":false}}");
        Assert.Null(SpotifyCardView.Player(info, "", false, null, "").Heart);
        var (heart, sh, rp) = SpotifyCardView.Player(info, "", false, true, "like");
        Assert.True(heart is { Enabled: true, On: true, Busy: true, Tip: "Remove from Liked Songs" });
        Assert.True(sh is { Enabled: true, On: true, Tip: "Turn shuffle off" });
        Assert.True(rp is { Enabled: false, On: true, Tip: "Repeat isn’t allowed for what’s playing" });
        info["player"]!["item"] = "spotify:local:a:b:c:1";
        Assert.True(SpotifyCardView.Player(info, "", false, false, "").Heart is { Enabled: false, Tip: "Local files can’t be saved to Liked Songs" });
    }

    [Fact]
    public void Player_buttons_say_why_they_cannot_act_yet()
    {
        Assert.Equal("Shuffle: Reading Spotify…", SpotifyCardView.Player(null, "", true, null, "").Shuffle.Tip);
        Assert.Equal("Repeat: The page is gone", SpotifyCardView.Player(null, "the page is gone", false, null, "").Repeat.Tip);
    }

    [Fact]
    public void Up_next_lists_the_queue_then_what_follows_with_the_right_buttons()
    {
        var q = J("{\"caps\":{\"move\":true,\"remove\":true},\"totalQueued\":5,\"queued\":[" +
            "{\"uri\":\"" + Track(1) + "\",\"uid\":\"a1\",\"name\":\"One\",\"artists\":\"X\"},{\"uri\":\"" + Track(2) + "\",\"uid\":\"a2\",\"name\":\"Two\",\"artists\":\"Y\"}]," +
            "\"nextUp\":[{\"uri\":\"" + Track(3) + "\",\"uid\":\"a3\",\"name\":\"Three\",\"artists\":\"Z\"}]}");
        var l = SpotifyCardView.Queue(q, null, false, "");
        Assert.Equal(new[] { "Next in queue", "Coming up" }, l.Where(i => i.Section != "").Select(i => i.Section));
        Assert.Equal("+3 more in the queue in Spotify", l.Single(i => i.Fine != "").Fine);
        var rows = l.Where(i => i.Row != null).Select(i => i.Row!).ToList();
        Assert.Equal(new[] { "One", "Two", "Three" }, rows.Select(r => r.Name));
        Assert.Contains(rows[0].Tools, t => t.Id == "remove");
        Assert.Contains("(the song before it are skipped)", rows[1].Tip);
        Assert.Contains("(the 2 songs before it are skipped)", rows[2].Tip);
    }

    [Fact]
    public void An_empty_a_failed_and_an_unread_queue_look_different()
    {
        Assert.All(SpotifyCardView.Queue(null, null, false, ""), i => Assert.True(i.Waiting));
        Assert.Equal("Nothing is queued after this song", SpotifyCardView.Queue(J("{}"), null, false, "")[0].Block?.Head);
        Assert.Equal("Nothing is playing", SpotifyCardView.Queue(J("{}"), null, true, "")[0].Block?.Head);
        var bad = SpotifyCardView.Queue(null, "timed out", false, "")[0].Block;
        Assert.Equal(("Up next didn’t load", "again:queue", "timed out"), (bad?.Head, bad?.Act?.Id, bad?.Raw));
    }

    [Fact]
    public void The_library_starts_with_liked_songs_and_marks_what_plays()
    {
        const string list = "spotify:playlist:0000000000000000000001";
        var lib = J("{\"liked\":{\"uri\":\"spotify:collection:tracks\",\"name\":\"Liked Songs\"},\"skipped\":1,\"items\":[{\"uri\":\"" + list + "\",\"kind\":\"playlist\",\"name\":\"Mix\",\"owner\":\"Someone\"}]}");
        var l = SpotifyCardView.Library(lib, null, list, "", None);
        Assert.True(l[0].Row is { Liked: true, Name: "Liked Songs", Current: false });
        Assert.True(l[1].Row is { Current: true, Sub: "Playlist · Someone" });
        Assert.StartsWith("1 folder or item that can’t be played from here is", l[2].Fine);
    }

    [Fact]
    public void Results_are_grouped_and_a_song_can_be_added_once()
    {
        var r = J("{\"tracks\":[{\"uri\":\"" + Track(7) + "\",\"kind\":\"track\",\"name\":\"Seven\",\"sub\":\"Band\"}],\"artists\":[{\"uri\":\"spotify:artist:0000000000000000000002\",\"kind\":\"artist\",\"name\":\"Band\"}]}");
        var l = SpotifyCardView.Results(r, null, "se", "", None);
        Assert.Equal(new[] { "Songs", "Artists" }, l.Where(i => i.Section != "").Select(i => i.Section));
        Assert.True(l[1].Row!.Tools.Single() is { Id: "add", Enabled: true });
        Assert.True(l[3].Row!.Round);
        Assert.True(SpotifyCardView.Results(r, null, "se", "", new HashSet<string> { Track(7) })[1].Row!.Tools.Single() is { Text: "Added", Enabled: false });
        Assert.Equal("No results for “zz”", SpotifyCardView.Results(J("{}"), null, "zz", "", None)[0].Block?.Head);
    }

    [Fact]
    public void The_same_list_has_the_same_signature_and_a_busy_row_does_not()
    {
        var q = J("{\"nextUp\":[{\"uri\":\"" + Track(3) + "\",\"uid\":\"a3\",\"name\":\"Three\",\"artists\":\"Z\"}]}");
        Assert.Equal(SpotifyCardView.Sig(SpotifyCardView.Queue(q, null, false, "")), SpotifyCardView.Sig(SpotifyCardView.Queue(q, null, false, "")));
        Assert.NotEqual(SpotifyCardView.Sig(SpotifyCardView.Queue(q, null, false, "")), SpotifyCardView.Sig(SpotifyCardView.Queue(q, null, false, "play:a3" + Track(3))));
    }

    [Fact]
    public void Auto_pause_shows_a_line_while_it_acts_and_its_switch_always()
    {
        var a = SpotifyCardView.AutoPause(J("{\"state\":\"holding\",\"card\":\"Paused for a video\",\"words\":\"Holding Spotify\"}"), false);
        Assert.Equal(("Paused for a video", "Holding Spotify", false, ""), (a.Line, a.Tip, a.Bad, a.More));
        Assert.True(a.Switch is { On: true, Enabled: true });
        Assert.True(SpotifyCardView.AutoPause(J("{\"state\":\"off\",\"words\":\"Off\"}"), false).Switch is { On: false });
        Assert.Null(SpotifyCardView.AutoPause(null, false).Switch);
    }

    [Fact]
    public void The_list_takes_the_room_left_and_folds_the_sources_only_when_it_must()
    {
        double[] tops = Enumerable.Range(0, 20).Select(i => i * 40.0).ToArray(), hs = Enumerable.Repeat(40.0, 20).ToArray();
        Assert.Equal((120.0, false), SpotifyCardView.Fit(200, 80, 20, 120, tops, hs));
        var (list, fold) = SpotifyCardView.Fit(500, 80, 20, 800, tops, hs);
        Assert.True(fold);
        Assert.InRange(list, SpotifyCardView.ListMin, 160);
        Assert.False(SpotifyCardView.Fit(500, 0, 20, 800, tops, hs).Fold);
        Assert.Equal(80, SpotifyCardView.Edge(85, tops, hs));    // a sliver of the third row is cut to a whole one
        Assert.Equal(100, SpotifyCardView.Edge(100, tops, hs));  // half a row says that there is more
    }
}
