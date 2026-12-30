using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TaskManager;

/// <summary>The task manager's own Settings page (files-taskmgr.md, TM-217..228).</summary>
[TestClass]
public class TaskSettingsTests
{
    static bool On(TaskRun r, string key) => r.El("taskmgr.settings." + key).Patterns.Toggle.Pattern.ToggleState.Value == ToggleState.On;

    /// The setting is higher up the page than what shows of it. One that is scrolled out has no place on the screen at all (an
    /// empty rectangle, whichever way it left), so its place in the page is what says which way to turn.
    static bool Above(TaskRun r, string id)
    {
        var all = r.El("taskmgr.settings").FindAllDescendants()
            .Select(e => (Id: e.Properties.AutomationId.ValueOrDefault ?? "", Shows: e.BoundingRectangle.Height > 0))
            .Where(e => e.Id.StartsWith("taskmgr.settings.") && !e.Id.StartsWith("taskmgr.settings.why.")).ToList();
        return all.FindIndex(e => e.Id == id) <= all.FindIndex(e => e.Shows);
    }

    /// Turns the wheel until the setting is in the part of the page that shows: a click lands on the screen, not on the element.
    static void See(TaskRun r, string id)
    {
        var page = r.El("taskmgr.settings").BoundingRectangle;
        // a real move: the page hears the wheel only under a pointer it was told of, and setting the cursor's place tells it nothing
        Mantle.UiTests.FrameProbe.MoveTo(page.X + page.Width / 2, page.Y + page.Height / 2);
        r.Until(() =>
        {
            var b = r.El(id).BoundingRectangle;
            if (b.Height > 0 && b.Top > page.Top && b.Bottom < page.Bottom) return true;   // one that touches the edge is cut off by it
            Mantle.UiTests.FrameProbe.Wheel(Above(r, id) ? 1 : -1);
            System.Threading.Thread.Sleep(350);                              // the page glides to its new place
            return false;
        }, id + " never came into view", 10000);
    }

    [TestMethod]
    public void The_switches_turn_and_a_choice_shows_what_was_picked()
    {
        using var r = new TaskRun("settings");
        r.Click("taskmgr.rail.settings");
        r.El("taskmgr.settings");
        r.Shot("settings-dark");
        foreach (var key in new[] { "alwaysOnTop", "minimizeOnUse", "hideWhenMinimized", "askBeforeEfficiency" })
        {
            bool was = On(r, key);
            See(r, "taskmgr.settings." + key);
            r.Click("taskmgr.settings." + key);
            r.Until(() => On(r, key) != was, "the switch " + key + " did not turn");
        }

        See(r, "taskmgr.settings.updateSpeed");
        r.Click("taskmgr.settings.updateSpeed");
        r.El("taskmgr.menu");
        r.Click("taskmgr.menu.set:updateSpeed=low");
        r.Until(() => r.Try("taskmgr.menu") == null && r.Text("taskmgr.settings.updateSpeed").EndsWith(": Low"), "the choice does not show");
        r.Until(() => r.FocusedId() == "taskmgr.settings.updateSpeed", "the keys did not go back to the choice");
    }

    [TestMethod]
    public void The_wheel_scrolls_over_anything_and_Tab_brings_the_last_setting_into_view()
    {
        using var r = new TaskRun("settings-wheel");
        r.Click("taskmgr.rail.settings");
        r.Resize(560, 500);                                                   // the page is longer than the window
        var first = "taskmgr.settings.alwaysOnTop";
        int Top() => r.El(first).BoundingRectangle.Top;
        var sw = r.El(first).BoundingRectangle;
        var page = r.El("taskmgr.settings").BoundingRectangle;
        foreach (var (what, x, y) in new[] {
            ("a switch", sw.X + sw.Width / 2, sw.Y + sw.Height / 2),
            ("a card", page.X + page.Width / 2, sw.Y + sw.Height / 2),
            ("the space beside the cards", page.X + 3, page.Y + page.Height / 2) })
        {
            int was = Top();
            Mantle.UiTests.FrameProbe.MoveTo(x, y);
            Mantle.UiTests.FrameProbe.Wheel(-1);
            r.Until(() => Top() < was, "the wheel over " + what + " does not scroll the page");
            Mantle.UiTests.FrameProbe.Wheel(3);
            r.Until(() => Top() == was, "the wheel over " + what + " does not scroll the page back");
        }

        var last = r.Ids().Last(i => i.StartsWith("taskmgr.settings.") && !i.StartsWith("taskmgr.settings.why."));
        r.Click(first);                                                       // the keys start at the first setting
        for (int i = 0; i < 30 && r.FocusedId() != last; i++) r.Key(VirtualKeyShort.TAB);
        Assert.AreEqual(last, r.FocusedId(), "Tab never reached the last setting");
        r.Until(() => { var b = r.El(last).BoundingRectangle; var p = r.El("taskmgr.settings").BoundingRectangle; return b.Height > 0 && b.Top >= p.Top && b.Bottom <= p.Bottom; },
            "the last setting has the keys and is out of view");
        r.Shot("settings-last");
    }

    [TestMethod]
    public void The_start_page_is_only_a_page_there_is_and_the_choices_come_back()
    {
        using var r = new TaskRun("settings-kept");
        r.Click("taskmgr.rail.settings");
        r.Click("taskmgr.settings.startPage");
        r.El("taskmgr.menu.set:startPage=processes");
        r.Key(VirtualKeyShort.ESCAPE);
        bool was = On(r, "hideWhenMinimized");
        r.Click("taskmgr.settings.hideWhenMinimized");
        r.Until(() => On(r, "hideWhenMinimized") != was, "the switch did not turn");
        r.Click("taskmgr.close");
        Assert.IsTrue(Host.Until(() => !r.Up(), 5000), "the window stayed after its close button");
        r.Open();
        r.Click("taskmgr.rail.settings");
        r.Until(() => On(r, "hideWhenMinimized") != was, "the choice was not kept");
        r.Shot("settings-kept");
    }
}
