using Mantle.Core.Features.Notes;
using Xunit;

namespace Mantle.Core.Tests.Features.Notes;

// Round 3b (NOTE-017): the pad window's place, Electron master 6f5735bb lib/features/notes.js place(): the primary display
// only, the pad's right edge at the icon's x (else 8 DIP in from the right), 4 DIP inside the edges, the top below the bar.
public class NotesPadPlaceTests
{
    static readonly PadRect Screen = new(0, 0, 1920, 1080);

    [Fact]
    public void The_window_is_the_pad_plus_its_shadow_room()
    {
        Assert.Equal(412, NotesPadPlace.WinW);
        Assert.Equal(364, NotesPadPlace.WinH);
    }

    [Fact]
    public void The_pads_right_edge_is_at_the_icon_and_the_top_is_below_the_bar()
    {
        var r = NotesPadPlace.Place(Screen, 1500);
        Assert.Equal(new PadRect(1500 - 380 - 16, 30, 412, 364), r);
        Assert.Equal(1500, r.X + NotesPadPlace.Side + NotesPadPlace.PadW);
    }

    [Fact]
    public void Without_an_icon_the_pad_sits_8_in_from_the_right()
    {
        Assert.Equal(1920 - 8, NotesPadPlace.Place(Screen, null).X + 16 + 380);
        Assert.Equal(1920 - 8, NotesPadPlace.Place(Screen, double.NaN).X + 16 + 380);
    }

    [Fact]
    public void The_pad_stays_4_inside_the_displays_edges()
    {
        Assert.Equal(4, NotesPadPlace.Place(Screen, 10).X + 16);            // the left edge
        Assert.Equal(1920 - 4, NotesPadPlace.Place(Screen, 5000).X + 16 + 380);   // the right edge
        var second = new PadRect(-1280, -200, 1280, 1024);                  // a primary display left of and above 0,0
        var r = NotesPadPlace.Place(second, -800);
        Assert.Equal(-800 - 380 - 16, r.X);
        Assert.Equal(-200 + 30, r.Y);
        Assert.Equal(-1280 + 4, NotesPadPlace.Place(second, -1000).X + 16);   // -1396 would put the pad off its left edge
    }

    [Fact]
    public void A_half_rounds_up_as_JavaScripts_Math_round_does()
    {
        Assert.Equal(1105, NotesPadPlace.Place(Screen, 1500.5).X);    // 1104.5 -> 1105
        var left = new PadRect(-1920, 0, 1920, 1080);
        Assert.Equal(-1499, NotesPadPlace.Place(left, -1103.5).X);    // -1499.5 -> -1499 (Math.round(-1499.5) = -1499)
    }
}
