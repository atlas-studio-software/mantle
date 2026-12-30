using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TaskManager;

/// <summary>
/// The Services and Startup apps pages on the machine's own lists (files-taskmgr.md, TM-334..387).
/// A test Mantle only finds out what an action would do, so nothing here changes a service or an entry.
/// </summary>
[TestClass]
public class TaskSystemPagesTests
{
    static TaskRun On(string page, string title, string run, string theme = "dark") => new TaskRun(run, theme).Then(r =>
    {
        r.Click("taskmgr.rail." + page);
        r.Until(() => r.On(page), "the rail did not open " + title);
    });
    static TaskRun Services(string run, string theme = "dark") =>
        On("services", "Services", run, theme).Then(r => r.Until(() => r.Rows().Count > 3, "no services came", 15000));
    static bool Can(TaskRun r, string id) => r.El(id).IsEnabled;
    static void Fits(TaskRun r, params string[] ids)
    {
        foreach (var id in ids)
            Assert.IsTrue(r.Win.BoundingRectangle.Contains(r.El(id).BoundingRectangle), id + " is cut off");
    }

    [TestMethod]
    [DataRow("dark")]
    [DataRow("light")]
    public void Services_come_by_name_with_the_bar_going_by_the_chosen_one(string theme)
    {
        using var r = Services("services-" + theme, theme);
        foreach (var c in new[] { "name", "pid", "desc", "status", "group" }) Assert.IsTrue(r.Has("taskmgr.head." + c), "no heading " + c);
        Assert.IsTrue(TaskRun.NameOf(r.El("taskmgr.head.name")).EndsWith("sorted up"), "the list does not say it is by name");
        Assert.IsFalse(Can(r, "taskmgr.cmd.start") || Can(r, "taskmgr.cmd.stop") || Can(r, "taskmgr.cmd.restart"), "a button is on with nothing chosen");
        Assert.IsTrue(Can(r, "taskmgr.cmd.open"), "Open services is off");
        r.Shot("services-" + theme);

        r.Search("eventlog");
        r.Until(() => r.Names().Contains("EventLog"), "the search did not find a service by its name");
        r.Pick(r.Names().IndexOf("EventLog"));
        r.Until(() => !Can(r, "taskmgr.cmd.start"), "Start is on for a running service");
        Mouse.RightClick(TaskRun.On(r.Picked()!));
        foreach (var id in new[] { "start", "stop", "restart", "open", "search", "details" }) r.El("taskmgr.menu." + id);
        Assert.IsFalse(Can(r, "taskmgr.menu.start"));
        Assert.IsTrue(Can(r, "taskmgr.menu.details"), "a running service has no way to its process");
        r.Shot("services-menu-" + theme);
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Try("taskmgr.menu") == null, "Esc did not close the menu");
    }

    [TestMethod]
    public void Start_in_a_test_Mantle_says_on_the_row_what_would_have_happened()
    {
        using var r = Services("services-start");
        r.Click("taskmgr.head.status");                                       // the stopped ones together
        r.Until(() => TaskRun.NameOf(r.El("taskmgr.head.status")).Contains("sorted"), "Status did not sort");
        if (!r.Rows().Any(x => TaskRun.NameOf(x).Contains("Stopped"))) r.Click("taskmgr.head.status");
        r.Until(() => r.Rows().Any(x => TaskRun.NameOf(x).Contains("Stopped")), "no stopped service on screen");
        r.Pick(r.Rows().FindIndex(x => TaskRun.NameOf(x).Contains("Stopped")));
        r.Until(() => Can(r, "taskmgr.cmd.start") && !Can(r, "taskmgr.cmd.stop"), "the bar does not go by a stopped service");
        r.Click("taskmgr.cmd.start");
        r.Until(() => r.Text("taskmgr.row.note") is { } n && (n.StartsWith("Test Mantle: ") || n.StartsWith("Not started: ")), "the row says nothing about it", 10000);
        r.Shot("services-start");
    }

    [TestMethod]
    public void Startup_apps_come_with_the_BIOS_time_or_say_there_are_none()
    {
        using var r = On("startup", "Startup apps", "startup");
        r.Until(() => r.Rows().Count > 0 || r.Text("taskmgr.state") == "There are no startup items to display.", "neither entries nor a word that there are none", 15000);
        r.Shot("startup");
        Assert.IsFalse(Can(r, "taskmgr.cmd.enable"), "Enable is on with nothing chosen");
        Assert.IsFalse(Can(r, "taskmgr.cmd.props"), "Properties is on with nothing chosen");
        if (r.Rows().Count == 0) return;                                      // a bare machine: the rest needs an entry
        r.Until(() => r.Text("taskmgr.extra").StartsWith("Last BIOS time: "), "no BIOS time", 15000);
        foreach (var c in new[] { "name", "publisher", "status", "impact" }) Assert.IsTrue(r.Has("taskmgr.head." + c), "no heading " + c);
        r.Pick(0);
        string todo = "";                                                     // the bar changes a moment after the choice: read each time
        r.Until(() => { todo = r.Has("taskmgr.cmd.disable") ? "disable" : "enable"; return Can(r, "taskmgr.cmd." + todo); }, "the switch is off for a chosen entry");
        r.Click("taskmgr.cmd." + todo);
        r.Until(() => r.Text("taskmgr.row.note") is { } n && (n.StartsWith("Test Mantle: ") || n.StartsWith("Not " + todo)), "the row says nothing about it", 10000);
    }

    [TestMethod]
    public void Both_pages_fit_the_smallest_window_and_differ_by_theme()
    {
        using var r = Services("system-narrow", "light");
        r.Resize(200, 200);                                                   // it stops at its smallest size
        r.Until(() => r.Rows().Count > 1, "no rows in the smallest window");
        Fits(r, "taskmgr.cmd.start", "taskmgr.cmd.stop", "taskmgr.cmd.restart", "taskmgr.cmd.open", "taskmgr.list");
        r.Shot("services-smallest");
        r.Click("taskmgr.rail.startup");
        r.Until(() => r.On("startup") && (r.Rows().Count > 0 || r.Text("taskmgr.state").Length > 0), "Startup apps did not come", 15000);
        // the app's own name gives its room to the search box in a small window (taskmgr.css, max-width 700); the page's name stays
        Fits(r, "taskmgr.cmd.props", "taskmgr.page.title", "taskmgr.find");
        Assert.AreEqual("Startup apps", r.Text("taskmgr.page.title"));
        Assert.IsFalse(r.Has("taskmgr.title"), "the app's name still takes the search box's room");
        r.Shot("startup-smallest-light");
        r.Second("--test-theme=dark");
        Host.LogContains(r.Log, "taskmgr: theme dark", "the window did not follow the theme", 8000);
        r.Shot("startup-smallest-dark");
    }

    [TestMethod]
    public void Go_to_details_and_back_by_Go_to_services_keeps_the_service_in_view()
    {
        using var r = Services("services-details");
        r.Resize(200, 200);                                                   // only a few rows fit: both lists have to scroll to it
        r.Search("eventlog");
        r.Until(() => r.Names().Contains("EventLog"), "the search did not find the service");
        r.Pick(r.Names().IndexOf("EventLog"));
        Mouse.RightClick(TaskRun.On(r.Picked()!));
        r.Click("taskmgr.menu.details");
        r.Until(() => r.On("details") && r.Picked() is { } p && TaskRun.Called(p).StartsWith("svchost", StringComparison.OrdinalIgnoreCase),
            () => "its process is not the chosen row in view; in view: " + string.Join(", ", r.Names()), 15000);
        r.Shot("services-to-details");
        Mouse.RightClick(TaskRun.On(r.Picked()!));
        r.Click("taskmgr.menu.services");
        r.Until(() => r.On("services") && r.Picked() != null, () => "no service of that process is the chosen row in view; in view: " + string.Join(", ", r.Names()), 15000);
        Assert.IsTrue(r.Names().Contains("EventLog"), "the service it came from is not in view: " + string.Join(", ", r.Names()));
        Assert.AreEqual("", r.El("taskmgr.find").AsTextBox().Text, "the search is still on");
        r.Shot("services-came-back");
    }

    [TestMethod]
    [DataRow("services", "Services")]
    [DataRow("startup", "Startup apps")]
    public void A_double_click_does_nothing_and_Shift_F10_opens_the_rows_menu(string page, string title)
    {
        using var r = On(page, title, page + "-double");
        r.Until(() => r.Rows().Count > 0 || r.Text("taskmgr.state") == "There are no startup items to display.", "neither rows nor a word that there are none", 15000);
        if (r.Rows().Count == 0) Assert.Inconclusive("nothing starts with Windows on this machine");
        r.Pick(0);
        var name = TaskRun.Called(r.Picked()!);
        r.DoubleClickAndBack(() => Assert.IsTrue(r.On(page) && r.Try("taskmgr.ask") == null && r.Text("taskmgr.row.note") == "", "the double click did something"));
        r.Key(VirtualKeyShort.F10, TaskRun.Shift);
        r.El("taskmgr.menu");
        Assert.AreEqual(name, TaskRun.Called(r.Picked()!), "the choice moved");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Try("taskmgr.menu") == null && r.FocusedId() == "taskmgr.list", "Esc did not give the keys back to the list");
    }

    [TestMethod]
    public void Diag_a_key_soon_after_a_double_click()
    {
        using var r = On("services", "Services", "services-diag");
        r.Until(() => r.Rows().Count > 0, "no rows", 15000);
        var said = new List<string>();
        foreach (int ms in new[] { 0, 0, 0, 0, 0, 10, 10, 10, 30, 30, 30, 60, 60, 60, 120, 120, 120, 250, 250 })
        {
            r.Pick(0);
            Thread.Sleep(700);
            Mouse.DoubleClick(TaskRun.On(r.Picked()!));
            if (ms > 0) Thread.Sleep(ms);
            r.Key(VirtualKeyShort.F10, TaskRun.Shift);
            bool seen = Host.Until(() => r.Try("taskmgr.menu") != null, 1500, 20);
            Thread.Sleep(500);
            bool stays = r.Try("taskmgr.menu") != null;
            said.Add($"{ms}: {(stays ? "open" : seen ? "gone" : "none")}");
            if (stays) { r.Key(VirtualKeyShort.ESCAPE); r.Until(() => r.Try("taskmgr.menu") == null, "Esc did not close it"); }
        }
        Assert.Fail("diag " + string.Join(", ", said));
    }
}
