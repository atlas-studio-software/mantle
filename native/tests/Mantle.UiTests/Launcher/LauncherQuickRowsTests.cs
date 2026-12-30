using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Launcher;

/// <summary>
/// Quick links' rows, LAU-108..112, and the launcher closing after a power action, LAU-210. The answers are the test's
/// (MANTLE_TEST_LAUNCHER_ANSWERS), so a link that fails and an action that "went through" can be shown with nothing done.
/// LauncherQuickLinksTests drives the same mode against the real feature, where every action is a dry run.
/// </summary>
public partial class LauncherTests
{
    static object Went(bool ok, string? reason = null) => new { ok = true, result = reason == null ? (object)new { ok } : new { ok, reason } };

    static void QuickLinksOver(Rig r)
    {
        Second(r.App, "--test-chord=Win+X");
        r.Is(() => r.Names.Count == 18 && r.Names[0] == "Installed apps", "Win+X did not show Quick links", 8000);
        r.Is(() => Win32.GetForegroundWindow() == r.H, "the launcher lost the keyboard");
    }

    [TestMethod]
    public void Quick_links_is_a_fixed_page_of_three_groups_with_its_keys_at_the_foot_and_nothing_is_searched()
    {
        using var r = Rig.Up("uitest-launcher-quick-page", new() { ["quicklinks.open"] = Went(false, "not this time") });
        int asked = r.Times(": launcher: asked ");
        QuickLinksOver(r);
        CollectionAssert.AreEqual(new[] { "Tools", "Open", "Power and desktop" }, Heads(r).ToArray());
        Assert.AreEqual("Letter Open  Enter Open  Esc Close", r.Hint.Trim());
        Assert.IsTrue(r.El("q")!.Patterns.Value.Pattern.IsReadOnly.Value, "the box takes text");
        r.Press(VirtualKeyShort.KEY_Z);                                      // no row has it
        r.Press(VirtualKeyShort.KEY_4);
        r.Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_V);             // Event Viewer's letter, but with a modifier
        Thread.Sleep(500);
        Assert.AreEqual(0, r.Times("asked quicklinks."), "a key with no row did something\n" + Tail(r.Log));
        Assert.AreEqual("Installed apps", r.Sel, "a key with no row moved the selection");
        Assert.AreEqual("", r.Typed, "a letter was typed in the box");
        Assert.AreEqual(18, r.Names.Count);
        Assert.AreEqual(asked, r.Times(": launcher: asked "), "Quick links asked for something");
    }

    [TestMethod]
    public void A_letter_in_any_case_sends_its_rows_id_and_nothing_else()
    {
        using var r = Rig.Up("uitest-launcher-quick-letter", new() { ["quicklinks.open"] = Went(false, "not this time") });
        QuickLinksOver(r);
        r.Press(VirtualKeyShort.KEY_V);
        r.Is(() => r.Times("asked quicklinks.open {\"link\":\"events\"}") == 1, "v did not send Event Viewer's id, and only that");
        Assert.AreEqual("Event Viewer", r.Sel);
        r.Is(() => Under(r, "Event Viewer").Contains("not this time", StringComparison.OrdinalIgnoreCase), "the answer is not under the row: " + Under(r, "Event Viewer"));
        r.Chord(VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_M);
        r.Is(() => r.Times("asked quicklinks.open {\"link\":\"devices\"}") == 1, "M did not send Device Manager's id, and only that");
        Assert.AreEqual("Device Manager", r.Sel);
        Assert.AreEqual(2, r.Times("asked quicklinks."), "more was sent than the two rows");
    }

    [TestMethod]
    public void The_shut_down_submenu_opens_by_U_or_Right_asks_first_where_it_must_and_goes_back_by_Left_or_Esc()
    {
        using var r = Rig.Up("uitest-launcher-quick-sub", new() { ["quicklinks.power"] = Went(false, "not this time") });
        string[] sub = ["Sign out", "Sleep", "Hibernate", "Shut down", "Restart"];
        QuickLinksOver(r);
        r.Press(VirtualKeyShort.RIGHT);
        Thread.Sleep(200);
        Assert.AreEqual(18, r.Names.Count, "Right on a plain row opened something");
        r.Press(VirtualKeyShort.DOWN, 16);
        r.Is(() => r.Sel == "Shut down or sign out", "not on the submenu's row: " + r.Sel);
        r.Press(VirtualKeyShort.RIGHT);
        r.Is(() => r.Names.SequenceEqual(sub), "Right did not open the submenu");
        Assert.AreEqual("Letter Open  Enter Open  Esc Back", r.Hint.Trim());
        r.Press(VirtualKeyShort.LEFT);
        r.Is(() => r.Names.Count == 18 && r.Sel == r.Names[0], "Left did not go back to the top of the list, selected: " + r.Sel);   // as Electron's quickBack
        r.Press(VirtualKeyShort.KEY_U);
        r.Is(() => r.Names.SequenceEqual(sub), "U did not open the submenu");

        // these ask first: one press sends nothing
        foreach (var (key, name, action) in new[] { (VirtualKeyShort.KEY_I, "Sign out", "signout"), (VirtualKeyShort.KEY_U, "Shut down", "shutdown"), (VirtualKeyShort.KEY_R, "Restart", "restart") })
        {
            r.Press(key);
            r.Said("quick links: " + name + " is armed: Press " + key.ToString()[^1] + " again to ");
            Assert.AreEqual(0, r.Times("asked quicklinks.power {\"action\":\"" + action + "\""), "one press sent " + name);
        }
        Thread.Sleep(400);
        r.Press(VirtualKeyShort.KEY_R);
        r.Is(() => r.Times("asked quicklinks.power {\"action\":\"restart\",\"confirmed\":true}") == 1, "the second press is not the answer");
        // Sleep does not
        r.Press(VirtualKeyShort.KEY_S);
        r.Is(() => r.Times("asked quicklinks.power {\"action\":\"sleep\"") == 1, "Sleep did not go through at once");
        Assert.AreEqual(2, r.Times("asked quicklinks.power"), "more was sent than Restart and Sleep");
        r.Press(VirtualKeyShort.ESCAPE);
        r.Is(() => r.Names.Count == 18 && r.Up_, "Esc in the submenu did not go back");
    }

    [TestMethod]
    public void Search_and_Run_in_Quick_links_switch_the_same_window_and_Win_X_again_closes_it()
    {
        using var r = Rig.Up("uitest-launcher-quick-switch", new()
        {
            ["apps.search"] = Found(Item("app:one", "app", "Repair Shop", "App")),
            ["run.history"] = History("synthpad"),
        });
        QuickLinksOver(r);
        int shown = r.Times("launcher: shown");
        r.Press(VirtualKeyShort.KEY_S);
        r.Is(() => r.Names.SequenceEqual(["Repair Shop"]), "S did not go to the search");
        Assert.AreEqual("", r.Typed, "the box is not empty");
        QuickLinksOver(r);
        r.Press(VirtualKeyShort.KEY_R);
        r.Is(() => r.Names.SequenceEqual(["synthpad"]) && r.Typed == "synthpad", "R did not go to Run on its last line");
        QuickLinksOver(r);                                                   // over Run, Win+X brings Quick links back
        Assert.AreEqual(shown, r.Times("launcher: shown"), "a switch closed the launcher and opened it again");
        Assert.AreEqual(1, AllWindows(r.App.Proc.Id, Title).Count, "a switch made another window");
        Second(r.App, "--test-chord=Win+X");
        r.Is(() => !r.Up_, "Win+X over Quick links did not close it", 8000);
    }

    [TestMethod]
    public void A_quick_link_that_fails_says_why_under_its_row_and_one_that_went_through_closes_the_launcher()
    {
        using var r = Rig.Up("uitest-launcher-quick-fail", new() { ["quicklinks.open"] = Went(false) });
        QuickLinksOver(r);
        r.Press(VirtualKeyShort.KEY_V);
        r.Is(() => Under(r, "Event Viewer").EndsWith("Event Viewer didn't open, and no reason came back."), "a silent failure says: " + Under(r, "Event Viewer"));
        Host.Screenshot("launcher-quick-failed");
        r.Set("quicklinks.open", new { ok = false, thrown = true, error = "the pipe is closed" });
        r.Press(VirtualKeyShort.KEY_M);
        r.Is(() => Under(r, "Device Manager").EndsWith("The quick link request failed: the pipe is closed"), "a failed request says: " + Under(r, "Device Manager"));
        Thread.Sleep(1700);
        Assert.IsTrue(r.Up_, "a failure closed the launcher");

        r.Set("quicklinks.open", Went(true, "Opened the classic page instead"));
        r.Press(VirtualKeyShort.KEY_V);
        r.Is(() => Under(r, "Event Viewer").EndsWith("Opened the classic page instead"), "the note is not said: " + Under(r, "Event Viewer"));
        Thread.Sleep(500);
        Assert.IsTrue(r.Up_, "it closed before the note could be read");
        r.Is(() => !r.Up_, "it stayed after the note", 3000);

        r.Set("quicklinks.open", Went(true));
        QuickLinksOver(r);
        var at = System.Diagnostics.Stopwatch.StartNew();
        r.Press(VirtualKeyShort.KEY_V);
        r.Is(() => !r.Up_, "it stayed after a link that opened");
        Assert.IsTrue(at.ElapsedMilliseconds < 1300, "with nothing to read it waited " + at.ElapsedMilliseconds + " ms");
    }

    [TestMethod]   // LAU-210
    public void A_power_action_that_went_through_closes_the_launcher_and_one_that_did_not_leaves_it_open()
    {
        using var r = Rig.Up("uitest-launcher-power-done", new()
        {
            ["apps.search"] = Found(Item("power:lock", "power", "Lock", "Lock this PC", path: "lock")),
            ["launcher.power"] = Went(false, "Windows refused"),
        });
        r.Is(() => r.Sel == "Lock", "no Lock row");
        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => Status(r.El("launcher.note")) == "failed", "the refusal is not said");
        Thread.Sleep(600);
        Assert.IsTrue(r.Up_, "a refused action closed the launcher");
        r.Set("launcher.power", Went(true));
        r.Press(VirtualKeyShort.RETURN);
        r.Said("launcher: hidden (launched)");
        r.Is(() => !r.Up_, "the launcher stayed after the action went through");
        Assert.AreEqual(2, r.Times("asked launcher.power {\"id\":\"power:lock\",\"action\":\"lock\""));
    }
}
