using Mantle.Core.Features.Osd;
using Mantle.Core.Features.Screenshot;
using Xunit;

namespace Mantle.Core.Tests.Features.Screenshot;

/// <summary>Where the screenshot card stands over the bar and over a pop-up of the bar (SHOT-402..409).</summary>
public class ShotCardPlaceTests
{
    // a bar's pill 48 high, 10 above the bottom, almost as wide as the screen
    static readonly OsdRect Work = new(0, 0, 1536, 864), Bar = new(20, 806, 1496, 58);
    const double W = 300, H = 120, Pill = 48;
    static (double Reach, double Hidden) At(OsdRect? popup, OsdRect? bar = null, OsdRect? work = null) => ShotCardPlace.Over(work ?? Work, W, H, bar ?? Bar, Pill, popup);

    [Fact]
    public void Over_the_bar_alone_it_stands_12_above_the_pill_and_on_the_hidden_one_SHOT_402()
    {
        var (reach, rest) = At(null);
        Assert.Equal(852 - 794, reach);
        Assert.Equal(System.Math.Ceiling(852 - (794 + .81 * 48)), rest);
        Assert.Equal((0, 0), ShotCardPlace.Over(Work, W, H, null, 0));
        Assert.Equal((0, 0), At(null, Bar with { Y = 0 }));                          // at the top
        Assert.Equal((0, 0), At(null, new OsdRect(500, 806, 536, 58)));              // ends short of the corner
        Assert.Equal(96, At(null, Bar with { Y = 600, Height = 264 }).Reach);        // never further for a bar
    }

    [Fact]
    public void A_pop_up_of_the_bar_over_the_corner_lifts_it_12_above_that_and_back_SHOT_408()
    {
        var bare = At(null);
        var open = At(new OsdRect(1100, 420, 420, 374));
        Assert.Equal(852 - 408, open.Reach);
        Assert.Equal(bare.Hidden, open.Hidden);          // the hidden bar has no pop-up
        Assert.Equal(bare, At(null));
        Assert.True(At(new OsdRect(1100, 500, 420, 294)).Reach < open.Reach, "a smaller pop-up lifts it less");
        // the pop-up counts also where the pill itself ends short of the corner
        Assert.Equal((852 - 408, 0), At(new OsdRect(1100, 420, 420, 374), new OsdRect(500, 806, 536, 58)));
    }

    [Fact]
    public void A_pop_up_that_is_not_in_its_way_changes_nothing_SHOT_408()
    {
        var bare = At(null);
        Assert.Equal(bare, At(new OsdRect(200, 420, 420, 374)));                     // the other side
        Assert.Equal(bare, At(new OsdRect(804, 420, 420, 374)));                     // ends where the card begins (1224)
        Assert.Equal(bare, At(new OsdRect(1100, 100, 420, 400)));                    // ends above the card
        Assert.Equal(bare, At(new OsdRect(1100, 800, 420, 0)));
        Assert.Equal((0, 0), At(new OsdRect(1100, 60, 420, 800), Bar with { Y = 0 }));   // hangs from a bar at the top
    }

    [Fact]
    public void One_too_tall_to_stand_on_leaves_the_card_whole_on_the_screen_SHOT_408()
    {
        Assert.Equal(852 - H, At(new OsdRect(1100, 40, 420, 754)).Reach);
        var second = new OsdRect(1536, 200, 1280, 720);
        Assert.Equal(908 - H - 200, At(new OsdRect(2300, 220, 420, 600), new OsdRect(1556, 862, 1240, 58), second).Reach);
    }
}
