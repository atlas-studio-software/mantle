using Mantle.Core.Features.Launcher;
using Xunit;

namespace Mantle.Core.Tests.Features.Launcher;

public class FrontHoldTests
{
    static FrontSeen Seen(double ms = 90, FrontIs front = FrontIs.Other, UserAct act = UserAct.None, bool had = true, int asks = 0, bool full = false, double? lost = null) => new(ms, front, act, had, asks, full, lost ?? ms);

    [Fact]
    public void A_front_lost_right_after_the_open_with_nothing_done_is_asked_for_again_and_only_so_often()
    {
        for (int asks = 0; asks < FrontHold.MaxAsks; asks++) Assert.Equal(FrontDo.Ask, FrontHold.Decide(Seen(asks: asks)));
        Assert.Equal(FrontDo.Close, FrontHold.Decide(Seen(asks: FrontHold.MaxAsks)));   // an app that insists keeps the front
        Assert.Equal(FrontDo.Ask, FrontHold.Decide(Seen(ms: FrontHold.HoldMs - 1, lost: 90)));
        Assert.Equal(FrontDo.Close, FrontHold.Decide(Seen(ms: FrontHold.HoldMs, lost: 90)));   // later a lost front closes it, as ever
    }

    [Fact]
    public void A_front_lost_later_than_an_app_takes_it_back_is_the_users_wish_also_with_no_key_seen()
    {
        Assert.Equal(FrontDo.Ask, FrontHold.Decide(Seen(ms: 399)));
        Assert.Equal(FrontDo.Close, FrontHold.Decide(Seen(ms: 400)));
        Assert.Equal(FrontDo.Close, FrontHold.Decide(Seen(ms: 748)));                     // a click whose button something else had read
        Assert.Equal(FrontDo.Ask, FrontHold.Decide(Seen(ms: 450, lost: 399, asks: 1)));   // it is when it was lost that counts, not when it is looked at
        Assert.Equal(FrontDo.Ask, FrontHold.Decide(Seen(ms: 900, had: false)));           // one that never had the front lost nothing
        Assert.Equal(FrontDo.LookAgain, FrontHold.Decide(Seen(ms: 700, act: UserAct.WinKey)));   // a second tap still closes it by itself
    }

    [Fact]
    public void Anything_the_user_did_closes_it_also_in_the_first_ms()
    {
        foreach (var act in new[] { UserAct.Click, UserAct.Escape, UserAct.KeyChord, UserAct.OtherKey })
            foreach (bool had in new[] { true, false })
                Assert.Equal(FrontDo.Close, FrontHold.Decide(Seen(ms: 1, act: act, had: had)));
    }

    [Fact]
    public void A_second_Win_tap_is_left_to_close_it_by_itself()
    {
        Assert.Equal(FrontDo.LookAgain, FrontHold.Decide(Seen(act: UserAct.WinKey)));   // closing it at the press would open it again at the release
        Assert.Equal(FrontDo.Close, FrontHold.Decide(Seen(ms: FrontHold.HoldMs, act: UserAct.WinKey)));
        Assert.Equal(FrontDo.Close, FrontHold.Decide(Seen(act: UserAct.KeyChord)));   // Win+E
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
        Assert.Equal(FrontDo.Ask, FrontHold.Decide(Seen(ms: FrontHold.HoldMs / 2, front: FrontIs.Nobody, lost: 90)));
        Assert.Equal(FrontDo.Close, FrontHold.Decide(Seen(front: FrontIs.Mantle)));   // another panel of Mantle's took its place
        Assert.Equal(FrontDo.Ask, FrontHold.Decide(Seen(front: FrontIs.Mantle, had: false)));   // opened over one of Mantle's own windows
    }

    static UserAct Did(params int[] keys)
    {
        var pressed = new bool[0xFF];
        foreach (int vk in keys) pressed[vk] = true;
        return FrontHold.Act(false, pressed);
    }

    [Fact]
    public void Typing_is_no_wish_to_leave_and_every_chord_is()
    {
        Assert.Equal(UserAct.None, Did());
        foreach (int vk in new[] { 0x41, 0x35, 0x20, 0x08, 0x27, 0xBA, 0x10, 0xA2, 0xE8 }) Assert.Equal(UserAct.None, Did(vk));
        Assert.Equal(UserAct.None, Did(0x11, 0xA2, 0x56));                  // Ctrl+V into the line
        Assert.Equal(UserAct.KeyChord, Did(0x12, 0xA4));                   // Alt alone is the start of Alt+Tab
        Assert.Equal(UserAct.KeyChord, Did(0x12, 0xA4, 0x09));
        Assert.Equal(UserAct.Escape, Did(0x1B));
        Assert.Equal(UserAct.Escape, Did(0x11, 0xA2, 0x1B));               // Ctrl+Esc
        Assert.Equal(UserAct.OtherKey, Did(0x0D));                         // Enter in another app
        Assert.Equal(UserAct.WinKey, Did(0x5B));
        Assert.Equal(UserAct.WinKey, Did(0x5B, 0xE8));                     // Mantle's own masking key is no second key
        Assert.Equal(UserAct.KeyChord, Did(0x5B, 0x45));                   // Win+E
        Assert.Equal(UserAct.KeyChord, Did(0x5B, 0x1B));
    }

    [Fact]
    public void A_click_outside_comes_first_and_the_buttons_themselves_are_no_keys()
    {
        Assert.Equal(UserAct.Click, FrontHold.Act(true, new bool[0xFF]));
        foreach (int vk in new[] { 1, 2, 4, 5, 6 }) { Assert.True(FrontHold.IsButton(vk)); Assert.Equal(UserAct.None, Did(vk)); }
        Assert.False(FrontHold.IsButton(3));
    }

    [Fact]
    public void The_log_line_says_why_and_when_and_which_ask()
    {
        Assert.Contains("no click or key", FrontHold.Words(Seen(ms: 93.4), 1));
        Assert.Contains("93 ms after the open", FrontHold.Words(Seen(ms: 93.4), 1));
        Assert.Contains("2 of 4", FrontHold.Words(Seen(had: false), 2));
    }
}
