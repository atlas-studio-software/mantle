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

    /// Turns the wheel until the setting is in the part of the page that shows: a click lands on the screen, not on the element.
    static void See(TaskRun r, string id)
    {
        var page = r.El("taskmgr.settings").BoundingRectangle;
        Mouse.Position = new System.Drawing.Point(page.X + page.Width / 2, page.Y + page.Height / 2);
        r.Until(() =>
        {
            var b = r.El(id).BoundingRectangle;
            if (b.Height > 0 && b.Top >= page.Top && b.Bottom <= page.Bottom) return true;
            Mantle.UiTests.FrameProbe.Wheel(b.Top < page.Top ? 1 : -1);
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
