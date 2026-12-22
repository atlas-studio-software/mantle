using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.GameMode;
using Mantle.Core.Features.Spotify;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.Spotify;

/// <summary>Spotify around a game: a death is brought back once, a close by Mantle always, and every refusal has words.</summary>
public class SpotifyReviveTests
{
    sealed class Rig
    {
        public readonly List<string> Log = new(), Starts = new();
        public IReadOnlyList<GameProc> Games = new[] { new GameProc(70, "Game-Win64-Shipping.exe") };
        public Exception? GamesFail;
        public IReadOnlyList<int> Running = Array.Empty<int>();
        public (bool, string?, bool) Answer = (true, null, false);
        public bool On = true;
        public readonly SpotifyRevive Revive;

        public Rig(ManualTime time) => Revive = new SpotifyRevive(new SpotifyReviveIo
        {
            Games = () => GamesFail != null ? Task.FromException<IReadOnlyList<GameProc>>(GamesFail) : Task.FromResult(Games),
            Running = () => Task.FromResult(Running),
            Relaunch = why => { Starts.Add(why); return Task.FromResult(Answer); },
            Enabled = () => On,
            Log = Log.Add,
        }, new HostClock(time));

        public void NoGame() => Games = Array.Empty<GameProc>();
    }

    [Theory]
    [InlineData(0, "it closed normally")]
    [InlineData(1, "something outside Spotify ended it")]
    [InlineData(0xC0000005, "it crashed")]
    [InlineData(-1073741819, "it crashed")]
    [InlineData(7, "it closed with an error")]
    public void An_exit_code_has_plain_words(long code, string words) =>
        Assert.Equal(words, SpotifyRevive.ExitPlain(new SpotifyExit(code, null)));

    [Fact]
    public void The_log_keeps_the_code_and_an_unknown_exit_says_nothing()
    {
        Assert.Equal("it crashed (exit code 0xC0000005)", SpotifyRevive.ExitWords(new SpotifyExit(0xC0000005, null)));
        Assert.Equal("", SpotifyRevive.ExitWords(null));
        Assert.Equal("", SpotifyRevive.ExitPlain(new SpotifyExit(null, null)));
    }

    [Fact]
    public void A_death_during_a_game_is_brought_back_once_after_it() => HostLoop.Run(async (_, time) =>
    {
        var r = new Rig(time);
        var v = await r.Revive.Died(10, new SpotifyExit(0xC0000005, null));
        Assert.Equal("Spotify closed while Game was running: it crashed.", v.Text);
        Assert.Equal("Mantle starts it again, hidden, when Game exits. Press play then.", v.Plan);
        time.AdvanceMs(15_000);
        Assert.Empty(r.Starts);
        r.NoGame();
        time.AdvanceMs(15_000);
        Assert.Empty(r.Starts);          // it settles for 8 s first
        time.AdvanceMs(8_000);
        Assert.Equal(new[] { "after Game exited" }, r.Starts);
        Assert.Equal("done", r.Revive.View.State);
        Assert.Equal(0, time.PendingTimers);

        // The same game session again: not a second time.
        r.Games = new[] { new GameProc(70, "Game-Win64-Shipping.exe") };
        await r.Revive.Died(11, null);
        r.NoGame();
        time.AdvanceMs(23_000);
        Assert.Single(r.Starts);
        Assert.Equal("Not started again: it was already started again once for this Game session.", r.Revive.View.Plan);
    });

    [Fact]
    public void A_death_without_a_game_is_only_said() => HostLoop.Run(async (_, time) =>
    {
        var r = new Rig(time);
        r.NoGame();
        var v = await r.Revive.Died(10, null);
        Assert.Equal("Spotify closed without being asked, and no game was running.", v.Text);
        Assert.Equal("Mantle only starts it again on its own after a game. Start it from here.", v.Plan);
        r.GamesFail = new InvalidOperationException("no list");
        v = await r.Revive.Died(10, new SpotifyExit(0, null));
        Assert.Equal("Spotify closed without being asked: it closed normally. Mantle couldn’t tell whether a game was running.", v.Text);
        Assert.Equal(0, time.PendingTimers);
        r.Revive.Seen();
        Assert.Equal("idle", r.Revive.View.State);
    });

    [Fact]
    public void The_toggle_off_keeps_a_death_closed_but_not_Mantles_own_close() => HostLoop.Run(async (_, time) =>
    {
        var r = new Rig(time) { On = false };
        var v = await r.Revive.Died(10, null);
        Assert.Equal("“Restart Spotify after games” is off, so it stays closed.", v.Plan);
        r.NoGame();
        time.AdvanceMs(23_000);
        Assert.Empty(r.Starts);
        Assert.Equal("skipped", r.Revive.View.State);

        r.Revive.Closed(10, "Game", "71");
        Assert.Equal("Closed for Game to save memory; it comes back when the game exits.", r.Revive.View.Text);
        r.Revive.GameOver();             // game mode woke Mantle: asked now, not in 15 s
        time.AdvanceMs(1);
        time.AdvanceMs(8_000);
        Assert.Single(r.Starts);
        Assert.Equal("Mantle closed Spotify for Game to save memory.", r.Revive.View.Text);
    });

    [Fact]
    public void A_running_Spotify_a_failed_start_and_a_cancel_each_end_it() => HostLoop.Run(async (_, time) =>
    {
        var r = new Rig(time) { Running = new[] { 5 } };
        await r.Revive.Died(10, null);
        r.NoGame();
        time.AdvanceMs(23_000);
        Assert.Equal("Not started again: Spotify is already running.", r.Revive.View.Plan);

        r.Running = Array.Empty<int>();
        r.Answer = (false, "Spotify isn’t installed", false);
        r.Games = new[] { new GameProc(72, "Game.exe") };
        await r.Revive.Died(10, null);
        r.NoGame();
        time.AdvanceMs(23_000);
        Assert.Equal("Mantle could not start it again: Spotify isn’t installed.", r.Revive.View.Plan);

        r.Games = new[] { new GameProc(73, "Game.exe") };
        await r.Revive.Died(10, null);
        r.Revive.Cancel("Spotify was started from the card");
        Assert.Equal("idle", r.Revive.View.State);
        Assert.Equal(0, time.PendingTimers);
    });

    [Fact]
    public void A_second_game_joins_the_session_and_a_kept_open_goes_when_the_game_does() => HostLoop.Run((_, time) =>
    {
        var r = new Rig(time);
        Assert.True(r.Revive.Session(new[] { new GameProc(1, "One.exe") }).First);
        var s = r.Revive.Session(new[] { new GameProc(2, "Two.exe"), new GameProc(1, "One.exe") });
        Assert.False(s.First);
        Assert.Equal("1,2", s.Key);
        Assert.False(r.Revive.Session(new[] { new GameProc(2, "Two.exe") }).First);
        Assert.True(r.Revive.Session(new[] { new GameProc(3, "One.exe") }).First);

        r.Revive.Kept("One", "music is playing");
        Assert.Equal("Kept open: music is playing.", r.Revive.View.Text);
        r.Revive.GameOver();
        Assert.Equal("idle", r.Revive.View.State);
        return Task.CompletedTask;
    });
}
