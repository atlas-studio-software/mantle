using System.Linq;
using Mantle.Core.Features.Screenshot;
using Xunit;

namespace Mantle.Core.Tests.Features.Screenshot;

/// <summary>One overlay per screen, by place; when the windows follow a change; when a frame is not its screen's.</summary>
public class ShotScreensTests
{
    static readonly PxRect Main = new(0, 0, 1920, 1080), Left = new(-2560, -200, 2560, 1440), Right = new(1920, 0, 1280, 720);

    [Fact]
    public void Every_screen_gets_its_own_window_and_a_first_run_makes_them_all()
    {
        var f = ShotScreens.Fit([], [Main, Left]);
        Assert.Equal([-1, -1], f.Window);
        Assert.Empty(f.Close); Assert.Empty(f.Move);
        Assert.False(f.Nothing);
        Assert.True(ShotScreens.Fit([Main, Left], [Main, Left]).Nothing);
    }

    [Fact]
    public void Windows_go_to_screens_by_place_never_by_order()
    {
        var f = ShotScreens.Fit([Main, Left, Right], [Left, Right, Main]);
        Assert.Equal([1, 2, 0], f.Window);
        Assert.True(f.Nothing);
    }

    [Fact]
    public void A_screen_that_left_takes_its_own_window_with_it_and_no_other()
    {
        var f = ShotScreens.Fit([Main, Left, Right], [Main, Right]);
        Assert.Equal([0, 2], f.Window);
        Assert.Equal([1], f.Close);
        Assert.Empty(f.Move);
    }

    [Fact]
    public void A_screen_that_changed_size_keeps_the_window_that_covers_it_most()
    {
        var small = new PxRect(0, 0, 1280, 720);
        var f = ShotScreens.Fit([Left, Main], [small, Left]);
        Assert.Equal([1, 0], f.Window);
        Assert.Equal([0], f.Move);
        Assert.Empty(f.Close);
    }

    [Fact]
    public void An_exact_place_wins_over_a_bigger_overlap_asked_for_first()
    {
        // The first screen covers both windows; the second is exactly the second window.
        var f = ShotScreens.Fit([new(0, 0, 100, 100), new(100, 0, 400, 100)], [new(0, 0, 500, 100), new(100, 0, 400, 100)]);
        Assert.Equal([0, 1], f.Window);
    }

    [Fact]
    public void A_window_left_over_moves_to_a_screen_nothing_overlaps_before_a_new_one_is_made()
    {
        var f = ShotScreens.Fit([Main, Right], [Main, Left]);
        Assert.Equal([0, 1], f.Window);
        Assert.Equal([1], f.Move);
        Assert.Empty(f.Close);
    }

    [Fact]
    public void A_window_serves_one_screen_only()
    {
        var f = ShotScreens.Fit([Main], [Main, Main]);
        Assert.Equal([0, -1], f.Window);
        var all = ShotScreens.Fit([Main, Left], [Right, new(0, 0, 800, 600), new(-100, 0, 300, 300)]).Window.Where(w => w >= 0).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());
    }

    [Fact]
    public void A_mirrored_or_empty_screen_is_not_a_second_place()
    {
        Assert.Equal([Main, Left], ShotScreens.Places([Main, Main, new(5, 5, 0, 0), Left]));
        Assert.Empty(ShotScreens.Places([]));
    }

    [Fact]
    public void The_windows_follow_a_change_once_it_is_quiet()
    {
        var r = new ShotRefit();
        Assert.False(r.Due(false));                     // nothing changed
        Assert.False(r.Closed());
        r.Changed(); r.Changed();
        Assert.True(r.Due(false));
        Assert.False(r.Due(false));                     // once
        Assert.Equal(600, ShotRefit.QuietMs);
    }

    [Fact]
    public void They_never_follow_under_an_open_capture_but_always_after_it()
    {
        var r = new ShotRefit();
        r.Changed();
        Assert.False(r.Due(captureOpen: true));
        Assert.True(r.Waiting);
        Assert.True(r.Closed());                        // the capture ended: the quiet time starts
        Assert.True(r.Due(captureOpen: false));
        Assert.False(r.Closed());                       // the next capture's end has nothing to do
    }

    [Theory]
    [InlineData(1920, 1080, null)]
    [InlineData(1920, 1079, "the picture is 1920 x 1079, the screen is 1920 x 1080")]
    [InlineData(1080, 1920, "the picture is 1080 x 1920, the screen is 1920 x 1080")]
    [InlineData(0, 0, "Windows did not say how big the picture of this screen is")]
    public void A_frame_of_another_size_says_both_sizes(int w, int h, string? why) => Assert.Equal(why, ShotScreens.SizeProblem(w, h, Main));

    [Theory]
    [InlineData(66 + 40 * 30 * 4, 66, null)]
    [InlineData(66 + 40 * 30 * 4 - 1, 66, "the picture file is not complete")]
    [InlineData(0, 66, "the picture file is not complete")]
    [InlineData(66 + 40 * 31 * 4, 66, "the picture file is bigger than the screen")]
    [InlineData(40 * 30 * 4, -1, "the picture file does not say where the picture starts")]
    public void A_frame_file_holds_exactly_its_screen(long bytes, int offset, string? why) => Assert.Equal(why, ShotScreens.FileProblem(bytes, offset, 40, 30));

    [Fact]
    public void A_frame_file_as_big_as_a_large_screen_is_counted_without_overflow() =>
        Assert.Null(ShotScreens.FileProblem(66 + 30000L * 30000 * 4, 66, 30000, 30000));

    [Fact]
    public void The_words_for_a_wrong_frame_name_the_reason_and_what_to_do()
    {
        Assert.Equal("Mantle could not show the picture of this screen (the picture file is not complete). Press Esc and take the screenshot again.",
            ShotWords.Unusable("the picture file is not complete"));
        Assert.EndsWith("Press Esc and take the screenshot again.", ShotWords.Unusable(null));
        Assert.DoesNotContain("(", ShotWords.Unusable(null));
    }
}
