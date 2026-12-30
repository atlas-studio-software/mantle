using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Platform;

public class FirstShowTests
{
    [Theory]
    [InlineData(FrontKind.Never)]
    [InlineData(FrontKind.WhenAsked)]
    public void What_nobody_opened_to_type_in_never_comes_to_the_front_by_being_shown(FrontKind kind)
    {
        var w = new FirstShow(kind);
        Assert.Equal(ShowRoad.FirstInactive, w.Show());
        Assert.Equal(ShowRoad.AgainInactive, w.Show());
        Assert.Equal(ShowRoad.AgainInactive, w.Show());
    }

    [Fact]
    public void A_window_opened_to_type_in_comes_to_the_front_with_its_first_show_only()
    {
        var w = new FirstShow(FrontKind.AtShow);
        Assert.Equal(ShowRoad.FirstActive, w.Show());
        Assert.Equal(ShowRoad.AgainInactive, w.Show());
    }
}
