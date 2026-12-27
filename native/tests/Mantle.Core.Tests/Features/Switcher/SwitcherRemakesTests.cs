using Mantle.Core.Features.Switcher;
using Xunit;

namespace Mantle.Core.Tests.Features.Switcher;

public class SwitcherRemakesTests
{
    const long Day = 86_400_000;

    [Fact]
    public void Three_windows_lost_in_a_row_are_the_last_tries()
    {
        var r = new SwitcherRemakes();
        for (int i = 1; i <= 3; i++) { Assert.True(r.Lost(i * 5000)); Assert.Equal(i, r.Tries); }
        Assert.False(r.Lost(20_000));
        Assert.False(r.Lost(20_000 + Day));       // time alone proves nothing: no window has drawn since
    }

    [Fact]
    public void Losses_days_apart_never_add_up()
    {
        var r = new SwitcherRemakes();
        for (int day = 0; day < 10; day++)
        {
            r.Drew(day * Day);
            Assert.True(r.Lost(day * Day + Day / 2), $"day {day}");
            Assert.Equal(1, r.Tries);
        }
    }

    [Fact]
    public void A_window_that_draws_and_dies_at_once_still_uses_up_the_tries()
    {
        var r = new SwitcherRemakes();
        long t = 0;
        for (int i = 0; i < 3; i++) { r.Drew(t); Assert.True(r.Lost(t + SwitcherRemakes.ProvedMs - 1)); t += 100_000; }
        r.Drew(t);
        Assert.False(r.Lost(t + SwitcherRemakes.ProvedMs - 1));
    }

    [Fact]
    public void The_minute_counts_from_the_first_drawing_and_belongs_to_that_window_only()
    {
        var r = new SwitcherRemakes();
        Assert.True(r.Lost(0));
        r.Drew(1000);
        r.Drew(1000 + SwitcherRemakes.ProvedMs - 5);
        Assert.True(r.Lost(1000 + SwitcherRemakes.ProvedMs));
        Assert.Equal(1, r.Tries);
        Assert.True(r.Lost(1000 + 5 * SwitcherRemakes.ProvedMs));      // this one never drew
        Assert.Equal(2, r.Tries);
    }
}
