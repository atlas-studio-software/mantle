using Mantle.Core.Features.Notes;
using Xunit;

namespace Mantle.Core.Tests.Features.Notes;

// Round 3b (NOTE-017): the pad island's place, from the Product Designer's NOTES-PAD.md ("spec over Electron 380x340"):
// 400 x 360, the top bar's bottom + 12, the right edge on the notes button's right edge, 12 inside the display; no top
// bar = 12 from the work area's top right.
public class NotesPadPlaceTests
{
    static readonly PadRect Screen = new(0, 0, 1920, 1080);
    static readonly PadRect Work = new(0, 0, 1920, 1032);

    [Fact]
    public void The_island_is_400_by_360_and_12_is_the_air()
    {
        Assert.Equal((400, 360, 12), (NotesPadPlace.PadW, NotesPadPlace.PadH, NotesPadPlace.Air));
        var r = NotesPadPlace.Place(Screen, Work, 1500, 28);
        Assert.Equal((400, 360), (r.Width, r.Height));
    }

    [Fact]
    public void The_right_edge_is_the_buttons_and_the_top_is_12_below_the_bar()
    {
        var r = NotesPadPlace.Place(Screen, Work, 1500, 28);
        Assert.Equal(new PadRect(1100, 40, 400, 360), r);
        Assert.Equal(1500, r.Right);
    }

    [Fact]
    public void Without_a_top_bar_the_pad_sits_12_from_the_work_areas_top_right()
    {
        var work = new PadRect(0, 40, 1920, 1040);   // a work area that does not start at the display's top
        var want = new PadRect(1920 - 12 - 400, 52, 400, 360);
        Assert.Equal(want, NotesPadPlace.Place(Screen, work, null, null));
        Assert.Equal(want, NotesPadPlace.Place(Screen, work, double.NaN, 28));   // the button's edge not read
        Assert.Equal(want, NotesPadPlace.Place(Screen, work, 1500, null));       // the bar not shown
    }

    [Fact]
    public void The_pad_stays_12_inside_the_displays_edges()
    {
        Assert.Equal(12, NotesPadPlace.Place(Screen, Work, 10, 28).X);                   // the left edge
        Assert.Equal(1920 - 12, NotesPadPlace.Place(Screen, Work, 5000, 28).Right);      // the right edge
        var second = new PadRect(-1280, -200, 1280, 1024);                               // a display left of and above 0,0
        Assert.Equal(new PadRect(-1200, -160, 400, 360), NotesPadPlace.Place(second, second, -800, -172));
        Assert.Equal(-1280 + 12, NotesPadPlace.Place(second, second, -1000, -172).X);    // -1400 would be off its left edge
    }

    [Fact]
    public void A_half_rounds_up_also_below_zero()
    {
        Assert.Equal(1101, NotesPadPlace.Place(Screen, Work, 1500.5, 28).X);             // 1100.5 -> 1101
        var left = new PadRect(-1920, 0, 1920, 1080);
        Assert.Equal(-1503, NotesPadPlace.Place(left, left, -1103.5, 28).X);             // -1503.5 -> -1503
        Assert.Equal(41, NotesPadPlace.Place(Screen, Work, 1500, 28.5).Y);               // 40.5 -> 41
    }
}
