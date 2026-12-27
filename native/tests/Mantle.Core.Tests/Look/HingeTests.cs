using Mantle.Core.Look;
using Xunit;

namespace Mantle.Core.Tests.Look;

/// UNF-100..104: the numbers of ui/shared/unfold-live.js (size 'pop') and who may answer when movements overlap.
public class HingeTests
{
    [Fact]
    public void The_numbers_are_Electrons_pop()
    {
        Assert.Equal(340, Hinge.PopMs);
        Assert.Equal(0.85, Hinge.Land);
        Assert.Equal(0.875, Hinge.GoneFrom);
        Assert.Equal(120, Hinge.ReducedMs);
        Assert.Equal(490, Hinge.AnswerMs);
        Assert.Equal((.4, 0, .1, 1), (Hinge.In.X1, Hinge.In.Y1, Hinge.In.X2, Hinge.In.Y2));
        Assert.Equal((.9, 0, .6, 1), (Hinge.Out.X1, Hinge.Out.Y1, Hinge.Out.X2, Hinge.Out.Y2));
        Assert.Equal(320, Hinge.Shut(640, 0));
        Assert.Equal(350, Hinge.Shut(640, 30));                             // the shadow past the edge goes too
    }

    [Fact]
    public void A_close_answers_once_whether_the_frame_or_the_timer_comes_first()
    {
        var t = new HingeTurn();
        long shut = t.Start(closing: true);
        Assert.True(t.Closing);
        Assert.True(t.Finish(shut));
        Assert.False(t.Closing);
        Assert.False(t.Finish(shut));
    }

    [Fact]
    public void An_open_during_a_close_wins_and_the_old_close_never_answers()
    {
        var t = new HingeTurn();
        long shut = t.Start(closing: true);
        long open = t.Start(closing: false);
        Assert.False(t.Closing);
        Assert.False(t.Finish(shut));
        Assert.True(t.Finish(open));
        long again = t.Start(closing: true);
        t.Cancel();                                                         // hidden at once (a theme change, a game)
        Assert.False(t.Closing);
        Assert.False(t.Finish(again));
    }
}
