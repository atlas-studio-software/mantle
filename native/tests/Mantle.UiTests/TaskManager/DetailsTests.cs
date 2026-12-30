using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Files;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TaskManager;

/// <summary>The Details page with a real mouse and keyboard (files-taskmgr.md, TM-229..333). Every question about a process is
/// answered with Cancel, and the process it is about is the test's own.</summary>
[TestClass]
public class DetailsTests
{
    const string Own = "Mantle.UiFixture";

    static TaskRun Open(string name, string theme = "dark")
    {
        var r = new TaskRun("details-" + name, theme);
        try
        {
            r.Click("taskmgr.rail.details");
            r.Until(() => r.Has("taskmgr.head.pid") && r.Rows().Count > 3, "the Details list did not come up", 15000);
            return r;
        }
        catch { r.Shot("details-" + name + "-failed"); r.Dispose(); throw; }
    }
    static Host.Fixture Fixture() => new("synthetic details", 40, 40, Host.Fixture.Native);
    /// Down to the test's own process, chosen.
    static void Find(TaskRun r)
    {
        r.Search(Own);
        r.Until(() => r.Rows().Count is > 0 and < 4 && TaskRun.Called(r.Rows()[0]).StartsWith(Own, StringComparison.OrdinalIgnoreCase), "the test's own process is not in the list", 10000);
        r.Pick(0);
    }
    static void Menu(TaskRun r, string item)
    {
        Mouse.RightClick(TaskRun.On(r.Picked()!));
        r.El("taskmgr.menu");
        r.Click("taskmgr.menu." + item);
    }
    static List<string> Heads(TaskRun r) => r.Ids().Where(i => i.StartsWith("taskmgr.head.")).Select(i => i[13..]).Distinct().ToList();

    [TestMethod]
    public void It_opens_by_name_with_Windows_columns_and_a_heading_sorts()
    {
        using var r = Open("sort");
        CollectionAssert.IsSubsetOf(new[] { "name", "pid", "status", "user" }, Heads(r));
        Assert.IsTrue(TaskRun.NameOf(r.El("taskmgr.head.name")).EndsWith("sorted up"), "it does not start by name");
        var names = r.Names();
        Assert.IsTrue(names.SequenceEqual(names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase)), "the names are not in order: " + string.Join(", ", names.Take(8)));
        r.Click("taskmgr.head.pid");
        r.Until(() => TaskRun.NameOf(r.El("taskmgr.head.pid")).Contains("sorted"), "a click on PID did not sort by it");
        r.Shot("details");
    }

    [TestMethod]
    public void Columns_are_chosen_in_the_dialog_and_from_the_heading()
    {
        using var r = Open("columns");
        Mouse.RightClick(TaskRun.Mid(r.El("taskmgr.head.name")));
        r.El("taskmgr.menu");
        r.Shot("details-head-menu");
        r.Click("taskmgr.menu.columns");
        r.El("taskmgr.ask");
        Assert.IsNull(r.Try("taskmgr.columns.name"), "the name can be taken away");
        r.Until(() => r.FocusedId().StartsWith("taskmgr.columns."), "the columns do not have the keyboard");
        r.Shot("details-columns");
        r.Click("taskmgr.columns.status");
        r.Click("taskmgr.ask.ok");
        r.Until(() => !Heads(r).Contains("status"), "Status is still there");
        Mouse.RightClick(TaskRun.Mid(r.El("taskmgr.head.pid")));
        r.El("taskmgr.menu");
        r.Click("taskmgr.menu.column:user");
        r.Until(() => !Heads(r).Contains("user"), "the heading's menu did not take User name away");
        r.Click("taskmgr.rail.processes");
        r.Until(() => r.Has("taskmgr.head.mem") && !r.Has("taskmgr.head.pid"), "Processes did not come up");
        r.Click("taskmgr.rail.details");
        r.Until(() => r.Has("taskmgr.head.pid"), "Details did not come back");
        Assert.IsFalse(Heads(r).Contains("status") || Heads(r).Contains("user"), "the choice was not kept");
    }

    [TestMethod]
    public void The_tree_question_has_Cancel_ready_and_Cancel_leaves_it_running()
    {
        using var fixture = Fixture();
        using var r = Open("tree");
        Find(r);
        Menu(r, "endtree");
        r.El("taskmgr.ask");
        r.Until(() => r.FocusedId() == "taskmgr.ask.cancel", "Cancel does not have the keyboard");
        r.Shot("details-tree-question");
        r.Key(VirtualKeyShort.RETURN);
        r.Until(() => !r.Has("taskmgr.ask"), "Enter on Cancel did not close the question");
        Assert.IsFalse(fixture.Proc.HasExited, "the process was ended though the answer was Cancel");
    }

    [TestMethod]
    public void Delete_and_Alt_E_ask_first_and_Cancel_leaves_it_running()
    {
        using var fixture = Fixture();
        using var r = Open("end");
        Find(r);
        foreach (var alt in new[] { false, true })
        {
            if (alt) r.Key(VirtualKeyShort.KEY_E, TaskRun.Alt); else r.Key(VirtualKeyShort.DELETE);
            r.El("taskmgr.ask");
            r.Until(() => r.FocusedId() == "taskmgr.ask.cancel", "Cancel does not have the keyboard");
            r.Shot(alt ? "details-end-alt-e" : "details-end-delete");
            r.Key(VirtualKeyShort.RETURN);
            r.Until(() => !r.Has("taskmgr.ask"), "Enter on Cancel did not close the question");
        }
        Assert.IsFalse(fixture.Proc.HasExited, "the process was ended though the answer was Cancel");
    }

    /// A test Mantle ends nothing, and here the answer is Cancel as well: only the question is looked at.
    [TestMethod]
    public void A_process_Windows_needs_is_not_ended_before_its_box_is_ticked()
    {
        using var r = Open("critical");
        r.Search("csrss.exe");
        r.Until(() => r.Rows().Count is > 0 and < 8 && TaskRun.Called(r.Rows()[0]).StartsWith("csrss.exe", StringComparison.OrdinalIgnoreCase), "Windows' own process is not in the list", 10000);
        r.Pick(0);
        r.Key(VirtualKeyShort.DELETE);
        r.El("taskmgr.ask");
        r.Until(() => r.FocusedId() == "taskmgr.ask.cancel", "Cancel does not have the keyboard");
        Assert.IsFalse(r.El("taskmgr.ask.ok").IsEnabled, "it can be ended without the tick");
        r.Click("taskmgr.ask.check");
        r.Until(() => r.El("taskmgr.ask.ok").IsEnabled, "the tick did not allow the button");
        r.Shot("details-critical");
        r.Click("taskmgr.ask.check");
        r.Until(() => !r.El("taskmgr.ask.ok").IsEnabled, "the button stayed on without the tick");
        r.Click("taskmgr.ask.cancel");
        r.Until(() => !r.Has("taskmgr.ask"), "Cancel did not close the question");
    }

    [TestMethod]
    public void The_row_menu_has_the_six_priorities_and_opens_from_the_keyboard()
    {
        using var fixture = Fixture();
        using var r = Open("menu");
        Find(r);
        r.Key(VirtualKeyShort.F10, TaskRun.Shift);
        r.El("taskmgr.menu");
        foreach (var id in new[] { "end", "endtree", "eff", "affinity", "wait", "uac", "dump", "reveal", "search", "properties", "services" })
            Assert.IsNotNull(r.Try("taskmgr.menu." + id), "no " + id + " in the menu");
        r.Shot("details-menu");
        r.Click("taskmgr.menu.sub:priority");
        r.Until(() => r.Try("taskmgr.menu.priority:normal") != null, "Set priority did not open");
        foreach (var id in new[] { "realtime", "high", "abovenormal", "belownormal", "low" }) Assert.IsNotNull(r.Try("taskmgr.menu.priority:" + id), "no " + id);
        r.Shot("details-priority");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => !r.Has("taskmgr.menu"), "Escape did not close the menu");
    }

    [TestMethod]
    public void Affinity_with_nothing_ticked_cannot_be_set_and_says_why()
    {
        using var fixture = Fixture();
        using var r = Open("affinity");
        Find(r);
        Menu(r, "affinity");
        r.Until(() => r.Has("taskmgr.affinity.cpu0"), "the processors are not there", 8000);
        r.Until(() => r.FocusedId() == "taskmgr.affinity.all", "the processors do not have the keyboard");
        r.Shot("details-affinity");
        r.Click("taskmgr.affinity.all");
        r.Until(() => r.Has("taskmgr.affinity.wrong") && !r.El("taskmgr.ask.ok").IsEnabled, "OK can be pressed with no processor ticked");
        r.Click("taskmgr.affinity.cpu0");
        r.Until(() => r.El("taskmgr.ask.ok").IsEnabled, "one processor is not enough for OK");
        r.Shot("details-affinity-some");
        r.Click("taskmgr.ask.cancel");
        r.Until(() => !r.Has("taskmgr.ask"), "Cancel did not close it");
    }

    [TestMethod]
    public void The_wait_chain_of_the_tests_own_process_is_read_and_closed()
    {
        using var fixture = Fixture();
        using var r = Open("wait", "light");
        Find(r);
        Menu(r, "wait");
        r.El("taskmgr.ask");
        r.Until(() => r.El("taskmgr.ask").FindAllDescendants().Select(TaskRun.NameOf).ToList() is var words && words.Contains("Close") && !words.Any(w => w.StartsWith("Analyzing")), "it is still analyzing", 12000);
        r.Shot("details-wait");
        r.Click("taskmgr.ask.cancel");
        r.Until(() => !r.Has("taskmgr.ask"), "it did not close");
        Assert.IsFalse(fixture.Proc.HasExited, "the process ended");
    }

    [TestMethod]
    public void In_a_small_window_the_list_scrolls_itself_in_both_themes()
    {
        foreach (var theme in new[] { "dark", "light" })
        {
            using var r = Open("small-" + theme, theme);
            r.Resize(560, 420);
            var island = r.Bounds();
            var list = r.El("taskmgr.list").BoundingRectangle;
            Assert.IsTrue(list.Right <= island.Right + 1 && list.Bottom <= island.Bottom + 1, "the list is outside the window");
            Assert.IsTrue(r.Rows().Count >= 3, "there is no room for three rows");
            r.Pick(0);
            r.Key(VirtualKeyShort.END);
            r.Until(() => r.Rows().FindIndex(FilesRun.IsPicked) > 0, "End did not go to the last row, on screen");
            r.Shot("details-small-" + theme);
        }
    }

    [TestMethod]
    public void A_search_that_finds_nothing_says_so()
    {
        using var r = Open("search");
        r.Search("zz-nothing-like-this");
        r.Until(() => r.Text("taskmgr.state").StartsWith("No results"), "it does not say that nothing was found");
        r.Click("taskmgr.nomatch.clear");
        r.Until(() => r.Rows().Count > 3, "the list did not come back");
    }

    [TestMethod]
    public void Go_to_details_from_Processes_chooses_the_process_and_brings_it_into_view()
    {
        using var fixture = Fixture();
        using var r = new TaskRun("details-arrive");
        r.Resize(200, 200);                                                   // the smallest window: only a few rows fit, so the list has to scroll
        r.Search(Own);
        r.Until(() => r.Rows().Count is > 0 and < 4, () => "the search did not leave only the app the test's own process is in; in view: " + string.Join(", ", r.Names()), 10000);
        r.Pick(0);                                                            // a click on the name chooses it: no Close comes up under the pointer in so narrow a column
        Assert.IsFalse(r.Has("taskmgr.row.close") || r.Has("taskmgr.row.force"), "Close or Force is in the place of the name");
        Assert.AreEqual("", r.Text("taskmgr.row.note"), "the click on the name did something to the app");
        bool Mine() => r.Picked() is { } p && TaskRun.Called(p).StartsWith(Own, StringComparison.OrdinalIgnoreCase);
        if (!Mine())
        {
            // An app's row has the name of the program that started the others (Electron's buildGroups), so where the tests were
            // started from a script its process is one line inside that app: open it and go down to that line.
            r.Key(VirtualKeyShort.RIGHT);
            r.Until(() => TaskRun.Status(r.Picked()!) == "open", "Right did not open the app the test's own process is in");
            for (int i = 0; i < 80 && !Host.Until(Mine, 300, 40); i++) r.Key(VirtualKeyShort.DOWN);
            r.Until(Mine, () => "the test's own process is not a line of the app the search found; in view: " + string.Join(", ", r.Names()));
        }
        Menu(r, "details");
        r.Until(() => r.On("details"), "it did not go to Details");
        r.Until(() => r.Picked() is { } p && TaskRun.Called(p).StartsWith(Own, StringComparison.OrdinalIgnoreCase),
            () => "the process is not the chosen row in view; in view: " + string.Join(", ", r.Names()), 10000);   // Rows() holds only what is whole inside the list
        Assert.IsTrue(r.Rows().Count > 1, "the search of the other page is still on");
        r.Shot("details-arrived");
    }

    [TestMethod]
    public void A_double_click_does_nothing_and_a_dump_in_a_test_Mantle_names_the_file_it_did_not_write()
    {
        using var fixture = Fixture();
        using var r = Open("dump");
        Find(r);
        r.DoubleClickAndBack(() => Assert.IsTrue(r.On("details") && r.Try("taskmgr.ask") == null && r.Text("taskmgr.row.note") == "", "the double click did something"));
        r.Key(VirtualKeyShort.F10, TaskRun.Shift);
        r.El("taskmgr.menu.dump");
        r.Click("taskmgr.menu.dump");
        r.Until(() => r.Text("taskmgr.ask") == "Dump process", () => "the dialog is headed \"" + r.Text("taskmgr.ask") + "\"", 15000);
        r.Until(() => r.El("taskmgr.ask").HelpText.StartsWith("Test Mantle: no dump file was written."), () => "the dialog says \"" + r.El("taskmgr.ask").HelpText + "\"");
        Assert.IsFalse(r.Has("taskmgr.ask.open"), "it offers the folder of a file that is not there");
        r.Shot("details-dump");
        r.Click("taskmgr.ask.ok");
        r.Until(() => r.Try("taskmgr.ask") == null, "OK did not close it");
        Assert.IsFalse(fixture.Proc.HasExited, "the test's own process is gone");
    }
}
