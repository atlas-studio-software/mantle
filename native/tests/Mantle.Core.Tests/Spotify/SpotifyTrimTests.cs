using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Spotify;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.Spotify;

/// <summary>The hidden Spotify's memory watch: the decision (pure) and the watch on a hand-moved clock.</summary>
public class SpotifyTrimTests
{
    static readonly SpotifyTrimConfig Cfg = new();
    static SpotifyReading Read(double mb, params int[] audio) =>
        new(mb, new[] { new SpotifyPart(10, 100), new SpotifyPart(11, mb - 160), new SpotifyPart(12, 60) }, audio, 10);

    [Fact]
    public void Under_the_line_nothing_is_trimmed()
    {
        var d = SpotifyTrim.Step(SpotifyTrim.Fresh(Cfg), Read(400), 0, Cfg);
        Assert.False(d.Trim);
        Assert.Equal("under", d.Why);
    }

    [Fact]
    public void Over_the_line_the_main_process_and_the_one_playing_are_left_alone()
    {
        var d = SpotifyTrim.Step(SpotifyTrim.Fresh(Cfg), Read(500, 12), 0, Cfg);
        Assert.True(d.Trim);
        Assert.Equal(new[] { 10, 12 }, d.Skip);
        Assert.Equal(340, d.GainMb);
    }

    [Fact]
    public void Unknown_audio_means_no_trim_and_a_small_gain_is_not_worth_one()
    {
        var s = SpotifyTrim.Fresh(Cfg);
        Assert.Equal("audio", SpotifyTrim.Step(s, new SpotifyReading(500, Array.Empty<SpotifyPart>(), null), 0, Cfg).Why);
        var d = SpotifyTrim.Step(s, Read(500, 11, 12), 0, Cfg);
        Assert.Equal("nothing", d.Why);
        Assert.False(d.Trim);
    }

    [Fact]
    public void Two_fast_refills_double_the_gap_and_ten_calm_minutes_reset_it()
    {
        var s = SpotifyTrim.AfterTrim(SpotifyTrim.Fresh(Cfg), 0);
        var d = SpotifyTrim.Step(s, Read(500), 30_000, Cfg);
        Assert.Equal("gap", d.Why);
        Assert.Empty(d.Notes);
        s = SpotifyTrim.AfterTrim(d.State, 120_000);
        d = SpotifyTrim.Step(s, Read(500), 150_000, Cfg);
        Assert.Equal(240_000, d.State.GapMs);
        Assert.Contains("at least 4 min (was 2 min)", Assert.Single(d.Notes));
        d = SpotifyTrim.Step(d.State, Read(300), 200_000, Cfg);
        d = SpotifyTrim.Step(d.State, Read(300), 799_000, Cfg);
        Assert.Equal(240_000, d.State.GapMs);
        d = SpotifyTrim.Step(d.State, Read(300), 800_000, Cfg);
        Assert.Equal(120_000, d.State.GapMs);
        Assert.Contains("trims may run every 2 min again", Assert.Single(d.Notes));
    }

    sealed class Rig
    {
        public readonly List<string> Log = new();
        public readonly List<string> Calls = new();
        public readonly List<string> Out = new();
        public Func<SpotifyMem> Mem = () => new SpotifyMem(true, Created: "133", Mb: 300);
        public Func<SpotifyAudio> Audio = () => new SpotifyAudio(Array.Empty<int>());
        public Func<SpotifyTrimmed> Trim = () => new SpotifyTrimmed(2, 500, 120);
        public double Above = 400;
        public Task<SpotifyMem>? Hangs;   // the next read's answer, when it is slow; the reads after it answer at once
        public readonly SpotifyTrimWatch Watch;

        public Rig(ManualTime time) => Watch = new SpotifyTrimWatch(new SpotifyTrimIo
        {
            Read = (root, created) => { Calls.Add($"read {root} {created}"); var slow = Hangs; Hangs = null; return slow ?? Task.FromResult(Mem()); },
            Audio = () => { Calls.Add("audio"); return Task.FromResult(Audio()); },
            Trim = (root, created, skip) => { Calls.Add($"trim {root} {created} skip {string.Join(",", skip)}"); return Task.FromResult(Trim()); },
            AboveMb = () => Above,
            Log = Log.Add,
            Shown = () => Out.Add("shown"),
            Unavailable = w => Out.Add("unavailable: " + w),
            Exited = (pid, why, exit) => Out.Add($"exited {pid} {exit?.Code}"),
        }, new HostClock(time));
    }

    static SpotifyMem Big() => new(true, Created: "133", Mb: 500,
        Procs: new[] { new SpotifyPart(10, 100), new SpotifyPart(11, 340), new SpotifyPart(12, 60) });

    [Fact]
    public void A_quiet_reading_is_one_call_and_the_start_time_is_passed_on() => HostLoop.Run((_, time) =>
    {
        var r = new Rig(time);
        Assert.True(r.Watch.Start(10, "started by Mantle"));
        time.AdvanceMs(8000);
        time.AdvanceMs(30_000);
        Assert.Equal(new[] { "read 10 ", "read 10 133" }, r.Calls);
        Assert.Equal(300, r.Watch.View.Mb);
        r.Watch.Stop("test over");
        time.AdvanceMs(120_000);
        Assert.Equal(2, r.Calls.Count);
        Assert.Equal(0, time.PendingTimers);
        return Task.CompletedTask;
    });

    /// Closed and started again while the first watch's read still hangs: the new watch keeps its timer.
    [Fact]
    public void A_new_watch_goes_on_when_an_older_read_still_hangs() => HostLoop.Run((_, time) =>
    {
        var slow = new TaskCompletionSource<SpotifyMem>();
        var r = new Rig(time) { Hangs = slow.Task };
        r.Watch.Start(10);
        time.AdvanceMs(8000);
        r.Watch.Stop("Spotify closed");
        Assert.True(r.Watch.Start(11));
        time.AdvanceMs(8000);
        Assert.Equal(new[] { "read 10 " }, r.Calls);   // one read at a time
        Assert.Equal(1, time.PendingTimers);           // put off, not dropped
        time.AdvanceMs(30_000);
        Assert.Equal(1, time.PendingTimers);
        slow.SetResult(new SpotifyMem(true, Created: "old", Mb: 999));
        Assert.Null(r.Watch.View.Mb);                  // the old watch's answer is not the new one's
        time.AdvanceMs(30_000);
        Assert.Equal(new[] { "read 10 ", "read 11 " }, r.Calls);
        Assert.Equal("watching", r.Watch.View.State);
        Assert.Equal(300, r.Watch.View.Mb);
        r.Watch.Stop();
        Assert.Equal(0, time.PendingTimers);
        return Task.CompletedTask;
    });

    [Fact]
    public void Over_the_line_it_trims_and_says_what_came_back() => HostLoop.Run((_, time) =>
    {
        var r = new Rig(time) { Mem = Big, Audio = () => new SpotifyAudio(new[] { 12 }) };
        r.Watch.Start(10);
        time.AdvanceMs(8000);
        Assert.Contains("trim 10 133 skip 10,12", r.Calls);
        var last = r.Watch.View.LastTrim!;
        Assert.True(last.Ok);
        Assert.Equal("Trimmed the hidden Spotify: 500 MB → 120 MB of RAM; the part playing the audio was left alone", last.Text);
        time.AdvanceMs(30_000);
        Assert.Single(r.Calls, c => c.StartsWith("trim", StringComparison.Ordinal));   // the 2 minute gap holds
        r.Watch.Stop();
        return Task.CompletedTask;
    });

    [Fact]
    public void The_setting_is_read_at_every_tick() => HostLoop.Run((_, time) =>
    {
        var r = new Rig(time) { Mem = Big, Above = 600 };
        r.Watch.Start(10);
        time.AdvanceMs(8000);
        Assert.DoesNotContain(r.Calls, c => c.StartsWith("trim", StringComparison.Ordinal));
        r.Above = 450;
        time.AdvanceMs(30_000);
        Assert.Contains(r.Calls, c => c.StartsWith("trim", StringComparison.Ordinal));
        Assert.Equal(450, r.Watch.View.AboveMb);
        r.Watch.Stop();
        return Task.CompletedTask;
    });

    [Fact]
    public void A_refused_trim_unknown_audio_and_an_old_helper_are_all_said() => HostLoop.Run((_, time) =>
    {
        var r = new Rig(time) { Mem = Big, Trim = () => new SpotifyTrimmed(0, Refused: new[] { (11, "access denied") }) };
        r.Watch.Start(10);
        time.AdvanceMs(8000);
        Assert.False(r.Watch.View.LastTrim!.Ok);
        Assert.Equal("The memory trim didn’t work this time; Windows may have refused it", r.Watch.View.LastTrim.Text);
        Assert.Contains("watching the hidden Spotify’s memory (pid 10): trimmed when over 400 MB, checked every 30 s, at most once per 2 min", r.Log);
        Assert.Contains(r.Log, l => l.Contains("11 (access denied)", StringComparison.Ordinal));

        r.Audio = () => new SpotifyAudio(null, "no audio service");
        time.AdvanceMs(150_000);
        Assert.Equal("over 400 MB but not trimmed: Mantle couldn’t tell which part of Spotify plays the audio", r.Watch.View.Note);
        r.Audio = () => new SpotifyAudio(new[] { 11, 12 });
        time.AdvanceMs(150_000);
        Assert.Equal("over 400 MB, but 500 MB of it is the process playing the audio, which is never trimmed while music plays", r.Watch.View.Note);

        r.Mem = () => throw new SpotifyException("busy");
        time.AdvanceMs(30_000);
        Assert.Equal("Mantle couldn’t read Spotify’s memory just now; it tries again in 30 s", r.Watch.View.Error);

        r.Mem = () => throw new SpotifyException("unknown command", "old");
        time.AdvanceMs(30_000);
        Assert.Equal("unavailable", r.Watch.View.State);
        Assert.Equal("unavailable: Mantle’s helper is older than this Mantle, so Spotify’s memory isn’t watched. Restart Mantle to update it", Assert.Single(r.Out));
        Assert.Equal(0, time.PendingTimers);
        return Task.CompletedTask;
    });

    [Fact]
    public void It_ends_when_the_window_shows_or_Spotify_exits() => HostLoop.Run((_, time) =>
    {
        var r = new Rig(time) { Mem = () => new SpotifyMem(true, Visible: 1, Mb: 900) };
        r.Watch.Start(10);
        time.AdvanceMs(8000);
        Assert.Equal("Spotify’s window is showing", r.Watch.View.Reason);
        r.Mem = () => new SpotifyMem(false, "pid 20 has exited", Exit: new SpotifyExit(1, null));
        r.Watch.Start(20);
        time.AdvanceMs(8000);
        Assert.Equal("Spotify closed", r.Watch.View.Reason);
        Assert.Equal(new[] { "shown", "exited 20 1" }, r.Out);
        Assert.Equal(0, time.PendingTimers);
        return Task.CompletedTask;
    });
}
