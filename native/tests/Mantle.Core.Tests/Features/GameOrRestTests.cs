using System.Collections.Generic;
using Mantle.Core.Features;
using Mantle.Core.Features.GameMode;
using Xunit;

namespace Mantle.Core.Tests.Features;

public class GameOrRestTests
{
    static GameNow Game(string? front) => new(true, new[] { "Elden Ring" }, front, false, GameList.Builtin);

    [Fact]
    public void A_game_in_front_says_yes_and_one_that_is_only_open_says_no()
    {
        var games = new GameWatch();
        var said = new List<bool>();
        using var one = new GameOrRest(games, said.Add);
        games.Say(Game(null));
        Assert.Empty(said);
        games.Say(Game("Elden Ring"));
        games.Say(Game("Elden Ring") with { HoldPopups = true });   // nothing new for it
        Assert.Equal(new[] { true }, said);
        games.Say(Game(null));
        Assert.Equal(new[] { true, false }, said);
    }

    [Fact]
    public void A_game_already_in_front_counts_and_after_the_end_nothing_is_said()
    {
        var games = new GameWatch();
        games.Say(Game("Elden Ring"));
        var said = new List<bool>();
        var one = new GameOrRest(games, said.Add);
        Assert.Equal(new[] { true }, said);
        one.Dispose();
        games.Say(Game(null));
        Assert.Equal(new[] { true }, said);
    }

    [Fact]
    public void A_rest_counts_too_and_the_no_comes_when_both_are_over()
    {
        var games = new GameWatch();
        var said = new List<bool>();
        using var one = new GameOrRest(games, said.Add);
        one.Rest(true);
        games.Say(Game("Elden Ring"));
        one.Rest(false);
        Assert.Equal(new[] { true }, said);
        games.Say(Game(null));
        Assert.Equal(new[] { true, false }, said);

        using var alone = new GameOrRest(null, said.Add);           // no game mode in this host
        alone.Rest(true);
        Assert.Equal(new[] { true, false, true }, said);
    }
}
