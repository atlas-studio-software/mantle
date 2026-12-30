using Mantle.Core.Look;
using Xunit;

namespace Mantle.Core.Tests.Look;

/// UNF-100
public class FoldShadeTests
{
    [Fact]
    public void The_shade_starts_at_nothing_and_darkens_all_the_way_to_the_free_edge()
    {
        var s = FoldShade.Stops;
        Assert.Equal((0d, 0d), s[0]);                          // a shade at the hinge draws a line there
        Assert.Equal((1d, .60), s[^1]);
        for (int i = 1; i < s.Count; i++)
            Assert.True(s[i].At > s[i - 1].At && s[i].Black > s[i - 1].Black, $"stop {i} does not rise");
    }

    [Fact]
    public void The_shade_has_Electrons_nine_steps()
    {
        (double, double)[] css = [(0, 0), (.07, .08), (.20, .12), (.34, .15), (.48, .18), (.62, .20), (.76, .32), (.89, .57), (1, .60)];
        Assert.Equal(css, FoldShade.Stops);
    }
}
