using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Spotify;
using Xunit;

namespace Mantle.Core.Tests.Spotify;

using static SpotifyRig;   // inside: Mantle.Core.Tests.Run is a namespace and would win over the rig's Run

/// <summary>What the card's queue, search and player buttons do and say. The window and the process are in SpotifyWindowTests.</summary>
public class SpotifyAppTests
{
    // ---- the state the card shows
    [Fact]
    public void Says_plainly_why_Spotify_cannot_be_reached() => Run(async rig =>
    {
        async Task Says(string state, string reason)
        {
            var v = await rig.App.Status();
            Assert.Equal(state, v.S("state"));
            Assert.Equal(reason, v.S("reason"));
            Assert.False(v.Is("ok"));
        }
        rig.Wire.Fault = "refused";
        await Says("notrunning", SpotifyRules.NotRunning);
        rig.Proc.Pids.Add(900);
        await Says("noport", SpotifyRules.NoPort);
        rig.Proc.RunningFails = "denied";
        await Says("error", SpotifyRules.Unsure);
        rig.Proc.Installed = false;
        await Says("noinstall", SpotifyRules.NoInstall);
        rig.Wire.Fault = "HTTP 404";
        await Says("portbusy", SpotifyRules.Busy);
        rig.Wire.Fault = null;
        rig.Wire.Connecting = "refuse";
        await Says("error", SpotifyRules.Connect);
    });

    [Fact]
    public void Says_plainly_what_is_wrong_inside_Spotify() => Run(async rig =>
    {
        rig.On["probe"] = _ => new JsonObject { ["ok"] = false, ["code"] = "internals", ["reason"] = "no player API", ["version"] = "Spotify/9.9" };
        Assert.Equal("internals", (await rig.App.Status()).S("state"));
        Assert.Equal(SpotifyRules.Internals("9.9"), rig.App.View().S("reason"));
        rig.On["probe"] = _ => new JsonObject { ["ok"] = false, ["code"] = "internals", ["loading"] = true, ["reason"] = "not yet" };
        Assert.Equal("loading", (await rig.App.Status()).S("state"));
        Assert.Equal(SpotifyRules.Loading, rig.App.View().S("reason"));
        rig.On["probe"] = _ => Refuse("threw", "TypeError at x");
        Assert.Equal("Spotify couldn’t answer Mantle just now. Try again", (await rig.App.Status()).S("reason"));
        Assert.Contains(rig.Log, x => x.Contains("TypeError at x", StringComparison.Ordinal));   // the raw words are in the log only
    });

    [Fact]
    public void A_page_that_never_answers_is_given_up_after_six_seconds() => Run(async rig =>
    {
        rig.On["probe"] = _ => null;
        var v = await rig.Finish(rig.App.Status());
        Assert.Equal("error", v.S("state"));
        Assert.Equal(SpotifyRules.Slow(6), v.S("reason"));
    });

    [Fact]
    public void The_card_is_told_only_when_something_changed() => Run(async rig =>
    {
        var v = await rig.App.Status();
        Assert.Equal("connected", v.S("state"));
        Assert.Equal("Spotify/1.2.3", v.S("version"));
        Assert.Equal(SpotifyRules.Port, v["port"]!.GetValue<int>());
        var told = rig.Pushed.Count;
        Assert.Equal(1, told);
        await rig.App.Status();
        Assert.Equal(told, rig.Pushed.Count);
        rig.Wire.Fault = "refused";
        await rig.App.Status();
        Assert.Equal(told + 1, rig.Pushed.Count);
        Assert.Equal("notrunning", rig.Pushed[^1].S("state"));
    });

    // ---- Up next
    [Fact]
    public void Reads_Up_next_with_every_cover_or_the_reason_there_is_none() => Run(async rig =>
    {
        rig.Current = Song('A');
        rig.Queued.Add(Song('B'));
        rig.On["queue"] = _ => new JsonObject
        {
            ["ok"] = true, ["current"] = new JsonObject { ["uri"] = Track('A'), ["name"] = "Song A", ["image"] = "https://i.scdn.co/image/a" },
            ["queued"] = new JsonArray(new JsonObject { ["uri"] = Track('B'), ["uid"] = "b", ["image"] = "https://example.com/x.png" }, new JsonObject { ["uri"] = "javascript:x" }),
            ["nextUp"] = new JsonArray(new JsonObject { ["uri"] = Track('C'), ["image"] = "https://i.scdn.co/image/bad" }, new JsonObject { ["uri"] = Track('D') }),
            ["totalQueued"] = 1, ["totalNextUp"] = 40,
        };
        var q = await rig.App.Queue();
        Assert.True(q.Is("ok"));
        Assert.Equal("data:image/png;base64,AQID", q["current"].S("image"));
        var b = Assert.Single(q["queued"]!.AsArray());                       // a row that is no song is dropped
        Assert.Equal("(no title)", b.S("name"));
        Assert.Null(b.S("image"));
        Assert.Equal("This artwork isn’t from Spotify, so Mantle didn’t load it", b.S("imageReason"));
        Assert.Equal("The artwork didn’t load", q["nextUp"]![0].S("imageReason"));
        Assert.Equal("Spotify has no artwork for it", q["nextUp"]![1].S("imageReason"));
        Assert.Equal(40, q["totalNextUp"]!.GetValue<double>());
    });

    [Fact]
    public void Jumps_to_the_picked_song_and_checks_that_it_plays() => Run(async rig =>
    {
        rig.Current = Song('A');
        rig.Queued = new() { Song('B'), Song('C') };
        var r = await rig.Finish(rig.App.Play(Track('C'), "id-C"));
        Assert.True(r.Is("ok"));
        Assert.True(r.Is("verified"));
        Assert.Equal("skipTo", r.S("via"));
        Assert.DoesNotContain(rig.Log, x => x.Contains("Song ", StringComparison.Ordinal) || x.Contains(Track('C'), StringComparison.Ordinal));   // never what is listened to

        rig.Queued = new() { Song('D') };
        rig.On["skipTo"] = _ => new JsonObject { ["ok"] = true };             // takes it, and does nothing
        r = await rig.Finish(rig.App.Play(Track('D'), "id-D"));
        Assert.False(r.Is("verified"));
        Assert.Equal("Spotify took the jump but is playing “Song C”, not “Song D”", r.S("reason"));
    });

    [Fact]
    public void Skips_ahead_when_Spotify_will_not_jump_but_never_far() => Run(async rig =>
    {
        rig.On["skipTo"] = _ => Refuse("threw");
        rig.Current = Song('A');
        rig.Queued = new() { Song('B'), Song('C'), Song('D') };
        var r = await rig.Finish(rig.App.Play(Track('C'), "id-C"));
        Assert.True(r.Is("verified"));
        Assert.Equal("next", r.S("via"));
        Assert.Equal("Spotify couldn’t jump straight to it, so Mantle skipped ahead 2 times", r.S("note"));
        Assert.Equal(2, rig.Count("next"));

        rig.Queued = Enumerable.Range(0, 25).Select(i => Song((char)('E' + i % 5), "n" + i)).ToList();
        r = await rig.Finish(rig.App.Play(rig.Queued[21].Uri, "n21"));
        Assert.False(r.Is("ok"));
        Assert.Equal("Spotify couldn’t jump straight to that song, and it is 22 songs away (Mantle skips ahead at most 20)", r.S("reason"));
        Assert.Equal(2, rig.Count("next"));
    });

    [Fact]
    public void Refuses_a_song_that_left_the_queue_a_bad_row_and_a_second_jump() => Run(async rig =>
    {
        rig.Queued.Add(Song('B'));
        Assert.Equal("moved", (await rig.Finish(rig.App.Play(Track('Z'), "id-Z"))).S("state"));
        Assert.Equal("That isn’t a song in Up next, so it wasn’t played", (await rig.App.Play("https://x", null)).S("reason"));
        Assert.Equal("That entry in Up next isn’t valid, so it wasn’t removed", (await rig.App.Remove(Track('B'), "a b")).S("reason"));
        var first = rig.App.Play(Track('B'), "id-B");
        Assert.Equal("busy", (await rig.App.Play(Track('B'), "id-B")).S("state"));
        Assert.True((await rig.Finish(first)).Is("verified"));
    });

    [Fact]
    public void Adds_and_removes_and_reads_it_back() => Run(async rig =>
    {
        Assert.True((await rig.App.Add(Track('B'))).Is("verified"));
        rig.On["add"] = _ => new JsonObject { ["ok"] = true };
        var r = await rig.App.Add(Track('C'));
        Assert.True(r.Is("ok"));
        Assert.Equal("Spotify accepted it, but it does not show in the queue yet", r.S("reason"));
        rig.On["add"] = _ => Refuse("noadd");
        Assert.Equal("This version of Spotify can’t add it to Up next from Mantle", (await rig.App.Add(Track('C'))).S("reason"));
        Assert.Equal("That isn’t a Spotify song or episode, so nothing was added", (await rig.App.Add("spotify:album:" + new string('a', 22))).S("reason"));

        // The same song twice: only the picked entry goes.
        rig.Queued = new() { Song('B', "one"), Song('B', "two") };
        Assert.True((await rig.App.Remove(Track('B'), "two")).Is("verified"));
        Assert.Equal("one", Assert.Single(rig.Queued).Uid);
        rig.On["queue"] = _ => new JsonObject
        {
            ["ok"] = true, ["caps"] = new JsonObject { ["remove"] = false, ["move"] = false }, ["queued"] = new JsonArray(new JsonObject { ["uri"] = Track('B'), ["uid"] = "one" }),
        };
        Assert.Equal("This version of Spotify can’t remove songs from Up next from Mantle", (await rig.App.Remove(Track('B'), "one")).S("reason"));
        Assert.Equal("This version of Spotify can’t reorder Up next from Mantle", (await rig.App.Move(Track('B'), "one", "up")).S("reason"));
        Assert.Equal(1, rig.Count("remove"));
    });

    [Fact]
    public void Moves_a_queued_song_one_place_and_stops_at_the_ends() => Run(async rig =>
    {
        rig.Queued = new() { Song('B'), Song('C'), Song('D') };
        Assert.True((await rig.App.Move(Track('D'), "id-D", "up")).Is("verified"));
        Assert.Equal("BDC", string.Concat(rig.Queued.Select(x => x.Uri[^1])));
        Assert.True((await rig.App.Move(Track('B'), "id-B", "down")).Is("verified"));
        Assert.Equal("DBC", string.Concat(rig.Queued.Select(x => x.Uri[^1])));
        Assert.Equal("it is already first in your queue", (await rig.App.Move(Track('D'), "id-D", "up")).S("reason"));
        Assert.Equal("it is already last in your queue", (await rig.App.Move(Track('C'), "id-C", "down")).S("reason"));
        rig.NextUp.Add(Song('E'));
        Assert.Equal("moved", (await rig.App.Move(Track('E'), "id-E", "up")).S("state"));
        rig.On["move"] = _ => new JsonObject { ["ok"] = true };
        Assert.Equal("Spotify accepted the move, but the order did not change", (await rig.App.Move(Track('C'), "id-C", "up")).S("reason"));
    });

    // ---- search and the library
    [Fact]
    public void Searches_songs_and_says_when_it_cannot() => Run(async rig =>
    {
        Assert.Empty((await rig.App.Search(" \t"))["items"]!.AsArray());
        Assert.Equal(0, rig.Count("search"));
        Assert.Equal("that search is longer than 100 characters", (await rig.App.Search(new string('x', 101))).S("reason"));
        rig.On["search"] = _ => new JsonObject
        {
            ["ok"] = true, ["via"] = "graphql", ["items"] = new JsonArray(new JsonObject { ["uri"] = Track('A'), ["name"] = "One" }, new JsonObject { ["uri"] = "spotify:album:" + new string('a', 22) }),
        };
        var r = await rig.App.Search("one\n");
        Assert.Equal("One", Assert.Single(r["items"]!.AsArray()).S("name"));
        Assert.Equal("one", r.S("q"));
        rig.On["search"] = _ => Refuse("nosearch");
        Assert.Equal("Search isn’t available in this version of Spotify", (await rig.App.Search("x")).S("reason"));
        rig.On["search"] = _ => Refuse("searchshape");
        Assert.Equal("Spotify’s search didn’t answer. Try again in a moment", (await rig.App.Search("x")).S("reason"));
    });

    [Fact]
    public void Searches_everything_and_reads_the_library_by_kind() => Run(async rig =>
    {
        string album = "spotify:album:" + new string('a', 22), list = "spotify:playlist:" + new string('p', 22);
        rig.On["searchall"] = _ => new JsonObject
        {
            ["ok"] = true, ["tracks"] = new JsonArray(new JsonObject { ["uri"] = Track('A'), ["name"] = "T" }, new JsonObject { ["uri"] = album }),
            ["albums"] = new JsonArray(new JsonObject { ["uri"] = album, ["name"] = "Al", ["sub"] = "Nobody" }),
        };
        var r = await rig.App.SearchAll("x");
        Assert.Equal("T", Assert.Single(r["tracks"]!.AsArray()).S("name"));       // an album among the songs is dropped
        Assert.Equal("Nobody", Assert.Single(r["albums"]!.AsArray()).S("sub"));
        Assert.Empty(r["artists"]!.AsArray());
        rig.On["library"] = _ => new JsonObject { ["ok"] = true, ["total"] = 9, ["items"] = new JsonArray(new JsonObject { ["uri"] = list, ["owner"] = "Me" }, new JsonObject { ["uri"] = "spotify:folder:1" }) };
        r = await rig.App.Library();
        Assert.Equal(SpotifyRules.LikedUri, r["liked"].S("uri"));
        Assert.Equal("(no name)", Assert.Single(r["items"]!.AsArray()).S("name"));
        Assert.Equal(9, r["total"]!.GetValue<double>());
        Assert.Equal(1, r["skipped"]!.GetValue<int>());
        rig.On["library"] = _ => Refuse("nolibrary");
        Assert.Equal("This version of Spotify can’t read your library from Mantle", (await rig.App.Library()).S("reason"));
    });

    // ---- the player
    [Fact]
    public void Plays_an_album_or_Liked_Songs_and_says_when_it_does_not_play() => Run(async rig =>
    {
        var album = "spotify:album:" + new string('a', 22);
        JsonObject? player = null;
        rig.On["playctx"] = _ => new JsonObject { ["ok"] = true, ["player"] = player?.DeepClone(), ["before"] = new JsonObject { ["context"] = "x", ["item"] = Track('A') } };
        Assert.Equal("Spotify took it but did not say what is playing", (await rig.App.PlayUri(album)).S("reason"));
        player = new JsonObject { ["context"] = album, ["item"] = Track('B'), ["paused"] = false };
        Assert.True((await rig.App.PlayUri(album)).Is("verified"));
        Assert.True((await rig.App.PlayUri(SpotifyRules.LikedUri)).Is("verified"));       // its context has another name: the song changed
        player["paused"] = true;
        Assert.Equal("Spotify took it, but it is paused", (await rig.App.PlayUri(album)).S("reason"));
        player = new JsonObject { ["context"] = "x", ["item"] = Track('A'), ["paused"] = false };
        Assert.Equal("Spotify took it, but it is playing something else", (await rig.App.PlayUri(SpotifyRules.LikedUri)).S("reason"));
        Assert.Equal("That isn’t something Spotify can play from Mantle, so nothing was played", (await rig.App.PlayUri("spotify:folder:1")).S("reason"));
    });

    [Fact]
    public void Shuffle_and_repeat_are_read_back() => Run(async rig =>
    {
        rig.On["shuffle"] = _ => new JsonObject { ["ok"] = true, ["player"] = new JsonObject { ["shuffle"] = true } };
        Assert.True((await rig.App.Shuffle(true)).Is("verified"));
        Assert.Equal("Spotify took it, but shuffle is still on", (await rig.App.Shuffle(false)).S("reason"));
        rig.On["repeat"] = _ => new JsonObject { ["ok"] = true, ["player"] = new JsonObject { ["repeat"] = 2 } };
        Assert.True((await rig.App.Repeat(2)).Is("verified"));
        Assert.Equal("Spotify took it, but its repeat did not change", (await rig.App.Repeat(0)).S("reason"));
        Assert.Equal("Repeat is off, all or this song, so nothing changed", (await rig.App.Repeat(3)).S("reason"));
        rig.On["shuffle"] = _ => Refuse("noshuffle");
        Assert.Equal("This version of Spotify can’t change Shuffle from Mantle", (await rig.App.Shuffle(true)).S("reason"));
    });

    // ---- Liked Songs
    [Fact]
    public void Saves_the_playing_song_and_never_claims_what_Spotify_did_not_do() => Run(async rig =>
    {
        var r = await rig.App.Like(true, null);
        Assert.True(r.Is("ok"));
        Assert.True(r.Is("liked"));
        Assert.Equal(Track('A'), r.S("uri"));
        rig.On["like"] = _ => new JsonObject { ["ok"] = true, ["liked"] = true };
        Assert.Equal("Spotify took it, but the song is still in Liked Songs", (await rig.App.Like(false, Track('A'))).S("reason"));
        rig.On["like"] = _ => new JsonObject { ["ok"] = true };
        Assert.Equal("Spotify took it, but didn’t say whether it is in Liked Songs now", (await rig.App.Like(true, Track('A'))).S("reason"));
        rig.On["like"] = _ => Refuse("nolike");
        Assert.Equal("This version of Spotify doesn’t let Mantle change Liked Songs", (await rig.App.Like(true, Track('A'))).S("reason"));
        rig.On["state"] = _ => new JsonObject { ["ok"] = true, ["player"] = new JsonObject { ["item"] = "" } };
        Assert.Equal("Nothing is playing, so there is no song to save", (await rig.App.Like(true, null)).S("reason"));
        Assert.Equal("Mantle didn’t get whether to save or remove it, so nothing changed", (await rig.App.Like(null, null)).S("reason"));
    });

    [Fact]
    public void Heart_clicks_apply_in_order_and_a_third_is_refused() => Run(async rig =>
    {
        var n = 0;
        rig.On["like"] = arg => ++n == 1 ? null : new JsonObject { ["ok"] = true, ["liked"] = arg.Is("on") };
        var one = rig.App.Like(true, Track('A'));
        var two = rig.App.Like(false, Track('A'));
        var third = await rig.App.Like(true, Track('A'));
        Assert.Equal("busy", third.S("state"));
        Assert.Equal("Still saving your last change to Liked Songs", third.S("reason"));
        Assert.Equal(1, rig.Count("like"));                                 // the second waits for the first
        Assert.Equal(SpotifyRules.Slow(6), (await rig.Finish(one)).S("reason"));
        Assert.True((await rig.Finish(two)).Is("ok"));
        Assert.False(rig.Wire.Ops.Last(x => x.Op == "like").Arg.Is("on"));
    });

    [Fact]
    public void A_heart_click_still_waiting_when_the_feature_goes_off_changes_nothing() => Run(async rig =>
    {
        rig.On["like"] = _ => null;
        var one = rig.App.Like(true, Track('A'));
        var two = rig.App.Like(false, Track('A'));
        rig.App.Stop();
        Assert.False((await rig.Finish(one)).Is("ok"));
        Assert.Equal("The Spotify queue was turned off, so nothing changed", (await rig.Finish(two)).S("reason"));
        Assert.Equal(1, rig.Count("like"));
    });

    [Fact]
    public void The_cards_status_line_has_the_memory_the_player_and_the_heart() => Run(async rig =>
    {
        await rig.Started();
        var i = await rig.App.Info();
        Assert.True(i.Is("running"));
        Assert.False(i.Is("visible"));
        Assert.Equal(200, i["memory"]!["privateWsMB"]!.GetValue<double>());
        Assert.True(i.Is("liked"));
        Assert.Equal(Track('A'), i.S("likedUri"));
        rig.On["liked"] = _ => Refuse("nolike");
        Assert.Equal("This version of Spotify can’t check Liked Songs from Mantle", (await rig.App.Info()).S("likedReason"));
    });
}
