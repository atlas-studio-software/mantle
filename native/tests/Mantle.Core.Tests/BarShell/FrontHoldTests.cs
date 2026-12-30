using Mantle.Core.Features.BarShell;
using Xunit;

namespace Mantle.Core.Tests.BarShell;

public class FrontHoldTests
{
    [Fact]
    public void Nothing_or_an_ordinary_window_in_front_is_not_in_the_way()
    {
        Assert.Null(FrontHold.Why(FrontWindow.None));
        Assert.Null(FrontHold.Why(new FrontWindow(7, "editor.exe", "Notes - Editor")));
    }

    [Theory]
    [InlineData("cs2.exe", false, "a game is in front")]          // in a window: still a game
    [InlineData("cs2.exe", true, "a game is in front")]
    [InlineData("video.exe", true, "a full-screen app is in front")]
    public void A_game_or_a_full_screen_app_is_in_the_way(string exe, bool fullscreen, string why) =>
        Assert.Equal(why, FrontHold.Why(new FrontWindow(7, exe, "A window", Fullscreen: fullscreen)));

    [Fact]
    public void A_window_of_Mantles_own_or_an_unread_front_is_in_the_way()
    {
        Assert.Equal("a window of Mantle's own is in front", FrontHold.Why(new FrontWindow(7, "MantleNative.exe", "", Self: true)));
        Assert.Equal("Mantle could not tell what is in front", FrontHold.Why(new FrontWindow(0, Error: "no answer")));
    }
}
