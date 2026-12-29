using System.Linq;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Timer;

/// <summary>
/// The timer the way a person uses it (TIMER-*): its cell and menu on the top bar, a length typed in Custom… (a bad one
/// keeps the box and says why), and a three second timer that ends in the done pop-up, whose four buttons are each pressed.
/// A --test run plays no sound; the log says it would have.
/// </summary>
[TestClass]
public class TimerTests
{
    /// A second press this soon after the first is taken for a double click and does nothing (300 ms, TIMER-016).
    const int Again = 500;

    /// Types a length in Custom… and presses Enter. A real click on the box gives the bar the keyboard.
    static void Custom(ToolRig rig, string length)
    {
        rig.OpenTimerMenu();
        rig.Pick("Custom…");
        Type(rig, length);
    }

    static void Type(ToolRig rig, string length)
    {
        var box = rig.Find(rig.Bar, "topbar.menu.namebox");
        var r = box.BoundingRectangle;
        Mouse.Click(new System.Drawing.Point(r.Left + r.Width / 2, r.Top + r.Height / 2));
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == rig.BarHwnd, 4000), "a click on the length box did not give the bar the keyboard: " + Win32.Title(Win32.GetForegroundWindow()));
        rig.Find(rig.Bar, "topbar.menu.namebox").AsTextBox().Text = "";
        Keyboard.Type(length);
        Assert.IsTrue(Host.Until(() => ToolRig.Peek(rig.Bar, "topbar.menu.namebox")?.AsTextBox().Text == length, 3000), "the length box did not take the typed keys:\n" + rig.Tail());
        Keyboard.Type(VirtualKeyShort.RETURN);
    }

    [TestMethod]
    public void The_cell_and_its_menu_run_a_timer_and_a_stopwatch()
    {
        using var rig = ToolRig.Launch("timer-menu");
        Assert.AreEqual("Timer and stopwatch", rig.Find(rig.Bar, "topbar.tool.timer").Name, "nothing runs, so the button is the plain one");

        rig.OpenTimerMenu();
        CollectionAssert.AreEqual(new[] { "5 minutes", "15 minutes", "25 minutes", "50 minutes", "Custom…", "Stopwatch" }, rig.Rows(), "the idle menu: " + string.Join(" | ", rig.Rows()));
        Host.Screenshot("timer-menu-idle");
        rig.Pick("25 minutes");
        rig.Says("timer: a 25 min timer started", "25 minutes started nothing");
        rig.NameIs(rig.Bar, "topbar.tool.timer", n => n.Contains(" timer · ends ", StringComparison.Ordinal), "the bar does not show the timer");
        Assert.IsTrue(Host.Until(() => ToolRig.Peek(rig.Bar, "topbar.menu.0") == null, 3000), "the menu stayed open after a pick");

        rig.OpenTimerMenu();
        Host.Screenshot("timer-menu-running");
        rig.Pick("Pause");
        rig.Says("timer: paused the ", "Pause did not pause");
        rig.NameIs(rig.Bar, "topbar.tool.timer", n => n.Contains("paused with 2", StringComparison.Ordinal), "the bar does not say it is paused");

        rig.OpenTimerMenu();
        rig.Pick("Add 5 minutes");
        rig.Says("timer: added 5 min", "Add 5 minutes added nothing");
        rig.OpenTimerMenu();
        rig.Pick("Resume");
        rig.Says("timer: resumed the ", "Resume did not resume");
        rig.NameIs(rig.Bar, "topbar.tool.timer", n => n.Contains(" timer · ends ", StringComparison.Ordinal), "the bar still says paused");

        // cancelling asks first: the row's own words change, and only the second press cancels
        rig.OpenTimerMenu();
        rig.Pick("Cancel timer");
        var ask = rig.Row("Click again to cancel the timer");
        Assert.IsFalse(rig.Log.Contains("timer: cancelled the ", StringComparison.Ordinal), "the first press on Cancel timer already cancelled it");
        Thread.Sleep(Again);
        ask.AsButton().Invoke();
        rig.Says("timer: cancelled the ", "the second press did not cancel");
        rig.NameIs(rig.Bar, "topbar.tool.timer", n => n == "Timer and stopwatch", "the bar still shows the cancelled timer");

        rig.OpenTimerMenu();
        rig.Pick("Stopwatch");
        rig.Says("timer: a stopwatch started", "the stopwatch did not start");
        rig.NameIs(rig.Bar, "topbar.tool.timer", n => n.StartsWith("Stopwatch · 0:0", StringComparison.Ordinal), "the bar does not count the stopwatch");
        rig.OpenTimerMenu();
        CollectionAssert.AreEqual(new[] { "Pause", "Reset to 0:00", "Stop stopwatch", "Start a timer" }, rig.Rows(), "the stopwatch menu: " + string.Join(" | ", rig.Rows()));
        Host.Screenshot("timer-menu-stopwatch");
        rig.Pick("Stop stopwatch");
        Thread.Sleep(Again);
        rig.Pick("Click again to stop the stopwatch");
        rig.NameIs(rig.Bar, "topbar.tool.timer", n => n == "Timer and stopwatch", "the bar still shows the stopped stopwatch");
    }

    [TestMethod]
    public void A_typed_length_that_is_no_time_keeps_the_box_and_says_why()
    {
        using var rig = ToolRig.Launch("timer-custom");
        Custom(rig, "soon");
        rig.NameIs(rig.Bar, "topbar.menu.0.info", n => n == "Type minutes (12) or hours:minutes (1:30)", "a length that is no time gives no reason");
        Assert.IsNotNull(ToolRig.Peek(rig.Bar, "topbar.menu.namebox"), "the box closed on a bad length");
        Host.Screenshot("timer-custom-refused");
        Type(rig, "1:30");
        rig.NameIs(rig.Bar, "topbar.tool.timer", n => n.Contains(" timer · ends ", StringComparison.Ordinal), "1:30 started no timer");
        Assert.IsTrue(Host.Until(() => ToolRig.Peek(rig.Bar, "topbar.menu.0") == null, 3000), "the menu stayed open after a good length");
    }

    [TestMethod]
    public void A_short_timer_ends_in_the_pop_up_and_each_of_its_buttons_works()
    {
        using var rig = ToolRig.Launch("timer-done");
        Assert.AreEqual(IntPtr.Zero, rig.Window(ToolRig.ToastTitle), "there is a banner window before any timer ended");
        Custom(rig, "3s");
        rig.Says("timer: a 3 s timer started", "3s started no timer");

        // Restart: the same three seconds again, and so a second pop-up
        var pop = Popped(rig, 1);
        Assert.AreEqual("Timer done: 3 s", rig.Find(pop, "title--1").Name);
        string body = rig.Find(pop, "body--1").Name;
        StringAssert.StartsWith(body, "Ended at ");
        CollectionAssert.AreEquivalent(new[] { "+1 min", "+5 min", "Restart", "Dismiss" },
            new[] { "snooze-1", "snooze-5", "again", "dismiss" }.Select(a => rig.Find(pop, "act--1-" + a).Name).ToList());
        IntPtr hwnd = rig.Window(ToolRig.ToastTitle);
        Assert.IsTrue((GetWindowLongPtrW(hwnd, -20).ToInt64() & 0x08000000) != 0, "the pop-up can take the keyboard (no WS_EX_NOACTIVATE)");
        Assert.AreNotEqual(hwnd, Win32.GetForegroundWindow(), "the pop-up took the keyboard");
        rig.Says("muted in --test", "a finished timer asked for no sound");
        Host.Screenshot("timer-done");
        Answer(rig, pop, 1, "again");
        // TimerEngine says a restart in its own words ("again: a 3 s timer started"), so it is no second plain start
        rig.Says("timer: again: a 3 s timer started", "Restart did not start the same timer again");
        Assert.AreEqual(1, rig.Count("timer: again: a 3 s timer started"), "one press on Restart started more than one timer:\n" + rig.Tail());
        Assert.AreEqual(1, rig.Count("timer: a 3 s timer started"), "Restart also started a new timer of its own:\n" + rig.Tail());

        // +5 min and +1 min run on from here
        pop = Popped(rig, 2);
        Answer(rig, pop, 2, "snooze-5");
        rig.NameIs(rig.Bar, "topbar.tool.timer", n => n.Contains(" timer · ends ", StringComparison.Ordinal), "+5 min started no timer");
        rig.OpenTimerMenu();
        rig.Pick("Pause");
        rig.NameIs(rig.Bar, "topbar.tool.timer", n => n.Contains("paused with 4:", StringComparison.Ordinal) || n.Contains("paused with 5:00", StringComparison.Ordinal), "+5 min is not five minutes");

        Custom3(rig);
        pop = Popped(rig, 3);
        Answer(rig, pop, 3, "snooze-1");
        rig.NameIs(rig.Bar, "topbar.tool.timer", n => n.Contains(" timer · ends ", StringComparison.Ordinal), "+1 min started no timer");
        rig.OpenTimerMenu();
        rig.Pick("Pause");
        rig.NameIs(rig.Bar, "topbar.tool.timer", n => n.Contains("paused with 0:", StringComparison.Ordinal) || n.Contains("paused with 1:00", StringComparison.Ordinal), "+1 min is not one minute");

        Custom3(rig);
        pop = Popped(rig, 4);
        Answer(rig, pop, 4, "dismiss");
        rig.Says("timer: the done pop-up was dismissed", "Dismiss did not reach the timer");
        rig.NameIs(rig.Bar, "topbar.tool.timer", n => n == "Timer and stopwatch", "the bar still says something after Dismiss");
    }

    /// A paused timer has no Custom… in its menu, so it is cancelled first.
    static void Custom3(ToolRig rig)
    {
        rig.OpenTimerMenu();
        rig.Pick("Cancel timer");
        Thread.Sleep(Again);
        rig.Pick("Click again to cancel the timer");
        rig.NameIs(rig.Bar, "topbar.tool.timer", n => n == "Timer and stopwatch", "the paused timer was not cancelled");
        Custom(rig, "3s");
    }

    /// The nth pop-up, on the screen. A timer's pop-ups all have the id -1 (OwnBanners keeps one per key), so they are counted.
    static AutomationElement Popped(ToolRig rig, int n)
    {
        Assert.IsTrue(Host.Until(() => rig.Count("toasts: card -1 arrived (Mantle's own") >= n, 12000), $"pop-up {n} never came:\n{rig.Tail()}");
        Assert.IsTrue(Host.Until(() => rig.Shown(ToolRig.ToastTitle), 4000), $"the window of pop-up {n} is not on the screen:\n{rig.Tail()}");
        var win = Host.Uia.FromHandle(rig.Window(ToolRig.ToastTitle));
        rig.Find(win, "toast--1");
        return win;
    }

    /// Presses one of its buttons; the pop-up leaves.
    static void Answer(ToolRig rig, AutomationElement pop, int n, string action)
    {
        rig.Press(pop, "act--1-" + action);
        rig.Says($"toasts: card -1: \"{action}\" answered ok=true", $"\"{action}\" was not answered");
        Assert.IsTrue(Host.Until(() => rig.Count("toasts: card -1 left (") >= n, 8000), $"pop-up {n} stayed after \"{action}\":\n{rig.Tail()}");
    }

    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtrW(IntPtr h, int i);
}
