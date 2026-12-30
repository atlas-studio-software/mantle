using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features.Spotify;
using Xunit;

namespace Mantle.Core.Tests.Spotify;

/// <summary>What the Spotify section does: one change at a time, two presses for what stops the music, no timer at rest.</summary>
public sealed class SpotifyCardTests
{
    static string Track(int n) => "spotify:track:" + n.ToString("D22", System.Globalization.CultureInfo.InvariantCulture);
    static JsonObject J(string s) => (JsonObject)JsonNode.Parse(s)!;

    /// Late answers run on the test's own thread, in order.
    sealed class Inline : SynchronizationContext { public override void Post(SendOrPostCallback d, object? state) => d(state); }

    sealed class Rig : IDisposable
    {
        readonly SynchronizationContext? _was = SynchronizationContext.Current;
        public readonly SpotifyCard Card;
        public readonly List<(string Verb, JsonObject Args)> Calls = new();
        public readonly Dictionary<string, string> Answers = new();
        public readonly Dictionary<string, TaskCompletionSource<SpotAnswer>> Held = new();
        public double Now = 1_000_000;

        public Rig(string state = "connected")
        {
            SynchronizationContext.SetSynchronizationContext(new Inline());
            Answers["spotify.status"] = "{\"ok\":true,\"state\":\"" + state + "\",\"revive\":{\"on\":false}}";
            Answers["spotify.queue"] = "{\"ok\":true,\"state\":\"connected\",\"caps\":{\"move\":true,\"remove\":true},\"queued\":[" +
                "{\"uri\":\"" + Track(1) + "\",\"uid\":\"a1\",\"name\":\"One\"},{\"uri\":\"" + Track(2) + "\",\"uid\":\"a2\",\"name\":\"Two\"}],\"nextUp\":[]}";
            Answers["spotify.info"] = "{\"ok\":true,\"state\":\"connected\",\"liked\":false,\"player\":{\"item\":\"" + Track(9) + "\",\"hasItem\":true,\"shuffle\":false,\"repeat\":0,\"canShuffle\":true,\"canRepeat\":true}}";
            Answers["spotify.library"] = "{\"ok\":true,\"state\":\"connected\",\"liked\":{\"uri\":\"spotify:collection:tracks\",\"name\":\"Liked Songs\"},\"items\":[]}";
            Card = new SpotifyCard((verb, args) =>
            {
                Calls.Add((verb, args));
                if (Held.TryGetValue(verb, out var h)) return h.Task;
                return Task.FromResult(Answers.TryGetValue(verb, out var a) ? new SpotAnswer(true, J(a), null) : new SpotAnswer(false, null, "no such command"));
            }, () => Now, () => { });
        }
        public static JsonObject Song(string title = "Nine") => J("{\"aumid\":\"Spotify.exe\",\"title\":\"" + title + "\",\"artist\":\"X\"}");
        public Rig Opened() { Card.Open(Song()); Card.Do("toggle"); Calls.Clear(); return this; }
        public int Count(string verb) => Calls.Count(c => c.Verb == verb);
        public JsonObject Args(string verb) => Calls.Last(c => c.Verb == verb).Args;
        public SpotRow Row(int i) => Card.Paint().Items.Where(x => x.Row != null).ElementAt(i).Row!;
        public void After(double ms) { Now += ms; Card.Tick(); }
        public void Dispose() => SynchronizationContext.SetSynchronizationContext(_was);
    }

    [Fact]
    public void Another_apps_session_has_no_spotify_section_and_costs_nothing()
    {
        using var r = new Rig();
        r.Card.Open(J("{\"aumid\":\"Player.exe\",\"title\":\"A\"}"));
        Assert.False(r.Card.Paint().Show);
        Assert.Empty(r.Calls);
        Assert.Null(r.Card.Wait());
    }

    [Fact]
    public void Shut_it_reads_the_status_once_and_nothing_is_due()
    {
        using var r = new Rig();
        r.Card.Open(Rig.Song());
        Assert.Equal(new[] { "spotify.status" }, r.Calls.Select(c => c.Verb));
        Assert.True(r.Card.Paint() is { Show: true, Open: false });
        Assert.Null(r.Card.Wait());
    }

    [Fact]
    public void Open_it_reads_the_queue_and_the_player_and_again_every_eight_seconds()
    {
        using var r = new Rig();
        r.Card.Open(Rig.Song());
        r.Card.Do("toggle");
        Assert.Equal((1, 1), (r.Count("spotify.queue"), r.Count("spotify.info")));
        Assert.Equal(SpotifyCard.Every, r.Card.Wait());
        r.After(SpotifyCard.Every);
        Assert.Equal((2, 1), (r.Count("spotify.queue"), r.Count("spotify.info")));
        Assert.Equal("2 in queue", r.Card.Paint().Hint);
        r.Card.Close();
        Assert.Null(r.Card.Wait());
        Assert.False(r.Card.Paint().Show);
    }

    [Fact]
    public void Connecting_while_the_first_read_waits_still_reads_the_queue()
    {
        using var r = new Rig();
        var hold = r.Held["spotify.status"] = new TaskCompletionSource<SpotAnswer>();
        r.Card.Open(Rig.Song());
        r.Card.Do("toggle");
        r.Held.Remove("spotify.status");
        hold.SetResult(new SpotAnswer(true, J(r.Answers["spotify.status"]), null));
        Assert.True(r.Count("spotify.queue") >= 1);
        Assert.Contains(r.Card.Paint().Items, i => i.Row?.Name == "One");
    }

    [Fact]
    public void A_new_song_reads_again_once_it_settled()
    {
        using var r = new Rig().Opened();
        r.Card.Shown(Rig.Song("Ten"));
        Assert.Empty(r.Calls);
        r.After(SpotifyCard.Settle);
        Assert.Equal((1, 1), (r.Count("spotify.queue"), r.Count("spotify.info")));
    }

    [Fact]
    public void A_click_plays_the_row_by_its_own_place_in_the_queue_and_says_so_for_six_seconds()
    {
        using var r = new Rig().Opened();
        r.Answers["spotify.play"] = "{\"ok\":true,\"verified\":true}";
        r.Card.Play(r.Row(1));
        Assert.Equal((Track(2), "a2"), ((string?)r.Args("spotify.play")["uri"], (string?)r.Args("spotify.play")["uid"]));
        Assert.Equal("Playing “Two”", r.Card.Paint().Note);
        r.After(SpotifyCard.NoteFor);
        Assert.Equal("", r.Card.Paint().Note);
    }

    [Fact]
    public void A_refusal_stays_and_keeps_the_raw_reason_for_the_tooltip()
    {
        using var r = new Rig().Opened();
        r.Answers["spotify.play"] = "{\"ok\":false,\"state\":\"error\",\"reason\":\"skipTo failed (E1)\"}";
        r.Card.Play(r.Row(0));
        r.After(60_000);
        Assert.True(r.Card.Paint() is { NoteBad: true, Note: "Didn’t play it: Spotify couldn’t jump to that song", NoteRaw: "skipTo failed (E1)" });
    }

    [Fact]
    public void One_change_at_a_time()
    {
        using var r = new Rig().Opened();
        var hold = r.Held["spotify.remove"] = new TaskCompletionSource<SpotAnswer>();
        var (one, two) = (r.Row(0), r.Row(1));
        r.Card.Tool(one, "remove");
        r.Card.Tool(one, "remove");
        Assert.Equal("", r.Card.Paint().Note);
        r.Card.Tool(two, "up");
        Assert.Equal("Still working on the last change…", r.Card.Paint().Note);
        Assert.Equal((1, 0), (r.Count("spotify.remove"), r.Count("spotify.move")));
        hold.SetResult(new SpotAnswer(true, J("{\"ok\":true,\"verified\":true}"), null));
        Assert.Equal("Removed “One” from the queue", r.Card.Paint().Note);
        Assert.Equal(1, r.Count("spotify.queue"));
    }

    [Fact]
    public void The_heart_flips_at_once_and_goes_back_when_spotify_refuses()
    {
        using var r = new Rig().Opened();
        var hold = r.Held["spotify.like"] = new TaskCompletionSource<SpotAnswer>();
        r.Card.Do("like");
        Assert.True(r.Card.Paint().Heart is { On: true, Busy: true });
        Assert.Equal(Track(9), (string?)r.Args("spotify.like")["uri"]);
        hold.SetResult(new SpotAnswer(true, J("{\"ok\":false,\"state\":\"error\",\"reason\":\"it is offline\"}"), null));
        Assert.True(r.Card.Paint() is { Heart: { On: false }, Note: "Not saved to Liked Songs: It is offline", NoteBad: true });
    }

    [Theory]
    [InlineData("{\"ok\":true,\"liked\":true}", "Saved to Liked Songs", false)]
    [InlineData("{\"ok\":false,\"state\":\"error\",\"reason\":\"it is offline\"}", "Not saved to Liked Songs: It is offline", true)]
    public void A_slow_like_never_paints_the_next_songs_heart(string answer, string note, bool bad)
    {
        // the old song: not liked, being liked. The next song: liked in the refusal's case, not liked in the other, so the old song's answer would show.
        using var r = new Rig().Opened();
        var hold = r.Held["spotify.like"] = new TaskCompletionSource<SpotAnswer>();
        r.Card.Do("like");
        r.Answers["spotify.info"] = r.Answers["spotify.info"].Replace(Track(9), Track(8)).Replace("\"liked\":false", bad ? "\"liked\":true" : "\"liked\":false");
        r.Card.Shown(Rig.Song("Eight"));
        r.After(60_000);
        Assert.Equal(1, r.Count("spotify.info"));
        Assert.Equal(bad, r.Card.Paint().Heart?.On);   // the new song's own, while the like still hangs
        hold.SetResult(new SpotAnswer(true, J(answer), null));
        Assert.Equal(2, r.Count("spotify.info"));
        Assert.True(r.Card.Paint() is { Heart: { Busy: false } h } p && h.On == bad && p.Note == note && p.NoteBad == bad);
    }

    [Fact]
    public void A_like_that_did_not_stick_is_said()
    {
        using var r = new Rig().Opened();
        r.Answers["spotify.like"] = "{\"ok\":true,\"liked\":false}";
        r.Card.Do("like");
        Assert.True(r.Card.Paint() is { Heart: { On: false }, NoteBad: true, Note: "Spotify took it, but the song is not in Liked Songs" });
    }

    [Fact]
    public void Shuffle_and_repeat_take_the_player_from_the_answer()
    {
        using var r = new Rig().Opened();
        r.Answers["spotify.repeat"] = "{\"ok\":true,\"verified\":true,\"player\":{\"item\":\"" + Track(9) + "\",\"hasItem\":true,\"repeat\":1,\"canRepeat\":true}}";
        r.Card.Do("repeat");
        Assert.Equal(1, (int?)r.Args("spotify.repeat")["mode"]);
        Assert.True(r.Card.Paint() is { Repeat: { On: true }, RepeatOne: false, Note: "Repeat: all" });
        r.Card.Do("repeat");
        Assert.Equal(2, (int?)r.Args("spotify.repeat")["mode"]);
        r.Answers["spotify.shuffle"] = "{\"ok\":true,\"verified\":false,\"reason\":\"it stayed off\"}";
        r.Card.Do("shuffle");
        Assert.True(r.Card.Paint() is { NoteBad: true, Note: "It stayed off" });
    }

    [Fact]
    public void A_search_waits_for_the_typing_and_a_late_answer_never_wins()
    {
        using var r = new Rig().Opened();
        var first = r.Held["spotify.searchAll"] = new TaskCompletionSource<SpotAnswer>();
        r.Card.Search("ab");
        Assert.Equal(0, r.Count("spotify.searchAll"));
        r.After(SpotifyCard.TypeWait);
        Assert.Equal("ab", (string?)r.Args("spotify.searchAll")["q"]);
        r.Held.Remove("spotify.searchAll");
        r.Answers["spotify.searchAll"] = "{\"ok\":true,\"tracks\":[{\"uri\":\"" + Track(5) + "\",\"kind\":\"track\",\"name\":\"Five\"}]}";
        r.Card.SearchNow("abc");                   // Enter before the box has told the card of the "c"
        Assert.Equal("abc", (string?)r.Args("spotify.searchAll")["q"]);
        first.SetResult(new SpotAnswer(true, J("{\"ok\":true}"), null));
        var v = r.Card.Paint();
        Assert.Contains(v.Items, i => i.Row?.Name == "Five");
        Assert.False(v.QueueTab?.On);
        r.Card.ClearSearch();
        Assert.True(r.Card.Paint() is { Typed: "", QueueTab: { On: true } });
    }

    [Fact]
    public void An_added_song_is_marked_even_when_spotify_did_not_confirm_it()
    {
        using var r = new Rig().Opened();
        r.Answers["spotify.searchAll"] = "{\"ok\":true,\"tracks\":[{\"uri\":\"" + Track(5) + "\",\"kind\":\"track\",\"name\":\"Five\"}]}";
        r.Answers["spotify.add"] = "{\"ok\":true,\"verified\":false,\"reason\":\"not seen in the queue yet\"}";
        r.Card.SearchNow("five");
        r.Card.Tool(r.Row(0), "add");
        r.Card.Tool(r.Row(0), "add");
        Assert.Equal(1, r.Count("spotify.add"));
        Assert.True(r.Card.Paint() is { NoteBad: true, Note: "Not seen in the queue yet" });
    }

    [Fact]
    public void The_library_is_read_when_its_tab_is_first_shown()
    {
        using var r = new Rig().Opened();
        r.Card.Do("tab:lib");
        r.Card.Do("tab:queue");
        r.Card.Do("tab:lib");
        Assert.Equal(1, r.Count("spotify.library"));
        Assert.True(r.Row(0).Liked);
        r.Answers["spotify.playUri"] = "{\"ok\":true,\"verified\":true}";
        r.Card.Play(r.Row(0));
        Assert.Equal("Playing “Liked Songs”", r.Card.Paint().Note);
    }

    [Fact]
    public void Quit_takes_two_presses_and_disarms_by_itself()
    {
        using var r = new Rig().Opened();
        r.Answers["spotify.quit"] = "{\"ok\":true,\"state\":\"notrunning\"}";
        r.Card.Do("more");
        r.Card.Do("quit");
        Assert.True(r.Card.Paint().Quit is { Armed: true, Text: "Click again to quit" });
        r.After(SpotifyCard.ArmFor);
        Assert.False(r.Card.Paint().Quit?.Armed);
        r.Card.Do("quit");
        Assert.Equal(0, r.Count("spotify.quit"));
        r.Card.Do("quit");
        Assert.Equal(1, r.Count("spotify.quit"));
        Assert.Equal("Spotify quit.", r.Card.Paint().Note);
    }

    [Fact]
    public void BAR_1009_a_dry_run_says_so_and_never_claims_it_was_done()
    {
        using var r = new Rig().Opened();
        r.Answers["spotify.like"] = r.Answers["spotify.quit"] = "{\"ok\":true,\"dryRun\":true,\"reason\":\"nothing was sent\"}";
        r.Card.Do("like");
        Assert.True(r.Card.Paint() is { Heart: { On: false }, Note: "Test instance: nothing was sent", NoteBad: false });
        r.Card.Do("more");
        r.Card.Do("quit"); r.Card.Do("quit");
        Assert.Equal(1, r.Count("spotify.quit"));
        Assert.Equal("Test instance: nothing was sent", r.Card.Paint().Note);
    }

    [Fact]
    public void Restart_takes_two_presses_and_says_what_it_is_doing()
    {
        using var r = new Rig("noport").Opened();
        r.Card.Do("restart");
        Assert.Equal(0, r.Count("spotify.restart"));
        var hold = r.Held["spotify.restart"] = new TaskCompletionSource<SpotAnswer>();
        r.Card.Do("restart");
        Assert.Equal("Restarting Spotify…", r.Card.Paint().Items[0].Block?.Head);
        r.Answers["spotify.status"] = "{\"ok\":true,\"state\":\"connected\"}";
        hold.SetResult(new SpotAnswer(true, J("{\"ok\":true,\"state\":\"connected\"}"), null));
        Assert.True(r.Card.Paint() is { Connected: true, Note: "Spotify restarted. Press play to carry on." });
    }

    [Fact]
    public void A_host_without_the_commands_is_a_state_with_a_reason()
    {
        using var r = new Rig();
        r.Answers.Clear();
        r.Card.Open(Rig.Song());
        r.Card.Do("toggle");
        Assert.Equal("missing", r.Card.State);
        Assert.Equal("Spotify controls aren’t available", r.Card.Paint().Items[0].Block?.Head);
        Assert.Null(r.Card.Wait());
    }

    [Fact]
    public void A_refused_queue_read_moves_the_card_to_the_state_it_names()
    {
        using var r = new Rig().Opened();
        r.Answers["spotify.queue"] = "{\"ok\":false,\"state\":\"notrunning\",\"reason\":\"it closed\"}";
        r.After(SpotifyCard.Every);
        Assert.Equal("start", r.Card.Paint().Items[0].Block?.Act?.Id);
    }

    [Fact]
    public void A_game_switch_shows_the_press_and_a_failed_save_is_said()
    {
        using var r = new Rig().Opened();
        r.Card.Do("more");
        var hold = r.Held["spotify.revive"] = new TaskCompletionSource<SpotAnswer>();
        r.Card.Do("revive");
        Assert.True((bool?)r.Args("spotify.revive")["on"]);
        Assert.True(r.Card.Paint().GameBack is { On: true, Enabled: false });
        hold.SetResult(new SpotAnswer(true, J("{\"ok\":false,\"reason\":\"the setting could not be saved\"}"), null));
        Assert.True(r.Card.Paint() is { GameBack: { On: false, Enabled: true }, NoteBad: true, Note: "Not changed: The setting could not be saved" });
    }

    [Fact]
    public void The_auto_pause_switch_asks_for_the_other_state_and_keeps_a_failure_on_its_row()
    {
        using var r = new Rig().Opened();
        r.Card.Do("more");
        r.Card.AutoPause(J("{\"state\":\"idle\",\"words\":\"On\"}"));
        r.Answers["autopause.switch"] = "{\"ok\":true,\"state\":\"off\",\"words\":\"Off\"}";
        r.Card.Do("autopause");
        Assert.False((bool?)r.Args("autopause.switch")["on"]);
        Assert.False(r.Card.Paint().Auto?.On);
        r.Answers["autopause.switch"] = "{\"ok\":false,\"reason\":\"timed out\"}";
        r.Card.Do("autopause");
        Assert.Equal("Couldn’t turn auto-pause on: Mantle didn’t answer in time. Try again in a moment", r.Card.Paint().AutoFail);
    }

    [Fact]
    public void An_answer_after_the_card_closed_is_dropped()
    {
        using var r = new Rig().Opened();
        var hold = r.Held["spotify.play"] = new TaskCompletionSource<SpotAnswer>();
        r.Card.Play(r.Row(0));
        r.Card.Close();
        hold.SetResult(new SpotAnswer(true, J("{\"ok\":true}"), null));
        r.Card.Open(Rig.Song());
        Assert.Equal("", r.Card.Paint().Note);
        Assert.True(r.Card.Paint().Open);   // the section stays as it was left
    }

    [Fact]
    public void With_nothing_loaded_it_offers_liked_songs()
    {
        using var r = new Rig();
        r.Answers["spotify.info"] = "{\"ok\":true,\"player\":{\"hasItem\":false}}";
        r.Answers["spotify.playUri"] = "{\"ok\":true,\"verified\":true}";
        r.Card.Open(SpotifyCardView.Idle());
        Assert.Equal("Play Liked Songs", r.Card.Paint().Idle?.Text);
        r.Card.Do(SpotifyCard.LikedId);
        Assert.Equal("spotify:collection:tracks", (string?)r.Args("spotify.playUri")["uri"]);
    }

    [Fact]
    public void A_box_without_the_keyboard_says_why()
    {
        using var r = new Rig().Opened();
        r.Card.Typing(false, "");
        Assert.Equal("Typing may not reach this box: the bar was not given the keyboard", r.Card.Paint().Typing);
        r.Card.Typing(true, null);
        Assert.Equal("", r.Card.Paint().Typing);
    }

    [Fact]
    public void BAR_988_esc_undoes_the_nearest_thing_first()
    {
        using var r = new Rig();
        r.Card.Open(Rig.Song());
        Assert.False(r.Card.Escape(false, false));   // nothing to undo: the card closes
        r.Card.Do("toggle");
        r.Card.Do("more");
        r.Card.Do("quit");
        r.Card.Search("night");
        Assert.True(r.Card.Escape(true, true));
        Assert.Equal("", r.Card.Paint().Typed);
        Assert.True(r.Card.Paint().Quit is { Armed: true });
        Assert.True(r.Card.Escape(false, true));
        Assert.True(r.Card.Paint().Quit is { Armed: false });
        Assert.False(r.Card.Escape(false, false));   // More stays when the focus is elsewhere
        Assert.True(r.Card.Escape(false, true));
        Assert.False(r.Card.Paint().MoreOpen);
        r.Card.Close();
        Assert.False(r.Card.Escape(true, true));
    }

    [Fact]
    public void Status_pushes_that_cannot_be_heard_are_said()
    {
        using var r = new Rig().Opened();
        r.Card.Unheard("the host is gone");
        Assert.StartsWith("Live updates from Spotify are off (", r.Card.Paint().Note, StringComparison.Ordinal);
        Assert.True(r.Card.Paint().NoteBad);
        Assert.Equal("the host is gone", r.Card.Paint().NoteRaw);
    }
}
