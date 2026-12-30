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

    [Fact]
    public void When_the_plain_call_works_nobody_reads_what_is_in_front()
    {
        Assert.Equal((TopStep.Plain, "Plain"), Climb(TopStep.Plain, false, NotRead));
        Assert.Equal((TopStep.Plain, "Plain"), Climb(TopStep.Plain, true, NotRead));
    }

    [Theory]
    [InlineData(TopStep.Attached)]
    [InlineData(TopStep.None)]
    public void With_an_app_the_desktop_or_Mantle_in_front_the_second_way_is_tried_once(TopStep gives)
    {
        foreach (var front in new[] { App, FrontWindow.None, new FrontWindow(7, "MantleNative.exe", Self: true) })
            Assert.Equal((gives, "Plain Attached"), Climb(gives, false, () => front));
    }

    [Fact]
    public void Over_a_game_anything_full_screen_or_a_window_it_cannot_read_only_the_plain_call_is_made()
    {
        foreach (var front in new[] { App with { Fullscreen = true }, new FrontWindow(7, "valorant-win64-shipping.exe", "VALORANT"), new FrontWindow(0, Error: "no answer") })
            Assert.Equal((TopStep.None, "Plain"), Climb(TopStep.Attached, false, () => front));
    }

    [Fact]
    public void A_quiet_run_makes_only_the_plain_call_too() =>
        Assert.Equal((TopStep.None, "Plain"), Climb(TopStep.Attached, true, NotRead));
}
