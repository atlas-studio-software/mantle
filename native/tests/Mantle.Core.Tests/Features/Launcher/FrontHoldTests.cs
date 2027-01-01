using Mantle.Core.Features.Launcher;
using Xunit;

namespace Mantle.Core.Tests.Features.Launcher;

public class FrontHoldTests
{
    static FrontSeen Seen(double ms = 90, FrontIs front = FrontIs.Other, UserAct act = UserAct.None, bool had = true, int asks = 0, bool held = false, bool full = false) => new(ms, front, act, had, asks, held, full);

    [Fact]
    public void A_front_lost_right_after_the_open_with_nothing_done_is_asked_for_again_and_only_so_often()
    {
        for (int asks = 0; asks < FrontHold.MaxAsks; asks++) Assert.Equal(FrontDo.Ask, FrontHold.Decide(Seen(asks: asks)));
        Assert.Equal(FrontDo.Close, FrontHold.Decide(Seen(asks: FrontHold.MaxAsks)));   // an app that insists keeps the front
        Assert.Equal(FrontDo.Ask, FrontHold.Decide(Seen(ms: FrontHold.HoldMs - 1)));
        Assert.Equal(FrontDo.Close, FrontHold.Decide(Seen(ms: FrontHold.HoldMs)));   // later a lost front closes it, as ever
    }

    [Fact]
    public void Anything_the_user_did_closes_it_also_in_the_first_ms()
    {
        foreach (var act in new[] { UserAct.Click, UserAct.Escape, UserAct.KeyChord, UserAct.OtherKey, UserAct.Unseen, UserAct.WinKey })
            foreach (bool had in new[] { true, false })
                Assert.Equal(FrontDo.Close, FrontHold.Decide(Seen(ms: 1, act: act, had: had)));
    }

    [Fact]
    public void A_second_Win_tap_is_left_to_close_it_by_itself()
    {
        Assert.Equal(FrontDo.LookAgain, FrontHold.Decide(Seen(act: UserAct.WinKey, held: true)));   // closing it at the press would open it again at the release
        Assert.Equal(FrontDo.Close, FrontHold.Decide(Seen(ms: FrontHold.HoldMs, act: UserAct.WinKey, held: true)));
        Assert.Equal(FrontDo.Close, FrontHold.Decide(Seen(act: UserAct.KeyChord, held: false)));   // Win+E
    }

    [Fact]
    public void A_refused_front_is_asked_for_within_the_same_limits_and_then_said()
    {
        Assert.Equal(FrontDo.Ask, FrontHold.Decide(Seen(ms: 2, had: false)));
        Assert.Equal(FrontDo.SayNoKeyboard, FrontHold.Decide(Seen(had: false, asks: FrontHold.MaxAsks)));
        Assert.Equal(FrontDo.SayNoKeyboard, FrontHold.Decide(Seen(ms: FrontHold.HoldMs, had: false, asks: 1)));
    }

    [Fact]
    public void A_full_screen_app_is_asked_once_and_never_fought()
    {
        Assert.Equal(FrontDo.Ask, FrontHold.Decide(Seen(had: false, full: true)));
        Assert.Equal(FrontDo.SayNoKeyboard, FrontHold.Decide(Seen(had: false, full: true, asks: 1)));
        Assert.Equal(FrontDo.Close, FrontHold.Decide(Seen(had: true, full: true)));
    }

    [Fact]
    public void In_front_it_stays_whatever_was_pressed_and_nobody_in_front_is_looked_at_again()
    {
        Assert.Equal(FrontDo.Keep, FrontHold.Decide(Seen(front: FrontIs.Ours, act: UserAct.Click)));
        Assert.Equal(FrontDo.LookAgain, FrontHold.Decide(Seen(front: FrontIs.Nobody)));
        Assert.Equal(FrontDo.Ask, FrontHold.Decide(Seen(ms: FrontHold.HoldMs / 2, front: FrontIs.Nobody)));
        Assert.Equal(FrontDo.Close, FrontHold.Decide(Seen(front: FrontIs.Mantle)));   // another panel of Mantle's took its place
    }

    [Fact]
    public void Typing_is_no_wish_to_leave_and_every_chord_is()
    {
        foreach (int vk in new[] { 0x41, 0x35, 0x20, 0x08, 0x27, 0xBA, 0x10, 0xA2, 0xA4, 0xFF }) Assert.Equal(UserAct.None, FrontHold.Key(vk, false, false, false));
        Assert.Equal(UserAct.KeyChord, FrontHold.Key(0x09, true, false, false));   // Alt+Tab
        Assert.Equal(UserAct.KeyChord, FrontHold.Key(0x1B, false, true, false));   // Ctrl+Esc
        Assert.Equal(UserAct.Escape, FrontHold.Key(0x1B, false, false, false));
        Assert.Equal(UserAct.WinKey, FrontHold.Key(0x5B, false, false, false));
        Assert.Equal(UserAct.OtherKey, FrontHold.Key(0x0D, false, false, false));   // Enter in another app
    }

    [Fact]
    public void The_first_act_stays_and_a_press_in_the_launcher_is_none()
    {
        var a = new UserActs(1000);
        Assert.False(a.Press(inside: true, 1010));
        Assert.Equal(UserAct.None, a.Act);
        Assert.True(a.Key(0x5B, true, false, false, 1020));
        Assert.True(a.WinHeld);
        Assert.True(a.Key(0x45, true, false, false, 1030), "Win+E is no tap");
        Assert.Equal(UserAct.KeyChord, a.Act);
        Assert.False(a.WinHeld);
        Assert.False(a.Press(inside: false, 1040));
        Assert.Equal(UserAct.KeyChord, a.Act);
        Assert.Equal(1040, a.LastSeen);
        var b = new UserActs(0);
        b.Key(0x5B, true, false, false, 1); b.Key(0x5B, false, false, false, 2);
        Assert.False(b.WinHeld, "let go");
    }

    [Fact]
    public void Input_the_watch_never_saw_counts_also_when_the_clock_wraps()
    {
        Assert.True(FrontHold.Unseen(1200, 1000, 1000));
        Assert.False(FrontHold.Unseen(1200, 1000, 1190));
        Assert.False(FrontHold.Unseen(990, 1000, 1000), "the press that opened it");
        Assert.True(FrontHold.Unseen(int.MinValue + 100, int.MaxValue - 10, int.MaxValue - 10));
    }

    [Fact]
    public void The_log_line_says_why_and_when_and_which_ask()
    {
        Assert.Contains("no click or key", FrontHold.Words(Seen(ms: 93.4), 1));
        Assert.Contains("93 ms after the open", FrontHold.Words(Seen(ms: 93.4), 1));
        Assert.Contains("2 of 4", FrontHold.Words(Seen(had: false), 2));
    }
}
