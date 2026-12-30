using System;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Platform;

public class StackOrderTests
{
    [Fact]
    public void The_walk_that_finds_the_other_window_decides()
    {
        Assert.True(StackOrder.Above(() => true, () => throw new InvalidOperationException("asked for nothing")));
        Assert.False(StackOrder.Above(() => false, () => true));
    }

    [Fact]
    public void A_walk_cut_short_is_read_again_and_never_taken_for_covered()
    {
        int walks = 0;
        Assert.True(StackOrder.Above(() => ++walks == 2, () => false));
        Assert.Equal(2, walks);

        walks = 0;
        Assert.Null(StackOrder.Above(() => { walks++; return false; }, () => false));
        Assert.Equal(3, walks);
    }
}
