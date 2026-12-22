using System.Linq;
using Mantle.Core.Features.Launcher;
using Xunit;
using Mantle.Core.Features.LauncherIndex;

namespace Mantle.Core.Tests.Launcher;

/// <summary>The launcher without the keyboard, its footer's order, and the index's background rebuild.</summary>
public class LauncherKeyboardTests
{
    [Fact]   // LAU-024
    public void A_new_press_outside_or_Esc_closes_and_one_already_held_does_not()
    {
        var w = new OutsideWatch(left: true, right: false, middle: false, esc: false);
        Assert.Null(w.Tick(true, false, false, false, inside: false));       // held since before the watch
        Assert.Null(w.Tick(false, false, false, false, false));
        Assert.Null(w.Tick(true, false, false, false, inside: true));        // a click in it: Windows gives it the keyboard
        Assert.Null(w.Tick(false, false, false, false, false));
        Assert.Equal("a click outside", w.Tick(true, false, false, false, false));
        Assert.Equal("a click outside", new OutsideWatch(false, false, false, false).Tick(false, true, false, false, false));
        Assert.Equal("a click outside", new OutsideWatch(false, false, false, false).Tick(false, false, true, false, false));
        Assert.Equal("Esc", new OutsideWatch(false, false, false, false).Tick(false, false, false, true, true));
        Assert.Null(new OutsideWatch(false, false, false, esc: true).Tick(false, false, false, true, false));
    }

    [Fact]   // LAU-022, 023
    public void The_note_says_why_there_is_no_keyboard_and_how_to_close()
    {
        Assert.Equal("No keyboard: Windows kept the keyboard on the app in front. Click here to type; click outside or press Esc to close.", LauncherWords.NoKeyboard(null, true));
        Assert.Equal("No keyboard: a game has it. Click here to type, or click here and press Esc to close.", LauncherWords.NoKeyboard("a game has it.", false));
    }

    [Fact]   // LAU-080
    public void The_helper_line_tells_starting_from_stopped()
    {
        Assert.Null(LauncherWords.Helper(true, false, "x"));
        Assert.StartsWith("Mantle is still starting", LauncherWords.Helper(false, true, null)!.Text);
        var down = LauncherWords.Helper(false, false, "exit 3")!;
        Assert.StartsWith("App icons are unavailable", down.Text);
        Assert.Equal("exit 3", down.Detail);
    }

    [Fact]   // LAU-078
    public void The_footer_starts_with_what_stops_a_person_from_typing()
    {
        var lines = LauncherWords.Footer("boom", [new("apps", 0, "error", "denied")], "no frame", new("helper", null), "keys");
        Assert.Equal(["keys", LauncherWords.IndexFailed, "Your apps could not be listed, so only settings, files and the web can be searched.", "helper", LauncherWords.NoPicture],
            lines.Select(l => l.Text));
    }

    [Fact]   // LAU-018
    public void The_background_rebuild_runs_at_most_every_30_seconds_and_a_changed_count_is_seen()
    {
        var f = new IndexFreshen();
        Assert.True(f.Due(1000));
        Assert.False(f.Due(30_999));
        Assert.True(f.Due(31_000));
        IndexSource[] a = [new("apps", 3, "ok", ""), new("settings", 2, "ok", "")];
        Assert.Equal(IndexFreshen.Counts(a), IndexFreshen.Counts([new("apps", 3, "error", "x"), new("settings", 2, "ok", "")]));
        Assert.NotEqual(IndexFreshen.Counts(a), IndexFreshen.Counts([new("apps", 4, "ok", ""), new("settings", 2, "ok", "")]));
    }

    [Theory]      // LAU-260
    [InlineData(1000, 1005, true)]        // the press closed it
    [InlineData(1000, 990, true)]         // its close was written down first
    [InlineData(1000, 1900, true)]        // a long press
    [InlineData(1000, 700, false)]        // closed by an earlier click: this one opens
    [InlineData(1000, -1, false)]
    [InlineData(-1, 1000, false)]         // Start by keyboard or a screen reader: a plain toggle
    public void A_click_that_closed_the_launcher_does_not_open_it_again(long press, long away, bool same) => Assert.Equal(same, SameClick.Closed(press, away));
}
