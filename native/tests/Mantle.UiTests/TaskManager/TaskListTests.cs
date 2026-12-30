using System.Drawing;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Files;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TaskManager;

/// <summary>Processes in the one table: rows, order, headings, keys, and the question on a row (files-taskmgr.md, TM-078..130).</summary>
[TestClass]
public class TaskListTests
{
    static double Mb(AutomationElement row)
    {
        var m = Regex.Match(TaskRun.NameOf(row), @"Memory ([\d.,]+) (KB|MB|GB)");
        if (!m.Success) return -1;
        double n = double.Parse(m.Groups[1].Value.Replace(",", ""), System.Globalization.CultureInfo.InvariantCulture);
        return m.Groups[2].Value switch { "GB" => n * 1024, "KB" => n / 1024, _ => n };
    }
    /// The biggest first inside each group (Apps, Background processes, Windows processes): the groups stand in their own
    /// order and are sorted inside themselves, as in ui/taskmgr/pages/processes.js. More than three rows must have been compared.
    static bool Falls(TaskRun r)
    {
        var heads = r.El("taskmgr.list").FindAllDescendants(cf => cf.ByAutomationId("taskmgr.group")).Select(h => h.BoundingRectangle).Where(b => !b.IsEmpty).Select(b => b.Top).ToList();
        int compared = 0;
        foreach (var group in r.Rows().Select(x => (Mb: Mb(x), x.BoundingRectangle.Top)).Where(x => x.Mb >= 0).GroupBy(x => heads.Count(h => h <= x.Top)))
        {
            var v = group.Select(x => x.Mb).ToList();
            if (!v.Zip(v.Skip(1)).All(p => p.First >= p.Second)) return false;
            if (v.Count > 1) compared += v.Count;
        }
        return heads.Count > 0 && compared > 3;
    }

    [TestMethod]
    public void It_opens_with_the_most_memory_first_and_a_heading_sorts()
    {
        using var r = new TaskRun("sort");
        r.Until(() => Falls(r), "the list is not sorted by memory inside its groups", 10000);
        Assert.IsTrue(TaskRun.NameOf(r.El("taskmgr.head.mem")).EndsWith("sorted down"), "the heading does not say so");
        r.Click("taskmgr.head.name");
        r.Until(() => TaskRun.NameOf(r.El("taskmgr.head.name")).EndsWith("sorted up"), "a click on Name did not sort by it");
        r.Click("taskmgr.head.name");
        r.Until(() => TaskRun.NameOf(r.El("taskmgr.head.name")).EndsWith("sorted down"), "a second click did not turn it round");
        Mouse.RightClick(TaskRun.Mid(r.El("taskmgr.head.name")));
        r.El("taskmgr.menu");
        r.Shot("head-menu");
        r.Key(VirtualKeyShort.ESCAPE);
    }

    [TestMethod]
    public void A_heading_edge_drags_wider_and_a_double_click_puts_it_back()
    {
        using var r = new TaskRun("widths");
        int was = r.El("taskmgr.head.mem").BoundingRectangle.Width;
        Point Edge() { var b = r.El("taskmgr.head.mem").BoundingRectangle; return new Point(b.Right - 2, b.Y + b.Height / 2); }
        var from = Edge();
        FilesRun.MoveTo(from);
        Mouse.Down(MouseButton.Left);
        FilesRun.MoveTo(new Point(from.X + 40, from.Y));
        Mouse.Up(MouseButton.Left);
        r.Until(() => r.El("taskmgr.head.mem").BoundingRectangle.Width > was + 20, "the drag did not make the column wider");
        Mouse.DoubleClick(Edge());
        r.Until(() => Math.Abs(r.El("taskmgr.head.mem").BoundingRectangle.Width - was) <= 2, "a double click did not put the width back");
    }

    [TestMethod]
    public void Keys_walk_the_list_and_letters_go_to_a_name()
    {
        using var r = new TaskRun("keys");
        r.Pick(0);
        string first = TaskRun.Called(r.Picked()!);
        r.Key(VirtualKeyShort.DOWN);
        r.Until(() => r.Picked() is { } p && TaskRun.Called(p) != first || r.Rows().FindIndex(FilesRun.IsPicked) == 1, "Down did not move the choice");
        r.Key(VirtualKeyShort.HOME);
        r.Until(() => r.Rows().FindIndex(FilesRun.IsPicked) == 0, "Home did not go to the first row");
        r.Key(VirtualKeyShort.END);
        r.Until(() => r.Rows().FindIndex(FilesRun.IsPicked) > 0, "End did not go to the last row, on screen");
        Keyboard.Type("m");
        r.Until(() => r.Picked() is { } p && TaskRun.Called(p).StartsWith("m", StringComparison.OrdinalIgnoreCase), "a letter did not go to a name that starts with it");
        FilesRun.Wheel(20);
        FilesRun.Wheel(-6);
        r.Until(() => r.Rows().Count > 3, "the rows did not come back after scrolling");
    }

    [TestMethod]
    public void The_order_stands_still_under_the_pointer()
    {
        using var r = new TaskRun("still");
        r.Click("taskmgr.head.cpu");
        FilesRun.MoveTo(TaskRun.On(r.Rows()[2]));
        Thread.Sleep(400);
        var was = r.Names();
        for (int i = 0; i < 12; i++)
        {
            Thread.Sleep(500);
            var now = r.Names();
            // a process may end or start; the ones still there keep their order
            Assert.IsTrue(was.Where(now.Contains).Distinct().SequenceEqual(now.Where(was.Contains).Distinct()), "the rows changed places under the pointer");
        }
    }

    [TestMethod]
    public void Force_asks_on_the_row_with_Cancel_ready_and_Cancel_leaves_it_running()
    {
        using var fixture = new Host.Fixture("synthetic task", 40, 40, Host.Fixture.Native);
        using var r = new TaskRun("force");
        r.Search("Mantle.UiFixture");
        r.Until(() => r.Rows().Count is > 0 and < 4, "the test's own process is not in the list", 10000);
        r.Pick(0);
        r.Until(() => r.Has("taskmgr.row.force") && r.Has("taskmgr.row.close"), "Close and Force are not on the row");
        r.Shot("row-buttons");
        r.Click("taskmgr.row.force");
        r.Until(() => r.Has("taskmgr.row.yes") && r.Has("taskmgr.row.no") && r.Text("taskmgr.row.note").Length > 0, "Force did not ask first");
        r.Until(() => r.FocusedId() == "taskmgr.row.no", "Cancel does not have the keyboard");
        r.Shot("row-question");
        r.Key(VirtualKeyShort.RETURN);
        r.Until(() => !r.Has("taskmgr.row.yes"), "Enter on Cancel did not take the question away");
        r.Until(() => r.FocusedId() == "taskmgr.list", "the keys did not go back to the list");
        Assert.IsFalse(fixture.Proc.HasExited, "the process was ended though the answer was Cancel");
    }

    [TestMethod]
    public void A_window_row_opens_under_its_app()
    {
        using var one = new Host.Fixture("synthetic one", 40, 40, Host.Fixture.Native);
        using var two = new Host.Fixture("synthetic two", 90, 90, Host.Fixture.Native);
        using var r = new TaskRun("open-row");
        r.Search("Mantle.UiFixture");
        r.Until(() => r.Rows().Count is > 0 and < 4, "the test's own app is not in the list", 10000);
        int was = r.Rows().Count;
        r.Pick(0);
        r.Key(VirtualKeyShort.RIGHT);
        r.Until(() => r.Rows().Count > was && TaskRun.Status(r.Rows()[0]) == "open", "Right did not open the row");
        r.Key(VirtualKeyShort.LEFT);
        r.Until(() => r.Rows().Count == was && TaskRun.Status(r.Rows()[0]) == "closed", "Left did not close it");
    }

    [TestMethod]
    public void Minimised_and_opened_again_it_comes_back_with_its_list()
    {
        using var r = new TaskRun("minimised");
        r.Click("taskmgr.minimise");
        Host.Until(() => Win32.IsIconic(r.Hwnd), 3000);
        Assert.IsTrue(Win32.IsIconic(r.Hwnd), "the window was not minimised");
        r.Second("--test-surface=show:taskmgr");
        Assert.IsTrue(Host.Until(() => !Win32.IsIconic(r.Hwnd), 5000), "opening it again did not bring it back");
        r.Until(() => r.Rows().Count > 3, "the list did not come back");
    }
}
