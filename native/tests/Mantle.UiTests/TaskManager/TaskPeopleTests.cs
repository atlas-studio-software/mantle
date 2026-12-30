using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Files;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TaskManager;

/// <summary>Users and App history in the real window (files-taskmgr.md, TM-388..420). Nobody is signed off or disconnected here:
/// the questions are answered with Cancel, and the test instance only does dry runs.</summary>
[TestClass]
public class TaskPeopleTests
{
    static void Go(TaskRun r, string page, string title)
    {
        r.Click("taskmgr.rail." + page);
        r.Until(() => TaskRun.Status(r.El("taskmgr.rail." + page)) == "open", "the rail did not open " + title);
    }
    /// Users with the first person's row in it.
    static TaskRun Users(string name, string theme = "dark") => new TaskRun(name, theme).Then(r =>
    {
        Go(r, "users", "Users");
        r.Until(() => r.Names().Any(n => Regex.IsMatch(n, @" \(\d+\)$")), "nobody signed in was listed", 15000);
    });
    /// What a user's row says of a job, as a person sees it: the words in its Status column (a screen reader hears them after the
    /// heading's name) and the line under it. The user's own name is not in it.
    static string[] Said(AutomationElement row)
    {
        var said = Regex.Matches(TaskRun.NameOf(row), @", Status ([^,]+)").Select(m => m.Groups[1].Value).ToList();
        said.AddRange(row.FindAllDescendants(cf => cf.ByAutomationId("taskmgr.row.note")).Where(TaskRun.Shown).Select(TaskRun.NameOf).Where(n => n.Length > 0));
        return said.ToArray();
    }
    /// Everything the list shows of its headings stays inside the window.
    static void Fits(TaskRun r)
    {
        var win = r.Bounds();
        foreach (var id in new[] { "taskmgr.list", "taskmgr.find" })
        {
            var b = r.El(id).BoundingRectangle;
            Assert.IsTrue(b.Left >= win.Left - 1 && b.Right <= win.Right + 1, $"{id} runs out of the window: {b} in {win}");
        }
    }

    [TestMethod]
    public void A_user_opens_onto_their_processes_and_closes_by_key()
    {
        using var r = Users("users-open");
        int people = r.Rows().Count;
        r.Pick(0);
        r.Key(VirtualKeyShort.RIGHT);
        r.Until(() => r.Rows().Count > people + 2, "Right did not show the user's processes");
        r.Shot("users-open");
        r.Key(VirtualKeyShort.LEFT);
        r.Until(() => r.Rows().Count == people, "Left did not close the user again");
    }

    [TestMethod]
    public void A_users_menu_and_the_question_that_Cancel_answers()
    {
        using var r = Users("users-menu");
        r.Pick(0);
        Mouse.RightClick(TaskRun.On(r.Rows()[0]));
        var words = string.Join("|", r.El("taskmgr.menu").FindAllDescendants().Select(TaskRun.NameOf));
        foreach (var w in new[] { "Expand", "Connect", "Disconnect", "Sign off", "Manage user accounts" }) StringAssert.Contains(words, w);
        r.Shot("users-menu");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => !r.Has("taskmgr.menu"), "Esc did not close the menu");
        Assert.IsTrue(r.El("taskmgr.cmd.disconnect").IsEnabled, "Disconnect is off for a chosen user");
        r.Click("taskmgr.cmd.disconnect");
        r.El("taskmgr.ask.ok", 10000);                                        // Windows is asked first, which may take up to 8 s
        r.Shot("users-question");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => !r.Has("taskmgr.ask.ok"), "Esc did not answer the question");
        // the row's Status column is empty and no line stands under it: "Asking Windows..." went, and nothing took its place
        r.Until(() => r.Rows().Count > 0 && Said(r.Rows()[0]).Length == 0, () => "something was said of a user nothing happened to: " + string.Join(" + ", r.Rows().Take(1).SelectMany(Said)));
        Assert.AreEqual("closed", TaskRun.Status(r.Rows()[0]), "the question opened the user");
        r.Until(() => r.FocusedId() == "taskmgr.list", "the keys did not go back to the list");
    }

    [TestMethod]
    public void App_history_says_whose_record_it_is_and_a_delete_says_it_was_a_test()
    {
        using var r = new TaskRun("history");
        Go(r, "apphistory", "App history");
        r.Until(() => r.Text("taskmgr.history.since").StartsWith("Resource usage since "), "the page does not say since when it counts", 10000);
        StringAssert.StartsWith(r.Text("taskmgr.history.source"), "This is Mantle's own record");
        foreach (var id in new[] { "name", "cpu", "net", "metered", "tiles" }) r.El("taskmgr.head." + id);
        Mouse.RightClick(TaskRun.Mid(r.El("taskmgr.head.name")));
        StringAssert.Contains(string.Join("|", r.El("taskmgr.menu").FindAllDescendants().Select(TaskRun.NameOf)), "Non-metered network");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Click("taskmgr.cmd.clear");
        r.Until(() => r.Text("taskmgr.history.deleted") == "Test Mantle: usage history was not deleted.", "the delete was not answered on the page");
    }

    [TestMethod]
    [DataRow("dark")]
    [DataRow("light")]
    public void Both_pages_fit_the_smallest_window_and_a_wide_one(string theme)
    {
        using var r = Users("people-" + theme, theme);
        int pct = FrameProbe.PrimaryScale();
        foreach (var (page, title) in new[] { ("users", "Users"), ("apphistory", "App history") })
        {
            Go(r, page, title);
            foreach (int w in new[] { 1040, 480 })                               // 480 = its smallest, which is 560
            {
                r.Resize(w * pct / 100, (w > 500 ? 700 : 420) * pct / 100);
                Thread.Sleep(400);
                Fits(r);
                r.Shot($"{page}-{w}-{theme}");
            }
        }
    }
}
