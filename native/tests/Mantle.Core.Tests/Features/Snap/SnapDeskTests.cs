using System;
using Mantle.Core.Features.Snap;
using Xunit;

namespace Mantle.Core.Tests.Features.Snap;

// lane n-snap: where the snap panel goes on displays of different scales (snap.js: screen.screenToDipRect, getDisplayMatching).
public class SnapDeskTests
{
    static readonly SnapDisplay Left = new(SnapBox.Xywh(-1920, 0, 1920, 1080), SnapBox.Xywh(-1920, 0, 1920, 1040), 1);
    static readonly SnapDisplay Main = new(SnapBox.Xywh(0, 0, 2560, 1440), SnapBox.Xywh(0, 50, 2560, 1390), 1.25);
    static readonly SnapDesk Desk = new(new[] { Left, Main });

    [Fact]
    public void A_box_goes_to_dips_and_back_on_its_own_display()
    {
        Assert.Equal(SnapBox.Xywh(800, 80, 800, 400), Desk.ToDip(SnapBox.Xywh(1000, 100, 1000, 500)));
        Assert.Equal(SnapBox.Xywh(1000, 100, 1000, 500), Desk.ToPixels(SnapBox.Xywh(800, 80, 800, 400)));
        Assert.Equal(SnapBox.Xywh(-1000, 100, 500, 500), Desk.ToDip(SnapBox.Xywh(-1000, 100, 500, 500)));
        Assert.Equal(1.25, Desk.ScaleOf(SnapBox.Xywh(800, 80, 800, 400)));
        Assert.Equal(1, Desk.ScaleOf(SnapBox.Xywh(-1000, 100, 500, 500)));
    }

    [Fact]
    public void The_work_area_is_the_one_of_the_display_the_box_is_on()
    {
        Assert.Equal(SnapBox.Xywh(0, 40, 2048, 1112), Desk.WorkOf(SnapBox.Xywh(800, 80, 800, 400)));
        Assert.Equal(SnapBox.Xywh(-1920, 0, 1920, 1040), Desk.WorkOf(SnapBox.Xywh(-1000, 100, 500, 500)));
        Assert.Equal(SnapBox.Xywh(-1920, 0, 1920, 1040), Desk.WorkOf(SnapBox.Xywh(-5000, 100, 100, 100)));   // off every display: the nearest
    }

    [Fact]
    public void With_no_display_at_all_a_box_stays_as_it_is()
    {
        var none = new SnapDesk(Array.Empty<SnapDisplay>());
        Assert.Equal(SnapBox.Xywh(1, 2, 3, 4), none.ToDip(SnapBox.Xywh(1, 2, 3, 4)));
        Assert.Null(none.WorkOf(SnapBox.Xywh(1, 2, 3, 4)));
    }
}
