using Mantle.Core.Platform;
using System;
using System.Collections.Generic;
using Mantle.Core.Features;
using Mantle.Core.Features.BarShell;
using Mantle.Core.Features.GameMode;
using Xunit;

namespace Mantle.Core.Tests.BarShell;

/// main.js foregroundBlocksReveal, sidecar/Foreground.cs Covers: when the bottom edge may show the bar. Native only: a game
/// does not keep the bar down; another full-screen app still does.
public sealed class RevealGateTests
{
    const string Known = "VALORANT-Win64-Shipping.exe";
    GameNow _games = GameNow.None;
    Func<FrontWindow> _front = () => FrontWindow.None;
    int _reads;
    bool _hidden;
    int _pointerReads;
    readonly List<string> _log = new();
    readonly RevealGate _gate;
    public RevealGateTests() => _gate = new RevealGate(() => _games, () => { _reads++; return _front(); }, _log.Add, () => { _pointerReads++; return _hidden; });

    /// Game mode with one game the user added, in front or only open.
    static GameNow Added(string exe, bool front = true) => new(true, new[] { "Sample Game" }, front ? "Sample Game" : null, false, new[] { new GameEntry(exe, "Sample Game", false) });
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
        const string tail = " is fullscreen in front, so the bar stays hidden (it is not a known game)";
        Assert.Equal(new RevealVerdict(true, "player.exe" + tail), RevealGate.Judge(App(@"C:\Apps\player.exe", true, "A film")));
        Assert.Equal("A film" + tail, RevealGate.Judge(App("", true, "A film")).Reason);
        Assert.Equal("an unnamed window" + tail, RevealGate.Judge(App("", true)).Reason);
    }

    [Fact]
    public void A_known_game_in_front_lets_the_edge_work_in_a_window_and_full_screen()
    {
        foreach (bool full in new[] { false, true })
        {
            Assert.Equal(new RevealVerdict(false, Known + " is a game, so the edge brings the bar up over it", ByGame: true),
                RevealGate.Judge(App(@"D:\Games\" + Known, full)));
            Assert.False(RevealGate.Judge(App(Known, full)).Blocked);   // only the name could be read
            Assert.False(RevealGate.Judge(App(@"C:\Java\javaw.exe", full, "Minecraft 1.21")).Blocked);
        }
        // not known as games: an ordinary window in a window, blocked full screen
        Assert.Equal(new RevealVerdict(false, null), RevealGate.Judge(App(@"D:\Games\some-indie-game.exe")));
        Assert.True(RevealGate.Judge(App(@"D:\Games\some-indie-game.exe", true)).Blocked);
        Assert.True(RevealGate.Judge(App(@"C:\Java\javaw.exe", true, "A tool")).Blocked);
    }

    [Fact]
    public void A_full_screen_game_the_user_added_lets_the_edge_work()
    {
        var game = App(@"D:\Games\SomeStoreGame.exe", true);
        Assert.True(RevealGate.Judge(game).Blocked);
        Assert.Equal(new RevealVerdict(false, "SomeStoreGame.exe is a game, so the edge brings the bar up over it", ByGame: true),
            RevealGate.Judge(game, Added("SomeStoreGame.exe")));
        Assert.True(RevealGate.Judge(game, Added("another.exe")).Blocked);
    }

    [Fact]
    public void A_window_that_cannot_be_read_never_blocks_and_the_reason_is_said_once()
    {
        _front = () => throw new SaidException("access refused");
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
    public void A_full_screen_video_in_front_blocks_while_a_game_is_open_behind_it_too()
    {
        _games = Added("SomeStoreGame.exe", front: false);
        _front = () => App(@"C:\Apps\player.exe", true, "A film");
        Assert.Equal(new RevealVerdict(true, "player.exe is fullscreen in front, so the bar stays hidden (it is not a known game)"), _gate.Ask(0));
        _front = () => App(@"C:\Apps\player.exe", title: "A film");   // the video left full screen; the game is still open
        Assert.Equal(new RevealVerdict(false, null), _gate.Ask(600));
    }

    [Fact]
    public void A_change_of_the_list_is_judged_at_once_not_from_the_kept_answer()
    {
        _front = () => App("SomeStoreGame.exe", true);
        Assert.True(_gate.Ask(0).Blocked);
        _games = Added("SomeStoreGame.exe");
        Assert.False(_gate.Ask(10).Blocked);
        Assert.False(_gate.Ask(20).Blocked);
        Assert.Equal(2, _reads);   // the second answer is kept as before
        _games = GameNow.None;
        Assert.True(_gate.Ask(30).Blocked);
        Assert.Equal(3, _log.Count);   // blocked, over a game, blocked: one line for each change
    }

    [Fact]
    public void What_game_mode_says_during_the_check_counts()
    {
        _front = () => { _games = Added("SomeStoreGame.exe"); return App("SomeStoreGame.exe", true); };
        Assert.False(_gate.Ask(0).Blocked);
    }

    [Fact]
    public void A_hidden_pointer_keeps_the_bar_down_over_a_game_and_is_read_fresh_each_time()
    {
        _front = () => App(Known, true);
        _hidden = true;
        const string said = "the pointer is hidden, as games do while you play, so the edge does nothing";
        Assert.Equal(new RevealVerdict(true, said, ByGame: true), _gate.Ask(0));
        _gate.Ask(80); _gate.Ask(160);
        Assert.Equal(new[] { "bar reveal check: " + said }, _log);
        _hidden = false;   // the game opened its menu
        Assert.False(_gate.Ask(240).Blocked);
        Assert.Equal(1, _reads);
    }

    [Fact]
    public void Away_from_games_the_pointer_is_never_asked_about()
    {
        _hidden = true;
        _front = () => App("editor.exe");
        Assert.False(_gate.Ask(0).Blocked);
        _front = () => App("player.exe", true);
        Assert.True(_gate.Ask(1000).Blocked);
        Assert.Equal(0, _pointerReads);
    }

    [Fact]
    public void A_window_that_cannot_be_read_while_a_game_is_in_front_never_blocks_but_a_hidden_pointer_does()
    {
        _games = Added("SomeStoreGame.exe");
        _front = () => throw new SaidException("access refused");
        var v = _gate.Ask(0);
        Assert.False(v.Blocked);
        Assert.Contains("(access refused), so the bar reveals anyway", v.Reason);
        _hidden = true;
        Assert.True(_gate.Ask(10).Blocked);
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
