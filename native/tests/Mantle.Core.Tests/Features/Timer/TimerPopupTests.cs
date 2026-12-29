using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Notifications;
using Mantle.Core.Features.Timers;
using Xunit;

namespace Mantle.Core.Tests.Features.Timers;

// lane n-timer-notes: the done pop-up as one of Mantle's own banners (TIMER-062..071, 075, 076). The page that draws it is
// played by OwnBanners.Drew; no window, no sound. Clock, stores and platform are the feature host's test rig.
public class TimerPopupTests
{
    sealed class World
    {
        public OwnBanners Own = new();
        public List<string> Beeps = new();
        public int Chimes;
        public Func<Task<(bool, string?)>> Sound = () => Task.FromResult<(bool, string?)>((true, null));
        public OwnBanner? Card => Own.List().SingleOrDefault();
    }

    static void T(Func<Rig, World, Task> body, bool test = false) => HostLoop.Run(async (_, time) => {
        var r = new Rig(time, test); var w = new World();
        var h = new TimerFeature.Host(Clock: HostClock.Inline(r.Time), Beep: w.Beeps.Add, Banners: w.Own, Chime: () => { w.Chimes++; return w.Sound(); });
        r.Platform.Start();
        r.Platform.Answer("hotkey", "{\"ok\":true}");
        r.Host.Load(new[] { FeatureDescriptor.Of(typeof(TimerFeature).GetCustomAttribute<FeatureAttribute>()!, () => new TimerFeature(h)) });
        await r.Host.Installed;
        await body(r, w);
    });

    static async Task Yields() { for (int i = 0; i < 30; i++) await Task.Yield(); }
    static JsonElement State(Rig r) => (JsonElement)r.Events.Published.Last(p => p.Name == TimerFeature.StateEvent).Payload!;
    static string? Done(Rig r, string k) => State(r).GetProperty("done") is { ValueKind: JsonValueKind.Object } d ? d.GetProperty(k).GetString() : null;

    /// A one-minute timer, run to its end (well after the start-up grace).
    static async Task Finish(Rig r, bool settled = true)
    {
        if (settled) r.Time.AdvanceMs(TimerFeature.DrawnAtStartMs);
        var res = await r.Bus.CallAsync("timer.start", new JsonObject { ["text"] = "1" });
        Assert.True(res.Ok, res.Error);
        r.Time.AdvanceMs(60_000);
        await Yields();
    }

    [Fact]
    public void A_finish_posts_the_card_and_the_chime_plays_once_it_is_really_on_the_screen() => T(async (r, w) =>
    {
        await Finish(r);
        Assert.Equal("Timer done: 1 min", w.Card!.Title);
        Assert.StartsWith("Ended at ", w.Card.Body);
        Assert.True(w.Card.Alarm);
        Assert.Equal(new[] { "+1 min", "+5 min", "Restart", "Dismiss" }, w.Card.Actions.Select(a => a.Label));
        Assert.Equal("shown", Done(r, "popup")); Assert.Equal(0, w.Chimes);
        w.Own.Drew(new[] { w.Card.Id }); w.Own.Drew(new[] { w.Card.Id });
        await Yields();
        Assert.Equal(1, w.Chimes); Assert.Equal("played", Done(r, "sound")); Assert.Empty(w.Beeps);
        Assert.Null(w.Card.Note);
    });

    [Fact]
    public void A_test_run_never_asks_for_the_chime() => T(async (r, w) =>
    {
        await Finish(r);
        Assert.False(r.Logged("would play the chime"));   // only once the card is drawn
        w.Own.Drew(new[] { w.Card!.Id });
        await Yields();
        Assert.Equal(0, w.Chimes); Assert.Empty(w.Beeps); Assert.Equal("muted", Done(r, "sound"));
        Assert.True(r.Logged("would play the chime (muted in --test)"));
    }, test: true);

    [Fact]
    public void A_chime_that_cannot_play_says_so_on_the_card_and_beeps_once() => T(async (r, w) =>
    {
        w.Sound = () => Task.FromResult<(bool, string?)>((false, "there is nothing to play it on"));
        await Finish(r);
        w.Own.Drew(new[] { w.Card!.Id });
        await Yields();
        Assert.Equal("No sound: there is nothing to play it on", w.Card!.Note);
        Assert.Equal("failed", Done(r, "sound")); Assert.Single(w.Beeps);
        Assert.True((await w.Own.ActAsync(w.Card.Id, "dismiss")).Ok);        // its buttons still work after the re-post
        Assert.Null(w.Card);
    });

    [Fact]
    public void A_chime_that_never_answers_is_given_up_after_five_seconds() => T(async (r, w) =>
    {
        w.Sound = () => new TaskCompletionSource<(bool, string?)>().Task;
        await Finish(r);
        w.Own.Drew(new[] { w.Card!.Id });
        r.Time.AdvanceMs(TimerFeature.ChimeMs);
        await Yields();
        Assert.Contains("within 5 seconds", w.Card!.Note); Assert.Single(w.Beeps);
    });

    [Fact]
    public void A_card_that_does_not_come_up_is_taken_back_said_and_beeped_once() => T(async (r, w) =>
    {
        await Finish(r);
        long id = w.Card!.Id;
        r.Time.AdvanceMs(TimerFeature.DrawnMs - 1); await Yields();
        Assert.NotNull(w.Card);
        r.Time.AdvanceMs(1); await Yields();
        Assert.Null(w.Card);
        Assert.Equal("failed", Done(r, "popup")); Assert.Equal(TimerFeature.NotDrawn, Done(r, "reason"));
        Assert.Single(w.Beeps);
        w.Own.Drew(new[] { id }); await Yields();
        Assert.Equal(0, w.Chimes);
    });

    [Theory]
    [InlineData("snooze-1", 60_000)]
    [InlineData("snooze-5", 300_000)]
    [InlineData("again", 60_000)]
    public void A_button_starts_the_next_timer_and_the_card_goes(string action, long ms) => T(async (r, w) =>
    {
        await Finish(r);
        long id = w.Card!.Id;
        w.Own.Drew(new[] { id }); await Yields();
        Assert.Contains(w.Card.Actions, a => a.Id == action);
        var a1 = await w.Own.ActAsync(id, action);
        Assert.True(a1.Ok, a1.Reason); Assert.False(a1.Keep);
        await Yields();
        Assert.Null(w.Card);
        Assert.Equal("timer", State(r).GetProperty("kind").GetString());
        Assert.Equal(ms, State(r).GetProperty("leftMs").GetInt64());
        Assert.Equal(JsonValueKind.Null, State(r).GetProperty("done").ValueKind);
        Assert.False((await w.Own.ActAsync(id, action)).Ok);                 // a second click reaches nothing
    });

    // a cloud run's TimerTests waited for a second pop-up under a new id and never saw it: it comes, under the first one's id
    [Fact]
    public void A_restarted_timer_ends_in_a_new_pop_up_of_the_same_id_with_its_own_sound() => T(async (r, w) =>
    {
        var seen = new List<OwnBannerEvent>();
        using var sub = w.Own.OnChange(seen.Add);
        await Finish(r);
        long id = w.Card!.Id;
        for (int n = 1; n <= 3; n++)
        {
            w.Own.Drew(new[] { id }); await Yields();
            Assert.Equal(n, w.Chimes);                                       // every end is heard, not only the first
            Assert.True((await w.Own.ActAsync(id, "again")).Ok);
            await Yields();
            Assert.Null(w.Card);
            r.Time.AdvanceMs(60_000); await Yields();
            Assert.Equal(id, w.Card!.Id);
            Assert.Equal("shown", Done(r, "popup"));
            var last = seen.Last(e => e.Type == OwnChange.Post);
            Assert.False(last.Update);                                       // an arrival, not a quiet change of the old card
            Assert.Equal(n, seen.Count(e => e.Type == OwnChange.Drop));
            Assert.Equal(n + 1, seen.Count(e => e.Type == OwnChange.Post && !e.Update));
        }
    });

    [Theory]
    [InlineData("dismiss")]
    [InlineData("esc")]
    public void Dismiss_and_Esc_close_it_and_clear_the_finish(string how) => T(async (r, w) =>
    {
        await Finish(r);
        var a = await w.Own.ActAsync(w.Card!.Id, how);
        Assert.True(a.Ok, a.Reason); Assert.False(a.Keep);
        await Yields();
        Assert.Null(w.Card);
        Assert.Equal(JsonValueKind.Null, State(r).GetProperty("done").ValueKind);
        Assert.Equal("idle", State(r).GetProperty("kind").GetString());
    });

    [Fact]
    public void It_closes_itself_after_two_minutes_and_says_so_in_the_log() => T(async (r, w) =>
    {
        await Finish(r);
        w.Own.Drew(new[] { w.Card!.Id }); await Yields();
        r.Time.AdvanceMs(TimerEngine.DoneMs - 1); await Yields();
        Assert.NotNull(w.Card);
        r.Time.AdvanceMs(1); await Yields();
        Assert.Null(w.Card);
        Assert.True(r.Logged("closed itself after 2 min"));
        Assert.Equal(JsonValueKind.Null, State(r).GetProperty("done").ValueKind);
        Assert.Empty(w.Beeps);
    });

    [Fact]
    public void A_stopped_timer_takes_its_card_away() => T(async (r, w) =>
    {
        await Finish(r);
        Assert.NotNull(w.Card);
        await r.Host.StopAllAsync("the test is over");
        Assert.Null(w.Card);
        r.Time.AdvanceMs(TimerEngine.DoneMs); await Yields();
        Assert.Empty(w.Beeps);
    });

    [Fact]
    public void While_Mantle_is_starting_the_card_has_longer_to_come_up() => T(async (r, w) =>
    {
        r.Time.AdvanceMs(0);
        var res = await r.Bus.CallAsync("timer.start", new JsonObject { ["text"] = "10s" });
        Assert.True(res.Ok, res.Error);
        r.Time.AdvanceMs(10_000); await Yields();
        r.Time.AdvanceMs(TimerFeature.DrawnMs + 1000); await Yields();
        Assert.NotNull(w.Card);
        r.Time.AdvanceMs(TimerFeature.DrawnAtStartMs); await Yields();
        Assert.Null(w.Card);
        Assert.Equal("failed", Done(r, "popup"));
    });
}
