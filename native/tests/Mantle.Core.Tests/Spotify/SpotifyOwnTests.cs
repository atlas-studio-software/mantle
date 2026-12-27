using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.GameMode;
using Mantle.Core.Features.Spotify;
using Mantle.Core.Tests.Features;
using Xunit;
using static Mantle.Core.Tests.Spotify.SpotifyRig;

namespace Mantle.Core.Tests.Spotify;

/// <summary>The Spotify that Mantle started: hiding it, taking it over, quitting, restarting and closing it for a game, to the word.</summary>
public class SpotifyOwnTests
{
    static JsonObject Fine() => new() { ["ok"] = true };
    static readonly double Then = new DateTimeOffset(2026, 5, 4, 12, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
    static string FileTime(double ms) => ((ulong)(ms + 11644473600000d) * 10000UL).ToString(System.Globalization.CultureInfo.InvariantCulture);
    static SpotifyProc Hidden(int pid, double? created = null) => new(pid, 1, Exe, $"\"{Exe}\" {string.Join(' ', SpotifyRules.Signature)}", created);
    static bool Logged(SpotifyRig rig, string part) => rig.Log.Any(l => l.Contains(part, StringComparison.Ordinal));

    // ---- the connection and a jump

    /// SPOT-020: Spotify's page reloaded. The closed connection is dropped and the next question opens a new one.
    [Fact]
    public void A_page_that_reloaded_is_connected_to_again_by_the_next_question() => SpotifyRig.Run(async rig =>
    {
        rig.NextUp.Add(Song('B'));
        Assert.True((await rig.App.Queue()).Is("ok"));
        rig.Wire.Sockets[0].Closed();
        Assert.True((await rig.Finish(rig.App.Queue())).Is("ok"));
        Assert.Equal(2, rig.Wire.Sockets.Count);
        Assert.Empty(rig.Proc.Did);
    });

    [Fact]
    public void Before_the_first_look_the_card_reads_checking() => SpotifyRig.Run(rig =>
    {
        Assert.Equal(("checking", "checking Spotify…"), (rig.App.View().S("state"), rig.App.View().S("reason")));
        Assert.Empty(rig.Wire.Sockets);
        return Task.CompletedTask;
    });

    [Fact]
    public void A_jump_that_landed_on_another_song_names_both() => SpotifyRig.Run(async rig =>
    {
        rig.Current = Song('A');
        rig.NextUp.AddRange(new[] { Song('B'), Song('C') });
        rig.On["skipTo"] = _ => { rig.Current = Song('B'); return Fine(); };
        var r = await rig.Finish(rig.App.Play(Track('C'), "id-C"));
        Assert.True(r.Is("ok"));
        Assert.False(r.Is("verified"));
        Assert.Equal("Spotify took the jump but is playing “Song B”, not “Song C”", r.S("reason"));

        rig.On["skipTo"] = _ => { rig.Current = null; return Fine(); };
        r = await rig.Finish(rig.App.Play(Track('C'), "id-C"));
        Assert.Equal("Spotify took the jump but did not say what is playing, not “Song C”", r.S("reason"));
        Assert.DoesNotContain(rig.Log, l => l.Contains("Song ", StringComparison.Ordinal));      // names stay out of the log
    });

    // ---- hiding

    [Fact]
    public void A_launched_Spotify_is_not_taken_while_another_start_runs() => SpotifyRig.Run(async rig =>
    {
        rig.On["probe"] = _ => null;
        var first = rig.App.Start();
        var r = await rig.App.Adopt(900, "the launcher");
        Assert.Equal(("starting", "Spotify is already being started"), (r.S("state"), r.S("reason")));
        Assert.Equal("Spotify is already being started", (await rig.App.Start()).S("reason"));
        Assert.Equal("Spotify is already being restarted", (await rig.App.Restart()).S("reason"));
        Assert.True(Logged(rig, "a Spotify started from the launcher was not hidden here: one is already being started"));
        await rig.Finish(first);
        Assert.Single(rig.Launches);
    });

    [Fact]
    public void A_window_that_came_back_during_the_start_is_hidden_twice_and_the_log_says_so() => SpotifyRig.Run(async rig =>
    {
        var n = 0;
        rig.On["window"] = _ => { rig.Proc.Showing = ++n == 1; return Fine(); };
        await rig.Started();
        Assert.Equal(2, rig.Count("window"));
        Assert.True(Logged(rig, SpotifyRules.HowAsked + " (second try: it came back once)"));
        Assert.Equal("Spotify itself, when Mantle asked", rig.Window.S("how"));
    });

    [Fact]
    public void A_Spotify_that_cannot_hide_its_window_is_not_asked_again() => SpotifyRig.Run(async rig =>
    {
        rig.On["window"] = _ => Refuse("nowindowapi");
        var r = await rig.Finish(rig.App.Start());
        Assert.False(r.Is("hidden") || r.Is("hiding"));
        Assert.Equal("failed", rig.WindowState);
        Assert.Equal("Could not hide Spotify’s window: This version of Spotify can’t hide its window from Mantle", rig.Window.S("reason"));
        rig.Time.AdvanceMs(600_000);
        Assert.Equal(1, rig.Count("window"));
        Assert.Equal("connected", rig.App.State);
        Assert.DoesNotContain(rig.Proc.Did, d => !d.StartsWith("launch ", StringComparison.Ordinal));
    });

    [Fact]
    public void The_hiding_waits_for_a_quit_and_ends_with_the_Spotify_it_was_for() => SpotifyRig.Run(async rig =>
    {
        rig.On["window"] = _ => null;                                         // too slow every time
        await rig.Finish(rig.App.Start());
        Assert.Equal("hiding", rig.WindowState);
        var asked = rig.Count("window");
        rig.Proc.Pids.Clear();
        rig.Time.AdvanceMs(2_500);
        await Task.Yield();
        Assert.Null(rig.Window);
        Assert.Equal(asked, rig.Count("window"));
        Assert.True(Logged(rig, "stopped hiding Spotify’s window: the Spotify Mantle started (pid 500) is not running any more"));
        rig.Time.AdvanceMs(600_000);
        Assert.Equal(asked, rig.Count("window"));
        Assert.Single(rig.Launches);
    });

    // ---- the card's Open and Hide

    [Fact]
    public void A_hide_from_the_card_that_did_not_work_says_so_and_is_tried_on() => SpotifyRig.Run(async rig =>
    {
        await rig.Started();
        rig.Proc.Showing = true;
        Assert.True((await rig.Finish(rig.App.OpenWindow())).Is("verified"));
        Assert.Equal("Spotify itself, from the card", rig.Window.S("how"));

        rig.On["window"] = _ => Fine();
        var r = await rig.Finish(rig.App.HideWindow());
        Assert.False(r.Is("verified"));
        Assert.True(r.Is("hiding"));
        Assert.Equal("Spotify took it, but its window is still showing. Its window is not hidden yet (its window is still showing); Mantle keeps trying", r.S("reason"));
        rig.On["window"] = _ => { rig.Proc.Showing = false; return Fine(); };
        rig.Time.AdvanceMs(3_000);
        await Task.Yield();
        rig.Time.AdvanceMs(2_000);
        Assert.Equal("hidden", rig.WindowState);

        rig.Proc.VisibleFails = "no answer";
        r = await rig.Finish(rig.App.OpenWindow());
        Assert.Equal("Spotify took it, but Mantle couldn’t check its window", r.S("reason"));
    });

    [Fact]
    public void A_Spotify_too_slow_to_hide_from_the_card_is_tried_again_only_when_it_is_Mantles() => SpotifyRig.Run(async rig =>
    {
        rig.On["window"] = _ => null;
        var r = await rig.Finish(rig.App.HideWindow());                       // one the user started
        Assert.False(r.Is("ok"));
        Assert.Null(rig.Window);
        rig.On.Remove("window");
        await rig.Started();
        rig.Proc.Showing = true;
        await rig.Finish(rig.App.OpenWindow());
        rig.On["window"] = _ => null;
        r = await rig.Finish(rig.App.HideWindow());
        Assert.False(r.Is("ok"));
        Assert.True(r.Is("hiding"));
        Assert.Equal("Its window is not hidden yet (Spotify is slow to answer); Mantle keeps trying", r.S("reason"));
    });

    // ---- taking over

    [Fact]
    public void A_process_with_another_start_time_is_not_the_same_Spotify() => SpotifyRig.Run(async rig =>
    {
        rig.Proc.Pids.Add(700);
        rig.Proc.Rows.Add(Hidden(700, Then));
        rig.Proc.Created = FileTime(Then + 2_500);
        var r = await rig.App.TakeOver("Mantle started");
        Assert.False(r.Is("adopted"));
        Assert.True(rig.Window.Is("takeOverFailed"));
        Assert.True(Logged(rig, "pid 700 is not the same process it was a moment ago (its start time changed)"));
        rig.Proc.Created = FileTime(Then + 1_500);                            // two clocks, one start
        Assert.True((await rig.App.TakeOver("again")).Is("adopted"));
        Assert.Equal("adopted after a Mantle restart", rig.Window.S("how"));
        Assert.Empty(rig.Proc.Did);
    });

    [Fact]
    public void A_test_run_takes_no_Spotify_over_and_says_which_it_would() => SpotifyRig.Run(async rig =>
    {
        rig.Proc.Pids.Add(700);
        rig.Proc.Rows.Add(Hidden(700));
        var r = await rig.App.TakeOver("Mantle started");
        Assert.True(r.Is("dryRun"));
        Assert.False(r.Is("adopted"));
        Assert.Equal("dry run: would take over the Spotify an earlier Mantle started hidden (pid 700, window hidden); not taken over in a test run", r.S("reason"));
        Assert.Null(rig.Window);
        rig.Time.AdvanceMs(60_000);
        Assert.Empty(rig.Proc.Did);
        Assert.Empty(rig.Wire.Ops);
    }, dryRun: true);

    // ---- quit and restart

    [Fact]
    public void One_quit_at_a_time_and_no_restart_in_the_middle_of_it() => SpotifyRig.Run(async rig =>
    {
        await rig.Started();
        rig.On["quit"] = _ => Fine();                                         // took it, and is slow to go
        var first = rig.App.Quit();
        var second = await rig.App.Quit();
        Assert.Equal(("busy", "Spotify is already being quit"), (second.S("state"), second.S("reason")));
        Assert.Equal("Spotify is being quit right now, so it was not restarted", (await rig.App.Restart()).S("reason"));
        rig.Proc.Pids.Clear();
        Assert.True((await rig.Finish(first)).Is("ok"));
        Assert.Single(rig.Launches);
        Assert.Equal("notrunning", rig.App.State);
    });

    [Fact]
    public void A_restart_says_it_closes_first_and_that_it_had_to_force_it() => SpotifyRig.Run(async rig =>
    {
        await rig.Started();
        rig.On["quit"] = _ => Fine();
        rig.Proc.OnKill = _ => rig.Proc.Pids.Clear();
        var r = await rig.Finish(rig.App.Restart());
        Assert.Contains(rig.Pushed, p => p.S("reason") == "Closing Spotify…");
        Assert.True(r.Is("ok") && r.Is("forced"));
        Assert.Matches("^Spotify didn’t close on its own within [0-9.]+ s, so Mantle closed it before starting it again$", r.S("note")!);
        Assert.Equal(new[] { "close 500", "kill 500" }, rig.Proc.Did.Where(d => !d.StartsWith("launch ", StringComparison.Ordinal)));
        Assert.Equal(2, rig.Launches.Count);

        rig.Quits();
        rig.Proc.LaunchFails = "no";
        r = await rig.Finish(rig.App.Restart());
        Assert.Equal("Windows couldn’t start Spotify. Try again; if it keeps happening, reinstall Spotify from spotify.com", r.S("reason"));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Quit_and_restart_from_the_card_end_the_plan_to_bring_it_back(bool restart) => SpotifyRig.Run(async rig =>
    {
        await rig.Started();
        rig.Quits();
        rig.Plays("Game.exe");
        Assert.Equal("closed", (await rig.Finish(rig.App.GameRest(true))).S("action"));
        Assert.True(rig.App.RevivePending);
        await rig.Finish(restart ? rig.App.Restart() : rig.App.Quit());
        Assert.False(rig.App.RevivePending);
        var starts = rig.Launches.Count;
        rig.Proc.Playing.Clear();
        await rig.App.GameRest(false);
        rig.Time.AdvanceMs(120_000);
        Assert.Equal(starts, rig.Launches.Count);
    });

    // ---- a game

    [Fact]
    public void Two_games_at_once_are_one_question() => SpotifyRig.Run(async rig =>
    {
        await rig.Started();
        rig.Plays("Game.exe");
        rig.On["state"] = _ => null;                                          // Spotify thinks about it
        var first = rig.App.GameRest(true);
        Assert.Equal("busy", (await rig.App.GameRest(true)).S("action"));
        Assert.Equal("kept", (await rig.Finish(first)).S("action"));
        Assert.Single(rig.Proc.Did);
    });

    [Fact]
    public void Turned_off_while_it_closes_for_a_game_Spotify_is_not_closed_after_all() => SpotifyRig.Run(async rig =>
    {
        await rig.Started();
        rig.Plays("Game.exe");
        rig.On["quit"] = _ => null;                                           // no answer yet, and the switch goes off
        var closing = rig.App.GameRest(true);
        await Task.Yield();
        rig.App.Stop("turned off");
        var r = await rig.Finish(closing);
        Assert.Equal("failed", r.S("action"));
        Assert.DoesNotContain(rig.Proc.Did, d => d.StartsWith("close ", StringComparison.Ordinal) || d.StartsWith("kill ", StringComparison.Ordinal));
        Assert.Equal(new[] { FakeSpotify.NewPid }, rig.Proc.Pids);
    });

    /// SPOT-102: a Spotify that was uninstalled during the game is not started, and the card says why.
    [Fact]
    public void A_Spotify_that_is_gone_after_the_game_is_not_started_and_the_card_says_why() => SpotifyRig.Run(async rig =>
    {
        await rig.Started();
        rig.Quits();
        rig.Plays("Game.exe");
        await rig.Finish(rig.App.GameRest(true));
        var starts = rig.Launches.Count;
        rig.Proc.Installed = false;
        rig.Proc.Playing.Clear();
        await rig.App.GameRest(false);
        for (var i = 0; i < 60; i++) { rig.Time.AdvanceMs(1000); await Task.Yield(); }
        Assert.Equal(starts, rig.Launches.Count);
        Assert.Contains("Spotify isn’t installed where Mantle starts it from", rig.App.View()["revive"]!.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), StringComparison.Ordinal);
    });

    /// SPOT-104: the card's words about a closed or skipped Spotify go when it is seen running; "started again" stays.
    [Fact]
    public void A_Spotify_seen_running_clears_the_words_about_the_closed_one_only() => HostLoop.Run(async (_, time) =>
    {
        IReadOnlyList<GameProc> games = Array.Empty<GameProc>();
        var r = new SpotifyRevive(new SpotifyReviveIo
        {
            Games = () => Task.FromResult(games), Running = () => Task.FromResult<IReadOnlyList<int>>(Array.Empty<int>()),
            Relaunch = _ => Task.FromResult<(bool, string?, bool)>((true, null, false)), Enabled = () => true, Log = _ => { },
        }, new HostClock(time));
        await r.Died(10, null);
        Assert.Equal("closed", r.View.State);
        r.Seen();
        Assert.Equal("idle", r.View.State);

        games = new[] { new GameProc(70, "Game.exe") };
        await r.Died(11, null);
        r.Seen();
        Assert.Equal("waiting", r.View.State);                                // the plan is not dropped by a look
        games = Array.Empty<GameProc>();
        time.AdvanceMs(15_000);
        time.AdvanceMs(8_000);
        Assert.Equal("done", r.View.State);
        r.Seen();
        Assert.Equal("done", r.View.State);
    });
}
