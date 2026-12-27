using System;
using Mantle.Core.Features.Spotify;
using Xunit;

namespace Mantle.Core.Tests.Spotify;

/// <summary>The sentences the card shows, word for word as Electron's Mantle says them.</summary>
public class SpotifyWordsTests
{
    [Fact]
    public void Why_Spotify_cannot_be_reached_is_said_as_in_Electron()
    {
        Assert.Equal("Spotify is not running", SpotifyRules.NotRunning);
        Assert.Equal("Spotify is running, but it was not started by Mantle, so Up next cannot reach it", SpotifyRules.NoPort);
        Assert.Equal("Spotify isn’t installed where Mantle starts it from (Spotify.exe in your AppData folder). Mantle needs the Spotify from spotify.com: "
            + "the Microsoft Store Spotify can’t be started by Mantle", SpotifyRules.NoInstall);
        Assert.Equal("Mantle couldn’t check whether Spotify is running. Try again in a moment", SpotifyRules.Unsure);
        Assert.Equal("Another program is using the connection Mantle uses for Spotify, so Up next can’t reach it. Close that program, then restart Spotify from here", SpotifyRules.Busy);
        Assert.Equal("Mantle couldn’t connect to Spotify. Try again, or restart Spotify from here", SpotifyRules.Connect);
        Assert.Equal("Spotify closed the connection. Try again in a moment", SpotifyRules.ClosedWords);
        Assert.Equal("Spotify is still loading. Up next works once it has loaded", SpotifyRules.Loading);
        Assert.Equal("Spotify didn’t answer within 6 s. Try again; if it keeps happening, restart Spotify from here", SpotifyRules.Slow(6));
        Assert.Equal("This version of Spotify (1.2.3) works differently from what Mantle knows, so Up next can’t reach it. A Spotify update probably changed it", SpotifyRules.Internals("1.2.3"));
        Assert.Equal("Something went wrong inside Mantle, so that didn’t happen. Try again", SpotifyFeature.Broke);
    }

    [Theory]
    [InlineData("spotify:track:x", "a song")]
    [InlineData("spotify:episode:x", "an episode")]
    [InlineData("spotify:local:x", "a local file")]
    [InlineData("spotify:album:x", "an album")]
    [InlineData("spotify:playlist:x", "a playlist")]
    [InlineData("spotify:collection:tracks", "Liked Songs")]
    [InlineData("anything else", "an item")]
    public void The_log_names_the_kind_only(string uri, string words) => Assert.Equal(words, SpotifyRules.KindWords(uri));

    static readonly SpotifyExit Fine = new(0, null), Crash = new(0xC0000005, null), Ended = new(1, null), Odd = new(7, null);

    [Fact]
    public void A_Spotify_that_closed_is_told_with_the_cause_and_the_plan()
    {
        var v = new SpotifyReviveView { State = "waiting", Game = "Game", Exit = Crash };
        Assert.Equal(("Spotify closed while Game was running: it crashed.", "Mantle starts it again, hidden, when Game exits. Press play then."), SpotifyRevive.Words(v));
        Assert.Equal("“Restart Spotify after games” is off, so it stays closed.", SpotifyRevive.Words(v with { On = false }).Plan);
        Assert.Equal("Game exited: starting Spotify again, hidden…", SpotifyRevive.Words(v with { State = "starting" }).Plan);
        Assert.Equal("Mantle started it again, hidden, after Game exited. Press play to carry on.", SpotifyRevive.Words(v with { State = "done" }).Plan);
        Assert.Equal("Not started again: why.", SpotifyRevive.Words(v with { State = "skipped", Why = "why" }).Plan);
        Assert.Equal("Mantle could not start it again: why.", SpotifyRevive.Words(v with { State = "failed", Why = "why" }).Plan);

        v = new SpotifyReviveView { State = "closed", Exit = Ended };
        Assert.Equal(("Spotify closed without being asked: something outside Spotify ended it, and no game was running.",
            "Mantle only starts it again on its own after a game. Start it from here."), SpotifyRevive.Words(v));
        Assert.Equal("Spotify closed without being asked: it closed normally. Mantle couldn’t tell whether a game was running.", SpotifyRevive.Words(v with { Exit = Fine, ScanError = "x" }).Head);
        Assert.Equal("Spotify closed without being asked: it closed with an error, and no game was running.", SpotifyRevive.Words(v with { Exit = Odd }).Head);
    }

    [Fact]
    public void A_Spotify_closed_for_a_game_is_told_from_start_to_end()
    {
        var v = new SpotifyReviveView { State = "closing", Game = "Game", Mine = true };
        Assert.Equal("Closing Spotify for Game to save memory…", SpotifyRevive.Words(v).Head);
        Assert.Equal(("Closed for Game to save memory; it comes back when the game exits.", "It comes back hidden and not playing: press play then."), SpotifyRevive.Words(v with { State = "waiting" }));
        Assert.Equal("Closed for Game to save memory; it comes back when the game exits (dry run: nothing was closed).", SpotifyRevive.Words(v with { State = "waiting", DryRun = true }).Head);
        Assert.Equal(("Mantle could not close Spotify for Game: it ignored its own quit and a close request.", "It stays open."),
            SpotifyRevive.Words(v with { State = "closefailed", Why = "it ignored its own quit and a close request" }));
        Assert.Equal("Kept open: music was playing when Game started.", SpotifyRevive.Words(v with { State = "kept", Why = "music was playing when Game started" }).Head);
    }
}
