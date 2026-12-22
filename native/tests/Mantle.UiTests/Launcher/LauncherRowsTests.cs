using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Launcher;

/// The launcher's rows: the keys and the pointer on them, what is said when there are none, and how they are drawn.
public partial class LauncherTests
{
    static object LongList() => Found([.. Enumerable.Range(1, 6).Select(i => Item("app:a" + i, "app", "Alpha " + i, "App")),
        .. Enumerable.Range(1, 4).Select(i => Item("setting:s" + i, "setting", "Sigma " + i, "Settings")), .. Enumerable.Range(1, 6).Select(i => Item("power:p" + i, "power", "Pi " + i, "Power"))]);

    static bool OnScreen(Rig r, AutomationElement? e)
    {
        var list = r.El("results")?.Parent?.BoundingRectangle ?? default;
        if (e == null || list.Height == 0) return false;
        var b = e.BoundingRectangle;
        return b.Height > 0 && b.Top >= list.Top - 1 && b.Bottom <= list.Bottom + 1;
    }

    [TestMethod]   // LAU-048, 049, 051
    public void In_a_long_list_the_keys_wrap_or_stop_and_the_selected_row_is_always_in_view()
    {
        using var r = Rig.Up("uitest-launcher-long", new() { ["apps.search"] = LongList() });
        r.Is(() => r.Names.Count == 16, "not the 16 rows");
        AutomationElement Row() => Rows(r.Win).First(e => e.Properties.ItemStatus.ValueOrDefault == "selected");
        AutomationElement? Head() => r.El("results")!.FindFirstChild(cf => cf.ByControlType(ControlType.Text));
        Assert.AreEqual("Alpha 1", r.Sel);
        r.Press(VirtualKeyShort.PRIOR);
        Assert.AreEqual("Alpha 1", r.Sel, "Page Up on the first row wrapped");
        for (int i = 0; i < 17; i++)
        {
            r.Is(() => OnScreen(r, Row()), "row " + i + " (" + r.Sel + ") is not in view");
            r.Press(VirtualKeyShort.DOWN);
        }
        r.Is(() => r.Sel == "Alpha 2", "Down sixteen times and once more is not back past the top");
        r.Press(VirtualKeyShort.UP);
        r.Is(() => r.Sel == "Alpha 1" && OnScreen(r, Head()), "the first row does not bring its group's heading into view");
        r.Press(VirtualKeyShort.UP);
        r.Is(() => r.Sel == "Pi 6" && OnScreen(r, Row()), "Up on the first row did not wrap to the last");
        r.Press(VirtualKeyShort.NEXT);
        Assert.AreEqual("Pi 6", r.Sel, "Page Down on the last row wrapped");
        r.Press(VirtualKeyShort.PRIOR);
        r.Is(() => r.Sel != "Pi 6" && OnScreen(r, Row()), "Page Up did not move");
        r.Press(VirtualKeyShort.PRIOR, 4);
        r.Is(() => r.Sel == "Alpha 1", "Page Up does not end on the first row");

        r.Press(VirtualKeyShort.TAB);
        r.Is(() => r.Sel == "Sigma 1", "Tab did not go to the next group");
        r.Press(VirtualKeyShort.TAB);
        r.Is(() => r.Sel == "Pi 1" && OnScreen(r, Row()), "Tab did not go to the third group");
        r.Press(VirtualKeyShort.TAB);
        r.Is(() => r.Sel == "Alpha 1", "Tab on the last group did not wrap");
        r.Chord(VirtualKeyShort.SHIFT, VirtualKeyShort.TAB);
        r.Is(() => r.Sel == "Pi 1", "Shift+Tab did not go back a group");
        StringAssert.Contains(r.Hint, "Tab Next group");
        Assert.AreEqual("focused", Status(r.El("field-line")), "Tab took the keyboard off the search line");
    }

    [TestMethod]   // LAU-052, 093, 094, 095, 096
    public void Enter_runs_once_per_press_and_a_failure_is_said_under_the_row()
    {
        using var r = Rig.Up("uitest-launcher-fire", new()
        {
            ["apps.search"] = Found(Item("app:one", "app", "Zephyr One", "App"), Item("app:two", "app", "Zephyr Two", "App")),
            ["apps.launch"] = new { ok = false, error = "The app is not there any more.", delay = 500 },
        });
        r.Is(() => r.Names.Count == 2, "not the two rows");
        const string Asked = "launcher: asked apps.launch";
        for (int i = 0; i < 12; i++) { Keyboard.Press(VirtualKeyShort.RETURN); Thread.Sleep(30); }   // held down: Windows repeats the key
        Keyboard.Release(VirtualKeyShort.RETURN);
        r.Is(() => Status(r.El("launcher.note")) == "failed", "no note under the row for a launch that failed");
        Assert.AreEqual(1, r.Times(Asked), "a held Enter asked more than once\n" + Tail(r.Log));
        StringAssert.Contains(r.Text("launcher.note"), "The app is not there any more.");
        var note = r.El("launcher.note")!.BoundingRectangle;
        var rows = Rows(r.Win);
        Assert.IsTrue(note.Top >= rows[0].BoundingRectangle.Bottom - 1 && note.Bottom <= rows[1].BoundingRectangle.Top + 1, "the note is not between its row and the next");
        Host.Screenshot("launcher-note-failed");
        Assert.IsTrue(r.Up_, "it closed although nothing was opened");

        // pressed again: asked again; two presses while it is still going: one
        r.Press(VirtualKeyShort.RETURN);
        Thread.Sleep(100);
        r.Press(VirtualKeyShort.RETURN);
        r.Said("held back, it is already going");
        Thread.Sleep(800);
        Assert.AreEqual(2, r.Times(Asked), "a second press after the failure is one more ask, and a third during it none\n" + Tail(r.Log));

        // another row: the note goes; a new query: the same
        r.Press(VirtualKeyShort.DOWN);
        r.Is(() => r.El("launcher.note") is null, "the note stayed when another row was selected");
        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => Status(r.El("launcher.note")) == "failed", "no note on the second row");
        r.Type("z");
        r.Is(() => r.El("launcher.note") is null, "the note stayed over a new query");

        // it works again: opened, and the launcher goes
        r.Set("apps.launch", new { ok = true, result = new { ok = true, reason = "opened" } });
        r.Press(VirtualKeyShort.RETURN);
        r.Said("launcher: hidden (launched)");
        r.Is(() => !r.Up_, "it stayed after a launch that worked");
    }

    [TestMethod]   // LAU-054, 062, 097..100
    public void A_power_row_that_asks_first_arms_confirms_and_can_be_taken_back()
    {
        using var r = Rig.Up("uitest-launcher-power", new()
        {
            ["apps.search"] = Found(Restart, Item("power:lock", "power", "Lock", "Lock this PC", path: "lock")),
            ["launcher.power"] = new { ok = true, result = new { ok = true, dryRun = true, reason = "dry run" } },
        });
        r.Is(() => r.Names.Count == 2, "not the two rows");
        const string Asked = "launcher: asked launcher.power";
        StringAssert.StartsWith(r.Hint, "Enter Restart");
        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => r.Sel == "Restart now?", "the row does not ask");
        StringAssert.StartsWith(r.Hint, "Enter Confirm  Esc Cancel");
        Assert.AreEqual(0, r.Times(Asked), "the first Enter already did it");
        Host.Screenshot("launcher-power-armed");
        r.Press(VirtualKeyShort.ESCAPE);
        r.Is(() => r.Sel == "Restart" && r.Up_, "the first Esc did not take the ask back and stay open");

        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => r.Sel == "Restart now?", "it does not ask again");
        r.Press(VirtualKeyShort.DOWN);
        r.Is(() => r.Sel == "Lock" && r.Names[0] == "Restart", "moving off the row did not take the ask back");
        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => r.Times(Asked) == 1, "Lock asks first, or did nothing");
        StringAssert.Contains(r.Log, "\"action\":\"lock\",\"confirmed\":false");
        r.Is(() => Status(r.El("launcher.note")) == "ok", "the dry run is not said under the row");

        r.Press(VirtualKeyShort.UP);
        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => r.Sel == "Restart now?", "it does not ask the third time");
        r.Press(VirtualKeyShort.RETURN);                                     // too soon: a double tap is not an answer
        Assert.AreEqual(1, r.Times(Asked), "a double tap on Enter restarted the machine");
        Thread.Sleep(400);
        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => r.Times(Asked) == 2, "the second Enter is not the answer");
        StringAssert.Contains(r.Log, "\"action\":\"restart\",\"confirmed\":true");

        Thread.Sleep(300);
        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => r.Sel == "Restart now?", "it does not ask the fourth time");
        r.Said("launcher: the ask ran out", 7000);
        r.Is(() => r.Sel == "Restart", "the ask that ran out is still shown");
        r.Press(VirtualKeyShort.ESCAPE);
        r.Is(() => !r.Up_, "Esc with nothing to take back did not close it");
        Assert.AreEqual(2, r.Times(Asked), "something else ran");
    }

    [TestMethod]   // LAU-056
    public void The_pointer_selects_only_when_it_moves_and_a_click_or_double_click_opens_once()
    {
        using var r = Rig.Up("uitest-launcher-pointer", new()
        {
            ["apps.search"] = Found(Item("app:one", "app", "Zephyr One", "App"), Item("app:two", "app", "Zephyr Two", "App"), Item("app:three", "app", "Zephyr Three", "App")),
            ["apps.launch"] = new { ok = false, error = "no", delay = 300 },
        });
        r.Is(() => r.Names.Count == 3, "not the three rows");
        var third = Mid(Rows(r.Win)[2]);
        PointTo(third);
        r.Is(() => r.Sel == "Zephyr Three", "the pointer over a row did not select it");
        r.Press(VirtualKeyShort.HOME);
        r.Is(() => r.Sel == "Zephyr One", "Home did not move the selection off the row under the pointer");
        r.Type("z");                                                         // the rows are made again under a pointer that lies still
        Thread.Sleep(600);
        Assert.AreEqual("Zephyr One", r.Sel, "a pointer that did not move took the selection back");
        Assert.AreEqual(0, r.Times("launcher: asked apps.launch"));
        ZOrder.Click(third.X, third.Y);
        ZOrder.Click(third.X, third.Y);
        r.Said("launcher: Enter on \"Zephyr Three\": FAILED");
        Thread.Sleep(500);
        Assert.AreEqual(1, r.Times("launcher: asked apps.launch"), "a double click asked twice\n" + Tail(r.Log));
        Assert.AreEqual("focused", Status(r.El("field-line")), "a click on a row took the keyboard off the search line");
    }

    [TestMethod]   // LAU-061, 063, 064
    public void Each_kind_of_row_has_its_own_hint_a_name_that_fits_and_a_letter_when_its_icon_is_broken()
    {
        const string Png = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";
        string longName = "Zephyr " + string.Join(' ', Enumerable.Repeat("extraordinarily", 12));
        using var r = Rig.Up("uitest-launcher-kinds", new()
        {
            ["apps.search"] = Found(Item("app:good", "app", "Good", "App", icon: Png), Item("app:bad", "app", "Kite", "App", icon: "data:image/png;base64,AAAA"),
                Item("app:long", "app", longName, "App"), Item("app:none", "app", "", "App"), Item("command:c", "command", "Get-Thing", "PowerShell"),
                Item("setting:s", "setting", "Display", "Settings"), Item("power:lock", "power", "Lock", "Lock this PC", path: "lock")),
        });
        r.Is(() => r.Names.Count == 7, "not the seven rows");
        CollectionAssert.Contains(r.Names, "(unnamed)");
        AutomationElement Named(string n) => Rows(r.Win).First(e => e.Name == n);
        List<string> TextsOf(string n) => Named(n).FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).Where(e => !e.IsOffscreen).Select(e => e.Name).ToList();
        r.Said("launcher: an app icon did not decode");
        r.Is(() => TextsOf("Kite").Contains("K"), "no letter for a broken icon: " + string.Join("|", TextsOf("Kite")));
        Assert.IsFalse(TextsOf("Good").Contains("G"), "a letter over a good icon");
        double s = Win32.GetDpiForWindow(r.H) / 96.0;
        foreach (var row in Rows(r.Win)) Assert.AreEqual(36 * s, row.BoundingRectangle.Height, 1.5, "row \"" + row.Name + "\" is not 36 DIP tall");
        var longText = Named(longName).BoundingRectangle;
        Assert.IsTrue(longText.Right <= r.El("panel")!.BoundingRectangle.Right, "a long name runs out of the panel");
        PointTo(Mid(Named(longName)));
        r.Is(() => Host.Uia.GetDesktop().FindAllChildren(cf => cf.ByProcessId(r.App.Proc.Id)).SelectMany(w => w.FindAllDescendants(cf => cf.ByControlType(ControlType.ToolTip))).Concat(
            r.Win.FindAllDescendants(cf => cf.ByControlType(ControlType.ToolTip))).Any(t => t.Name.Contains("extraordinarily") || t.FindAllDescendants().Any(c => c.Name.Contains("extraordinarily"))), "no tooltip for a name that is cut off", 6000);
        Host.Screenshot("launcher-kinds");

        r.Press(VirtualKeyShort.HOME);
        var hints = new Dictionary<string, string>();
        for (int i = 0; i < 7; i++) { string at = r.Sel; Thread.Sleep(120); hints[at] = r.Hint; r.Press(VirtualKeyShort.DOWN); }
        StringAssert.StartsWith(hints["Good"], "Enter Open");
        StringAssert.StartsWith(hints["Get-Thing"], "Enter Run");
        StringAssert.StartsWith(hints["Display"], "Enter Open");
        StringAssert.StartsWith(hints["Lock"], "Enter Lock");
        foreach (var h in hints.Values) { StringAssert.Contains(h, "Tab Next group"); StringAssert.EndsWith(h, "Esc Close"); }
    }

    [TestMethod]   // LAU-072, 073, 077, 078, 079, 080, 081
    public void Every_kind_of_nothing_and_of_failure_says_what_it_is()
    {
        using var r = Rig.Up("uitest-launcher-states", new() { ["apps.search"] = new { ok = true, delay = 5000, result = new { items = Array.Empty<object>(), sources = new[] { Source("apps") } } } }, open: false);
        r.OpenIt(click: false);
        r.Is(() => r.Text("launcher.none") == "Getting your apps ready…", "a slow first answer does not say it is getting the apps ready: \"" + r.Text("launcher.none") + "\"");
        Assert.AreEqual("Loading", r.Text("counts"));
        Host.Screenshot("launcher-getting-ready");
        r.Is(() => r.Text("launcher.none").StartsWith("No apps to show yet. Type to search"), "an empty answer says: " + r.Text("launcher.none"), 9000);
        Assert.AreEqual("No results", r.Text("counts"));
        Assert.AreEqual("Esc Close", r.Hint, "the hint with no rows");
        Mouse.Click(Mid(r.El("q")!));
        Thread.Sleep(200);

        r.Set("apps.search", new { ok = false, error = "boom" });
        r.Type("a");
        r.Is(() => r.Text("launcher.problem").StartsWith("The search did not answer (boom). Type again to retry;"), "a failed search says: " + r.Text("launcher.problem"));
        Host.Screenshot("launcher-search-failed");
        r.Set("apps.search", new { thrown = true, ok = false, error = "gone" });
        r.Type("ab");
        r.Is(() => r.Text("launcher.problem").StartsWith("The search did not run: Mantle did not answer."), "a search that never ran says: " + r.Text("launcher.problem"));

        // a slow answer to an old query never replaces the new query's rows
        r.Set("apps.search", new { ok = true, delay = 1500, result = new { items = new[] { Item("app:old", "app", "Old answer") }, sources = new[] { Source("apps") } } });
        r.Type("abc");
        Thread.Sleep(200);
        r.Set("apps.search", Found(Item("app:new", "app", "New answer")));
        r.Type("abcd");
        r.Is(() => r.Names.Contains("New answer"), "no rows for the new query");
        Assert.AreEqual("", r.Text("launcher.problem"), "the old failure is still shown over an answer");
        Thread.Sleep(1800);
        Assert.IsFalse(r.Names.Contains("Old answer"), "an old query's late answer replaced the rows");

        // sources that could not be read, and the helper
        r.Set("apps.search", FoundWith([Source("apps", "error", "denied"), Source("commands", "error", "bad json")], Item("setting:s", "setting", "Display")));
        r.Set("helper", new { ok = false, starting = false, reason = "exit 3" });
        r.Type("d");
        r.Is(() => r.Text("notice").StartsWith("Your apps could not be listed"), "no line for the apps source: " + r.Text("notice"));
        Assert.AreEqual("Your PowerShell commands could not be read.", r.Text("launcher.notice-2"));
        StringAssert.StartsWith(r.Text("launcher.notice-3"), "App icons are unavailable because Mantle's helper stopped");
        r.Is(() => r.Names.Contains("Display"), "a bad source hid the good rows");
        Host.Screenshot("launcher-sources");
        r.Set("apps.search", Found(Item("setting:s", "setting", "Display")));
        r.Set("helper", new { ok = true });
        r.Type("di");
        r.Is(() => r.Text("notice") == "" && r.Text("launcher.notice-2") == "", "the lines stayed after everything answered: " + r.Text("notice"));
    }

    [TestMethod]   // LAU-032..040
    [DataRow("light")]
    [DataRow("dark")]
    public void It_wears_the_theme_and_says_so_with_the_same_parts(string theme)
    {
        using var r = Rig.Up("uitest-launcher-" + theme, new() { ["apps.search"] = Found(Item("app:one", "app", "Zephyr One", "App"), Item("app:two", "app", "Zephyr Two", "App"), Item("setting:s", "setting", "Display", "Settings"), Restart) }, theme);
        r.Is(() => r.Names.Count == 4, "not the four rows");
        PointTo(new System.Drawing.Point(4, 4));
        Thread.Sleep(500);
        Host.Screenshot("launcher-theme-" + theme);
        double lum = Host.Luminance(r.El("panel")!.BoundingRectangle);
        if (theme == "dark") Assert.IsTrue(lum < 110, "a dark launcher of luminance " + lum);
        else Assert.IsTrue(lum > 150, "a light launcher of luminance " + lum);
        Assert.AreEqual("4 results", r.Text("counts"));
        CollectionAssert.AreEqual(new[] { "on", "", "", "" }, Ticks(r.Win));
        // the shadow's room at the window's edges is see-through: the same pixels with the launcher up and gone
        var w = Rect(r.H);
        System.Drawing.Rectangle[] room = [new(w.L, w.T, w.R - w.L, 6), new(w.L, w.B - 6, w.R - w.L, 6), new(w.L, w.T, 6, w.B - w.T), new(w.R - 6, w.T, 6, w.B - w.T)];
        var up = room.Select(Host.Luminance).ToArray();
        r.Press(VirtualKeyShort.ESCAPE);
        r.Is(() => !r.Up_, "Esc did not close it");
        Thread.Sleep(600);
        for (int i = 0; i < 4; i++)
        {
            double gone = Host.Luminance(room[i]);
            Assert.IsTrue(Math.Abs(up[i] - gone) < 14, $"the window paints its shadow's room (edge {i}): {up[i]:0} with the launcher up, {gone:0} without");
        }
    }

    [TestMethod]   // LAU-046
    public void The_keyboard_stays_on_the_search_line_whatever_is_clicked()
    {
        using var r = Rig.Up("uitest-launcher-field", new() { ["apps.search"] = Found(Item("app:one", "app", "Zephyr One", "App")) }, open: false);
        r.OpenIt(click: false);
        r.Is(() => r.Names.Count == 1, "no rows");
        r.Is(() => Status(r.El("field-line")) == "focused", "the search line does not have the focus on open");
        var list = r.El("panel")!.BoundingRectangle;
        ZOrder.Click(list.Left + list.Width / 2, list.Bottom - 70);          // empty space under the rows
        Thread.Sleep(300);
        Keyboard.Type("zep");
        r.Is(() => r.Typed == "zep", "typing after a click in the empty list did not reach the search line: \"" + r.Typed + "\"");
        var head = r.El("results")!.FindFirstChild(cf => cf.ByControlType(ControlType.Text));
        Mouse.Click(Mid(head!));
        Thread.Sleep(200);
        Keyboard.Type("hyr");
        r.Is(() => r.Typed == "zephyr", "typing after a click on a heading did not reach the search line: \"" + r.Typed + "\"");
        Assert.IsTrue(r.Up_, "a click inside closed it");
    }
}
