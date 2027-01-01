using Mantle.Core.Features.Launcher;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Core.Tests.Features.Launcher;

[TestClass]
public class FrontHoldTests
{
    static FrontSeen Seen(double ms = 90, FrontIs front = FrontIs.Other, UserAct act = UserAct.None, bool had = true, int asks = 0, bool held = false, bool full = false) => new(ms, front, act, had, asks, held, full);

    [TestMethod]
    public void A_front_lost_right_after_the_open_with_nothing_done_is_asked_for_again_and_only_so_often()
    {
        for (int asks = 0; asks < FrontHold.MaxAsks; asks++) Assert.AreEqual(FrontDo.Ask, FrontHold.Decide(Seen(asks: asks)));
        Assert.AreEqual(FrontDo.Close, FrontHold.Decide(Seen(asks: FrontHold.MaxAsks)), "an app that insists keeps the front");
        Assert.AreEqual(FrontDo.Ask, FrontHold.Decide(Seen(ms: FrontHold.HoldMs - 1)));
        Assert.AreEqual(FrontDo.Close, FrontHold.Decide(Seen(ms: FrontHold.HoldMs)), "later a lost front closes it, as ever");
    }

    [TestMethod]
    public void Anything_the_user_did_closes_it_also_in_the_first_ms()
    {
        foreach (var act in new[] { UserAct.Click, UserAct.Escape, UserAct.KeyChord, UserAct.OtherKey, UserAct.Unseen, UserAct.WinKey })
            foreach (bool had in new[] { true, false })
                Assert.AreEqual(FrontDo.Close, FrontHold.Decide(Seen(ms: 1, act: act, had: had)), act + " " + had);
    }

    [TestMethod]
    public void A_second_Win_tap_is_left_to_close_it_by_itself()
    {
        Assert.AreEqual(FrontDo.LookAgain, FrontHold.Decide(Seen(act: UserAct.WinKey, held: true)), "closing it at the press would open it again at the release");
        Assert.AreEqual(FrontDo.Close, FrontHold.Decide(Seen(ms: FrontHold.HoldMs, act: UserAct.WinKey, held: true)));
        Assert.AreEqual(FrontDo.Close, FrontHold.Decide(Seen(act: UserAct.KeyChord, held: false)), "Win+E");
    }

    [TestMethod]
    public void A_refused_front_is_asked_for_within_the_same_limits_and_then_said()
    {
        Assert.AreEqual(FrontDo.Ask, FrontHold.Decide(Seen(ms: 2, had: false)));
        Assert.AreEqual(FrontDo.SayNoKeyboard, FrontHold.Decide(Seen(had: false, asks: FrontHold.MaxAsks)));
        Assert.AreEqual(FrontDo.SayNoKeyboard, FrontHold.Decide(Seen(ms: FrontHold.HoldMs, had: false, asks: 1)));
    }

    [TestMethod]
    public void A_full_screen_app_is_asked_once_and_never_fought()
    {
        Assert.AreEqual(FrontDo.Ask, FrontHold.Decide(Seen(had: false, full: true)));
        Assert.AreEqual(FrontDo.SayNoKeyboard, FrontHold.Decide(Seen(had: false, full: true, asks: 1)));
        Assert.AreEqual(FrontDo.Close, FrontHold.Decide(Seen(had: true, full: true)));
    }

    [TestMethod]
    public void In_front_it_stays_whatever_was_pressed_and_nobody_in_front_is_looked_at_again()
    {
        Assert.AreEqual(FrontDo.Keep, FrontHold.Decide(Seen(front: FrontIs.Ours, act: UserAct.Click)));
        Assert.AreEqual(FrontDo.LookAgain, FrontHold.Decide(Seen(front: FrontIs.Nobody)));
        Assert.AreEqual(FrontDo.Ask, FrontHold.Decide(Seen(ms: FrontHold.HoldMs / 2, front: FrontIs.Nobody)));
        Assert.AreEqual(FrontDo.Close, FrontHold.Decide(Seen(front: FrontIs.Mantle)), "another panel of Mantle's took its place");
    }

    [TestMethod]
    public void Typing_is_no_wish_to_leave_and_every_chord_is()
    {
        foreach (int vk in new[] { 0x41, 0x35, 0x20, 0x08, 0x27, 0xBA, 0x10, 0xA2, 0xA4, 0xFF }) Assert.AreEqual(UserAct.None, FrontHold.Key(vk, false, false, false), vk.ToString("X"));
        Assert.AreEqual(UserAct.KeyChord, FrontHold.Key(0x09, true, false, false), "Alt+Tab");
        Assert.AreEqual(UserAct.KeyChord, FrontHold.Key(0x1B, false, true, false), "Ctrl+Esc");
        Assert.AreEqual(UserAct.Escape, FrontHold.Key(0x1B, false, false, false));
        Assert.AreEqual(UserAct.WinKey, FrontHold.Key(0x5B, false, false, false));
        Assert.AreEqual(UserAct.OtherKey, FrontHold.Key(0x0D, false, false, false), "Enter in another app");
    }

    [TestMethod]
    public void The_first_act_stays_and_a_press_in_the_launcher_is_none()
    {
        var a = new UserActs(1000);
        Assert.IsFalse(a.Press(inside: true, 1010));
        Assert.AreEqual(UserAct.None, a.Act);
        Assert.IsTrue(a.Key(0x5B, true, false, false, 1020));
        Assert.IsTrue(a.WinHeld);
        Assert.IsTrue(a.Key(0x45, true, false, false, 1030), "Win+E is no tap");
        Assert.AreEqual(UserAct.KeyChord, a.Act);
        Assert.IsFalse(a.WinHeld);
        Assert.IsFalse(a.Press(inside: false, 1040));
        Assert.AreEqual(UserAct.KeyChord, a.Act);
        Assert.AreEqual(1040, a.LastSeen);
        var b = new UserActs(0);
        b.Key(0x5B, true, false, false, 1); b.Key(0x5B, false, false, false, 2);
        Assert.IsFalse(b.WinHeld, "let go");
    }

    [TestMethod]
    public void Input_the_watch_never_saw_counts_also_when_the_clock_wraps()
    {
        Assert.IsTrue(FrontHold.Unseen(1200, 1000, 1000));
        Assert.IsFalse(FrontHold.Unseen(1200, 1000, 1190));
        Assert.IsFalse(FrontHold.Unseen(990, 1000, 1000), "the press that opened it");
        Assert.IsTrue(FrontHold.Unseen(int.MinValue + 100, int.MaxValue - 10, int.MaxValue - 10));
    }

    [TestMethod]
    public void The_log_line_says_why_and_when_and_which_ask()
    {
        StringAssert.Contains(FrontHold.Words(Seen(ms: 93.4), 1), "no click or key");
        StringAssert.Contains(FrontHold.Words(Seen(ms: 93.4), 1), "93 ms after the open");
        StringAssert.Contains(FrontHold.Words(Seen(had: false), 2), "2 of 4");
    }
}
