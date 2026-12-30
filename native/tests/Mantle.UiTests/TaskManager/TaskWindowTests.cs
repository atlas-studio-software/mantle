using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Files;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TaskManager;

/// <summary>The task manager's window: its header, rail, search, commands, menus and questions (files-taskmgr.md, TM-001..090).</summary>
[TestClass]
public class TaskWindowTests
{
    [TestMethod]
    [DataRow("dark")]
    [DataRow("light")]
    public void It_opens_on_Processes_with_its_header_and_closes_from_its_button(string theme)
    {
        using var r = new TaskRun("open-" + theme, theme);
        foreach (var id in new[] { "taskmgr.rail", "taskmgr.rail.processes", "taskmgr.rail.settings", "taskmgr.find", "taskmgr.minimise", "taskmgr.maximise", "taskmgr.close", "taskmgr.count", "taskmgr.windows" })
            Assert.IsTrue(r.Has(id), "no " + id + "; ids: " + string.Join(", ", r.Ids()));
        Assert.AreEqual("open", TaskRun.Status(r.El("taskmgr.rail.processes")), "the rail does not say which page is open");
        r.Shot("processes-" + theme);
        Corners(r, theme);
        // TaskRun.Front saw Windows give this window the keyboard; this is where in the window it went
        r.Until(() => r.Log().Contains("the keys are on taskmgr.list"), "the first list did not get the keyboard when it came");

        r.Click("taskmgr.maximise");
        r.Until(() => TaskRun.NameOf(r.Try("taskmgr.maximise")) == "Restore", "the window did not grow");
        r.Click("taskmgr.maximise");
        r.Until(() => TaskRun.NameOf(r.Try("taskmgr.maximise")) == "Maximise", "the window did not go back");
        r.Click("taskmgr.close");
        Assert.IsTrue(Host.Until(() => !r.Up(), 5000), "the window stayed after its close button");
        r.Open();                                                             // and it comes back
    }

    /// Outside the island's round corners there is nothing of the window's own: no white corner on a dark theme (step 90). Only
    /// dark, and a PC with something white behind the window says nothing either way, so that is read next to the window first.
    static void Corners(TaskRun r, string theme)
    {
        if (theme != "dark") return;
        var b = r.Win.BoundingRectangle;
        using var bmp = new System.Drawing.Bitmap(b.Width + 24, b.Height + 24);
        using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(b.Left - 12, b.Top - 12, 0, 0, bmp.Size);
        var white = System.Drawing.Color.White.ToArgb();
        int l = 12, t = 12, rt = 12 + b.Width - 1, bt = 12 + b.Height - 1;
        foreach (var (where, x, y, ox, oy) in new[] { ("top left", l, t, 0, 0), ("top right", rt, t, bmp.Width - 1, 0), ("bottom left", l, bt, 0, bmp.Height - 1), ("bottom right", rt, bt, bmp.Width - 1, bmp.Height - 1) })
            if (bmp.GetPixel(ox, oy).ToArgb() != white)
                Assert.AreNotEqual(white, bmp.GetPixel(x, y).ToArgb(), $"the window's {where} corner is white outside the island");
    }

    [TestMethod]
    public void The_rail_goes_to_a_page_folds_by_hand_and_when_the_window_is_narrow()
    {
        using var r = new TaskRun("rail");
        int wide = r.El("taskmgr.rail").BoundingRectangle.Width;
        r.Click("taskmgr.rail.settings");
        r.Until(() => r.On("settings") && r.Has("taskmgr.settings"), "the rail did not open Settings");
        r.Key(VirtualKeyShort.UP);                                            // the keys walk the rail and Enter opens
        r.Until(() => r.FocusedId().StartsWith("taskmgr.rail.") && r.FocusedId() != "taskmgr.rail.settings", "Up did not walk the rail");
        r.Key(VirtualKeyShort.RETURN);
        r.Until(() => !r.On("settings"), "Enter did not open the page the keys are on");

        r.Click("taskmgr.rail.toggle");
        r.Until(() => r.El("taskmgr.rail").BoundingRectangle.Width < wide / 2, "the rail did not fold to its icons");
        r.Click("taskmgr.rail.toggle");
        r.Until(() => r.El("taskmgr.rail").BoundingRectangle.Width == wide, "the rail did not open again");

        r.Resize(620, 460);
        r.Until(() => r.El("taskmgr.rail").BoundingRectangle.Width < wide / 2, "a narrow window kept the wide rail");
        Assert.IsTrue(r.Win.BoundingRectangle.Contains(r.El("taskmgr.rail.settings").BoundingRectangle), "Settings is cut off in a short window");
        r.Shot("narrow");
        r.Resize(200, 200);
        int pct = FrameProbe.PrimaryScale();
        var b = r.Win.BoundingRectangle;
        Assert.IsTrue(b.Width >= 560 * pct / 100 - 2 && b.Height >= 420 * pct / 100 - 2, $"the window went under its smallest size: {b.Width} x {b.Height}");
    }

    [TestMethod]
    public void Search_filters_says_when_nothing_matches_and_Esc_clears_it()
    {
        using var fixture = new Host.Fixture("synthetic task", 40, 40, Host.Fixture.Native);
        using var r = new TaskRun("search");
        int all = r.Rows().Count;
        r.Search("Mantle.UiFixture");
        r.Until(() => r.Rows().Count is > 0 and < 4 && r.Rows().Count < all, "the search did not narrow the list");
        r.Key(VirtualKeyShort.DOWN);
        r.Until(() => r.Picked() != null, "Down in the box did not choose the first match");

        r.Search("zzz-no-such-thing-zzz");
        r.Until(() => r.Has("taskmgr.nomatch.clear") && r.Rows().Count == 0, "nothing says that nothing matches");
        r.Shot("no-match");
        r.Click("taskmgr.nomatch.clear");
        r.Until(() => r.Rows().Count > 3 && r.El("taskmgr.find").AsTextBox().Text == "", "Clear did not bring the list back");

        r.Search("mantle");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.El("taskmgr.find").AsTextBox().Text == "" && r.Rows().Count > 3, "Esc did not clear the search");
        r.Pick(0);
        r.Key(VirtualKeyShort.KEY_F, TaskRun.Ctrl);
        r.Until(() => r.FocusedId() == "taskmgr.find", "Ctrl+F did not go to the search box");
    }

    [TestMethod]
    public void A_row_menu_opens_under_the_pointer_walks_by_key_and_gives_the_keys_back()
    {
        using var r = new TaskRun("menu");
        r.Pick(1);
        Mouse.RightClick(TaskRun.On(r.Picked()!));
        var menu = r.El("taskmgr.menu");
        Assert.IsTrue(menu.FindAllDescendants().Length > 5, "the menu is nearly empty");
        r.Shot("row-menu");
        r.Key(VirtualKeyShort.DOWN);
        r.Until(() => r.FocusedId().StartsWith("taskmgr.menu."), "Down did not light a line");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Try("taskmgr.menu") == null, "Esc did not close the menu");
        r.Until(() => r.FocusedId() == "taskmgr.list", "the keys did not go back to the list");

        r.Key(VirtualKeyShort.F10, TaskRun.Shift);                            // the same menu, from the keyboard
        r.El("taskmgr.menu");
        Mouse.Click(TaskRun.Mid(r.El("taskmgr.title")));
        r.Until(() => r.Try("taskmgr.menu") == null, "a click outside did not close the menu");
    }

    [TestMethod]
    public void Run_new_task_asks_for_a_line_holds_the_keys_and_Esc_starts_nothing()
    {
        using var r = new TaskRun("run");
        r.Pick(0);
        r.Click("taskmgr.cmd.run");                                           // no key for it, as in Electron's
        var ask = r.El("taskmgr.ask");
        Assert.AreEqual("Create new task", TaskRun.NameOf(ask));
        r.Until(() => r.FocusedId() == "taskmgr.run.line", "the box does not have the keyboard");
        r.Shot("run");
        r.Resize(200, 200);                                                   // its smallest size: the whole question still fits
        r.Until(() => r.Win.BoundingRectangle.Contains(ask.BoundingRectangle) && ask.BoundingRectangle.Contains(r.El("taskmgr.ask.ok").BoundingRectangle),
            "the question does not fit the smallest window");
        r.Shot("run-smallest");
        r.Until(() => !r.El("taskmgr.ask.ok").IsEnabled, "OK can be pressed with nothing typed");
        Keyboard.Type("synthetic");
        r.Until(() => r.El("taskmgr.ask.ok").IsEnabled, "OK stayed off with a line typed");
        for (int i = 0; i < 12; i++)
        {
            r.Key(VirtualKeyShort.TAB);
            var on = r.FocusedId();
            Assert.IsTrue(on.StartsWith("taskmgr.run.") || on.StartsWith("taskmgr.ask"), "Tab left the question for \"" + on + "\"");
        }
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Try("taskmgr.ask") == null, "Esc did not close it");
        r.Until(() => r.FocusedId() == "taskmgr.list", "the keys did not go back to the list");
        var was = r.Picked() is { } p ? TaskRun.NameOf(p) : "";
        r.Key(VirtualKeyShort.DOWN);
        r.Until(() => r.Picked() is { } n && TaskRun.NameOf(n) != was, "Down did not go on from the row that was chosen");
    }

    [TestMethod]
    public void Enter_straight_after_typing_runs_the_whole_line()
    {
        const string line = "synthetic-line";                                 // a test Mantle only says what it would run, and keeps the line
        using var r = new TaskRun("run-enter");
        r.Pick(0);
        r.Click("taskmgr.cmd.run");
        r.Until(() => r.FocusedId() == "taskmgr.run.line", "the box does not have the keyboard");
        Keyboard.Type(line);
        Keyboard.Press(VirtualKeyShort.RETURN);                               // no wait in between: XAML has not told of the last letters yet
        Keyboard.Release(VirtualKeyShort.RETURN);
        r.Until(() => r.Try("taskmgr.ask") == null, () => "Enter did not run the line; the question says \"" + r.Text("taskmgr.run.why") + "\"");
        r.Click("taskmgr.cmd.run");
        r.Until(() => r.Try("taskmgr.run.line")?.AsTextBox().Text == line, () => "the line that ran is \"" + r.Try("taskmgr.run.line")?.AsTextBox().Text + "\"");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Try("taskmgr.ask") == null, "Esc did not close it");
    }

    [TestMethod]
    public void It_opens_1000_by_700_with_its_own_icon_and_comes_back_where_it_was_left()
    {
        using var r = new TaskRun("place");
        int pct = FrameProbe.PrimaryScale();
        var first = r.Win.BoundingRectangle;
        var work = Host.Uia.GetDesktop().BoundingRectangle;
        Assert.IsTrue(Math.Abs(first.Width - 1000 * pct / 100) <= 20 || first.Width >= work.Width - 60, $"it opened {first.Width} wide");
        Assert.IsTrue(Math.Abs(first.Height - 700 * pct / 100) <= 20 || first.Height >= work.Height - 160, $"it opened {first.Height} high");
        Assert.IsFalse(r.Has("taskmgr.note.icon"), "the window's own icon is not in the app's folder");
        r.Resize(720 * pct / 100, 520 * pct / 100);
        Thread.Sleep(1200);                                                   // the place is saved a moment after the last change
        var left = r.Win.BoundingRectangle;
        r.Click("taskmgr.close");
        Assert.IsTrue(Host.Until(() => !r.Up(), 5000), "the window stayed after its close button");
        r.Open();
        var back = r.Win.BoundingRectangle;
        Assert.IsTrue(Math.Abs(back.X - left.X) <= 2 && Math.Abs(back.Y - left.Y) <= 2 && Math.Abs(back.Width - left.Width) <= 2 && Math.Abs(back.Height - left.Height) <= 2,
            $"it came back at {back}, not {left}");
    }

    [TestMethod]
    public void The_theme_changes_in_the_open_window()
    {
        using var r = new TaskRun("theme", "light");
        r.Second("--test-theme=dark");
        Host.LogContains(r.Log, "taskmgr: theme dark", "the window did not follow the theme", 8000);
        r.Shot("theme-dark");
        r.Second("--test-theme=light");
        Host.LogContains(r.Log, "taskmgr: theme light", "the window did not follow the theme back", 8000);
        Assert.IsTrue(r.Rows().Count > 3, "the list went with the theme");
    }
}
