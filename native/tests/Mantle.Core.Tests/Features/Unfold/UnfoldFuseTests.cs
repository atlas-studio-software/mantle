using System.Collections.Generic;
using Mantle.Core.Features.Unfold;
using Xunit;

namespace Mantle.Core.Tests.Features.Unfold;

// The fuse alone: no feature, no host thread, no sidecar.
public class UnfoldFuseTests
{
    readonly ManualTime _time = new();
    readonly FakeWindows _w = new();
    readonly List<string> _said = new();
    bool? _locked = true;
    long? _since = 1_000_000;

    UnfoldFuse Lit(bool show = true)
    {
        if (show) _ = _w.ShowAsync();
        return new UnfoldFuse(_time, _w, () => _locked, () => _since, _said.Add);
    }

    [Fact]
    public void A_window_past_its_time_is_taken_away_and_said_once()
    {
        Lit().By(500);
        _time.AdvanceMs(499);
        Assert.True(_w.Up);
        _time.AdvanceMs(1);
        Assert.False(_w.Up);
        Assert.Equal(new[] { "its time was up" }, _said);
        _time.AdvanceMs(10_000);
        Assert.Equal(1, _w.Vanishes);
    }

    [Fact]
    public void A_hidden_window_is_left_alone()
    {
        Lit(show: false).By(500);
        _time.AdvanceMs(10_000);
        Assert.Equal((0, 0), (_w.Vanishes, _said.Count));
    }

    [Fact]
    public void A_new_step_gives_new_time()
    {
        var f = Lit();
        f.By(500);
        _time.AdvanceMs(400);
        f.By(500);
        _time.AdvanceMs(499);
        Assert.True(_w.Up);
        _time.AdvanceMs(1);
        Assert.False(_w.Up);
    }

    [Fact]
    public void A_window_that_comes_back_is_taken_away_again_until_it_stays_away()
    {
        Lit().By(500);
        _w.Stubborn = 3;
        _time.AdvanceMs(500);
        Assert.True(_w.Up);
        _time.AdvanceMs(60_000);
        Assert.False(_w.Up);
        Assert.Equal(4, _w.Vanishes);
        Assert.Single(_said);
    }

    [Fact]
    public void Black_stays_while_locked_however_much_is_typed()
    {
        _since = 10;
        Lit().WhileDark();
        _time.AdvanceMs(3_600_000);
        Assert.True(_w.Up);
    }

    [Fact]
    public void Black_with_nobody_there_stays_and_two_looks_with_input_end_it()
    {
        _locked = false;
        Lit().WhileDark();
        _time.AdvanceMs(60_000);
        Assert.True(_w.Up);
        _since = 10;
        _time.AdvanceMs(2000);
        Assert.True(_w.Up);
        _time.AdvanceMs(2000);
        Assert.False(_w.Up);
        Assert.Equal(new[] { "the unlock was missed" }, _said);
    }

    [Fact]
    public void When_Windows_says_nothing_at_all_the_black_still_ends()
    {
        _locked = null; _since = null;
        Lit().WhileDark();
        _time.AdvanceMs(4000);
        Assert.False(_w.Up);
    }
}
