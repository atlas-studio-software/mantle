using Mantle.Core.Features.Snap;
using Xunit;

namespace Mantle.Core.Tests.Features.Snap;

public class SnapSpotTests
{
    static SnapDisplay D(int x, int y, int w, int h, double s = 1) => new(SnapBox.Xywh(x, y, w, h), SnapBox.Xywh(x, y, w, h - 40), s);

    [Fact]
    public void The_window_is_the_panel_plus_room_for_its_shadow_at_the_displays_own_scale()
    {
        var desk = new SnapDesk(new[] { D(0, 0, 1920, 1080), D(1920, 0, 2560, 1440, 1.25) });
        var spot = SnapSpot.For(desk, SnapBox.Xywh(1920 + 100, 200, 400, 268), SnapSpot.Margin)!;
        Assert.Equal(1.25, spot.Scale);
        Assert.Equal((100.0 + 16, 200.0 + 16, 368.0, 236.0), (spot.X, spot.Y, spot.W, spot.H));
        Assert.Equal((2048.0, 1152.0), (spot.MonW, spot.MonH));
        Assert.Equal(new SnapBox(1920 + 125 - 35, 250 - SnapFaces.JsRound(12.5), 1920 + 125 + 500 + 35, 250 + 335 + 90), spot.Window);
        // the panel's corner in the window lands where Core put the panel
        Assert.Equal(1920 + (int)(116 * 1.25), spot.Window.Left + (int)(spot.Side * 1.25));
    }

    [Fact]
    public void A_waiting_window_is_on_no_display_and_nearest_to_its_own()
    {
        var left = D(0, 0, 1920, 1080);
        var right = D(1920, 0, 2560, 1440, 1.5);
        var desk = new SnapDesk(new[] { left, right });
        Assert.Equal((-550, 390), desk.Park(left, 500, 300));
        Assert.Equal((1920 + 2560 + 50, 570), desk.Park(right, 500, 300));   // beside it on the left is the other display
        var tall = new SnapDesk(new[] { left, D(-1920, 0, 1920, 1080), D(1920, 0, 1920, 1080) });
        Assert.Equal((710, -350), tall.Park(left, 500, 300));
    }

    [Fact]
    public void Shut_in_on_every_side_it_waits_past_the_corner_of_them_all()
    {
        var mid = D(0, 0, 1000, 1000);
        var desk = new SnapDesk(new[] { mid, D(-1000, 0, 1000, 1000), D(1000, 0, 1000, 1000), D(0, -1000, 1000, 1000), D(0, 1000, 1000, 1000) });
        Assert.Equal((-1550, -1350), desk.Park(mid, 500, 300));
    }

    [Fact]
    public void With_no_display_there_is_no_place() => Assert.Null(SnapSpot.For(new SnapDesk(System.Array.Empty<SnapDisplay>()), SnapBox.Xywh(0, 0, 400, 268), 16));
}
