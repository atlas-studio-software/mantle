using System.Linq;
using Mantle.Core.Features.BarShell;
using Mantle.Core.Platform;
using Mantle.Core.State;
using Xunit;

namespace Mantle.Core.Tests.BarShell;

// ui/bar/bar.js fail / clearFail / chipData / renderChips: BAR-183..190.
public sealed class BarProblemsTests
{
    /// A live shell with nothing wrong.
    static ShellState Well(ShellMode mode = ShellMode.Live)
    {
        var s = ShellState.Initial(mode, BarEdge.Bottom);
        return s with {
            Sidecar = new SidecarPiece(PlatformState.Ok, ""),
            Taskbar = new TaskbarPiece(true, false, ""),
            Desktop = s.Desktop with { Attached = true, Reason = "" },
            Hotkey = new HotkeyPiece(true, ""),
            Tray = new TrayPiece(true, "", true, ""),
            Bar = s.Bar with { Ok = true, Reason = "" },
        };
    }

    static string[] Keys(ChipList l, ShellState? s) => l.List(s).Select(c => c.Key).ToArray();

    [Fact]
    public void Nothing_wrong_is_no_pip_and_a_plain_tooltip()
    {
        var l = new ChipList();
        Assert.Empty(l.List(Well()));
        Assert.Null(l.Pip(Well()));   // nothing drawn yet and nothing to draw
        Assert.Equal("More", ChipList.Tip(l.List(Well())));
        Assert.Empty(l.List(null));
    }

    [Fact]
    public void A_failure_is_one_chip_per_key_in_plain_words_until_it_is_cleared()
    {
        var l = new ChipList();
        Assert.True(l.Fail("open", "App did not open", "the sidecar is not running", "warn"));
        Assert.Equal(new Chip("open", "App did not open", "Mantle's helper is not running", "warn"), Assert.Single(l.List(Well())));
        Assert.False(l.Fail("open", "App did not open", "the sidecar is not running", "warn"));   // the same again: no change
        Assert.True(l.Fail("open", "App did not open", "Windows said no", "warn"));
        Assert.Equal("Windows said no", Assert.Single(l.List(Well())).Reason);
        Assert.True(l.Clear("open"));
        Assert.False(l.Clear("open"));
        Assert.Empty(l.List(Well()));
    }

    [Fact]
    public void A_dead_link_to_Mantle_reads_first_and_the_shells_own_state_last()
    {
        var l = new ChipList();
        l.Fail("open", "App did not open", "a");
        l.Fail("volume", "Volume did not change", "b");
        l.Fail("bridge", "Mantle is not answering", "c", "warn");
        Assert.Equal(new[] { "bridge", "open", "volume", "sidecar" }, Keys(l, Well() with { Sidecar = new SidecarPiece(PlatformState.Starting, "") }));
    }

    [Fact]
    public void The_helper_starting_is_calm_and_the_helper_lost_is_a_warning()
    {
        var l = new ChipList();
        var starting = Assert.Single(l.List(Well() with { Sidecar = new SidecarPiece(PlatformState.Starting, "x") }));
        Assert.Equal(("Starting up", ""), (starting.Label, starting.Tone));
        var lost = Assert.Single(l.List(Well() with { Sidecar = new SidecarPiece(PlatformState.Down, "x") }));
        Assert.Equal(("Windows link lost", "warn"), (lost.Label, lost.Tone));
        Assert.Contains("restart Mantle from this menu", lost.Reason);
    }

    [Fact]
    public void Windows_taskbar_and_the_desktop_say_why_but_not_before_they_started_or_in_a_test()
    {
        var l = new ChipList();
        var s = Well() with { Taskbar = new TaskbarPiece(false, false, "Windows refused it"), Desktop = Well().Desktop with { Attached = false, Reason = "WorkerW hwnd 0x1f was not found by the hook" } };
        var chips = l.List(s);
        Assert.Equal(new[] { "Windows taskbar showing", "Desktop not attached" }, chips.Select(c => c.Label));
        Assert.Equal("Windows refused it", chips[0].Reason);
        Assert.StartsWith("Mantle's desktop could not sit on the wallpaper", chips[1].Reason);   // technical: the bar's own sentence
        Assert.Empty(l.List(s with { Taskbar = s.Taskbar with { PutBack = true }, Desktop = s.Desktop with { Reason = ShellState.NotStartedYet } }));
        Assert.Empty(l.List(s with { Mode = ShellMode.Test }));
    }

    [Fact]
    public void The_Windows_key_not_taken_is_said_except_while_it_rests_for_a_game_or_in_a_test()
    {
        var l = new ChipList();
        var s = Well() with { Hotkey = new HotkeyPiece(false, "the hook was refused") };
        Assert.Equal("Windows key not taken", Assert.Single(l.List(s)).Label);
        Assert.Empty(l.List(s with { Hotkey = s.Hotkey with { Resting = true } }));
        Assert.Empty(l.List(s with { Mode = ShellMode.Test }));
    }

    [Fact]
    public void A_bar_that_may_not_hide_is_said_once_whoever_noticed_it()
    {
        var l = new ChipList();
        var s = Well() with { Bar = Well().Bar with { Ok = false, Reason = "the edge rule was refused with code 5" } };
        var c = Assert.Single(l.List(s));
        Assert.Equal((ChipList.StuckLabel, PlainWords.Said(ChipList.StuckReason, "")), (c.Label, c.Reason));
        l.Fail("bar", ChipList.StuckLabel, "noticed by the bar itself");
        Assert.Equal("Noticed by the bar itself", Assert.Single(l.List(s)).Reason);
        Assert.Empty(new ChipList().List(s with { Bar = s.Bar with { Reason = ShellState.NotStartedYet } }));
    }

    [Fact]
    public void The_taskbar_coming_up_over_the_bar_is_said_but_not_before_it_is_known_or_in_a_test()
    {
        var l = new ChipList();
        var s = Well() with { Tray = new TrayPiece(false, "", false, "the bar gave up after 20 raises") };
        Assert.Equal("Bar may be covered", l.List(s).Single().Label);
        Assert.Empty(l.List(s with { Mode = ShellMode.Test }));
        Assert.Empty(l.List(s with { Tray = s.Tray with { WatchReason = ShellState.NotStartedYet } }));
        Assert.Empty(l.List(s with { Tray = s.Tray with { Watch = true } }));
    }

    [Fact]
    public void The_pip_is_redrawn_only_on_a_change_warns_when_any_chip_does_and_counts_in_words()
    {
        var l = new ChipList();
        l.Fail("a", "One", "first");
        var p = l.Pip(Well());
        Assert.Equal((true, false, "More — 1 thing needs attention:\nOne: First"), p);
        Assert.Null(l.Pip(Well()));
        l.Fail("b", "Two", "second", "warn");
        Assert.Equal((true, true, "More — 2 things need attention:\nOne: First\nTwo: Second"), l.Pip(Well()));
        l.Clear("a"); l.Clear("b");
        Assert.Equal((false, false, "More"), l.Pip(Well()));
    }
}
