using Mantle.Core.Features.Snap;
using Xunit;

namespace Mantle.Core.Tests.Features.Snap;

// Which window in front closes Quick notes, the clipboard panel and the Project pop-up. Made-up window numbers; nothing in
// Windows is asked.
public class PopupFrontTests
{
    const uint Own = 40, Other = 77;
    const long Popup = 1000, Bar = 1001, Before = 2000, Elsewhere = 3000;

    static PopupFront Open()
    {
        var f = new PopupFront();
        f.Open(Popup, Before);
        Assert.True(f.Asked(Popup));
        return f;
    }

    [Fact]
    public void Nothing_in_front_does_not_close_it()
    {
        var f = Open();
        Assert.False(f.Away(0, 0));
        Assert.True(f.Away(Elsewhere, Other));         // and the window that comes after it does
    }

    [Fact]
    public void An_event_while_the_pop_up_is_still_in_front_does_not_close_it()
    {
        var f = Open();
        Assert.False(f.Away(Popup, Own));
    }

    [Fact]
    public void The_window_from_before_does_not_close_it_while_it_asks()
    {
        var f = new PopupFront();
        f.Open(Popup, Before);
        Assert.False(f.Away(Popup, Own));              // it had the front for a moment
        Assert.False(f.Away(Before, Other));           // and Windows gave it back
        Assert.False(f.Asked(Before));
        Assert.False(f.Away(Before, Other));
        Assert.True(f.Holds(Popup));                   // the second ask
        Assert.True(f.Away(Before, Other));            // now a click on it counts like any other
    }

    [Theory]
    [InlineData(Before, Other)]
    [InlineData(Elsewhere, Other)]
    [InlineData(Bar, Own)]                             // the bar or the desktop: Mantle's own, and still a click elsewhere
    public void Another_window_closes_it_once(long front, uint process)
    {
        var f = Open();
        Assert.True(f.Away(front, process));
        Assert.False(f.Away(front, process));          // WinUI's word after Windows' own
    }

    [Fact]
    public void A_pop_up_that_never_had_the_keyboard_has_none_to_lose()
    {
        var f = new PopupFront();
        f.Open(Popup, Before);
        Assert.False(f.Asked(Before));
        Assert.False(f.Away(Elsewhere, Other));
        Assert.True(f.Holds(Popup));                   // the user clicked into it
        Assert.True(f.Away(Elsewhere, Other));
    }

    [Fact]
    public void Back_in_front_it_can_lose_the_keyboard_again()
    {
        var f = Open();
        Assert.True(f.Away(Elsewhere, Other));         // the Project pop-up keeps a question open
        Assert.True(f.Holds(Popup));
        Assert.True(f.Away(Elsewhere, Other));
    }

    [Fact]
    public void After_it_closed_nothing_counts_and_the_next_open_starts_anew()
    {
        var f = Open();
        f.Closed();
        Assert.False(f.Away(Elsewhere, Other));
        f.Open(Popup, Before);
        Assert.False(f.Away(Elsewhere, Other));        // what the last open had does not carry over
    }
}
