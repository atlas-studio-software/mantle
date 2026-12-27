using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.LookAway;
using Mantle.Core.Features.Unfold;
using Mantle.Core.Platform;
using Xunit;
using static Mantle.Core.Tests.Features.LookAway.LookBench;

namespace Mantle.Core.Tests.Features.LookAway;

/// <summary>The feature (lib/features/lookaway.test.js, case for case, and what the native one adds): made-up camera, cover and Windows.</summary>
public class LookAwayFeatureTests
{
    private const string Off = "The camera is off";

    /* ---- on and off ---- */

    [Fact]
    public void Off_there_is_no_camera_and_nothing_ticks_and_switching_on_starts_it() => LookBench.Run(async b =>
    {
        Assert.Empty(b.Cams);
        await b.NothingTicks();
        Assert.True(b.Piece.Ok);
        Assert.False((await b.Status()).GetProperty("on").GetBoolean());
        b.Setup = c => c.Opens = false;
        await b.Switch(true);
        Assert.Equal((320, 240, 3), b.Cam.Asked);
        Assert.Equal((true, "Starting the camera"), b.Health);
        Assert.True(b.R.Time.PendingTimers > 0);
        b.Cam.Watching();
        await b.Settle();
        Assert.Equal((true, "Watching. The camera light is on"), b.Health);
        var s = await b.Status();
        Assert.True(s.GetProperty("watching").GetBoolean());
        Assert.False(s.GetProperty("cover").GetProperty("covered").GetBoolean());
        Assert.Equal(320, s.GetProperty("camera").GetProperty("width").GetInt32());
    }, on: false);

    [Fact]
    public void Switched_off_it_shows_the_screen_lets_the_camera_go_and_nothing_ticks() => LookBench.Run(async b =>
    {
        await b.Blurred();
        await b.Switch(false);
        Assert.False(b.Blur.Covered);
        Assert.True(b.Cam.Stopped);
        await b.NothingTicks();
        Assert.True(b.Piece.Ok);
        Assert.True(b.R.Logged("now: off (camera off)"));
        var s = await b.Status();
        Assert.Equal("off", s.GetProperty("core").GetProperty("paused").GetString());
        Assert.False(s.GetProperty("watching").GetBoolean());
        await b.Wait(200_000);
        Assert.Single(b.Cams);
        await b.Switch(true);
        Assert.Equal(2, b.Cams.Count);
    });

    [Fact]
    public void Stopped_it_shows_the_screen_lets_the_camera_go_and_later_signals_do_nothing() => LookBench.Run(async b =>
    {
        await b.Blurred();
        await b.R.Host.StopAllAsync("the test ends");
        Assert.False(b.Blur.Covered);
        Assert.True(b.Cam.Ended);
        Assert.Equal(0, b.R.Time.PendingTimers);
        int did = b.Blur.Did.Count, lines = b.R.Lines.Count;
        b.Cam.See(Nobody); b.Cam.Fail("late");
        await b.Lock(true); await b.Lock(false); await b.Power("resume");
        b.Provided!.Dispose();
        await b.Wait(30_000);
        Assert.Equal((1, did, lines), (b.Cams.Count, b.Blur.Did.Count, b.R.Lines.Count));
    });

    [Fact]
    public void A_stop_waits_for_the_camera_two_seconds_and_says_when_it_did_not_let_go() => LookBench.Run(async b =>
    {
        b.Cam.LetsGo = false;
        Task stop = b.R.Host.StopAllAsync("the test ends");
        await b.Settle();
        Assert.False(stop.IsCompleted);
        await b.Wait(2100);
        await stop;
        Assert.True(b.R.Logged("the camera had not let go when look-away stopped"));
    });

    /* ---- the blur ---- */

    [Fact]
    public void Away_for_the_delay_blurs_and_looking_back_shows_the_screen() => LookBench.Run(async b =>
    {
        await b.Learn();
        Assert.False(b.Blur.Covered);
        long t0 = b.Now;
        while (!b.Blur.Covered && b.Now - t0 < 5000) await b.See(Nobody, 250);
        Assert.InRange(b.Now - t0, 1500, 1750);
        Assert.Equal("cover lookaway", Assert.Single(b.Blur.Did));
        Assert.Contains(b.R.Lines, l => System.Text.RegularExpressions.Regex.IsMatch(l, @"cover: away for 15\d\d ms \(no face\)"));
        Assert.Equal([4, 10], b.Cam.Rates);
        Assert.Equal(0.4, (await b.Status()).GetProperty("core").GetProperty("usual").GetProperty("size").GetDouble());
        Assert.True((await b.Status()).GetProperty("core").GetProperty("covered").GetBoolean());
        await b.See(Nobody, 3000);
        Assert.Equal((1, 0), (b.Blur.Covers, b.Blur.Reveals));
        b.Cam.See(Face);
        await b.Settle();
        Assert.False(b.Blur.Covered);
        Assert.Equal((1, 1), (b.Blur.Covers, b.Blur.Reveals));
        Assert.True(b.R.Logged("reveal: he looked back"));
        Assert.Equal(3, b.Cam.Rates[^1]);
    });

    [Fact]
    public void The_blur_comes_when_the_delay_is_up_not_with_the_next_picture() => LookBench.Run(async b =>
    {
        await b.Learn();
        b.Cam.See(Nobody);
        await b.Wait(1000); b.Cam.See(Nobody);   // a fresh picture, then none
        b.R.Time.AdvanceMs(490); await b.Settle();
        Assert.False(b.Blur.Covered);
        b.R.Time.AdvanceMs(20); await b.Settle();
        Assert.True(b.Blur.Covered);
        b.Cam.See(Face); await b.Settle();
        Assert.Equal(1, b.R.Time.PendingTimers);   // only the once-a-second check
    });

    [Fact]
    public void The_switch_is_off_until_he_turns_it_on_and_the_two_options_say_what_they_do()
    {
        var f = (FeatureAttribute)Attribute.GetCustomAttribute(typeof(LookAwayFeature), typeof(FeatureAttribute))!;
        Assert.Equal(("lookaway", "Blur the screen when I look away", false), (f.Name, f.Label, f.DefaultOn));
        FeatureOption delay = LookAwayFeature.Options[0], turn = LookAwayFeature.Options[1];
        Assert.Equal(("delay", "Blur after looking away for", "Uses the camera while it is on, so the camera light stays on. Pictures never leave your PC."), (delay.Key, delay.Label, delay.Help));
        Assert.Equal((0.5, 10d, 0.5, 1.5), (delay.Min, delay.Max, delay.Step, FeatureOptions.DefaultValue(delay).GetDouble()));
        Assert.False(FeatureOptions.Check(delay, FeatureOptions.Parse("0.2")).Ok);
        Assert.False(FeatureOptions.Check(delay, FeatureOptions.Parse("11")).Ok);
        Assert.Equal(("turn", "A turned head counts as away", "normal"), (turn.Key, turn.Label, FeatureOptions.DefaultValue(turn).GetString()));
        Assert.Equal(["Small turn", "Clear turn", "Never, only when no face is seen"], turn.Choices.Select(c => c.Label));
    }

    [Fact]
    public void The_delay_option_counts_at_once_and_so_does_the_turn() => LookBench.Run(async b =>
    {
        await b.Learn();
        await b.Option("delay", 5);
        await b.See(Nobody, 4750);
        Assert.False(b.Blur.Covered);
        await b.See(Nobody, 500);
        Assert.True(b.Blur.Covered);
        await b.See(Face, 500);
        await b.Option("delay", 1);
        await b.See(Turned, 1250);
        Assert.True(b.Blur.Covered);
        await b.See(Face, 500);
        await b.Option("turn", "never");
        await b.See(Turned, 4000);
        Assert.False(b.Blur.Covered);
    });

    [Fact]
    public void Shown_again_by_input_it_waits_for_a_look_and_a_fresh_look_away() => LookBench.Run(async b =>
    {
        await b.Blurred();
        b.InputAt = b.Now;
        b.Blur.Drop();
        await b.Settle();
        Assert.Equal(0, b.Blur.Reveals);
        Assert.True(b.R.Logged("the cover was taken down by input or the provider: waiting for a fresh look away"));
        await b.See(Nobody, 8000);
        Assert.Equal(1, b.Blur.Covers);
        await b.See(Face, 500);
        long t0 = b.Now;
        while (!b.Blur.Covered && b.Now - t0 < 5000) await b.See(Nobody, 250);
        Assert.InRange(b.Now - t0, 1500, 1750);
    });

    [Fact]
    public void A_key_or_the_mouse_holds_the_blur_back() => LookBench.Run(async b =>
    {
        await b.Learn();
        for (int i = 0; i < 20; i++) { b.InputAt = b.Now; await b.See(Nobody, 250); }
        Assert.False(b.Blur.Covered);
        Assert.Equal(1, b.Cam.Rates[^1]);
        await b.See(Nobody, 2500);
        Assert.False(b.Blur.Covered);
        await b.See(Nobody, 1000);
        Assert.True(b.Blur.Covered);
    });

    [Fact]
    public void A_cover_that_ignores_input_is_taken_down_from_here() => LookBench.Run(async b =>
    {
        await b.Blurred();
        await b.Wait(500);
        b.InputAt = b.Now;   // the cover should go by itself: it does not
        await b.See(Nobody, 2000);
        Assert.False(b.Blur.Covered);
        Assert.Equal((1, 1), (b.Blur.Covers, b.Blur.Reveals));
        await b.See(Nobody, 6000);
        Assert.Equal(1, b.Blur.Covers);
    });

    [Fact]
    public void Back_before_the_blur_was_up_it_goes_again() => LookBench.Run(async b =>
    {
        await b.Learn();
        b.Blur.Hold = new();
        await b.See(Nobody, 2000);
        Assert.True(b.Blur.Covered);
        b.Blur.Clings = "it is still going up";
        b.Cam.See(Face); await b.Settle();
        b.Blur.Clings = null; b.Blur.Hold.SetResult(); b.Blur.Hold = null;
        await b.Settle(); await b.See(Face, 1250);
        Assert.False(b.Blur.Covered);
    });

    [Fact]
    public void A_blur_that_does_not_work_is_said_and_tried_again_a_failed_reveal_too() => LookBench.Run(async b =>
    {
        await b.Learn();
        b.Blur.Refuses = "no display has a picture";
        await b.See(Nobody, 6000);
        Assert.InRange(b.Blur.Covers, 2, 3);
        Assert.Single(b.R.Lines, l => l.Contains("cover failed: no display has a picture", StringComparison.Ordinal));
        Assert.Equal((true, "Watching. The camera light is on. Note: the last blur did not work: no display has a picture"), b.Health);
        b.Blur.Refuses = null;
        await b.See(Nobody, 2500);
        Assert.True(b.Blur.Covered);
        Assert.Equal((true, "Watching. The camera light is on"), b.Health);
        b.Blur.Clings = "the windows did not answer";
        await b.See(Face, 500);
        Assert.True(b.Blur.Covered);
        Assert.True(b.R.Logged("reveal failed: the windows did not answer; trying again every second"));
        b.Blur.Clings = null;
        await b.See(Face, 1500);
        Assert.False(b.Blur.Covered);
    });

    /// <summary>The provider says no at once and the cover stays: asked again at once, that would never end, on the thread that draws the bar.</summary>
    [Theory]
    [InlineData("he looks back")]
    [InlineData("lock")]
    [InlineData("switch off")]
    [InlineData("a key")]
    [InlineData("camera gone")]
    public void A_cover_that_will_not_go_is_asked_once_a_second_not_without_end(string what) => LookBench.Run(async b =>
    {
        await b.Blurred();
        b.Blur.Clings = "the windows did not answer";
        b.Blur.Most = 50;   // a loop ends here, as a failed test and not as a full disk
        int had = b.Blur.Reveals;
        switch (what)
        {
            case "he looks back": b.Cam.See(Face); break;
            case "lock": await b.Lock(true); break;
            case "switch off": await b.Switch(false); break;
            case "a key": b.InputAt = b.Now; await b.Wait(1800); break;
            default: b.Cam.Fail(LookCameraException.Gone); break;
        }
        await b.Settle();
        Assert.InRange(b.Blur.Reveals - had, 1, 2);
        await b.Wait(5000);
        Assert.InRange(b.Blur.Reveals - had, 5, 8);
        Assert.True(b.Blur.Covered);
        Assert.Single(b.R.Lines, l => l.Contains("reveal failed: the windows did not answer", StringComparison.Ordinal));
        b.Blur.Clings = null;
        await b.Wait(1100);
        Assert.False(b.Blur.Covered);
        had = b.Blur.Reveals;
        await b.Wait(3000);
        Assert.Equal(had, b.Blur.Reveals);
    });

    /* ---- every pause ---- */

    [Theory]
    [InlineData("lock", "Paused while the screen is locked", "locked")]
    [InlineData("missed lock", "Paused while the screen is locked", "locked")]
    [InlineData("sleep", "Paused while the PC sleeps", "asleep")]
    [InlineData("other app", "Paused while another app uses the camera", "otherApp")]
    [InlineData("full screen", "Paused while a full-screen app is in front", "fullscreen")]
    public void A_pause_lets_the_camera_go_shows_the_screen_says_so_and_ends(string what, string words, string field) => LookBench.Run(async b =>
    {
        await b.Blurred();
        await Set(true);
        Assert.False(b.Blur.Covered);
        Assert.True(b.Cam.Ended);
        Assert.Equal((true, $"{words}. {Off}"), b.Health);
        Assert.True((await b.Status()).GetProperty("pauses").GetProperty(field).GetBoolean());
        Assert.Equal(what is "lock" or "sleep" ? 0 : 1, b.R.Time.PendingTimers);   // a lock and a sleep end with a signal
        await b.Wait(20_000);
        Assert.Single(b.Cams);
        Assert.Equal(1, b.Blur.Covers);
        await Set(false);
        Assert.Equal(2, b.Cams.Count);
        Assert.Equal((true, "Watching. The camera light is on"), b.Health);

        async Task Set(bool on)
        {
            switch (what)
            {
                case "lock": await b.Lock(on); return;
                case "sleep": await b.Power(on ? "suspend" : "resume"); return;
                case "missed lock": b.Locked = on; break;
                case "other app": b.Others = on ? 1 : 0; break;
                default: b.FullScreen = on; break;
            }
            await b.Wait(3100);
        }
    });

    [Fact]
    public void A_short_lock_starts_it_again_and_a_lock_while_it_opens_closes_it() => LookBench.Run(async b =>
    {
        await b.Lock(true); await b.Lock(false);
        Assert.Equal(2, b.Cams.Count);
        b.Setup = c => c.Opens = false;
        await b.Lock(true); await b.Lock(false);
        Assert.Equal((3, "Starting the camera"), (b.Cams.Count, b.Health.Reason));
        await b.Lock(true);
        Assert.True(b.Cam.Stopped);
        b.Cam.Watching();   // it opened after all: nobody listens, it is closed already
        await b.Settle();
        Assert.Equal($"Paused while the screen is locked. {Off}", b.Health.Reason);
        Assert.False((await b.Status()).GetProperty("watching").GetBoolean());
    });

    [Fact]
    public void It_looks_for_a_reason_not_to_before_it_opens_the_camera() => LookBench.Run(async b =>
    {
        Assert.Empty(b.Cams);
        Assert.Equal((true, $"Paused while another app uses the camera. {Off}"), b.Health);
        b.Others = 0; b.FullScreen = true;
        await b.Wait(4000);
        Assert.Empty(b.Cams);
        Assert.Equal((true, $"Paused while a full-screen app is in front. {Off}"), b.Health);
        b.FullScreen = false;
        await b.Wait(3000);
        Assert.Single(b.Cams);
    }, before: b => b.Others = 1);

    [Fact]
    public void Without_a_screen_cover_there_is_no_camera_and_it_says_why() => LookBench.Run(async b =>
    {
        b.Provided!.Dispose();
        await b.Settle();
        Assert.True(b.Cam.Ended);
        Assert.Equal((false, ScreenCover.None), b.Health);
        await b.NothingTicks();
        await b.Wait(60_000);
        Assert.Single(b.Cams);
        b.Provided = b.Cover.Provide(b.Blur);
        await b.Settle();
        Assert.Equal((2, true), (b.Cams.Count, b.Piece.Ok));
    });

    [Fact]
    public void In_a_test_run_without_made_up_pictures_there_is_no_camera() => LookBench.Run(async b =>
    {
        Assert.Empty(b.Cams);
        Assert.Equal((false, "no camera in this test"), b.Health);
        await b.NothingTicks();
    }, test: true, before: b => b.NoCamera = true);

    [Fact]
    public void A_test_run_has_its_own_commands_and_never_asks_what_is_in_front() => LookBench.Run(async b =>
    {
        await b.Learn();
        foreach (var (verb, words) in new[] { ("testLock", "the screen is locked"), ("testOtherApp", "another app uses the camera"), ("testFullscreen", "a full-screen app is in front") })
        {
            Assert.True((await b.R.Bus.CallAsync("lookaway." + verb, new() { ["on"] = true })).Ok);
            await b.Settle();
            Assert.Equal($"Paused while {words}. {Off}", b.Health.Reason);
            await b.R.Bus.CallAsync("lookaway." + verb, new() { ["on"] = false });
            await b.Settle();
            Assert.Equal("Watching. The camera light is on", b.Health.Reason);
        }
        await b.R.Bus.CallAsync("lookaway.testInput");
        Assert.DoesNotContain(b.R.Platform.Calls, c => c.Verb == "foreground");
    }, test: true);

    [Fact]
    public void A_live_run_has_no_test_commands() => LookBench.Run(async b =>
    {
        Assert.Equal(["lookaway.status"], b.R.Bus.Names.Where(n => n.StartsWith("lookaway.", StringComparison.Ordinal)));
        await Task.CompletedTask;
    });

    [Fact]
    public void While_a_game_runs_the_whole_of_it_stops_and_comes_back() => LookBench.Run(async b =>
    {
        await b.Blurred();
        await b.R.Host.RestAllAsync("a game runs");
        await b.Settle();
        Assert.False(b.Blur.Covered);
        Assert.True(b.Cam.Ended);
        await b.NothingTicks();
        await b.R.Host.WakeAllAsync("the game ended");
        await b.Settle();
        Assert.Equal((2, "Watching. The camera light is on"), (b.Cams.Count, b.Health.Reason));
    });

    /* ---- failures ---- */

    [Fact]
    public void A_camera_that_fails_is_said_and_tried_again_after_10_30_and_120_seconds() => LookBench.Run(async b =>
    {
        await b.Blurred();
        foreach (int s in new[] { 10, 30, 120, 120 })
        {
            int had = b.Cams.Count;
            b.Setup = c => c.Opens = false;
            b.Cam.Fail(LookCameraException.Busy);
            await b.Settle();
            Assert.False(b.Blur.Covered);
            Assert.Equal((false, $"{LookCameraException.Busy}. Trying again in {s} s"), b.Health);
            Assert.True(b.R.Logged($"camera stopped: {LookCameraException.Busy}; trying again in {s} s"));
            await b.Wait(s * 1000 - 100);
            Assert.Equal(had, b.Cams.Count);
            await b.Wait(200);
            Assert.Equal(had + 1, b.Cams.Count);
        }
        b.Cam.Watching();
        await b.See(Face, 500);
        b.Cam.Fail(LookCameraException.Gone);
        await b.Settle();
        Assert.Equal((false, $"{LookCameraException.Gone}. Trying again in 10 s"), b.Health);
    });

    [Fact]
    public void Switching_it_off_and_on_tries_at_once() => LookBench.Run(async b =>
    {
        b.Cam.Fail(LookCameraException.None);
        await b.Settle();
        await b.Switch(false); await b.Switch(true);
        Assert.Equal((2, true), (b.Cams.Count, b.Piece.Ok));
    });

    [Fact]
    public void A_camera_that_cannot_even_be_made_is_a_reason_not_a_crash() => LookBench.Run(async b =>
    {
        Assert.Equal((false, "the camera failed. Trying again in 10 s"), b.Health);
        Assert.Single(b.R.Lines, l => l.Contains("camera stopped: the camera failed (InvalidOperationException 0x80131509); trying again in 10 s", StringComparison.Ordinal));
        Assert.DoesNotContain(b.R.Lines, l => l.Contains("no room", StringComparison.Ordinal));   // an error's own text can hold a path or a name
        b.MakeThrows = null;
        await b.Wait(10_100);
        Assert.Single(b.Cams);
        Assert.True(b.Piece.Ok);
    }, before: b => b.MakeThrows = new InvalidOperationException("no room"));

    [Fact]
    public void A_frozen_camera_takes_the_blur_down_and_is_started_again() => LookBench.Run(async b =>
    {
        await b.Blurred();
        await b.Wait(6000);   // its thread says nothing any more
        Assert.False(b.Blur.Covered);
        Assert.Equal((false, "the camera stopped answering. Trying again in 10 s"), b.Health);
        Assert.True(b.Cam.Stopped);
        await b.Wait(10_000);
        Assert.Equal((2, true), (b.Cams.Count, b.Piece.Ok));
    });

    [Fact]
    public void A_camera_that_never_opens_is_given_up_and_a_thread_that_ends_is_noticed() => LookBench.Run(async b =>
    {
        await b.Wait(22_000);
        Assert.Equal((false, "the camera did not answer. Trying again in 10 s"), b.Health);
        b.Setup = static _ => { };
        await b.Wait(10_000);
        Assert.Equal(2, b.Cams.Count);
        b.Cam.See(LookBench.Face);   // only a picture ends the longer and longer waits
        b.Cam.End();
        await b.Settle();
        Assert.Equal((false, "the camera stopped by itself. Trying again in 10 s"), b.Health);
    }, before: b => b.Setup = c => c.Opens = false);

    /* ---- the light ---- */

    [Fact]
    public void It_only_says_the_camera_is_off_once_it_is() => LookBench.Run(async b =>
    {
        b.Cam.LetsGo = false;
        await b.Lock(true);
        Assert.Equal((true, "Paused while the screen is locked. Switching the camera off"), b.Health);
        await b.Lock(false);
        Assert.Single(b.Cams);   // the next one waits for this one
        await b.Lock(true);
        await b.Wait(6000);
        Assert.Equal((false, "Paused while the screen is locked. The camera did not let go: its light may still be on"), b.Health);
        b.Cam.End();
        await b.Settle();
        Assert.Equal((true, $"Paused while the screen is locked. {Off}"), b.Health);
        await b.Lock(false);
        Assert.Equal(2, b.Cams.Count);
    });

    [Fact]
    public void Windows_own_record_has_the_last_word_on_it() => LookBench.Run(async b =>
    {
        b.Self = true;
        await b.Lock(true);
        Assert.True(b.Cam.Ended);
        Assert.Equal((true, "Paused while the screen is locked. Switching the camera off"), b.Health);
        await b.Wait(6000);
        Assert.Equal((false, "Paused while the screen is locked. The camera did not let go: its light may still be on"), b.Health);
        b.Self = false;
        await b.Wait(5100);
        Assert.Equal((true, $"Paused while the screen is locked. {Off}"), b.Health);
        Assert.Equal(0, b.R.Time.PendingTimers);
    });

    [Fact]
    public void Switched_off_with_a_camera_that_will_not_go_it_still_says_so() => LookBench.Run(async b =>
    {
        b.Cam.Releases = false; b.Self = true;
        await b.Switch(false);
        Assert.Equal((false, "The camera did not let go: its light may still be on"), b.Health);
        b.Self = false;
        await b.Wait(5100);
        Assert.True(b.Piece.Ok);
        Assert.Equal(0, b.R.Time.PendingTimers);
    });

    /* ---- what it cannot know, and what it never says ---- */

    [Fact]
    public void What_it_cannot_read_is_on_the_state_line() => LookBench.Run(async b =>
    {
        b.UseError = "Windows did not let Mantle read its record";
        b.R.Platform.Handle("foreground", _ => PlatformReply.Fail(PlatformOutcome.TimedOut, "no answer"));
        await b.See(Face, 8000);
        Assert.Equal((true, "Watching. The camera light is on. Note: a full-screen app does not pause it: Mantle's helper did not answer; it cannot tell when another app uses the camera: Windows did not let Mantle read its record"), b.Health);
    });

    [Fact]
    public void No_app_and_no_window_is_ever_named() => LookBench.Run(async b =>
    {
        await b.Blurred();
        b.FullScreen = true;
        await b.Wait(8000);
        Assert.True(b.R.Platform.Calls.Count(c => c.Verb == "foreground") >= 3);
        string all = string.Join("\n", b.R.Lines) + (await b.Status()).GetRawText() + b.Health.Reason;
        Assert.DoesNotContain("secret", all, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("full-screen", all, StringComparison.Ordinal);
    });
}
