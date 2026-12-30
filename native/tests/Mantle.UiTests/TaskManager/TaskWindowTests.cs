using System.Drawing;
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
        r.Until(() => r.Log().Contains("taskmgr: destroyed"), "the closed window was not taken down");
        Assert.IsFalse(r.Log().Contains("did not let go of its list"), "a page of the closed window kept its list" + r.Tail());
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

    [TestMethod]
    public void Ctrl_Tab_walks_all_the_pages_and_round_and_the_list_has_the_keys_after_it()
    {
        using var r = new TaskRun("pages");
        var pages = r.Ids().Where(i => i.StartsWith("taskmgr.rail.") && i != "taskmgr.rail.toggle").Select(i => i["taskmgr.rail.".Length..]).ToArray();
        Assert.AreEqual(9, pages.Length, "the rail has " + string.Join(", ", pages));
        string Here() => pages.FirstOrDefault(r.On) ?? "";
        r.Click("taskmgr.rail.processes");
        r.Until(() => Here() == "processes", "the rail did not open Processes");

        var seen = new List<string>();
        foreach (var _ in pages)
        {
            var was = Here();
            r.Key(VirtualKeyShort.TAB, TaskRun.Ctrl);
            r.Until(() => Here() is { Length: > 0 } now && now != was, "Ctrl+Tab did not leave " + was);
            seen.Add(Here());
            if (seen[^1] is "details" or "services" or "processes")            // the others have no list, or may have nothing in it here
                r.Until(() => r.FocusedId() == "taskmgr.list", () => "the list of " + seen[^1] + " does not have the keys, \"" + r.FocusedId() + "\" has", 15000);
        }
        CollectionAssert.AreEquivalent(pages, seen, "Ctrl+Tab went " + string.Join(", ", seen));
        Assert.AreEqual("processes", seen[^1], "it did not come round");
        r.Key(VirtualKeyShort.TAB, TaskRun.Ctrl, TaskRun.Shift);
        r.Until(() => Here() == seen[^2], () => "Ctrl+Shift+Tab went to " + Here() + ", not back round to " + seen[^2]);
        r.Key(VirtualKeyShort.TAB, TaskRun.Ctrl, TaskRun.Shift);
        r.Until(() => Here() == seen[^3], () => "Ctrl+Shift+Tab went to " + Here() + ", not to " + seen[^3]);

        r.Click("taskmgr.rail.details");
        r.Until(() => r.On("details") && r.Rows().Count > 3, "Details did not come", 15000);
        r.Key(VirtualKeyShort.F3);
        r.Until(() => r.FocusedId() == "taskmgr.find", "F3 did not go to the search box");
    }

    [TestMethod]
    public void Lines_that_ran_are_under_Recent_newest_first_and_picking_one_fills_the_box()
    {
        using var r = new TaskRun("run-recent");
        r.Pick(0);
        List<AutomationElement> Lines() => r.Try("taskmgr.ask")?.FindAllDescendants(c => c.ByAutomationId("taskmgr.run.recent.line")).Where(TaskRun.Shown).ToList() ?? new();
        void Ask()
        {
            r.Click("taskmgr.cmd.run");
            r.Until(() => r.FocusedId() == "taskmgr.run.line", "the box does not have the keyboard");
        }
        Ask();
        Assert.IsFalse(r.Has("taskmgr.run.recent"), "Recent is there with nothing in it");
        r.Key(VirtualKeyShort.ESCAPE);
        foreach (var line in new[] { "synthetic-one", "synthetic-two" })
        {
            r.Until(() => r.Try("taskmgr.ask") == null, "the question did not close");
            Ask();
            r.Key(VirtualKeyShort.KEY_A, TaskRun.Ctrl);                       // the last line is in the box: it is typed over
            Keyboard.Type(line);
            if (line == "synthetic-two") r.Click("taskmgr.run.admin");
            r.Click("taskmgr.ask.ok");                                        // a test Mantle only says what it would run
            r.Until(() => r.Text("taskmgr.note.said").Contains(line), () => "what came of it is not under the heading: \"" + r.Text("taskmgr.note.said") + "\"");
        }
        Assert.IsTrue(r.Text("taskmgr.note.test").StartsWith("Test Mantle: "), "the quiet line of a test Mantle is not there");
        Assert.IsTrue(r.El("taskmgr.note.said").BoundingRectangle.Top < r.El("taskmgr.note.test").BoundingRectangle.Top, "what was said last is not the first line");
        r.Shot("run-said");

        Ask();
        Assert.AreEqual(0, Lines().Count, "Recent stands open by itself");
        r.Key(VirtualKeyShort.DOWN, TaskRun.Alt);
        r.Until(() => Lines().Count == 2, "Alt+Down did not open Recent");
        CollectionAssert.AreEqual(new[] { "synthetic-two", "synthetic-one" }, Lines().OrderBy(e => e.BoundingRectangle.Top).Select(TaskRun.NameOf).ToArray());
        r.Shot("run-recent");
        Mouse.Click(TaskRun.Mid(Lines().Single(e => TaskRun.NameOf(e) == "synthetic-one")));
        r.Until(() => r.El("taskmgr.run.line").AsTextBox().Text == "synthetic-one" && Lines().Count == 0, "picking a line did not fill the box");
        r.Until(() => r.FocusedId() == "taskmgr.run.line", "the keys did not go back to the box");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Try("taskmgr.ask") == null, "Esc did not close it");
    }

    /// The header is the handle, and a window grown to the screen that is dragged away is an ordinary one again.
    [TestMethod]
    public void The_header_drags_the_window_and_a_grown_one_that_was_dragged_can_be_maximised_again()
    {
        using var r = new TaskRun("drag");
        int pct = FrameProbe.PrimaryScale();
        var first = r.Win.BoundingRectangle;
        var work = FrameProbe.WorkArea();
        Assert.IsTrue(Math.Abs(first.X + first.Width / 2 - (work.Left + work.Right) / 2) <= 3 && Math.Abs(first.Y + first.Height / 2 - (work.Top + work.Bottom) / 2) <= 3,
            $"it did not open in the middle of the work area: {first}, work {work.Left},{work.Top} to {work.Right},{work.Bottom}");
        r.Resize(720 * pct / 100, 520 * pct / 100);
        // between the search box and the buttons, where there is no control
        void DragBy(int dx, int dy)
        {
            var find = r.El("taskmgr.find").BoundingRectangle;
            var minimise = r.El("taskmgr.minimise").BoundingRectangle;
            var from = new Point((find.Right + minimise.Left) / 2, minimise.Top + minimise.Height / 2);
            FilesRun.MoveTo(from);
            Mouse.Down(MouseButton.Left);
            try { FilesRun.MoveTo(new Point(from.X + dx, from.Y + dy)); } finally { Mouse.Up(MouseButton.Left); }
        }
        var was = r.Win.BoundingRectangle;
        DragBy(-40, 50);
        r.Until(() => { var b = r.Win.BoundingRectangle; return Math.Abs(b.X - was.X + 40) <= 12 && Math.Abs(b.Y - was.Y - 50) <= 12; }, () => $"the header did not drag the window: {was} to {r.Win.BoundingRectangle}");

        r.Click("taskmgr.maximise");
        r.Until(() => TaskRun.NameOf(r.Try("taskmgr.maximise")) == "Restore", "the window did not grow");
        var grown = r.Win.BoundingRectangle;
        DragBy(-60, 80);
        r.Until(() => r.Win.BoundingRectangle != grown, "the grown window could not be dragged");
        r.Until(() => TaskRun.NameOf(r.Try("taskmgr.maximise")) == "Maximise", "a grown window that was dragged away still says Restore");
        r.Click("taskmgr.maximise");
        r.Until(() => r.Win.BoundingRectangle == grown, () => $"it did not grow again: {r.Win.BoundingRectangle}, not {grown}");
    }

    /// What gives way in a small window: the title's words, the search box's width, the rail's names and the pages' list.
    [TestMethod]
    public void A_narrow_window_opens_its_rail_over_the_page_and_a_short_one_scrolls_its_pages()
    {
        using var r = new TaskRun("small");
        int pct = FrameProbe.PrimaryScale();
        int Dip(int px) => px * 100 / pct;
        int wide = r.El("taskmgr.rail").BoundingRectangle.Width;
        Assert.IsTrue(Dip(r.El("taskmgr.find").BoundingRectangle.Width) is > 340 and <= 420, $"the search box is {r.El("taskmgr.find").BoundingRectangle.Width} wide in a wide window");
        Assert.IsTrue(r.Has("taskmgr.title"), "no title in a wide window");
        r.Resize(640 * pct / 100, 420 * pct / 100);
        bool Icons() => r.El("taskmgr.rail").BoundingRectangle.Width < wide / 2;
        bool Over() => r.El("taskmgr.rail").BoundingRectangle.Width == wide;
        r.Until(Icons, "a narrow window kept the wide rail");
        Assert.IsFalse(r.Has("taskmgr.title"), "the title's words are still there in a narrow window");
        var win = r.Win.BoundingRectangle;
        var find = r.El("taskmgr.find").BoundingRectangle;
        Assert.IsTrue(find.Left > r.El("taskmgr.rail.toggle").BoundingRectangle.Right && find.Right < r.El("taskmgr.minimise").BoundingRectangle.Left, $"the search box lies over the header's buttons: {find} in {win}");

        // the last page of the list is reached by the wheel, and Settings stays under it, whole
        var settings = r.El("taskmgr.rail.settings").BoundingRectangle;
        FilesRun.MoveTo(TaskRun.Mid(r.El("taskmgr.rail.performance")));
        FilesRun.Wheel(-5);
        r.Until(() => { var b = r.El("taskmgr.rail.game").BoundingRectangle; return b.Height >= 34 * pct / 100 && b.Bottom <= settings.Top; }, () => $"the wheel did not bring the last page over Settings: {r.El("taskmgr.rail.game").BoundingRectangle}, Settings {settings}");
        Assert.AreEqual(settings, r.El("taskmgr.rail.settings").BoundingRectangle, "Settings moved with the list");

        int title = r.El("taskmgr.page.title").BoundingRectangle.X;
        void Open() { r.Click("taskmgr.rail.toggle"); r.Until(Over, "the rail did not open"); Assert.AreEqual(title, r.El("taskmgr.page.title").BoundingRectangle.X, "the open rail pushed the page aside"); }
        Open();
        r.Shot("rail-over");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(Icons, "Esc did not close the rail");
        string picked = TaskRun.NameOf(r.Picked());
        Open();
        var b = r.Win.BoundingRectangle;
        Mouse.Click(new Point(b.Right - 60 * pct / 100, b.Bottom - 90 * pct / 100));
        r.Until(Icons, "a click beside the rail did not close it");
        Assert.AreEqual(picked, TaskRun.NameOf(r.Picked()), "the click that closed the rail went through to the list");
        Open();
        r.Click("taskmgr.rail.users");
        r.Until(() => r.On("users") && Icons(), "choosing a page left the rail over it");
    }

    [TestMethod]
    public void See_more_opens_and_closes_its_menu_and_a_menu_stays_in_the_window_and_closes_when_that_changes()
    {
        using var r = new TaskRun("more");
        int pct = FrameProbe.PrimaryScale();
        r.Click("taskmgr.rail.performance");
        r.El("taskmgr.more", 15000);
        r.Click("taskmgr.more");
        foreach (var id in new[] { "resmon", "copy", "gsv" }) r.El("taskmgr.menu." + id);
        r.Shot("see-more");
        r.Click("taskmgr.more");
        r.Until(() => r.Try("taskmgr.menu") == null, "a second click on See more did not close its menu");
        r.Click("taskmgr.more");
        r.Click("taskmgr.menu.resmon");
        r.Until(() => r.Has("taskmgr.note.said"), "Open Resource Monitor said nothing");   // a test Mantle only says what it would have opened

        r.Click("taskmgr.rail.processes");
        r.Until(() => r.On("processes") && r.Rows().Count > 3, "Processes did not come");
        r.Pick(0);
        // a row answers over its whole width: three low rows, at the left end, in the middle and far right
        var list = r.El("taskmgr.list").BoundingRectangle;
        foreach (var (end, x) in new[] { (3, list.Left + 24 * pct / 100), (2, list.Left + list.Width / 2), (1, list.Right - 40 * pct / 100) })
        {
            FilesRun.MoveTo(new Point(x, list.Top + list.Height / 2));        // the order stands still while the pointer is on the list
            Thread.Sleep(200);
            var row = r.Rows()[^end];
            var box = row.BoundingRectangle;
            var name = TaskRun.Called(row);
            var at = new Point(x, box.Top + 6);
            Mouse.RightClick(at);
            r.Until(() => r.Try("taskmgr.menu") != null, () => $"a right click at {at} on \"{name}\" {box} in the list {list} opened no menu");
            Assert.AreEqual(name, r.Picked() is { } p ? TaskRun.Called(p) : "none", $"the right click at {at} did not choose the row under it");
            Thread.Sleep(400);                                                // its slide has come to rest
            var menu = r.El("taskmgr.menu").BoundingRectangle;
            var win = r.Win.BoundingRectangle;
            Assert.IsTrue(win.Contains(menu), $"the menu hangs out of the window: {menu} in {win}");
            if (end == 1) break;
            if (end == 3) r.Key(VirtualKeyShort.ESCAPE);
            else Mouse.Click(TaskRun.On(r.Rows()[0]));                        // beside it
            r.Until(() => r.Try("taskmgr.menu") == null && r.FocusedId() == "taskmgr.list", (end == 3 ? "Esc" : "a click beside the menu") + " did not close it and give the list the keys");
            Assert.AreEqual(name, r.Picked() is { } q ? TaskRun.Called(q) : "none", "closing the menu moved the choice");
        }
        r.Resize(800 * pct / 100, 600 * pct / 100);
        r.Until(() => r.Try("taskmgr.menu") == null, "the menu stayed when the window changed its size");
    }
}
