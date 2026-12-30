using System;
using Mantle.Core.Features.TaskManager;
using Xunit;
using Box = Mantle.Core.Features.TaskManager.TaskMgrPlace.Box;

namespace Mantle.Core.Tests.Features.TaskManager;

/// <summary>Where the window opens and when it stops being "maximised" (files-taskmgr.md, TM-003, 004, 023).</summary>
public class TaskMgrPlaceTests
{
    static readonly Box[] One = { new(0, 48, 1920, 1032) }, Two = { new(0, 48, 1920, 1032), new(1920, 0, 2560, 1440) };

    [Theory]
    [InlineData(100, 100, true)]
    [InlineData(1800, 100, true)]        // 120 of it left on the right
    [InlineData(1801, 100, false)]       // 119
    [InlineData(-880, 100, true)]        // 120 left on the left
    [InlineData(-881, 100, false)]
    [InlineData(100, 28, true)]          // 20 of the header's 40 under the work area's top
    [InlineData(100, 27, false)]
    [InlineData(100, 1060, true)]        // 20 above its foot
    [InlineData(100, 1061, false)]
    [InlineData(2500, 100, false)]       // the display it was left on is gone
    public void A_saved_place_counts_only_while_its_header_can_be_taken_hold_of(int x, int y, bool ok)
        => Assert.Equal(ok, TaskMgrPlace.CanGrab(new Box(x, y, 1000, 700), One, 1));

    [Fact]
    public void The_place_may_be_on_any_display_and_the_amount_grows_with_the_scale()
    {
        Assert.True(TaskMgrPlace.CanGrab(new Box(2500, 100, 1000, 700), Two, 1));
        Assert.True(TaskMgrPlace.CanGrab(new Box(1800, 100, 1000, 700), One, 1));
        Assert.False(TaskMgrPlace.CanGrab(new Box(1800, 100, 1000, 700), One, 1.5));   // 180 is needed there
        Assert.False(TaskMgrPlace.CanGrab(new Box(0, 0, 1000, 700), Array.Empty<Box>(), 1));
    }

    [Fact]
    public void It_opens_1000_by_700_in_the_middle_of_the_work_area_and_smaller_where_that_does_not_fit()
    {
        Assert.Equal(new Box(460, 214, 1000, 700), TaskMgrPlace.Centred(One[0], 1000, 700, 12, 1));
        Assert.Equal(new Box(2450, 195, 1500, 1050), TaskMgrPlace.Centred(Two[1], 1000, 700, 12, 1.5));
        Assert.Equal(new Box(12, 12, 776, 576), TaskMgrPlace.Centred(new Box(0, 0, 800, 600), 1000, 700, 12, 1));
    }

    [Fact]
    public void A_grown_window_that_is_moved_or_resized_is_not_maximised_any_more()
    {
        var at = new Box(12, 60, 1896, 1008);
        Assert.True(TaskMgrPlace.StillGrown(true, at, at));
        Assert.False(TaskMgrPlace.StillGrown(true, at, at with { X = 40, Y = 90 }));
        Assert.False(TaskMgrPlace.StillGrown(true, at, at with { W = 1200 }));
        Assert.False(TaskMgrPlace.StillGrown(false, at, at));
    }
}
