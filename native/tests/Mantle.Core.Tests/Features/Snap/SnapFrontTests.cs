using Mantle.Core.Features.Snap;
using Xunit;

namespace Mantle.Core.Tests.Features.Snap;

// SNAP-072, 086: which window coming to the front closes the picker or Snap Assist. In the cloud run of step 90 the panel
// closed itself while it opened: Windows refused its first ask for the keyboard, and the window still in front was taken
// for a click elsewhere. Made-up window numbers; nothing in Windows is asked.
public class SnapFrontTests
{
    const uint Own = 40, Other = 77, Third = 91;
    const long Panel = 1000, Bar = 1001, Before = 2000, Elsewhere = 3000;

    static SnapFront Opening(long before = Before)
    {
        var f = new SnapFront(Own);
        f.Open(Panel, before);
        return f;
    }

    static SnapFront Open()
    {
        var f = Opening();
        Assert.True(f.Asked(Panel));
        return f;
    }

    [Fact]
    public void The_panels_own_focus_event_before_it_is_shown_does_not_close_it()
    {
        var f = Opening();
        Assert.False(f.ClickedAway(Panel, Own));       // it came to the front while it was still asking
        Assert.True(f.Opening);                        // which does not end the opening
        Assert.False(f.ClickedAway(Before, Other));    // the front went back for a moment: the fault of step 90
        Assert.True(f.Asked(Panel));
        Assert.False(f.Opening);
        Assert.False(f.ClickedAway(Panel, Own));       // and its event that arrives after "shown"
    }

    [Fact]
    public void A_late_event_of_the_window_that_was_in_front_before_does_not_close_it()
    {
        var f = Opening();
        Assert.False(f.ClickedAway(Before, Other));
        Assert.False(f.Asked(Before));                 // Windows refused: Core asks once more
        Assert.True(f.Opening);
        Assert.False(f.ClickedAway(Before, Other));
        Assert.True(f.Holds(Panel));                   // the second ask went through
        Assert.False(f.ClickedAway(Panel, Own));       // the late event: the panel is the one really in front
    }

    [Fact]
    public void Another_window_that_comes_to_the_front_while_it_opens_closes_it_at_once()
    {
        Assert.True(Opening().ClickedAway(Elsewhere, Third));
        Assert.True(Opening().ClickedAway(Elsewhere, Other));   // the same program's other window: told by window, not by program
        Assert.True(Opening(0).ClickedAway(Elsewhere, Third));  // nothing was in front before
        var refused = Opening();
        Assert.False(refused.Asked(Before));
        Assert.True(refused.ClickedAway(Elsewhere, Third));
    }

    [Fact]
    public void Once_it_has_had_the_keyboard_any_other_programs_window_closes_it()
    {
        Assert.True(Open().ClickedAway(Elsewhere, Third));
        Assert.True(Open().ClickedAway(Before, Other));         // a click back into the window it was opened over
    }

    [Fact]
    public void Mantles_own_windows_and_no_window_never_close_it()
    {
        foreach (var f in new[] { Opening(), Open() })
        {
            Assert.False(f.ClickedAway(Bar, Own));
            Assert.False(f.ClickedAway(0, 0));
        }
        var after = Open();
        Assert.False(after.ClickedAway(Bar, Own));
        Assert.True(after.ClickedAway(Elsewhere, Third));       // from Mantle's window on to another program's
    }

    [Fact]
    public void A_closed_panel_hears_nothing_and_the_next_one_starts_over()
    {
        var f = Open();
        f.Closed();
        Assert.False(f.ClickedAway(Elsewhere, Third));
        Assert.False(f.Holds(0));
        f.Open(Panel, Elsewhere);
        Assert.False(f.ClickedAway(Elsewhere, Third));          // now the window that was in front before
        Assert.True(f.ClickedAway(Before, Other));
    }
}
