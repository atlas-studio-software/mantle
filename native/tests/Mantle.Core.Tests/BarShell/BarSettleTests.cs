using System.Collections.Generic;
using Mantle.Core.Features;
using Mantle.Core.Features.BarShell;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.BarShell;

/// <summary>The bar's three placements after a live start, on made-up time.</summary>
public sealed class BarSettleTests
{
    readonly ManualTime _time = new();
    readonly List<string> _placed = new();
    bool _ended;
    BarSettle Make() => new(HostClock.Inline(_time), _placed.Add, () => _ended);

    [Fact]
    public void After_a_live_start_the_bar_is_placed_at_300_ms_1500_ms_and_6_s_and_never_again_BAR_151_CORE_017()
    {
        Make().Start();
        _time.AdvanceMs(299);
        Assert.Empty(_placed);
        _time.AdvanceMs(1);
        Assert.Equal(new[] { "300 ms after start" }, _placed);
        _time.AdvanceMs(1199);
        Assert.Single(_placed);
        _time.AdvanceMs(1);
        Assert.Equal(2, _placed.Count);
        _time.AdvanceMs(4499);
        Assert.Equal(2, _placed.Count);
        _time.AdvanceMs(1);
        Assert.Equal(new[] { "300 ms after start", "1.5 s after start", "6 s after start" }, _placed);
        _time.AdvanceMs(600_000);
        Assert.Equal(3, _placed.Count);
        Assert.Equal(0, _time.PendingTimers);
    }

    [Fact]
    public void A_new_start_begins_the_three_again_and_the_old_ones_are_dropped()
    {
        var s = Make();
        s.Start();
        _time.AdvanceMs(1000);      // one done, two waiting
        s.Start();
        Assert.Equal(3, _time.PendingTimers);
        _placed.Clear();
        _time.AdvanceMs(299);       // the old 1.5 s is not due any more, nor is anything else yet
        Assert.Empty(_placed);
        _time.AdvanceMs(10_000);
        Assert.Equal(new[] { "300 ms after start", "1.5 s after start", "6 s after start" }, _placed);
    }

    [Fact]
    public void An_end_stops_them_and_so_does_Windows_being_put_back_between_two()
    {
        var s = Make();
        s.Start();
        s.Stop();
        Assert.Equal(0, _time.PendingTimers);
        _time.AdvanceMs(10_000);
        Assert.Empty(_placed);

        s.Start();
        _time.AdvanceMs(300);
        _ended = true;
        _time.AdvanceMs(1200);      // the next one sees the end: it moves nothing and drops the last
        Assert.Single(_placed);
        Assert.Equal(0, _time.PendingTimers);

        s.Start();                  // a start while ending arms nothing
        Assert.Equal(0, _time.PendingTimers);
    }
}
