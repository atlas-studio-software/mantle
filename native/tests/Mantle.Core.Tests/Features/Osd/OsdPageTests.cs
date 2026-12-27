using System;
using System.Collections.Generic;
using System.Threading;
using Mantle.Core.Features;
using Mantle.Core.Features.Osd;
using Mantle.Core.Features.Toasts;
using Xunit;

namespace Mantle.Core.Tests.Features.Osd;

// A pop-up that cannot draw must not keep the volume keys (lib/features/osd.js pageBroke / answered / remake).
public class OsdPageTests
{
    static void T(Action<P> body) => HostLoop.Run((_, time) => { body(new P(time)); return System.Threading.Tasks.Task.CompletedTask; });

    sealed class P
    {
        public readonly ManualTime Time;
        public readonly OsdPage Page;
        public readonly List<int> Remade = new();
        public readonly List<string> Lines = new();
        public int Changed, Back;
        public P(ManualTime t)
        {
            Time = t;
            Page = new OsdPage(new HostToastClock(new HostClock(t, SynchronizationContext.Current)), () => Changed++, Remade.Add, () => Back++, Lines.Add);
        }
    }

    [Fact]
    public void Nothing_is_expected_of_a_surface_that_never_said_ready() => T(p =>
    {
        p.Page.Asked();
        p.Time.AdvanceMs(60000);
        Assert.Null(p.Page.Unhealthy);
        Assert.Null(p.Page.Refuse);
        Assert.Empty(p.Remade);
    });

    [Fact]
    public void A_show_drawn_in_time_changes_nothing() => T(p =>
    {
        p.Page.Ready();
        p.Page.Asked();
        p.Time.AdvanceMs(OsdPage.AnswerMs - 50);
        p.Page.Drawn();
        p.Time.AdvanceMs(60000);
        Assert.Equal((0, 0), (p.Changed, p.Back));
    });

    [Fact]
    public void A_silent_popup_gives_the_keys_back_at_2_s_is_made_again_at_10_s_and_an_answer_ends_it() => T(p =>
    {
        p.Page.Ready();
        p.Page.Asked();
        p.Page.Asked();                                   // a second press does not start the wait again
        p.Time.AdvanceMs(OsdPage.AnswerMs + 10);
        Assert.Contains("stopped responding, so the volume keys went back to Windows", p.Page.Unhealthy);
        Assert.Null(p.Page.Refuse);
        p.Page.Drawn();
        Assert.Null(p.Page.Unhealthy);
        Assert.Equal(1, p.Back);
        p.Page.Asked();
        p.Time.AdvanceMs(OsdPage.HangMs + 50);
        Assert.Contains("stopped responding for 10 s", p.Page.Unhealthy);
        Assert.Equal(new[] { 1 }, p.Remade);
        Assert.Equal("the pop-up is being made again", p.Page.Refuse);
        p.Page.Drawn();                                   // a last word of the old window
        Assert.NotNull(p.Page.Refuse);
        p.Page.Ready();
        Assert.Null(p.Page.Refuse);
        Assert.Equal(2, p.Back);
    });

    [Fact]
    public void Three_remakes_in_ten_minutes_then_it_stops_and_says_so() => T(p =>
    {
        for (int i = 1; i <= OsdPage.MaxRemakes; i++)
        {
            p.Page.Broke("could not be drawn");
            p.Time.AdvanceMs(5);
            Assert.Equal(i, p.Remade.Count);
            p.Page.Ready();
        }
        p.Page.Broke("could not be drawn");
        p.Time.AdvanceMs(5);
        Assert.Equal(3, p.Remade.Count);
        Assert.True(p.Page.GaveUp);
        Assert.Contains("failed 4 times in 10 minutes (last: it could not be drawn)", p.Page.Unhealthy);
        Assert.Contains("stay Windows’ until Mantle restarts", p.Page.Unhealthy);
        Assert.Equal("the pop-up failed too often and is not made again", p.Page.Refuse);
        p.Page.Ready();
        Assert.True(p.Page.GaveUp);
    });

    [Fact]
    public void Old_remakes_are_forgotten_after_ten_minutes() => T(p =>
    {
        for (int i = 0; i < 3; i++) { p.Page.Broke("failed"); p.Time.AdvanceMs(5); p.Page.Ready(); }
        p.Time.AdvanceMs(OsdPage.SpanMs);
        p.Page.Broke("failed");
        p.Time.AdvanceMs(5);
        Assert.False(p.Page.GaveUp);
        Assert.Equal(1, p.Page.Remakes);
    });

    [Fact]
    public void A_remade_popup_that_never_gets_ready_counts_as_the_next_failure() => T(p =>
    {
        p.Page.Broke("failed");
        p.Page.Broke("failed twice at once");             // the same failure saying it twice is one re-make
        p.Time.AdvanceMs(5);
        Assert.Single(p.Remade);
        p.Time.AdvanceMs(OsdPage.LoadMs + 10);
        Assert.Equal(2, p.Remade.Count);
        p.Page.Stop();
        p.Time.AdvanceMs(OsdPage.LoadMs * 5);
        Assert.Equal(2, p.Remade.Count);
    });
}
