using System;
using System.Collections.Generic;
using Mantle.Core.Features.BarShell;
using Xunit;

namespace Mantle.Core.Tests.BarShell;

/// main.js foregroundBlocksReveal and gameQuiet, sidecar/Foreground.cs Covers: when the bottom edge may show the bar.
public sealed class RevealGateTests
{
    const string Known = "VALORANT-Win64-Shipping.exe";
    string? _rest;
    Func<FrontWindow> _front = () => FrontWindow.None;
    int _reads;
    readonly List<string> _log = new();
    readonly RevealGate _gate;
    public RevealGateTests() => _gate = new RevealGate(() => _rest, () => { _reads++; return _front(); }, _log.Add);

    static FrontWindow App(string exe, bool full = false, string title = "") => new(77, exe, title, Fullscreen: full);

    [Fact]
    public void An_ordinary_window_the_desktop_and_Mantle_itself_never_block()
    {
        foreach (var f in new[] { FrontWindow.None, App(@"C:\Apps\editor.exe"), new FrontWindow(5, Self: true, Fullscreen: true) })
            Assert.Equal(new RevealVerdict(false, null), RevealGate.Judge(f));
    }

    [Fact]
    public void A_full_screen_window_blocks_and_is_named_by_its_file_its_title_or_as_unnamed()
    {
        const string tail = " is fullscreen in front, so the bar stays hidden (it must not paint over a game)";
        Assert.Equal(new RevealVerdict(true, "player.exe" + tail), RevealGate.Judge(App(@"C:\Apps\player.exe", true, "A film")));
        Assert.Equal("A film" + tail, RevealGate.Judge(App("", true, "A film")).Reason);
        Assert.Equal("an unnamed window" + tail, RevealGate.Judge(App("", true)).Reason);
    }

    [Fact]
    public void A_known_game_blocks_in_a_window_too_and_an_unknown_one_does_not()
    {
        Assert.Equal(new RevealVerdict(true, Known + " (a known game) is in front, so the bar stays hidden even though it is not full screen"),
            RevealGate.Judge(App(@"D:\Games\" + Known)));
        Assert.True(RevealGate.Judge(App(Known)).Blocked);   // only the name could be read
        Assert.False(RevealGate.Judge(App(@"D:\Games\some-indie-game.exe")).Blocked);
        Assert.False(RevealGate.Judge(App(@"C:\Java\javaw.exe", title: "A tool")).Blocked);
        Assert.True(RevealGate.Judge(App(@"C:\Java\javaw.exe", title: "Minecraft 1.21")).Blocked);
    }

    [Fact]
    public void A_window_that_cannot_be_read_never_blocks_and_the_reason_is_said_once()
    {
        _front = () => throw new InvalidOperationException("access refused");
        const string said = "Mantle could not check for a fullscreen window (access refused), so the bar reveals anyway";
        Assert.Equal(new RevealVerdict(false, said), _gate.Ask(0));
        _front = () => App("a.exe", true) with { Error = "access refused" };
        Assert.Equal(new RevealVerdict(false, said), _gate.Ask(1000));
        Assert.Equal(new[] { "bar reveal check: " + said }, _log);
    }

    [Fact]
    public void The_answer_is_kept_for_600_ms_and_each_new_reason_is_logged_once()
    {
        _front = () => App("a.exe", true);
        Assert.True(_gate.Ask(0).Blocked);
        _front = () => App("a.exe");
        Assert.True(_gate.Ask(599).Blocked);
        Assert.Equal(1, _reads);
        Assert.False(_gate.Ask(600).Blocked);
        Assert.Equal(2, _reads);
        _front = () => App("a.exe", true);
        _gate.Ask(1200); _gate.Ask(1800);
        Assert.Equal(2, _log.Count);   // blocked, free, blocked again: said for each start, not for each check
        Assert.All(_log, l => Assert.StartsWith("bar reveal check: a.exe is fullscreen in front", l));
    }

    [Fact]
    public void A_rest_for_a_game_blocks_whatever_is_in_front_at_once_and_ends_at_once()
    {
        Assert.False(_gate.Ask(0).Blocked);
        _rest = Known + " runs";
        const string said = "Mantle is resting while " + Known + " runs, so the edge does not reveal the bar (it must not paint over a game)";
        Assert.Equal(new RevealVerdict(true, said), _gate.Ask(10));   // the cached "yes" does not win
        Assert.Equal(1, _reads);
        Assert.Equal(new[] { "bar reveal check: " + said }, _log);
        Assert.Equal(Known + " runs", _gate.GameQuiet());
        _rest = null;
        Assert.False(_gate.Ask(20).Blocked);
        Assert.Null(_gate.GameQuiet());
    }

    [Fact]
    public void A_game_that_starts_during_the_check_still_wins()
    {
        _front = () => { _rest = "game.exe runs"; return FrontWindow.None; };
        Assert.True(_gate.Ask(0).Blocked);
    }

    [Fact]
    public void Game_mode_turned_on_by_hand_with_no_game_leaves_the_bar_reachable()
    {
        _rest = "game mode is on by hand";
        Assert.False(_gate.Ask(0).Blocked);
        Assert.Null(_gate.GameQuiet());
    }

    [Fact]
    public void Full_screen_is_a_window_that_fills_its_monitor_and_has_no_frame_when_maximised()
    {
        var mon = new BarBox(0, 0, 1920, 1080);
        const long Popup = 0x90000000, Framed = 0x00CF0000, Caption = 0x00C00000, Thick = 0x00040000;
        Assert.True(RevealGate.Covers(false, Popup, mon, mon));
        Assert.True(RevealGate.Covers(true, Popup, mon, mon));                                   // a borderless game or a browser's F11 on a maximised window
        Assert.False(RevealGate.Covers(true, Framed, new BarBox(-8, -8, 1928, 1088), mon));      // an ordinary maximised window overhangs
        Assert.False(RevealGate.Covers(true, Caption, mon, mon));
        Assert.False(RevealGate.Covers(true, Thick, mon, mon));
        Assert.False(RevealGate.Covers(false, Popup, new BarBox(0, 0, 1920, 1079), mon));
        Assert.False(RevealGate.Covers(false, Popup, new BarBox(1, 0, 1920, 1080), mon));
        Assert.True(RevealGate.Covers(false, Popup, new BarBox(1920, 0, 3840, 1080), new BarBox(1920, 0, 3840, 1080)));
    }
}
