using System;
using System.Collections.Generic;
using Mantle.Core.Features.BarShell;
using Xunit;

namespace Mantle.Core.Tests.BarShell;

public class TopLadderTests
{
    static readonly FrontWindow App = new(7, "editor.exe", "Notes - Editor");
    static readonly Func<FrontWindow> NotRead = () => throw new InvalidOperationException("the window in front was read for nothing");

    /// A window that becomes always on top at `gives`; None = never.
    static (TopStep Got, string Asked) Climb(TopStep gives, bool quiet, Func<FrontWindow> front, bool already = false)
    {
        bool top = already;
        var asked = new List<TopStep>();
        var got = TopLadder.Climb(() => top, s => { asked.Add(s); top |= s == gives; }, quiet, front);
        return (got, string.Join(" ", asked));
    }

    [Fact]
    public void A_window_that_is_on_top_gets_the_plain_call_and_nothing_else() =>
        Assert.Equal((TopStep.Had, "Plain"), Climb(TopStep.None, false, NotRead, already: true));

    [Theory]
    [InlineData(TopStep.Plain, "Plain")]
    [InlineData(TopStep.Behind, "Plain Behind")]
    public void The_first_two_ways_never_ask_what_is_in_front(TopStep gives, string asked)
    {
        Assert.Equal((gives, asked), Climb(gives, false, NotRead));
        Assert.Equal((gives, asked), Climb(gives, true, NotRead));
    }

    [Theory]
    [InlineData(TopStep.Attached, "Plain Behind Attached")]
    [InlineData(TopStep.Input, "Plain Behind Attached Input")]
    [InlineData(TopStep.None, "Plain Behind Attached Input")]
    public void With_an_app_or_the_desktop_in_front_it_goes_on_until_one_way_works(TopStep gives, string asked)
    {
        Assert.Equal((gives, asked), Climb(gives, false, () => App));
        Assert.Equal((gives, asked), Climb(gives, false, () => FrontWindow.None));
        Assert.Equal((gives, asked), Climb(gives, false, () => new FrontWindow(7, "MantleNative.exe", Self: true)));
    }

    [Fact]
    public void Over_a_game_anything_full_screen_or_a_window_it_cannot_read_it_stops_after_the_first_two()
    {
        foreach (var front in new[] { App with { Fullscreen = true }, new FrontWindow(7, "valorant-win64-shipping.exe", "VALORANT"), new FrontWindow(0, Error: "no answer") })
            Assert.Equal((TopStep.None, "Plain Behind"), Climb(TopStep.Attached, false, () => front));
    }

    [Fact]
    public void A_quiet_run_stops_after_the_first_two_too() =>
        Assert.Equal((TopStep.None, "Plain Behind"), Climb(TopStep.Attached, true, NotRead));
}
