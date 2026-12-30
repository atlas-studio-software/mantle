using System;
using Mantle.Core.Features.BarShell;
using Xunit;

namespace Mantle.Core.Tests.BarShell;

public class BarCoverTests
{
    const string Taskbar = "Shell_TrayWnd";
    static readonly FrontWindow App = new(7, "editor.exe", "Notes - Editor");
    static Func<FrontWindow> Front(FrontWindow f) => () => f;
    static readonly Func<FrontWindow> NotRead = () => throw new InvalidOperationException("the window in front was read for nothing");

    [Fact]
    public void A_revealed_bar_goes_over_anything_and_nobody_reads_what_is_in_front()
    {
        Assert.True(BarCover.Raise("hover", Taskbar, NotRead));
        Assert.True(BarCover.Raise("hover", "SomeApp", NotRead));
    }

    [Theory]
    [InlineData("up")]
    [InlineData("dock")]
    public void A_bar_that_is_up_for_good_goes_over_the_Windows_taskbar_and_over_no_app(string mode)
    {
        foreach (string taskbar in new[] { Taskbar, "Shell_SecondaryTrayWnd" })
        {
            Assert.True(BarCover.Raise(mode, taskbar, Front(FrontWindow.None)));                        // the desktop or the taskbar itself
            Assert.True(BarCover.Raise(mode, taskbar, Front(App)));
            Assert.True(BarCover.Raise(mode, taskbar, Front(new FrontWindow(7, "MantleNative.exe", "", Self: true))));
        }
        Assert.False(BarCover.Raise(mode, "SomeApp", NotRead));
        Assert.False(BarCover.Raise(mode, "", NotRead));
    }

    [Theory]
    [InlineData("up")]
    [InlineData("dock")]
    public void A_bar_Windows_took_out_of_its_always_on_top_windows_goes_over_any_app_but_not_over_a_game(string mode)
    {
        Assert.True(BarCover.Raise(mode, "SomeApp", Front(App), onTop: false));
        Assert.False(BarCover.Raise(mode, "SomeApp", Front(App with { Fullscreen = true }), onTop: false));
        Assert.False(BarCover.Raise(mode, "SomeApp", Front(new FrontWindow(0, Error: "no answer")), onTop: false));
    }

    [Theory]
    [InlineData("up")]
    [InlineData("dock")]
    public void Nothing_changes_order_under_a_game_a_full_screen_app_or_what_cannot_be_read(string mode)
    {
        Assert.False(BarCover.Raise(mode, Taskbar, Front(App with { Fullscreen = true })));
        Assert.False(BarCover.Raise(mode, Taskbar, Front(new FrontWindow(7, "cs2.exe", "A game"))));   // known by its name, in a window too
        Assert.False(BarCover.Raise(mode, Taskbar, Front(new FrontWindow(0, Error: "no answer"))));
        Assert.False(BarCover.Raise(mode, Taskbar, Front(App with { Error = "no answer" })));
    }
}
