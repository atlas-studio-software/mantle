using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Mantle.Core.Features.Unfold;
using Mantle.Core.Platform;
using Xunit;
using static Mantle.Core.Tests.Features.Unfold.FakeWindows;

namespace Mantle.Core.Tests.Features.Unfold;

// lib/features/unfold.test.js safetyChecks, and the one promise: no window of it stays over the screen.
public class UnfoldSafetyTests
{
    static async Task Play(Lab l) { await l.Pass(4000); await l.Lock(); await l.Unlock(); }

    /* ---- input ---- */

    [Fact]
    public void Typing_the_PIN_keeps_it_armed_and_a_missed_unlock_plays() => Lab.Run(async l =>
    {
        l.Locked = true;
        await l.Lock();
        int first = l.Token;
        Assert.True(first > 0);
        await l.Input();
        Assert.Equal("armed", await l.Phase());
        await l.Pass(1000);
        Assert.True(l.Token > first);                   // it watches again
        l.Locked = false;
        await l.Input(first);                           // news of an old watch
        Assert.Equal("armed", await l.Phase());
        await l.Input();
        Assert.Equal((1, "idle"), (await l.Count("plays"), await l.Phase()));
        Assert.Equal("input while the screen was dark", (await l.Status()).GetProperty("last").GetProperty("why").GetString());
    }, test: false);

    [Fact]
    public void On_and_unlocked_for_1200_ms_it_plays_by_itself() => Lab.Run(async l =>
    {
        l.Locked = false;                               // the lock was over before its signal was handled
        await l.Lock();
        await l.Pass(1100);
        Assert.Equal("armed", await l.Phase());
        await l.Pass(100);
        Assert.Equal(1, await l.Count("plays"));
        Assert.Equal("the screen was on and unlocked", (await l.Status()).GetProperty("last").GetProperty("why").GetString());
    }, test: false);

    [Fact]
    public void The_watch_at_its_longest_starts_again_and_a_broken_one_is_said() => Lab.Run(async l =>
    {
        l.Locked = true;
        await l.Lock();
        int first = l.Token;
        await l.Say($"{{\"what\":\"inputEnd\",\"token\":{first},\"why\":\"timeout\"}}");
        await l.Settle();
        int second = l.Token;
        Assert.True(second > first);
        l.R.Platform.Handle("unfold.input", _ => PlatformReply.Fail(PlatformOutcome.Failed, "Windows said no"));
        await l.Say($"{{\"what\":\"inputEnd\",\"token\":{second},\"why\":\"error\",\"reason\":\"the desktop is another one\"}}");
        await l.Pass(1000);
        Assert.Single(l.Lines("input cannot end the armed early: the input watch did not start (Windows said no)"));
    }, test: false);

    [Fact]
    public void The_first_280_ms_do_not_count_then_input_ends_the_play_at_once() => Lab.Run(async l =>
    {
        l.W.Mute.Add(UnfoldOp.Play);
        l.Locked = false;
        await l.Lock();
        await l.Unlock();
        Assert.Equal("playing", await l.Phase());
        await l.Pass(200);
        Assert.Equal(0, l.Token);
        await l.Pass(80);
        Assert.Equal((true, 16), (l.Token > 0, l.Poll));
        await l.Input();
        Assert.Equal(("Arm,Play,Finish,Park", false, "idle"), (l.W.Ops(), l.W.Up, await l.Phase()));
        Assert.Equal((1, 1, 0), (await l.Count("finishes"), await l.Count("plays"), await l.Count("skips")));
        Assert.Contains("ended early by input", Assert.Single(l.Lines("unfolded after")));
        await l.Pass(5000);
        Assert.Single(l.Lines("unfolded after"));
    }, test: false);

    [Fact]
    public void Input_ends_a_play_whose_window_does_not_answer_the_finish() => Lab.Run(async l =>
    {
        l.W.Mute.Add(UnfoldOp.Play); l.W.Mute.Add(UnfoldOp.Finish);
        l.Locked = false;
        await l.Lock();
        await l.Unlock();
        await l.Pass(300);
        await l.Input();
        Assert.True(l.W.Up);
        await l.Pass(400);
        Assert.Equal((false, "idle"), (l.W.Up, await l.Phase()));
    }, test: false);

    [Fact]
    public void Input_while_the_picture_is_being_taken_hides_at_once() => Lab.Run(async l =>
    {
        var go = l.R.Platform.Hold("backdrop");
        l.Locked = false;
        await l.Lock();
        await l.Unlock();
        Assert.Equal("capturing", await l.Phase());
        await l.Input();
        Assert.Equal(("Arm,Park", false), (l.W.Ops(), l.W.Up));
        go();
        await l.Settle();
        Assert.Equal("Arm,Park", l.W.Ops());
        Assert.True(Assert.Single(l.Reader.Made).Gone);  // the late picture is wiped, not kept
    }, test: false);

    /* ---- the picture ---- */

    [Theory]
    [InlineData("fails", "the picture of the screen failed (no screen)")]
    [InlineData("late", "the picture of the screen took longer than 900 ms")]
    [InlineData("empty", "the picture of the screen came back empty")]
    [InlineData("black", "the picture of the screen came back black")]
    [InlineData("unreadable", "the picture of the screen could not be read")]
    public void Without_a_picture_the_black_just_fades_out_and_the_reason_is_logged(string how, string words) => Lab.Run(async l =>
    {
        l.R.Platform.Handle("backdrop", a => how switch
        {
            "fails" => PlatformReply.Fail(PlatformOutcome.Failed, "no screen"),
            "late" => PlatformReply.Fail(PlatformOutcome.TimedOut, "no answer in 900 ms"),
            "empty" => Lab.Ok("{\"png\":\"\"}"),
            "black" => Lab.Picture(a, grey: 3),
            _ => Lab.Ok("{\"png\":\"data:image/png;base64,!!\"}"),
        });
        await l.Lock();
        await l.Unlock();
        Assert.Null(l.W.Last(UnfoldOp.Play).Picture);
        Assert.Equal((false, 0, 1), (l.W.Up, await l.Count("plays"), await l.Count("skips")));
        Assert.Single(l.Lines($"the unfold was skipped: {words}"));
        Assert.All(l.Reader.Made, p => Assert.True(p.Gone));
    });

    [Fact]
    public void One_display_without_a_picture_fades_while_the_other_opens() => Lab.Run(async l =>
    {
        l.W.Change(l.W.Displays[0], new UnfoldDisplay("2", 192, 0, 256, 144));
        await l.Pass(400);
        l.R.Platform.Handle("backdrop", a => a.GetProperty("x").GetInt32() == 0 ? Lab.Picture(a) : PlatformReply.Fail(PlatformOutcome.Failed, "no screen"));
        await l.Lock();
        await l.Unlock();
        var plays = l.W.Orders.Where(o => o.Op == UnfoldOp.Play).OrderBy(o => o.Display).ToArray();
        Assert.Equal((2, true, true), (plays.Length, plays[0].Picture != null, plays[1].Picture == null));
        Assert.Equal((false, 1, 0), (l.W.Up, await l.Count("plays"), await l.Count("skips")));
    });

    [Fact]
    public void With_no_window_ready_a_lock_arms_nothing_and_says_so() => Lab.Run(async l =>
    {
        l.W.Change();
        await l.Pass(400);
        await l.Lock();
        Assert.Equal((0, false, "idle"), (l.W.Shows, l.W.Up, await l.Phase()));
        Assert.Single(l.Lines("not armed (the screen was locked): no overlay window is ready"));
    });

    [Fact]
    public void Three_skips_running_show_in_the_health_and_the_next_good_play_clears_it() => Lab.Run(async l =>
    {
        l.R.Platform.Handle("backdrop", _ => PlatformReply.Fail(PlatformOutcome.Failed, "no screen"));
        await Play(l); await Play(l);
        Assert.True(l.R.Hub.Piece("unfold").Ok);
        await Play(l);
        Assert.Equal("the unfold was skipped 3 times in a row: the picture of the screen failed (no screen)", l.R.Hub.Piece("unfold").Reason);
        l.R.Platform.Handle("backdrop", a => Lab.Picture(a));
        await Play(l);
        Assert.True(l.R.Hub.Piece("unfold").Ok);
    });

    [Fact]
    public void With_animations_off_no_picture_is_taken_and_the_fade_is_no_skip() => Lab.Run(async l =>
    {
        l.Reduced = true;
        await l.Lock();
        await l.Unlock();
        Assert.Empty(l.Calls("backdrop"));
        var play = l.W.Last(UnfoldOp.Play);
        Assert.Equal((null, true), (play.Picture, play.Reduced));
        Assert.Equal((0, 1), (await l.Count("skips"), await l.Count("plays")));
        Assert.Contains("(a short fade: Windows animation effects are off)", Assert.Single(l.Lines("unfolded after")));
    });

    /* ---- it always ends ---- */

    [Fact]
    public void A_window_that_never_answers_the_play_is_hidden_by_the_deadline() => Lab.Run(async l =>
    {
        l.W.Mute.Add(UnfoldOp.Play);
        await l.Lock();
        await l.Unlock();
        await l.Pass(UnfoldTokens.FullMs + UnfoldTimes.PlayPad - 60);
        Assert.True(l.W.Up);
        await l.Pass(60);
        Assert.Equal((false, "idle", 1), (l.W.Up, await l.Phase(), await l.Count("skips")));
        Assert.Matches("hidden by hand|did not play", Assert.Single(l.Lines("the unfold was skipped: ")));
        Assert.Equal(0, l.W.Vanishes);                  // the feature did it; the fuse was not needed
    });

    [Fact]
    public void A_drawing_error_is_a_skip_with_its_words() => Lab.Run(async l =>
    {
        l.W.Say = (d, o) => o.Op == UnfoldOp.Play ? UnfoldAnswer.Failed("the overlay window is gone") : UnfoldAnswer.Done;
        await l.Lock();
        await l.Unlock();
        Assert.Equal((false, "the overlay window is gone"), (l.W.Up, await l.LastSkip()));
    });

    [Fact]
    public void A_dead_window_is_hidden_said_and_made_again() => Lab.Run(async l =>
    {
        await l.Lock();
        l.W.Die("the unfold overlay's window died (gone)");
        await l.Settle();
        Assert.Equal((false, "idle"), (l.W.Up, await l.Phase()));
        Assert.Equal("the unfold overlay's window died (gone)", l.R.Hub.Piece("unfold").Reason);
        await l.Lock();                                 // none is ready meanwhile: nothing is shown
        Assert.Single(l.Lines("not armed (the screen was locked): no overlay window is ready"));
        await l.Pass(1500);
        Assert.Single(l.Lines("the unfold overlay is back"));
        Assert.True(l.R.Hub.Piece("unfold").Ok);
        await Play(l);
        Assert.Equal(1, await l.Count("plays"));
    });

    [Fact]
    public void A_window_that_keeps_dying_is_made_again_less_and_less_often() => Lab.Run(async l =>
    {
        async Task<double> Remade() { int was = l.W.Syncs; double t = 0; while (l.W.Syncs == was && t < 100_000) { l.R.Time.AdvanceMs(500); t += 500; await Task.Yield(); } return t; }
        l.W.Displays.Clear();                           // no Back comes
        var waits = new System.Collections.Generic.List<double>();
        for (int i = 0; i < 8; i++) { l.W.Die("the unfold overlay did not load"); l.W.Dead = false; await Task.Yield(); waits.Add(await Remade()); }
        Assert.InRange(waits[0], 1000, 2000);
        Assert.True(waits[3] > waits[1] && waits[7] is > 55_000 and <= 61_000, string.Join(" ", waits));
    });

    [Fact]
    public void A_lock_during_the_play_ends_it_and_arms_again() => Lab.Run(async l =>
    {
        l.W.Mute.Add(UnfoldOp.Play);
        await l.Lock();
        await l.Unlock();
        await l.Lock();
        Assert.Equal(("armed", true, "the screen turned off or was locked again"), (await l.Phase(), l.W.Up, await l.LastSkip()));
        l.W.Answer(UnfoldOp.Play, new UnfoldAnswer { Played = true, Technique = "full" });
        await l.Settle();
        Assert.Equal(("armed", 0), (await l.Phase(), await l.Count("plays")));
    });

    [Fact]
    public void Switched_off_it_hides_at_once_and_a_lock_arms_nothing_but_the_cover_stays() => Lab.Run(async l =>
    {
        await l.Lock();
        l.R.Host.SetEnabled("unfold", false, "unit");
        await l.Settle();
        Assert.Equal((false, "idle"), (l.W.Up, await l.Phase()));
        await l.Lock();
        Assert.Equal((false, "idle"), (l.W.Up, await l.Phase()));
        Assert.True(l.Cover.State.Available);
        l.R.Host.SetEnabled("unfold", true, "unit");
        l.W.Mute.Add(UnfoldOp.Play);
        await Play(l);
        l.R.Host.SetEnabled("unfold", false, "unit");
        await l.Settle();
        Assert.Equal((false, "switched off"), (l.W.Up, await l.LastSkip()));
    });

    [Fact]
    public void Without_the_wake_signals_unlocks_still_play_and_it_is_said_once() => Lab.Run(async l =>
    {
        const string said = "the screen-off, lid and sleep signals are not available (no such window), so only unlocks play it";
        Assert.Single(l.Lines(said));
        l.R.Platform.Start();
        await l.Settle();
        Assert.Single(l.Lines(said));
        Assert.Equal(said, (await l.Status()).GetProperty("watchReason").GetString());
        await Play(l);
        Assert.Equal(1, await l.Count("plays"));
    }, before: l => l.R.Platform.Handle("unfold.watch", _ => PlatformReply.Fail(PlatformOutcome.Failed, "no such window")));

    [Fact]
    public void A_new_sidecar_is_asked_to_watch_again_also_while_armed() => Lab.Run(async l =>
    {
        l.Locked = true;
        await l.Lock();
        int was = l.Token;
        l.R.Platform.SetStatus(PlatformState.Down, "it crashed");
        l.R.Platform.Start();
        await l.Settle();
        Assert.Equal(2, l.Calls("unfold.watch").Count);
        Assert.True(l.Token > was);
    }, test: false);

    [Fact]
    public void A_window_not_on_top_or_silent_when_armed_is_logged_and_nothing_else() => Lab.Run(async l =>
    {
        l.W.OnTop = "another window stays above it";
        l.W.Mute.Add(UnfoldOp.Arm);
        await l.Lock();
        Assert.Single(l.Lines("the overlay may not be on top: another window stays above it"));
        await l.Pass(1500);
        Assert.Single(l.Lines("1 overlay window(s) did not answer the arm"));
        await l.Unlock();
        Assert.Equal(1, await l.Count("plays"));
    });

    /* ---- the fuse, through the feature ---- */

    [Fact]
    public void A_hung_window_thread_and_a_dead_sidecar_do_not_keep_the_black_up() => Lab.Run(async l =>
    {
        l.Locked = true;
        await l.Lock();
        l.R.Platform.SetStatus(PlatformState.Down, "the sidecar died");
        l.W.Hung = true;
        l.W.Mute.UnionWith(Enum.GetValues<UnfoldOp>());
        l.Locked = false;
        await l.Unlock();
        await l.Pass(UnfoldTimes.CaptureMax + UnfoldTokens.FullMs + UnfoldTimes.PlayPad + 2 * UnfoldTimes.FusePad + 100);
        Assert.False(l.W.Up);
        Assert.True(l.W.Vanishes >= 1);
        Assert.Single(l.Lines("was still on the screen and was taken away"));
        Assert.Equal("idle", await l.Phase());
    }, test: false);

    [Fact]
    public void A_missed_unlock_with_no_sidecar_and_no_signal_ends_when_someone_uses_the_PC() => Lab.Run(async l =>
    {
        l.Locked = true;
        await l.Lock();
        l.R.Platform.SetStatus(PlatformState.Down, "the sidecar died");
        l.SinceInput = 100;                             // typing the PIN
        await l.Pass(20_000);
        Assert.True(l.W.Up);
        l.Locked = false;                               // unlocked; nobody says so
        await l.Pass(4100);
        Assert.False(l.W.Up);
        Assert.Equal("idle", await l.Phase());
        Assert.Single(l.Lines("the unlock was missed"));
    }, test: false);

    [Fact]
    public void Stopped_with_hung_windows_they_are_still_taken_away() => Lab.Run(async l =>
    {
        await l.Lock();
        l.W.Hung = true;
        await l.R.Host.RestAllAsync("a game runs");
        Assert.True(l.W.Up);
        await l.Pass(UnfoldTimes.FusePad);
        Assert.False(l.W.Up);
        await l.R.Host.WakeAllAsync("the game ended");
        l.W.Hung = false;
        await l.Settle();
        await Play(l);
        Assert.Equal(1, await l.Count("plays"));
    });
}
