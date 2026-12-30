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

    // ---- the cell itself (TIMER-003, 004, 006, 007, 009) -------------------------------------------------------------------

    /// The time stands in a field of a fixed width, so the strip does not twitch as it counts; paused it changes its glyph and
    /// stands still, its time as strong as before (the look contract: no paler ink on the bare bar, a state is shown by
    /// content, never by dimming); Esc and a second press close the menu. Esc asks for the app before to have the keyboard again;
    /// a --test run stops at the asking (TOP-077 is live only, and the app on this bar is made up), the giving is
    /// TopBarMenuCommandsTests' in the Core tests.
    [TestMethod]
    public void The_cell_keeps_its_width_as_it_counts_and_changes_its_glyph_when_paused()
    {
        using var rig = ToolRig.Launch("timer-cell");
        using var front = new Host.Fixture("Notes - Harbor", 300, 300, Host.Fixture.Native);
        Assert.IsTrue(ZOrder.Foreground(front.Hwnd), "the test's own app could not be put in front");
        double s = Win32.GetDpiForWindow(rig.BarHwnd) / 96.0;

        // a real click opens the menu, Esc closes it and asks for the keyboard to go back; then open and closed by the button alone
        ClickOn(rig, "topbar.tool.timer");
        rig.Find(rig.Bar, "topbar.menu.0");
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == rig.BarHwnd, 4000), "the open menu has no keyboard, so Esc could not reach it");
        FrameProbe.Tap(0x1B);
        Assert.IsTrue(Host.Until(() => ToolRig.Peek(rig.Bar, "topbar.menu.0") == null, 3000), "Esc left the menu open:\n" + rig.Tail());
        rig.Says("topbar: menu closed (Escape; refocus yes)", "Esc did not ask for the app before to have the keyboard again");
        Thread.Sleep(Again);
        ClickOn(rig, "topbar.tool.timer");
        rig.Find(rig.Bar, "topbar.menu.0");
        Thread.Sleep(Again);
        ClickOn(rig, "topbar.tool.timer");
        Assert.IsTrue(Host.Until(() => ToolRig.Peek(rig.Bar, "topbar.menu.0") == null, 3000), "a second press on the button left the menu open:\n" + rig.Tail());

        rig.OpenTimerMenu();
        rig.Pick("5 minutes");
        rig.NameIs(rig.Bar, "topbar.tool.timer", n => n.Contains(" timer · ends ", StringComparison.Ordinal), "the bar does not show the timer");
        FrameProbe.MoveTo(400, 500);
        // 4:59, 4:58 … 4:51: every digit but a few passes, 1 among them, the narrow one
        var seen = new List<(int Left, int Width, string Ink)>();
        for (int i = 0; i < 10; i++) { var (r, ink) = Cell(rig); seen.Add((r.Left, r.Width, ink)); Thread.Sleep(900); }
        Assert.IsTrue(seen.Select(x => x.Ink).Distinct().Count() >= 5, "the drawn time does not count: " + seen.Select(x => x.Ink).Distinct().Count() + " pictures in 9 s");
        Assert.AreEqual(1, seen.Select(x => (x.Left, x.Width)).Distinct().Count(), "the cell moves as the time counts: " + string.Join(" ", seen.Select(x => $"{x.Left}+{x.Width}").Distinct()));
        Assert.IsTrue(seen[0].Width >= (13 + 5 + 4.6 * 6) * s, $"the cell has no room for its glyph and 4.6 digits ({seen[0].Width} px at {s:0.##})");

        // paused: another glyph, and a time that stands still in the same full ink
        var run = Cell(rig).Rect;
        var glyph = new System.Drawing.Rectangle(run.Left, run.Top, run.Width / 3, run.Height);
        var digits = new System.Drawing.Rectangle(run.Left + run.Width * 2 / 5, run.Top, run.Width * 3 / 5, run.Height);
        byte[] glyphRun = Px(glyph);
        double inkRun = Darkest(digits);
        rig.OpenTimerMenu();
        rig.Pick("Pause");
        rig.NameIs(rig.Bar, "topbar.tool.timer", n => n.Contains("paused with 4:", StringComparison.Ordinal), "the bar does not say it is paused");
        FrameProbe.MoveTo(400, 500);
        Thread.Sleep(600);
        Assert.IsFalse(glyphRun.SequenceEqual(Px(glyph)), "a paused timer has the running one's glyph");
        double inkPaused = Darkest(digits);
        Assert.AreEqual(inkRun, inkPaused, 15, "the paused time is not drawn in the running one's full ink (darkest pixel, running then paused)");
        string still = Cell(rig).Ink;
        Thread.Sleep(2200);
        Assert.AreEqual(still, Cell(rig).Ink, "the paused time still counts");
        Host.Screenshot("timer-cell-paused");
    }

    /// Hidden, the strip redraws nothing; the peek has the time of now on it, not the one it was hidden with.
    [TestMethod]
    public void A_bar_that_was_hidden_peeks_with_the_right_time()
    {
        FrameProbe.CursorAway();
        using var rig = ToolRig.Launch("timer-hidden");
        rig.OpenTimerMenu();
        rig.Pick("5 minutes");
        rig.Says("timer: a 5 min timer started", "5 minutes started nothing");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        FrameProbe.CursorAway();
        rig.Second("--test-chord=Win+Alt+T");
        Assert.IsTrue(Host.Until(() => !Win32.IsWindowVisible(rig.BarHwnd), 6000), "Win+Alt+T did not hide the bar:\n" + rig.Tail());
        rig.Says("topbar: peek: watching the top edge", "the top edge is not watched");
        rig.Says("topbar: peek: first look: ", "the first look never came");
        Thread.Sleep(4000);

        FrameProbe.GetWindowRect(rig.BarHwnd, out var r);
        FrameProbe.SetCursorPos(r.Left + (r.Right - r.Left) / 2, r.Top);
        Assert.IsTrue(Host.Until(() => Win32.IsWindowVisible(rig.BarHwnd), 6000, 15), "the top edge did not peek the bar:\n" + rig.Tail());
        string text = CellText(rig);   // the first thing it says: read before the next tick could have put it right
        double left = 300 - clock.Elapsed.TotalSeconds;
        var p = text.Split(':');
        Assert.IsTrue(p.Length == 2 && int.TryParse(p[0], out _) && int.TryParse(p[1], out _), $"no time on the peeked bar: \"{text}\"");
        int shown = int.Parse(p[0]) * 60 + int.Parse(p[1]);
        Assert.IsTrue(Math.Abs(shown - left) <= 2.5, $"the peeked bar says {text} with {left:0.0} s left");
        // and it runs on
        Assert.IsTrue(Host.Until(() => CellText(rig) != text, 3000), "the time stands still on the peeked bar");
    }

    // ---- what the strip says when something did not work (TIMER-025, 027) ----------------------------------------------------

    /// The page of the banners cannot draw the done pop-up (switching the banners off does not stop it, Mantle's own cards come
    /// all the same): the strip says the timer is done. Then the timer is switched off: a pick in its menu is refused, and the strip says so.
    [TestMethod]
    public void A_pop_up_that_cannot_come_and_a_refused_pick_are_said_on_the_bar()
    {
        using var rig = ToolRig.Launch("timer-notes", env: new() { ["MANTLE_TEST_TOASTS_DRAWFAIL"] = "1" });
        Custom(rig, "3s");
        rig.Says("timer: a 3 s timer started", "3s started no timer");
        rig.Says("timer: done (3 s)", "the timer never ended", 8000);
        // in Mantle's first half minute a card has 30 s to come up (TimerFeature.DrawnAtStartMs)
        rig.Says("timer: the done pop-up failed (", "the done pop-up did not count as failed", 40000);
        Assert.IsFalse(rig.Shown(ToolRig.ToastTitle), "the pop-up is up after all");
        rig.NameIs(rig.Bar, "topbar.note", n => n == "Timer done: 3 s", "the strip does not say the timer is done");
        Host.Screenshot("timer-note-done");
        rig.OpenTimerMenu();
        Assert.IsTrue(Host.Until(() => rig.Bar.FindAllDescendants().Any(e => (e.Properties.Name.ValueOrDefault ?? "").StartsWith("Timer done: 3 s. Its pop-up did not show: ", StringComparison.Ordinal)), 4000), "the menu does not say why no pop-up came: " + string.Join(" | ", rig.Rows()));
        rig.Press(rig.Bar, "topbar.tool.timer");
        Assert.IsTrue(Host.Until(() => ToolRig.Peek(rig.Bar, "topbar.menu.0") == null, 3000), "the menu did not close");
        rig.Says("topbar: note cleared after 8 s", "the note never went", 12000);
        Assert.IsNull(ToolRig.Peek(rig.Bar, "topbar.note"), "the note is still drawn after it was cleared");
        Assert.AreEqual(1, rig.Count("topbar: note: Timer done"), "the finish was said more than once:\n" + rig.Tail());

        rig.Second("--test-tray=feature:timer");
        rig.Says("mantle: test-tray: feature:timer: chosen", "the tray has no row for the timer");
        Thread.Sleep(Again);
        rig.OpenTimerMenu();
        rig.Pick("5 minutes");
        rig.NameIs(rig.Bar, "topbar.note", n => n.StartsWith("Timer: ", StringComparison.Ordinal) && n.Length > "Timer: ".Length + 8, "the strip does not say that the pick was refused, and why");
        Console.WriteLine("a refused pick says: " + ToolRig.Peek(rig.Bar, "topbar.note")?.Name);
        Host.Screenshot("timer-note-refused");
    }

    // ---- the pop-up among other windows (TIMER-060, 061, 064, 068, 072, 073, 081) -------------------------------------------

    /// It comes over a window that is always on top and has the keyboard, in the corner of the banners, and the typing goes on;
    /// a click beside it is the other app's; Esc in that app takes it away.
    [TestMethod]
    public void The_pop_up_stands_over_everything_takes_no_key_and_goes_on_Esc_from_any_app()
    {
        using var rig = ToolRig.Launch("timer-over", more: "--test-popwatch");
        using var front = new Host.Fixture("Notes - Harbor", 300, 300, Host.Fixture.Native);
        Custom(rig, "3s");
        rig.Says("timer: a 3 s timer started", "3s started no timer");
        // the other app over the corner the card comes to, always on top, in front
        int sw = FrameProbe.ScreenW, sh = FrameProbe.ScreenH;
        Assert.IsTrue(SetWindowPos(front.Hwnd, new IntPtr(-1), sw / 2, sh / 3, sw / 2, sh * 2 / 3, 0x0040), "the test's own app could not be put on top");
        Assert.IsTrue(ZOrder.Foreground(front.Hwnd), "the test's own app could not be put in front");
        Assert.IsTrue(ZOrder.KeepOnTop(front.Hwnd), "the test's own app is not always on top");

        var pop = Popped(rig, 1);
        IntPtr hwnd = rig.Window(ToolRig.ToastTitle);
        Assert.IsTrue(Host.Until(() => ZOrder.IsTopmost(hwnd) && ZOrder.IsAbove(hwnd, front.Hwnd), 3000), "the pop-up is under the other app that is always on top:\n" + rig.Tail());
        Assert.AreEqual(front.Hwnd, Win32.GetForegroundWindow(), "the pop-up took the front");
        int keys = front.Keys.Length;
        FrameProbe.Tap(0x41);
        Assert.IsTrue(Host.Until(() => front.Keys.Length > keys, 3000), "typing does not go on in the app before");

        double s = Win32.GetDpiForWindow(hwnd) / 96.0;
        System.Drawing.Rectangle last = default;
        Assert.IsTrue(Host.Until(() => { var r = rig.Find(pop, "toast--1").BoundingRectangle; bool same = !r.IsEmpty && r == last; last = r; return same; }, 5000, 200), "the card does not come to rest");
        Assert.IsTrue(last.Right <= sw && last.Right > sw - 40 * s && last.Top > sh / 2 && last.Bottom <= sh && last.Bottom > sh - 160 * s, $"the card is not in the bottom right corner: {last} on {sw}x{sh}");
        Host.Screenshot("timer-over");

        // as drawn and as a reader walks it: Dismiss last, all of one height on one line
        string[] ids = ["act--1-snooze-1", "act--1-snooze-5", "act--1-again", "act--1-dismiss"];
        var rects = ids.Select(i => rig.Find(pop, i).BoundingRectangle).ToList();
        for (int i = 1; i < 4; i++) Assert.IsTrue(rects[i].Left >= rects[i - 1].Right, $"{ids[i]} is not after {ids[i - 1]}");
        Assert.AreEqual(1, rects.Select(r => (r.Top, r.Height)).Distinct().Count(), "the four buttons are not of one height on one line: " + string.Join(" ", rects));
        Assert.IsTrue(rects.All(last.Contains), "a button stands out of the card");
        CollectionAssert.AreEqual(ids, pop.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Button))
            .Select(b => b.Properties.AutomationId.ValueOrDefault ?? "").Where(i => i.StartsWith("act--1-", StringComparison.Ordinal)).ToArray(), "a reader walks the buttons in another order");

        // beside the card is the other app's
        ZOrder.Click(sw / 2 + 60, sh / 3 + 90);
        Thread.Sleep(700);
        Assert.IsNotNull(ToolRig.Peek(pop, "toast--1"), "a click outside took the pop-up away");
        Assert.AreEqual(0, rig.Count("toasts: card -1 left ("), "a click outside answered the pop-up:\n" + rig.Tail());
        Assert.AreEqual(front.Hwnd, Win32.GetForegroundWindow(), "the click beside the card did not land in the other app");

        FrameProbe.Tap(0x1B);
        rig.Says("timer: the done pop-up was dismissed (Esc)", "Esc in another app did not dismiss the timer");
        rig.Says("toasts: card -1 left (", "the card stayed after Esc");
    }

    // ---- reading the cell ----

    static void ClickOn(ToolRig rig, string id)
    {
        var r = rig.Find(rig.Bar, id).BoundingRectangle;
        ZOrder.Click(r.Left + r.Width / 2, r.Top + r.Height / 2);
    }

    static byte[] Px(System.Drawing.Rectangle r) => Win32.Grab(r.Left, r.Top, r.Width, r.Height);

    static (System.Drawing.Rectangle Rect, string Ink) Cell(ToolRig rig)
    {
        var r = rig.Find(rig.Bar, "topbar.tool.timer").BoundingRectangle;
        return (r, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Px(r))));
    }

    /// The darkest pixel's brightness (the light theme's ink on its pale strip).
    static double Darkest(System.Drawing.Rectangle r)
    {
        byte[] b = Px(r);
        double min = 255;
        for (int i = 0; i + 3 < b.Length; i += 4) min = Math.Min(min, 0.114 * b[i] + 0.587 * b[i + 1] + 0.299 * b[i + 2]);
        return min;
    }

    /// The words drawn in the cell, not the button's name.
    static string CellText(ToolRig rig) => rig.Find(rig.Bar, "topbar.tool.timer").FindFirstDescendant(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Text))?.Name ?? "";

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);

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
