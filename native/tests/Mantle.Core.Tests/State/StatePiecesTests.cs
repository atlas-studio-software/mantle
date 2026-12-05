using System;
using System.Linq;
using Mantle.Core.State;
using Xunit;

namespace Mantle.Core.Tests.State;

/// r19 item 5: tray, taskbar watch and window glass were "not started yet" for the whole session, because nothing
/// ever reported them (ShellState.cs Initial; only ShellGuard.Unavailable wrote Tray). StatePieces.Report is the one
/// way the App says how they are.
public class StatePiecesTests
{
    static ShellStateHub Live() => new(ShellState.Initial(ShellMode.Live, BarEdge.Bottom));

    static string[] Rows(ShellStateHub hub) => ShellStateHub.Problems(hub.Current).Select(p => p.Piece).ToArray();

    [Fact]
    public void After_start_a_healthy_tray_taskbar_watch_and_glass_are_not_problems()
    {
        var hub = Live();
        Assert.Contains(StatePieces.Tray, Rows(hub));            // the start: all three say "not started yet"
        Assert.Contains(StatePieces.TaskbarWatch, Rows(hub));
        Assert.Contains(StatePieces.WindowGlass, Rows(hub));

        StatePieces.Report(hub, StatePieces.Tray, true, "12 notification-area items");
        StatePieces.Report(hub, StatePieces.TaskbarWatch, true, "the bar is raised whenever the Windows taskbar pops up");
        StatePieces.Report(hub, StatePieces.WindowGlass, true, "the bar and the launcher blur what is behind them");

        var rows = Rows(hub);
        Assert.DoesNotContain(StatePieces.Tray, rows);
        Assert.DoesNotContain(StatePieces.TaskbarWatch, rows);
        Assert.DoesNotContain(StatePieces.WindowGlass, rows);
        Assert.Equal(new TrayPiece(true, "12 notification-area items", true, "the bar is raised whenever the Windows taskbar pops up"), hub.Current.Tray);
        Assert.Equal(new GlassPiece(StatePieces.GlassApplied, "the bar and the launcher blur what is behind them"), hub.Current.Glass);
    }

    [Fact]
    public void A_later_failure_is_listed_again_with_its_own_words()
    {
        var hub = Live();
        StatePieces.Report(hub, StatePieces.Tray, true, "ok");
        StatePieces.Report(hub, StatePieces.TaskbarWatch, true, "ok");
        StatePieces.Report(hub, StatePieces.WindowGlass, true, "ok");

        StatePieces.Report(hub, StatePieces.Tray, false, "the notification area could not be read");
        StatePieces.Report(hub, StatePieces.TaskbarWatch, false, "the watch hook could not be set");
        StatePieces.Report(hub, StatePieces.WindowGlass, false, "the bar: its window does not exist");

        var p = ShellStateHub.Problems(hub.Current);
        Assert.Contains(new Problem(StatePieces.Tray, "the notification area could not be read"), p);
        Assert.Contains(new Problem(StatePieces.TaskbarWatch, "the watch hook could not be set"), p);
        Assert.Contains(new Problem(StatePieces.WindowGlass, "the bar: its window does not exist"), p);
        Assert.Equal("none", hub.Current.Glass.Material);
    }

    [Fact]
    public void Each_report_moves_only_its_own_piece_and_the_same_report_twice_publishes_once()
    {
        var hub = Live();
        int published = 0;
        using var sub = hub.OnChange(s => published++);

        Assert.True(StatePieces.Report(hub, StatePieces.TaskbarWatch, true, "watching"));
        Assert.Equal(new TrayPiece(false, ShellState.NotStartedYet, true, "watching"), hub.Current.Tray);   // tray itself untouched
        Assert.Equal(new GlassPiece("none", ShellState.NotStartedYet), hub.Current.Glass);
        Assert.False(StatePieces.Report(hub, StatePieces.TaskbarWatch, true, "watching"));
        Assert.Equal(1, published);

        Assert.True(StatePieces.Report(hub, StatePieces.Tray, false, "cannot read it"));
        Assert.Equal(new TrayPiece(false, "cannot read it", true, "watching"), hub.Current.Tray);   // the watch untouched
    }

    [Fact]
    public void A_report_without_words_says_so_and_an_unknown_piece_is_refused()
    {
        var hub = Live();
        StatePieces.Report(hub, StatePieces.WindowGlass, false, "  ");
        Assert.Contains(new Problem(StatePieces.WindowGlass, StatePieces.NoReason), ShellStateHub.Problems(hub.Current));
        Assert.Throws<ArgumentException>(() => StatePieces.Report(hub, "taskbar", true, "not one of the three"));
    }

    /// A run that is not live (--test, or a --user-data bench run: both are ShellMode.Test) never touches the Windows
    /// taskbar or the Win key (App.xaml.cs OnReadyAsync returns before ShellGuard.ApplyLiveAsync and
    /// RestCoordinator.ArmWinTapAsync), so both keep "not started yet". Left alone on purpose, like Alt+Tab: no problem.
    [Fact]
    public void Hub_problems_in_a_test_run_skip_the_Windows_taskbar_and_the_Win_key()
    {
        var test = new ShellStateHub(ShellState.Initial(ShellMode.Test, BarEdge.Bottom));
        Assert.Equal((ShellState.NotStartedYet, ShellState.NotStartedYet), (test.Current.Taskbar.Reason, test.Current.Hotkey.Reason));
        var rows = Rows(test);
        Assert.DoesNotContain("taskbar", rows);
        Assert.DoesNotContain("Win key", rows);
        Assert.Contains(StatePieces.Tray, rows);   // only those two are left out: the rest is still said

        // a test run's own quit words (ShellGuard.Restore in test mode) are no problem either
        test.Set(s => s with { Taskbar = s.Taskbar with { Autohide = false, Reason = "test mode: nothing was changed, so there is nothing to restore" } });
        Assert.DoesNotContain("taskbar", Rows(test));

        // a live run still lists both while they are unhealthy (also CommandBusTests LOG014)
        var live = Rows(Live());
        Assert.Contains("taskbar", live);
        Assert.Contains("Win key", live);
    }
}
