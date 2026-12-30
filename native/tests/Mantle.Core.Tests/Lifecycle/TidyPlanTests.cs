using Mantle.Core.Lifecycle;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

public class TidyPlanTests
{
    [Fact]
    public void It_waits_until_the_windows_have_settled_and_then_tidies_once()
    {
        var p = new TidyPlan();
        Assert.Equal(TidyPlan.SettleMs, p.Moved(1000));
        Assert.Null(p.Moved(6000));         // one wait is set already
        Assert.Equal(5000, p.Due(11000));   // a window moved 5 s ago
        Assert.Equal(0, p.Due(16000));
        Assert.False(p.Owed);               // nothing is owed after it, so no wait runs at rest
    }

    [Fact]
    public void It_does_not_tidy_twice_in_a_minute()
    {
        var p = new TidyPlan();
        p.Moved(0);
        Assert.Equal(0, p.Due(10_000));
        Assert.Equal(TidyPlan.GapMs - 1000, p.Moved(11_000));
        Assert.Equal(0, p.Due(70_000));
    }

    [Fact]
    public void It_never_tidies_while_a_listed_game_is_in_front()
    {
        var p = new TidyPlan();
        Assert.Equal(TidyPlan.SettleMs, p.Moved(0));
        Assert.Null(p.Game(true, 5000));
        Assert.Null(p.Due(10_000));                                  // due, but not now, and no wait runs meanwhile
        Assert.True(p.Owed);
        Assert.Null(p.Moved(20_000));
        Assert.Equal(TidyPlan.SettleMs, p.Game(false, 500_000));     // the game is left: a moment later, not at once
        Assert.Null(p.Game(true, 505_000));                          // back in it
        Assert.Null(p.Due(510_000));
        Assert.Equal(TidyPlan.SettleMs, p.Game(false, 600_000));
        Assert.Equal(0, p.Due(610_000));
        Assert.False(p.Owed);
    }

    [Fact]
    public void A_window_that_goes_during_the_game_is_tidied_up_after_it()
    {
        var p = new TidyPlan();
        Assert.Null(p.Game(true, 0));
        Assert.Null(p.Moved(1000));                                  // no wait is set in the game
        Assert.True(p.Owed);
        Assert.Equal(TidyPlan.SettleMs, p.Game(false, 50_000));
        Assert.Equal(0, p.Due(60_000));
    }

    [Fact]
    public void A_game_that_came_and_went_inside_a_wait_leaves_that_wait_as_it_was()
    {
        var p = new TidyPlan();
        p.Moved(0);
        Assert.Null(p.Game(true, 2000));
        Assert.Null(p.Game(false, 4000));                            // the wait of the window is still running
        Assert.Equal(0, p.Due(10_000));
        Assert.Null(p.Game(true, 20_000));
        Assert.Null(p.Game(false, 30_000));                          // nothing is owed, so nothing is planned
        Assert.False(p.Owed);
    }
}
