using System;
using System.Collections.Generic;
using Mantle.Core.Features.Screenshot;
using Xunit;

namespace Mantle.Core.Tests.Features.Screenshot;

public class RegionTests
{
    static readonly PxRect Mon = new(0, 0, 1920, 1080), Left = new(-1920, 0, 1920, 1080);
    static readonly ViewSize At125 = new(1536, 864);

    [Fact]
    public void AnyDragDirection_GivesTheSameRect()
    {
        var want = new ViewRect(10, 20, 30, 40);
        Assert.Equal(want, RegionGeometry.Norm(new(10, 20), new(40, 60)));
        Assert.Equal(want, RegionGeometry.Norm(new(40, 60), new(10, 20)));
        Assert.Equal(want, RegionGeometry.Norm(new(40, 20), new(10, 60)));
        Assert.Null(RegionGeometry.Intersect(new(0, 0, 10, 10), new(10, 0, 5, 5)));
    }

    [Theory]
    [InlineData(1.0)] [InlineData(1.25)] [InlineData(1.5)] [InlineData(2.0)]
    public void AtEveryScale_TheHoleIsWhatIsPicked_InsideTheMonitor(double scale)
    {
        var view = new ViewSize(1920 / scale, 1080 / scale);
        var s = new RegionSelector(Mon, view);
        s.Press(new(33.3, 41.7)); s.Move(new(200.1, 300.9));
        var drawn = s.View;
        var got = s.Release(new(200.1, 300.9))!;
        Assert.Equal(drawn.Selection, got.Rect);
        Assert.Equal(RegionGeometry.ToPhysical(RegionGeometry.Norm(new(33.3, 41.7), new(200.1, 300.9)), Mon, view), got.Rect);
        var hole = drawn.Hole!.Value;
        Assert.InRange(Math.Abs(hole.X - 33.3) * scale, 0, 0.5001);
        Assert.InRange(Math.Abs(hole.X + hole.W - 200.1) * scale, 0, 0.5001);
    }

    [Fact]
    public void ADragPastTheEdge_IsClampedToTheMonitor_AndNegativeOriginsCommitNegative()
    {
        var s = new RegionSelector(Left, At125);
        s.Press(new(1500, 800));
        Assert.Equal(new PxRect(-1920 + 1875, 1000, 45, 80), s.Release(new(1700, 990))!.Rect);
        var full = new RegionSelector(Left, At125, mode: PickMode.Monitor);
        full.Press(new(5, 5));
        var r = full.Release(new(5, 5))!;
        Assert.Equal((Left, "monitor", "pointer"), (r.Rect, r.Kind, r.Via));
    }

    [Fact]
    public void AClickWithoutADrag_PicksNothing_AndTheNextDragStillPicks()
    {
        var s = new RegionSelector(Mon, new(1920, 1080));
        s.Press(new(10, 10));
        Assert.Null(s.Release(new(11, 11)));
        Assert.False(s.Done); Assert.False(s.Selecting);
        s.Press(new(10, 10));
        Assert.Equal(new PxRect(10, 10, 2, 2), s.Release(new(12, 12))!.Rect);
        Assert.True(s.Done);
        s.Press(new(0, 0));
        Assert.Null(s.Release(new(50, 50)));             // once per capture
    }

    static readonly List<PickWindow> Wins = new() { new(1, "window", new(100, 100, 200, 200)), new(2, "window", new(50, 50, 900, 900)), new(3, "desktop", new(-1920, 0, 3840, 1080)) };

    [Fact]
    public void WindowMode_TopmostUnderThePointer_RightAndBottomEdgesExclusive_TheDesktopIsTheMonitor()
    {
        Assert.Equal(1, RegionGeometry.WindowAt(Wins, 299, 299, Mon).Hwnd);
        Assert.Equal(2, RegionGeometry.WindowAt(Wins, 300, 299, Mon).Hwnd);
        Assert.Equal((3L, "desktop", Mon), (RegionGeometry.WindowAt(Wins, 5, 5, Mon).Hwnd, RegionGeometry.WindowAt(Wins, 5, 5, Mon).Kind, RegionGeometry.WindowAt(Wins, 5, 5, Mon).Rect));
        Assert.Equal("desktop", RegionGeometry.WindowAt(null, 5, 5, Mon).Kind);
        var s = new RegionSelector(Mon, new(1920, 1080), Wins, PickMode.Window, (150, 150));
        Assert.Equal(new PxRect(100, 100, 200, 200), s.View.Selection);     // right before the first move
        Assert.True(s.View.Inset); Assert.Null(s.View.Crosshair);
        s.Press(new(150, 150));
        Assert.False(s.View.Selecting);
        Assert.Equal(("window", 1L), (s.Release(new(150, 150)) is { } r ? (r.Kind, r.Hwnd) : default));
    }

    [Fact]
    public void APressThatStartedOnTheBar_PicksNothing() =>
        Assert.Null(new RegionSelector(Mon, new(1920, 1080), mode: PickMode.Monitor).Release(new(500, 500)));

    [Fact]
    public void Keyboard_EnterAnchors_ArrowsStretch_EnterPicks()
    {
        var s = new RegionSelector(Mon, At125, cursor: (125, 125));
        Assert.Null(s.Confirm());
        for (int i = 0; i < 25; i++) s.Nudge(1, 0, true);
        for (int i = 0; i < 12; i++) s.Nudge(0, 1, true);
        Assert.True(s.View.Selecting);
        var r = s.Confirm()!;
        Assert.Equal((new PxRect(125, 125, 313, 150), "keyboard"), (r.Rect, r.Via));   // 250 x 120 DIP; edges are rounded
    }

    [Fact]
    public void Crosshair_StartsAtTheCentre_StaysOnThePage_AndThePointerTakesItBack()
    {
        var s = new RegionSelector(Left, new(1920, 1080), cursor: (5, 5));            // the pointer is on another monitor
        Assert.Null(s.View.Crosshair);
        s.Nudge(1, 0, false);
        Assert.Equal(new ViewPoint(961, 540), s.View.Crosshair);
        for (int i = 0; i < 200; i++) s.Nudge(-1, -1, true);
        Assert.Equal(new ViewPoint(0, 0), s.View.Crosshair);
        s.Move(new(7, 8));
        Assert.False(s.ByKeys);
        Assert.Equal(new ViewPoint(7, 8), s.View.Crosshair);
    }

    [Fact]
    public void RightClick_DuringADragDropsIt_WithoutOneItCancels()
    {
        var s = new RegionSelector(Mon, new(1920, 1080));
        s.Press(new(10, 10)); s.Move(new(100, 100));
        Assert.True(s.RightPress());
        Assert.Null(s.Release(new(100, 100)));
        Assert.NotNull(s.View.Crosshair);
        Assert.False(s.RightPress());
    }

    [Fact]
    public void AModeChange_DropsTheDrag()
    {
        var s = new RegionSelector(Mon, new(1920, 1080));
        s.Press(new(10, 10)); s.Move(new(100, 100));
        s.SetMode(PickMode.Window);
        Assert.False(s.Selecting);
        Assert.Null(s.Release(new(100, 100)));
    }

    [Fact]
    public void MonitorsArePairedByOverlap_NeverTwice()
    {
        Assert.Equal(new[] { 1, 0 }, RegionGeometry.MatchDisplays(new[] { Mon, Left }, new[] { Left, Mon }));
        Assert.Equal(new[] { 0, -1 }, RegionGeometry.MatchDisplays(new[] { Mon, Mon }, new[] { Mon }));
    }

    [Fact]
    public void Names_And_Sizes_ReadLikeWindows()
    {
        Assert.Equal("Screenshot 2026-09-24 143005", RegionGeometry.ScreenshotName(new DateTime(2026, 9, 24, 14, 30, 5)));
        Assert.Equal("640 \u00D7 360", RegionGeometry.SizeText(640, 360));
    }

    [Fact]
    public void TheSizeLabel_Below_ElseAbove_ElseInside()
    {
        var v = new ViewSize(1000, 600);
        Assert.Equal(new ViewPoint(220, 208), RegionGeometry.LabelSpot(new(100, 100, 200, 100), v, 80, 24));
        Assert.Equal(new ViewPoint(220, 468), RegionGeometry.LabelSpot(new(100, 500, 200, 95), v, 80, 24));
        Assert.Equal(new ViewPoint(916, 568), RegionGeometry.LabelSpot(new(0, 0, 1000, 600), v, 80, 24));
    }
}
