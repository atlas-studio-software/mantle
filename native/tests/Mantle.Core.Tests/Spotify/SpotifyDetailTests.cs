using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Spotify;
using Mantle.Core.Tests.Features;
using Xunit;
using static Mantle.Core.Tests.Spotify.SpotifyRig;

namespace Mantle.Core.Tests.Spotify;

/// <summary>The words, limits and small rules of the service, one parity row at a time.</summary>
public class SpotifyDetailTests
{
    static JsonObject Fine() => new() { ["ok"] = true };
    static SpotifyProc Hidden(int pid) => new(pid, 1, Exe, $"\"{Exe}\" {string.Join(' ', SpotifyRules.Signature)}", null);
    static SpotifyProc Users(int pid) => new(pid, 1, Exe, $"\"{Exe}\"", null);

    // ---- the state and the connection

    /// SPOT-006, SPOT-020: what the card is told, field by field, and that one state is told once.
    [Fact]
    public void The_state_has_every_field_the_card_reads_and_a_repeated_state_is_told_once() => SpotifyRig.Run(async rig =>
    {
        var v = await rig.App.Status();
        Assert.Equal(new[] { "port", "ok", "state", "reason", "via", "caps", "version", "window", "revive" }, v.Select(x => x.Key));
        Assert.Equal((47292, "connected", "queue", "Spotify/1.2.3"), (v["port"]!.GetValue<int>(), v.S("state"), v.S("via"), v.S("version")));
        Assert.True(v["caps"].Is("remove") && v["caps"].Is("move"));
        Assert.Null(v["window"]);

        var said = rig.Pushed.Count;
        await rig.App.Status();
        await rig.App.Status();
        Assert.Equal(said, rig.Pushed.Count);
        Assert.Single(rig.Log, l => l == "status connected");
    });

    /// SPOT-018: a connection quiet for a minute is asked one cheap question first, and a dead one is replaced.
    [Fact]
    public void A_connection_that_died_while_idle_is_replaced_before_the_question() => SpotifyRig.Run(async rig =>
    {
        rig.NextUp.Add(Song('B'));
        Assert.True((await rig.App.Queue()).Is("ok"));
        rig.Time.AdvanceMs(61_000);
        rig.Wire.Sockets[0].Dead = true;                                     // the PC slept: nobody was told

        Assert.True((await rig.Finish(rig.App.Queue())).Is("ok"));
        Assert.Equal(2, rig.Wire.Sockets.Count);
        Assert.True(rig.Wire.Sockets[0].IsClosed);
        Assert.Contains(rig.Log, l => l.StartsWith("an idle connection to Spotify did not answer; reconnecting", StringComparison.Ordinal));

        rig.Time.AdvanceMs(61_000);                                          // idle, but alive: the same connection is used on
        Assert.True((await rig.Finish(rig.App.Queue())).Is("ok"));
        Assert.Equal(2, rig.Wire.Sockets.Count);
    });

    /// SPOT-019: a search may take nine seconds, and a connection that closes says so.
    [Fact]
    public void A_search_waits_nine_seconds_and_a_closed_connection_says_so() => SpotifyRig.Run(async rig =>
    {
        await rig.App.Status();
        rig.On["search"] = _ => null;
        var search = rig.App.Search("a made up song");
        rig.Time.AdvanceMs(8900);
        await Task.Yield();
        Assert.False(search.IsCompleted);
        var r = await rig.Finish(search);
        Assert.False(r.Is("ok"));
        Assert.Equal(SpotifyRules.Slow(9), r.S("reason"));

        rig.On["queue"] = _ => null;
        var read = rig.App.Queue();
        await Task.Yield();
        rig.Wire.Sockets[^1].Closed();
        Assert.Equal("Spotify closed the connection. Try again in a moment", (await rig.Finish(read)).S("reason"));
    });

    /// SPOT-021: a hidden Spotify whose connection drops is looked at soon; one that still runs changes nothing.
    [Fact]
    public void A_dropped_connection_of_the_hidden_Spotify_is_looked_at_soon() => SpotifyRig.Run(async rig =>
    {
        await rig.Started();
        rig.Wire.Sockets[^1].Closed();
        rig.Time.AdvanceMs(1600);
        Assert.Equal("hidden", rig.WindowState);                             // the page only reloaded

        await rig.App.Status();
        rig.Proc.Pids.Clear();
        rig.Wire.Sockets[^1].Closed();
        rig.Time.AdvanceMs(1400);
        Assert.Equal("hidden", rig.WindowState);
        rig.Time.AdvanceMs(200);
        Assert.Equal("notrunning", rig.App.State);
        Assert.Null(rig.Window);
    });

    /// SPOT-023: whatever the page sends, the card gets at most 50 queued songs and 20 next up.
    [Fact]
    public void Up_next_is_bounded_here_too() => SpotifyRig.Run(async rig =>
    {
        rig.Queued = Enumerable.Range(0, 70).Select(i => Song('Q', "q" + i)).ToList();
        rig.NextUp = Enumerable.Range(0, 40).Select(i => Song('N', "n" + i)).ToList();
        var q = await rig.App.Queue();
        Assert.Equal((50, 20), (q["queued"]!.AsArray().Count, q["nextUp"]!.AsArray().Count));
        Assert.Equal((70d, 40d), (q["totalQueued"]!.GetValue<double>(), q["totalNextUp"]!.GetValue<double>()));
    });

    /// SPOT-026: the raw words go to the log, once while they stay the same.
    [Fact]
    public void A_raw_failure_is_in_the_log_once_and_never_on_the_card() => SpotifyRig.Run(async rig =>
    {
        rig.On["shuffle"] = _ => Refuse("threw", "TypeError: x is not a function");
        for (var i = 0; i < 3; i++) Assert.DoesNotContain("TypeError", (await rig.App.Shuffle(true)).S("reason")!, StringComparison.Ordinal);
        Assert.Single(rig.Log, l => l.Contains("TypeError", StringComparison.Ordinal));
    });

    /// SPOT-053: a process list that fails is "could not check", never "not running".
    [Fact]
    public void A_process_list_that_fails_is_never_read_as_not_running() => SpotifyRig.Run(async rig =>
    {
        rig.Wire.Fault = "refused";
        rig.Proc.RunningFails = "access denied";
        Assert.Equal(("error", SpotifyRules.Unsure), await Said(rig.App.Status()));
        Assert.Equal(("error", SpotifyRules.Unsure), await Said(rig.App.Start()));
        Assert.Empty(rig.Proc.Did);
    });

    // ---- the queue

    /// SPOT-029: an episode and a file of the user's own keep their kind; a row that is neither is dropped.
    [Fact]
    public void Up_next_names_each_kind_and_drops_what_is_not_a_song() => SpotifyRig.Run(async rig =>
    {
        rig.On["queue"] = _ => new JsonObject
        {
            ["ok"] = true, ["queued"] = new JsonArray(
                new JsonObject { ["uri"] = "spotify:episode:" + new string('E', 22), ["uid"] = "e1", ["name"] = "Episode E" },
                new JsonObject { ["uri"] = "spotify:local:a:b:c:10", ["uid"] = "l1" },
                new JsonObject { ["uri"] = "https://example.com/x", ["uid"] = "x1", ["name"] = "No" }),
        };
        var rows = (await rig.App.Queue())["queued"]!.AsArray();
        Assert.Equal(new[] { "episode", "local" }, rows.Select(r => r.S("kind")));
        Assert.Equal("(no title)", rows[1].S("name"));
    });

    /// SPOT-033, SPOT-035, SPOT-036: what a pick that cannot be done says, and nothing is asked of Spotify.
    [Fact]
    public void A_pick_that_is_not_in_the_queue_says_which_action_was_not_done() => SpotifyRig.Run(async rig =>
    {
        rig.Queued.Add(Song('B'));
        string gone = Track('Z');
        Assert.Equal("That isn’t a song in Up next, so it wasn’t played", (await rig.App.Play("nonsense", null)).S("reason"));
        Assert.Equal("That isn’t a song in Up next, so it wasn’t removed", (await rig.App.Remove("nonsense", null)).S("reason"));
        Assert.Equal("That isn’t a song in Up next, so it wasn’t moved", (await rig.App.Move(null, null, "up")).S("reason"));
        Assert.Equal("That entry in Up next isn’t valid, so it wasn’t played", (await rig.App.Play(gone, "a b \" c")).S("reason"));
        Assert.Equal("a move is \"up\" or \"down\"", (await rig.App.Move(Track('B'), "id-B", "left")).S("reason"));
        Assert.Empty(rig.Wire.Ops);

        var r = await rig.App.Play(gone, "id-Z");
        Assert.Equal(("moved", "that song is not in the queue any more (it changed since the list was drawn)"), (r.S("state"), r.S("reason")));
        r = await rig.App.Remove(gone, "id-Z");
        Assert.Equal(("moved", "that song is not in the queue any more"), (r.S("state"), r.S("reason")));
        r = await rig.App.Move(gone, "id-Z", "up");
        Assert.Equal(("moved", "only songs you queued can be moved, and that one is not in your queue any more"), (r.S("state"), r.S("reason")));
        Assert.Equal((0, 0, 0), (rig.Count("skipTo"), rig.Count("remove"), rig.Count("move")));
    });

    /// SPOT-034..036: Spotify said yes and nothing changed. The card is told that, not "done".
    [Fact]
    public void A_change_Spotify_took_but_did_not_make_is_not_called_done() => SpotifyRig.Run(async rig =>
    {
        rig.Queued.AddRange(new[] { Song('B'), Song('C') });
        rig.On["add"] = rig.On["remove"] = rig.On["move"] = _ => Fine();
        foreach (var (task, words) in new (Func<Task<JsonObject>>, string)[]
        {
            (() => rig.App.Add(Track('D')), "Spotify accepted it, but it does not show in the queue yet"),
            (() => rig.App.Remove(Track('B'), "id-B"), "Spotify accepted it, but the song is still listed"),
            (() => rig.App.Move(Track('B'), "id-B", "down"), "Spotify accepted the move, but the order did not change"),
        })
        {
            var r = await task();
            Assert.Equal((true, false, words), (r.Is("ok"), r.Is("verified"), r.S("reason")));
        }
    });

    // ---- search, play, Liked Songs

    /// SPOT-037, SPOT-039: each search says how many it wants and which saved question to fall back to.
    [Fact]
    public void A_search_carries_its_limit_and_its_fallback() => SpotifyRig.Run(async rig =>
    {
        await rig.App.Search("  one\u0007two ");
        await rig.App.SearchAll("one");
        var asked = rig.Wire.Ops.Where(o => o.Op is "search" or "searchall").Select(o => (o.Arg.S("q"), o.Arg!["limit"]!.GetValue<int>(), o.Arg.S("fallbackHash"))).ToList();
        Assert.Equal(new[] { ("one two", 8, (string?)SpotifyRules.SearchHash), ("one", 5, SpotifyRules.SearchAllHash) }, asked!);
        Assert.Equal("that search is longer than 100 characters", (await rig.App.Search(new string('a', 101))).S("reason"));
        Assert.Equal(2, asked.Count);
    });

    /// SPOT-031, SPOT-041: one jump and one start at a time, each with its own words.
    [Fact]
    public void A_second_pick_while_the_first_still_runs_is_refused_in_words() => SpotifyRig.Run(async rig =>
    {
        rig.Queued.Add(Song('B'));
        var first = rig.App.Play(Track('B'), "id-B");                        // waits before it reads back
        Assert.False(first.IsCompleted);
        Assert.Equal(("busy", "still jumping to the last song you picked"), await Said(rig.App.Play(Track('B'), "id-B")));
        Assert.Equal(("busy", "still starting the last thing you picked"), await Said(rig.App.PlayUri(Track('C'))));
        Assert.True((await rig.Finish(first)).Is("verified"));
    });
    static async Task<(string?, string?)> Said(Task<JsonObject> t) { var r = await t; return (r.S("state"), r.S("reason")); }

    /// SPOT-046, SPOT-048: what cannot be saved, and a save that Spotify did not make.
    [Fact]
    public void Liked_Songs_says_what_cannot_be_saved_and_what_did_not_change() => SpotifyRig.Run(async rig =>
    {
        Assert.Equal("That isn’t a Spotify song or episode, so nothing changed in Liked Songs", (await rig.App.Like(true, "spotify:local:a:b:c:10")).S("reason"));
        Assert.Equal("Mantle didn’t get whether to save or remove it, so nothing changed", (await rig.App.Like(null, Track('A'))).S("reason"));
        Assert.Empty(rig.Wire.Ops);

        rig.On["state"] = _ => new JsonObject { ["ok"] = true, ["player"] = new JsonObject { ["item"] = "spotify:local:a:b:c:10" } };
        Assert.Equal("Only Spotify songs and episodes can be saved to Liked Songs", (await rig.App.Like(true, null)).S("reason"));
        rig.On["state"] = _ => new JsonObject { ["ok"] = true, ["player"] = new JsonObject() };
        Assert.Equal("Nothing is playing, so there is no song to save", (await rig.App.Like(true, null)).S("reason"));

        rig.On["like"] = a => new JsonObject { ["ok"] = true, ["liked"] = !a.Is("on") };
        Assert.Equal("Spotify took it, but the song is still not in Liked Songs", (await rig.App.Like(true, Track('A'))).S("reason"));
        Assert.Equal("Spotify took it, but the song is still in Liked Songs", (await rig.App.Like(false, Track('A'))).S("reason"));
        rig.On["like"] = _ => Fine();
        Assert.Equal("Spotify took it, but didn’t say whether it is in Liked Songs now", (await rig.App.Like(true, Track('A'))).S("reason"));
        rig.On["like"] = _ => Refuse("nolike");
        Assert.Equal("This version of Spotify doesn’t let Mantle change Liked Songs", (await rig.App.Like(true, Track('A'))).S("reason"));
    });

    // ---- what the status line reads

    /// SPOT-049: a memory read that fails is said; the rest of the answer still comes.
    [Fact]
    public void A_memory_read_that_fails_is_said_and_the_rest_still_comes() => SpotifyRig.Run(async rig =>
    {
        await rig.App.Status();
        rig.Proc.SnapshotFails = "access denied";
        var r = await rig.App.Info();
        Assert.True(r.Is("ok"));
        Assert.Null(r["memory"]);
        Assert.Null(r["running"]);                                           // unknown, not "no"
        Assert.Equal("Mantle couldn’t read Spotify’s memory just now", r.S("memoryReason"));
        Assert.NotNull(r["player"]);
        Assert.True(r.Is("liked"));
    });

    /// SPOT-050: the card's read is the truth about the window, both ways.
    [Fact]
    public void The_cards_read_corrects_what_Mantle_thought_of_the_window() => SpotifyRig.Run(async rig =>
    {
        await rig.Started();
        rig.Time.AdvanceMs(61_000);                                          // past the minute in which a start's window is hidden again
        rig.Proc.Showing = true;                                             // opened from Spotify's own tray icon
        var r = await rig.Finish(rig.App.Info());
        Assert.Equal("shown", r["window"].S("state"));
        Assert.True(r.Is("visible"));
        rig.Proc.Showing = false;                                            // now it is the user's window: closing it is not "hidden by Mantle"
        Assert.Equal("shown", (await rig.Finish(rig.App.Info()))["window"].S("state"));
    });

    /// SPOT-050: a hide that was still being tried and landed late is hidden, whoever notices first.
    [Fact]
    public void The_cards_read_notices_a_hide_that_landed_late() => SpotifyRig.Run(async rig =>
    {
        rig.Proc.OnLaunch = () => rig.Proc.Showing = true;
        rig.On["window"] = _ => null;                                        // it never answers in time
        await rig.Finish(rig.App.Start());
        Assert.Equal("hiding", rig.WindowState);
        rig.Proc.Showing = false;
        var r = await rig.Finish(rig.App.Info());
        Assert.Equal(("hidden", "Spotify itself (its answer came late)"), (r["window"].S("state"), r["window"].S("how")));
    });

    // ---- artwork

    static void Art(Func<string, Task<(string Type, byte[] Bytes)?>> art, Func<SpotifyApp, FakeWire, List<string>, ManualTime, Task> body) => HostLoop.Run((_, time) =>
    {
        var wire = new FakeWire();
        var asked = new List<string>();
        return body(new SpotifyApp(new SpotifyAppParts { Wire = wire, Proc = new FakeSpotify(), Exe = Exe, Art = u => { asked.Add(u); return art(u); } }, new HostClock(time)), wire, asked, time);
    });
    static JsonObject Rows(params string[] images) => new()
    {
        ["ok"] = true, ["queued"] = new JsonArray(images.Select((u, i) => (JsonNode?)new JsonObject { ["uri"] = Track('A'), ["uid"] = "u" + i, ["name"] = "Song A", ["image"] = u }).ToArray()),
    };
    static string Img(string id) => "https://i.scdn.co/image/" + id;

    /// SPOT-051: only a picture of at most 256 KB is shown, and the row says why there is none.
    [Fact]
    public void Artwork_that_is_no_picture_or_too_big_is_left_out_with_a_reason() => Art(
        u => Task.FromResult<(string, byte[])?>(u.EndsWith("html", StringComparison.Ordinal) ? ("text/html", new byte[] { 1 })
            : u.EndsWith("big", StringComparison.Ordinal) ? ("image/jpeg", new byte[256 * 1024 + 1]) : ("image/jpeg", new byte[256 * 1024])),
        async (app, wire, asked, _) =>
        {
            wire.Answer = (op, _) => op == "queue" ? Rows(Img("html"), Img("big"), Img("ok"), "https://example.com/a", "") : Fine();
            var rows = (await app.Queue())["queued"]!.AsArray();
            Assert.Equal(new[] { false, false, true, false, false }, rows.Select(r => r.S("image")?.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal) == true));
            Assert.Equal(new[] { "The artwork didn’t load", "The artwork didn’t load", null, "This artwork isn’t from Spotify, so Mantle didn’t load it", "Spotify has no artwork for it" },
                rows.Select(r => r.S("imageReason")));
            Assert.DoesNotContain(asked, u => u.Contains("example", StringComparison.Ordinal));
        });

    /// SPOT-052: each picture is read once, a failure is tried again after a minute, the oldest of 300 leaves, and Stop lets all go (SPOT-007).
    [Fact]
    public void Artwork_is_kept_retried_after_a_minute_bounded_and_let_go()
    {
        var down = true;
        Art(u => down ? throw new InvalidOperationException("no network") : Task.FromResult<(string, byte[])?>(("image/png", new byte[] { 1 })), async (app, wire, asked, time) =>
        {
            var images = new[] { Img("a"), Img("a") };
            wire.Answer = (op, _) => op == "queue" ? Rows(images) : Fine();
            await app.Queue();
            down = false;
            time.AdvanceMs(59_000);
            await app.Queue();
            Assert.Single(asked);
            time.AdvanceMs(2000);
            Assert.NotNull((await time.Finish(app.Queue()))["queued"]![0].S("image"));
            await app.Queue();
            Assert.Equal(2, asked.Count);

            for (var i = 0; i < 300; i += 50)                                // 300 newer ones push the first out
            {
                images = Enumerable.Range(i, 50).Select(n => Img("n" + n)).ToArray();
                await app.Queue();
            }
            images = new[] { Img("a") };
            asked.Clear();
            await app.Queue();
            Assert.Equal(new[] { Img("a") }, asked);

            app.Stop();
            Assert.True(wire.Sockets[^1].IsClosed);
            await app.Queue();
            Assert.Equal(2, asked.Count);
        });
    }

    // ---- off, and on again

    /// SPOT-007: nothing keeps running after Stop, and Spotify itself is left as it is.
    [Fact]
    public void Off_leaves_no_timer_no_connection_and_the_Spotify_as_it_is() => SpotifyRig.Run(async rig =>
    {
        await rig.Started();
        var did = rig.Proc.Did.Count;
        rig.App.Stop();
        Assert.All(rig.Wire.Sockets, s => Assert.True(s.IsClosed));
        Assert.Equal(0, rig.Time.PendingTimers);
        var asked = rig.Wire.Ops.Count;
        rig.Time.AdvanceMs(600_000);
        Assert.Equal((did, asked), (rig.Proc.Did.Count, rig.Wire.Ops.Count));
        Assert.Equal(new[] { FakeSpotify.NewPid }, rig.Proc.Pids);
    });

    /// SPOT-008: on again, a hidden Spotify is watched again.
    [Fact]
    public void On_again_a_hidden_Spotify_is_watched_again() => SpotifyRig.Run(async rig =>
    {
        await rig.Started();
        rig.App.Stop();
        rig.Proc.Pids.Clear();
        rig.Time.AdvanceMs(600_000);
        Assert.Equal("hidden", rig.WindowState);                             // off: nobody looks
        rig.App.Resume();
        await rig.Finish(Later(rig));
        Assert.Equal("notrunning", rig.App.State);
    });
    static async Task<JsonObject> Later(SpotifyRig rig)
    {
        for (var i = 0; i < 100; i++) await Task.Yield();
        rig.Time.AdvanceMs(120_000);
        return new JsonObject();
    }

    /// SPOT-008: on again, a hide that was still being tried goes on.
    [Fact]
    public void On_again_a_hide_that_was_still_tried_goes_on() => SpotifyRig.Run(async rig =>
    {
        rig.Proc.OnLaunch = () => rig.Proc.Showing = true;
        rig.On["window"] = _ => null;
        await rig.Finish(rig.App.Start());
        Assert.Equal("hiding", rig.WindowState);
        rig.App.Stop();
        rig.On["window"] = _ => { rig.Proc.Showing = false; return Fine(); };
        rig.Time.AdvanceMs(600_000);
        Assert.Equal("hiding", rig.WindowState);
        rig.App.Resume();
        await rig.Finish(Later(rig));
        Assert.Equal("hidden", rig.WindowState);
    });

    /// SPOT-008: on again with no window held, the hidden Spotify an earlier Mantle started is taken over; the user's own is not.
    [Fact]
    public void On_again_with_no_window_the_earlier_hidden_Spotify_is_taken_over() => SpotifyRig.Run(async rig =>
    {
        rig.Proc.Pids.Add(700);
        rig.Proc.Rows.Add(Users(700));
        rig.App.Stop();
        rig.App.Resume();
        Assert.Null(rig.Window);
        rig.Proc.Rows[0] = Hidden(700);
        rig.App.Resume();
        await Task.Yield();
        Assert.Equal("hidden", rig.WindowState);
        Assert.True(rig.Window.Is("adopted"));
        Assert.Empty(rig.Proc.Did);
    });

    /// SPOT-056: a Spotify that never finishes loading is said after three minutes, not waited for for ever.
    [Fact]
    public void A_Spotify_that_never_loads_is_given_up_on_in_words() => SpotifyRig.Run(async rig =>
    {
        rig.On["probe"] = _ => new JsonObject { ["ok"] = false, ["code"] = "internals", ["loading"] = true, ["reason"] = "still loading" };
        Assert.True((await rig.Finish(rig.App.Start())).Is("loading"));
        for (var i = 0; i < 90; i++) { rig.Time.AdvanceMs(2000); await Task.Yield(); }
        Assert.Contains(rig.Log, l => l.Contains("did not finish loading within 180 s", StringComparison.Ordinal));
        Assert.StartsWith("Spotify started, but it didn’t finish loading within 180 s. Open its window to see what it shows (now: ", rig.App.View().S("reason"), StringComparison.Ordinal);
        Assert.Equal(new[] { FakeSpotify.NewPid }, rig.Proc.Pids);           // never closed for it
    });
}
