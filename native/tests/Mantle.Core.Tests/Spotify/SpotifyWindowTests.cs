using System;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Spotify;
using Xunit;

namespace Mantle.Core.Tests.Spotify;

using static SpotifyRig;   // inside: Mantle.Core.Tests.Run is a namespace and would win over the rig's Run

/// <summary>Starting Spotify hidden, keeping it hidden, taking it over, quitting it, and closing it for a game.</summary>
public class SpotifyWindowTests
{
    static readonly string Hidden = "launch " + SpotifyRules.Flag + " " + string.Join(' ', SpotifyRules.HiddenArgs);
    static SpotifyProc Old(int pid, int parent = 1) => new(pid, parent, Exe, $"\"{Exe}\" {string.Join(' ', SpotifyRules.Signature)}", null);
    static JsonObject Fine() => new() { ["ok"] = true };

    // ---- start
    [Fact]
    public void Starts_Spotify_hidden_and_connects() => Run(async rig =>
    {
        var r = await rig.Started();
        Assert.True(r.Is("ok"));
        Assert.True(r.Is("hidden"));
        Assert.Equal(SpotifyRules.HowAsked, r.S("how"));
        Assert.Equal(new[] { Hidden }, rig.Proc.Did);
        Assert.Equal("connected", rig.App.State);
        Assert.Equal(1, rig.Count("window"));
        Assert.Contains(rig.Pushed, x => x.S("state") == "starting" && x.S("reason") == "Starting Spotify hidden…");
    });

    [Fact]
    public void Will_not_start_a_second_Spotify() => Run(async rig =>
    {
        var one = rig.App.Start();
        Assert.Equal("starting", (await rig.App.Start()).S("state"));
        Assert.Equal("starting", (await rig.App.Queue()).S("state"));
        await rig.Finish(one);
        var r = await rig.App.Start();
        Assert.Equal("noport", r.S("state"));
        Assert.Equal("Spotify is already running: use Restart instead (a second start only wakes the running one)", r.S("reason"));
        rig.Proc.Installed = false;
        rig.Wire.Fault = "refused";
        Assert.Equal(SpotifyRules.NoInstall, (await rig.App.Start()).S("reason"));
        Assert.Single(rig.Launches);
    });

    [Fact]
    public void Says_why_a_start_failed() => Run(async rig =>
    {
        rig.Wire.Fault = "refused";
        rig.Proc.LaunchFails = "ENOENT";
        var r = await rig.Finish(rig.App.Start());
        Assert.False(r.Is("ok"));
        Assert.Equal("Windows couldn’t start Spotify. Try again; if it keeps happening, reinstall Spotify from spotify.com", r.S("reason"));
        Assert.StartsWith(r.S("reason")!, rig.App.View().S("reason"), StringComparison.Ordinal);

        rig.Proc.LaunchFails = null;                                         // it starts, and its port never opens
        r = await rig.Finish(rig.App.Start());
        Assert.StartsWith("Spotify started, but Mantle couldn’t connect to it within 30 s. Try Restart Spotify; if it keeps happening, this version of Spotify may not allow it", r.S("reason")!, StringComparison.Ordinal);
        Assert.Equal("noport", rig.App.State);
    });

    [Fact]
    public void A_Spotify_that_still_loads_is_hidden_once_it_has() => Run(async rig =>
    {
        var loading = true;
        rig.On["probe"] = _ => loading ? new JsonObject { ["ok"] = false, ["code"] = "internals", ["loading"] = true, ["reason"] = "not yet" } : Fine();
        var r = await rig.Finish(rig.App.Start());
        Assert.True(r.Is("loading"));
        Assert.Equal("Spotify is still loading. Mantle hides it and connects once it has loaded", r.S("note"));
        Assert.Equal("loading", rig.App.State);
        Assert.Equal(0, rig.Count("window"));
        loading = false;
        rig.Time.AdvanceMs(10_000);
        Assert.Equal("connected", rig.App.State);
        Assert.Equal("hidden", rig.WindowState);
    });

    [Fact]
    public void Turned_off_while_Spotify_starts_nothing_more_happens() => Run(async rig =>
    {
        var start = rig.App.Start();
        rig.Time.AdvanceMs(100);
        rig.App.Stop();
        var r = await rig.Finish(start);
        Assert.Equal("off", r.S("state"));
        Assert.Equal("The Spotify queue was turned off while Spotify started", r.S("reason"));
        Assert.Equal(0, rig.Count("window"));
        Assert.Null(rig.Window);
    });

    // ---- keeping it hidden
    [Fact]
    public void A_hide_that_lands_late_is_noticed() => Run(async rig =>
    {
        rig.On["window"] = _ => null;                                        // too slow to answer
        rig.Proc.Showing = true;
        var r = await rig.Finish(rig.App.Start());
        Assert.True(r.Is("ok"));
        Assert.False(r.Is("hidden"));
        Assert.True(r.Is("hiding"));
        Assert.Equal("Its window is not hidden yet (Spotify is slow to answer); Mantle keeps trying", r.S("reason"));
        Assert.Equal("hiding", rig.WindowState);
        rig.Proc.Showing = false;
        rig.Time.AdvanceMs(2_500);
        Assert.Equal("hidden", rig.WindowState);
        Assert.Equal(SpotifyRules.HowLate, rig.Window.S("how"));
        Assert.Equal(1, rig.Count("window"));
    });

    [Fact]
    public void A_slow_hide_is_tried_again() => Run(async rig =>
    {
        rig.On["window"] = _ => null;
        rig.Proc.Showing = true;
        await rig.Finish(rig.App.Start());
        rig.On["window"] = _ => { rig.Proc.Showing = false; return Fine(); };
        rig.Time.AdvanceMs(10_000);
        Assert.Equal("hidden", rig.WindowState);
        Assert.Equal(SpotifyRules.HowAsked, rig.Window.S("how"));
    });

    [Fact]
    public void Hiding_is_given_up_after_thirteen_tries_and_says_so() => Run(async rig =>
    {
        rig.On["window"] = _ => null;
        rig.Proc.Showing = true;
        await rig.Finish(rig.App.Start());
        rig.Time.AdvanceMs(1_500_000);
        Assert.Equal("failed", rig.WindowState);
        Assert.True(rig.Window.Is("gaveUp"));
        Assert.StartsWith("Could not hide Spotify’s window: Spotify was too slow to answer. Mantle tried 13 times over ", rig.Window.S("reason")!, StringComparison.Ordinal);
        Assert.Equal(13, rig.Count("window"));
        rig.Time.AdvanceMs(600_000);
        Assert.Equal(13, rig.Count("window"));                               // and nothing goes on afterwards
    });

    [Fact]
    public void A_window_that_comes_back_after_a_start_is_hidden_once_more_and_then_left_to_the_user() => Run(async rig =>
    {
        rig.On["window"] = _ => { rig.Proc.Showing = false; return Fine(); };
        await rig.Started();
        rig.Proc.Showing = true;
        rig.Time.AdvanceMs(12_000);
        Assert.Equal("hidden", rig.WindowState);
        Assert.Equal(2, rig.Count("window"));
        rig.Proc.Showing = true;
        rig.Time.AdvanceMs(60_000);
        Assert.Equal("shown", rig.WindowState);
        Assert.Equal("opened outside the card", rig.Window.S("how"));
        Assert.Equal(2, rig.Count("window"));
        Assert.True(rig.Proc.Showing);
    });

    [Fact]
    public void Opening_Spotify_from_a_pin_stops_the_hiding() => Run(async rig =>
    {
        rig.On["window"] = _ => null;
        rig.Proc.Showing = true;
        await rig.Finish(rig.App.Start());
        rig.App.Opening("a pin");
        Assert.Equal("shown", rig.WindowState);
        Assert.Equal("brought forward from a pin", rig.Window.S("how"));
        rig.Time.AdvanceMs(120_000);
        Assert.Equal(1, rig.Count("window"));
    });

    [Fact]
    public void A_start_that_only_woke_a_running_Spotify_leaves_its_window_alone() => Run(async rig =>
    {
        rig.Proc.OnLaunch = () => { rig.Proc.Pids.Clear(); rig.Proc.Pids.Add(900); };
        var r = await rig.Finish(rig.App.Start());
        Assert.False(r.Is("hidden"));
        Assert.Equal("failed", rig.WindowState);
        Assert.True(rig.Window.Is("handover"));
        Assert.Contains(rig.Log, l => l.Contains("Spotify’s window was left alone: the start handed over to a Spotify that was already running", StringComparison.Ordinal));
        Assert.Equal(0, rig.Count("window"));
    });

    [Fact]
    public void A_Spotify_started_from_a_pin_is_hidden_the_same_way() => Run(async rig =>
    {
        rig.Proc.Pids.Add(FakeSpotify.NewPid);
        var r = await rig.Finish(rig.App.Adopt(FakeSpotify.NewPid, "a pin"));
        Assert.True(r.Is("hidden"));
        Assert.Equal("a pin", rig.Window.S("source"));
        Assert.Empty(rig.Launches);
    });

    [Fact]
    public void Opens_and_hides_the_window_from_the_card_and_checks_it() => Run(async rig =>
    {
        rig.On["window"] = a => { rig.Proc.Showing = a.S("to") == "show"; return Fine(); };
        await rig.Started();
        Assert.True((await rig.Finish(rig.App.OpenWindow())).Is("verified"));
        Assert.Equal("shown", rig.WindowState);
        Assert.True((await rig.Finish(rig.App.HideWindow())).Is("verified"));
        Assert.Equal("hidden", rig.WindowState);
        rig.On["window"] = _ => Fine();
        var r = await rig.Finish(rig.App.OpenWindow());
        Assert.True(r.Is("ok"));
        Assert.False(r.Is("verified"));
        Assert.Equal("Spotify took it, but its window is not showing", r.S("reason"));
    });

    // ---- the hidden Spotify of an earlier Mantle
    [Fact]
    public void Takes_over_the_hidden_Spotify_an_earlier_Mantle_started() => Run(async rig =>
    {
        rig.Proc.Pids.Add(700);
        rig.Proc.Rows.Add(Old(700));
        await rig.App.Status();                                              // connecting is enough
        Assert.Equal("hidden", rig.WindowState);
        Assert.True(rig.Window.Is("adopted"));
        Assert.Equal(SpotifyRules.Adopted, rig.Window.S("how"));
        Assert.Empty(rig.Proc.Did);
        Assert.Equal(0, rig.Count("window"));
    });

    [Fact]
    public void Never_takes_over_a_Spotify_the_user_started() => Run(async rig =>
    {
        rig.Proc.Pids.Add(700);
        rig.Proc.Rows.Add(new SpotifyProc(700, 1, Exe, $"\"{Exe}\"", null));
        var r = await rig.App.TakeOver("Mantle started");
        Assert.False(r.Is("adopted"));
        Assert.EndsWith("It is left alone", r.S("reason")!, StringComparison.Ordinal);
        Assert.Null(rig.Window);
    });

    [Fact]
    public void Says_so_when_it_cannot_tell_which_Spotify_is_its_own() => Run(async rig =>
    {
        rig.Proc.Pids.Add(700);
        rig.Proc.Rows.Add(Old(700));
        rig.Proc.Rows.Add(Old(800, 2));
        var r = await rig.App.TakeOver("Mantle started");
        Assert.False(r.Is("ok"));
        Assert.True(rig.Window.Is("takeOverFailed"));
        Assert.StartsWith("Mantle couldn’t take over the hidden Spotify it started before it restarted", r.S("reason")!, StringComparison.Ordinal);
        rig.Proc.Rows.RemoveAt(1);
        Assert.True((await rig.App.TakeOver("again")).Is("adopted"));
    });

    // ---- quit and restart
    [Fact]
    public void Quits_Spotify_its_own_way_first() => Run(async rig =>
    {
        await rig.Started();
        rig.Quits();
        var r = await rig.Finish(rig.App.Quit());
        Assert.True(r.Is("ok"));
        Assert.False(r.Is("forced"));
        Assert.Null(r.S("note"));
        Assert.Equal("notrunning", rig.App.State);
        Assert.Null(rig.Window);
        Assert.Single(rig.Proc.Did);
    });

    [Fact]
    public void Asks_Windows_to_close_only_that_Spotify_then_forces_only_that_one() => Run(async rig =>
    {
        await rig.Started();
        rig.Proc.OnClose = _ => rig.Proc.Pids.Clear();
        var r = await rig.Finish(rig.App.Quit());
        Assert.True(r.Is("ok"));
        Assert.False(r.Is("forced"));
        Assert.Equal(new[] { Hidden, "close 500" }, rig.Proc.Did);

        rig.Proc.Did.Clear();
        await rig.Started();
        rig.Proc.OnClose = _ => { };
        rig.Proc.OnKill = _ => rig.Proc.Pids.Clear();
        r = await rig.Finish(rig.App.Quit());
        Assert.True(r.Is("forced"));
        Assert.StartsWith("Spotify didn’t quit on its own within ", r.S("note")!, StringComparison.Ordinal);
        Assert.Equal(new[] { Hidden, "close 500", "kill 500" }, rig.Proc.Did);
    });

    [Fact]
    public void Closes_nothing_when_it_cannot_tell_which_program_to_close() => Run(async rig =>
    {
        rig.Proc.Pids.Add(900);
        rig.Proc.ListFails = "access denied";
        var r = await rig.Finish(rig.App.Quit());
        Assert.False(r.Is("ok"));
        Assert.Equal("Spotify didn’t quit, and Mantle couldn’t tell which program to close. Quit it from its own window", r.S("reason"));
        Assert.Empty(rig.Proc.Did);
    });

    [Fact]
    public void A_Spotify_that_will_not_close_is_said_and_not_started_again() => Run(async rig =>
    {
        rig.Proc.Pids.Add(700);
        rig.Proc.Rows.Add(new SpotifyProc(700, 1, Exe, $"\"{Exe}\"", null));
        var r = await rig.Finish(rig.App.Restart());
        Assert.False(r.Is("ok"));
        Assert.True(r.Is("forced"));
        Assert.Equal("Spotify is still running even after Mantle forced it to close. Try again, or end it in Task Manager", r.S("reason"));
        Assert.Equal(new[] { "close 700", "kill 700" }, rig.Proc.Did);
    });

    [Fact]
    public void Restart_brings_Spotify_back_the_way_its_window_was() => Run(async rig =>
    {
        rig.Proc.Pids.Add(700);
        rig.Proc.Rows.Add(new SpotifyProc(700, 1, Exe, $"\"{Exe}\"", null));
        rig.Proc.Showing = true;
        rig.Quits();
        Assert.True((await rig.Finish(rig.App.Restart())).Is("ok"));
        rig.Proc.Showing = false;
        Assert.True((await rig.Finish(rig.App.Restart())).Is("ok"));
        Assert.Equal(new[] { "launch " + SpotifyRules.Flag, "launch " + SpotifyRules.Flag + " --minimized" }, rig.Launches);
        Assert.Equal(0, rig.Count("window"));
    });

    // ---- games
    [Fact]
    public void Closes_its_own_silent_Spotify_for_a_game_and_brings_it_back_hidden() => Run(async rig =>
    {
        await rig.Started();
        rig.Quits();
        rig.Plays("Game.exe");
        var r = await rig.Finish(rig.App.GameRest(true));
        Assert.Equal("closed", r.S("action"));
        Assert.Contains($"Mantle closed it for {r.S("game")} to save memory", rig.App.View().S("reason")!, StringComparison.Ordinal);
        Assert.True(rig.App.RevivePending);
        rig.Time.AdvanceMs(120_000);
        Assert.Single(rig.Launches);                                         // the game still runs
        rig.Proc.Playing.Clear();
        rig.Time.AdvanceMs(120_000);
        Assert.Equal(new[] { Hidden, Hidden }, rig.Proc.Did);
        Assert.Equal("hidden", rig.WindowState);
        Assert.Equal(0, rig.Count("playctx"));
    });

    [Fact]
    public void Keeps_Spotify_open_for_a_game_while_music_plays_or_may_play() => Run(async rig =>
    {
        await rig.Started();
        rig.Plays("Game.exe");
        rig.Media = true;
        var r = await rig.Finish(rig.App.GameRest(true));
        Assert.Equal("kept", r.S("action"));
        Assert.Equal($"music was playing when {r.S("game")} started", r.S("reason"));
        Assert.Equal("same", (await rig.Finish(rig.App.GameRest(true))).S("action"));      // once per game
        Assert.Single(rig.Proc.Did);
    });

    [Fact]
    public void Keeps_Spotify_open_when_nobody_can_say_whether_music_plays() => Run(async rig =>
    {
        await rig.Started();
        rig.Plays("Game.exe");
        rig.On["state"] = _ => Refuse("threw");
        var r = await rig.Finish(rig.App.GameRest(true));
        Assert.Equal("kept", r.S("action"));
        Assert.Equal($"Mantle couldn’t tell whether music was playing when {r.S("game")} started", r.S("reason"));
    });

    [Fact]
    public void Leaves_the_users_own_Spotify_alone_for_a_game() => Run(async rig =>
    {
        Assert.Equal("nogame", (await rig.App.GameRest(true)).S("action"));
        rig.Proc.Pids.Add(700);
        rig.Plays("Game.exe");
        var r = await rig.App.GameRest(true);
        Assert.Equal("kept", r.S("action"));
        Assert.StartsWith("this Spotify was not started by Mantle", r.S("reason")!, StringComparison.Ordinal);
        rig.CloseOn = false;
        Assert.Equal("off", (await rig.App.GameRest(true)).S("action"));
        Assert.Empty(rig.Proc.Did);
    });

    [Fact]
    public void Never_forces_Spotify_closed_for_a_game() => Run(async rig =>
    {
        await rig.Started();
        rig.Plays("Game.exe");
        var r = await rig.Finish(rig.App.GameRest(true));
        Assert.Equal("failed", r.S("action"));
        Assert.Equal(new[] { Hidden, "close 500" }, rig.Proc.Did);
        Assert.Contains(rig.Log, x => x.Contains("could NOT be closed", StringComparison.Ordinal));
    });

    [Fact]
    public void A_hidden_Spotify_that_closed_by_itself_comes_back_only_after_a_game() => Run(async rig =>
    {
        await rig.Started();
        rig.Plays("Game.exe");
        rig.Proc.Pids.Clear();
        rig.Time.AdvanceMs(60_000);
        Assert.Equal("notrunning", rig.App.State);
        Assert.Single(rig.Launches);
        rig.Proc.Playing.Clear();
        rig.Time.AdvanceMs(120_000);
        Assert.Equal(2, rig.Launches.Count);
        Assert.Equal("hidden", rig.WindowState);

        rig.Proc.Pids.Clear();                                               // this time no game runs: it stays closed
        rig.Time.AdvanceMs(300_000);
        Assert.Equal("notrunning", rig.App.State);
        Assert.Equal(2, rig.Launches.Count);
    });

    [Fact]
    public void A_test_run_only_says_what_it_would_do() => Run(async rig =>
    {
        foreach (var act in new Func<Task<JsonObject>>[] { rig.App.Start, rig.App.Quit, rig.App.Restart, rig.App.OpenWindow, rig.App.HideWindow, () => rig.App.Like(true, Track('A')) })
        {
            var r = await act();
            Assert.True(r.Is("dryRun"));
            Assert.StartsWith("dry run: ", r.S("reason")!, StringComparison.Ordinal);
        }
        Assert.Empty(rig.Proc.Did);
        Assert.Empty(rig.Wire.Ops);
    }, dryRun: true);
}
