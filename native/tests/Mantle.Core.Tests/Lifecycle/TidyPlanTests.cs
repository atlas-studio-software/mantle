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
}
