using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Launcher;

/// The ways in (tray, a request that comes too early or too late, a rest), the display it opens on, the theme that
/// changes under it, what is typed while it opens, and what a screen reader is told.
public partial class LauncherTests
{
    [TestMethod]   // LAU-006, 262, 263: every way in goes through one gate, and the last request wins
    public void The_tray_opens_it_and_the_last_of_many_requests_wins()
    {
        using var r = Rig.Up("uitest-launcher-tray", open: false);
        Second(r.App, "--test-tray=launcher");
        r.Said("mantle: test-tray: launcher: chosen");
        r.Said("launcher: shown (the tray menu)");
        r.Is(() => r.Up_, "the tray's row did not open it");
        // a second request over an open launcher changes nothing
        Second(r.App, "--test-tray=launcher");
        Thread.Sleep(300);
        Assert.AreEqual(1, r.Times(": launcher: shown ("), "an open over an open launcher showed it again");
        Assert.IsFalse(r.Log.Contains("The launcher did not open"), "an open launcher was called a failure");

        // Start pressed five more times, faster than it opens or folds: closed, open, closed, open, closed
        var bar = Host.Uia.FromHandle(Win32.WindowsOf(r.App.Proc.Id, BarApp.WindowTitle)[0]);
        var start = Mid(Host.Until(() => bar.FindFirstDescendant(cf => cf.ByAutomationId("bar.start")), 8000)!);
        PointTo(start);
        for (int i = 0; i < 5; i++) { ZOrder.Click(start.X, start.Y); Thread.Sleep(40); }
        r.Is(() => r.Times(": launcher: shown (") == 3 && r.Times(": launcher: hidden (") == 3, "five quick clicks on Start were not five changes");
        r.Is(() => !r.Up_, "the last click closed it, and it is still on screen");
        Thread.Sleep(700);
        Assert.IsFalse(r.Up_, "it came back after the last request closed it");
        Assert.AreEqual(1, AllWindows(r.App.Proc.Id, Title).Count, "more than one launcher window");
    }

    [TestMethod]   // LAU-019, 272
    public void A_rest_takes_it_away_at_once_and_the_wake_makes_it_ready_again()
    {
        using var r = Rig.Up("uitest-launcher-rest");
        Second(r.App, "--test-rest=on:uitest-game runs");
        r.Said("mantle: test-rest on: ok: ", 15000);
        Assert.AreEqual(0, AllWindows(r.App.Proc.Id, Title).Count, "the launcher's window outlived the rest");
        Assert.IsFalse(r.Log.Contains("gave the keyboard back"), "a rest handed the keyboard to another window:\n" + Tail(r.Log));
        // a request during the rest is refused in words, from the tray as a notice
        Second(r.App, "--test-tray=launcher");
        r.Said("The launcher did not open: Mantle is resting while a game runs (uitest-game runs), so launcher was not shown");
        Assert.AreEqual(0, AllWindows(r.App.Proc.Id, Title).Count, "a launcher was made during the rest");

        Second(r.App, "--test-rest=off:uitest-game exited");
        r.Said("mantle: test-rest off: ok: ", 15000);
        Assert.IsTrue(Host.Until(() => AllWindows(r.App.Proc.Id, Title).Count == 1, 5000), "the launcher was not made again after the rest:\n" + Tail(r.Log));
        r.H = AllWindows(r.App.Proc.Id, Title)[0];
        r.Win = Host.Uia.FromHandle(r.H);
        Assert.IsFalse(r.Up_, "the launcher made again is on screen before it was asked for");
        r.OpenIt();
        r.Type("zephyr");
        r.Is(() => r.Names.Any(n => n.StartsWith("Zephyr", StringComparison.Ordinal)), "the launcher made again finds nothing");
    }

    [TestMethod]   // LAU-003, 031, 266
    public void A_display_change_re_centres_an_open_launcher_and_leaves_a_hidden_one_to_its_next_open()
    {
        using var r = Rig.Up("uitest-launcher-display");
        var home = Rect(r.H);
        // what a new primary display does to it: the window is somewhere else, and WM_DISPLAYCHANGE comes
        SetWindowPos(r.H, IntPtr.Zero, home.L - 90, home.T - 40, 0, 0, 0x1 | 0x4 | 0x10);
        Assert.AreEqual(home.L - 90, Rect(r.H).L, "the window did not move for the test");
        Win32.PostMessageW(r.H, 0x007E, new IntPtr(32), IntPtr.Zero);
        r.Said("launcher: re-centred: the display changed");
        r.Is(() => Rect(r.H).L == home.L && Rect(r.H).T == home.T && Rect(r.H).R == home.R && Rect(r.H).B == home.B, "it did not go back to the middle");
        Assert.IsTrue(r.Up_, "a display change closed it");

        r.Press(VirtualKeyShort.ESCAPE);
        r.Is(() => !r.Up_, "Esc did not close it");
        int said = r.Times("re-centred: the display changed");
        SetWindowPos(r.H, IntPtr.Zero, 5, 5, 0, 0, 0x1 | 0x4 | 0x10);
        Win32.PostMessageW(r.H, 0x007E, new IntPtr(32), IntPtr.Zero);
        Thread.Sleep(700);
        Assert.AreEqual(said, r.Times("re-centred: the display changed"), "a hidden launcher was moved by a display change");
        Assert.IsFalse(r.Up_, "a display change showed it");
        r.OpenIt();
        Assert.AreEqual((home.L, home.T), (Rect(r.H).L, Rect(r.H).T), "the open after a display change is not centred");
    }

    [TestMethod]   // LAU-018
    public void Each_open_checks_the_index_and_builds_it_again_behind_the_rows_at_most_every_30_seconds()
    {
        using var r = Rig.Up("uitest-launcher-fresh", new() { ["apps.index"] = new { ok = true, result = new { ok = true } } });
        r.Is(() => r.Log.Contains("asked apps.index {\"refresh\":true}"), "the first open did not build the index again");
        int rows = r.Log.IndexOf("launcher: first frame with rows", StringComparison.Ordinal), again = r.Log.IndexOf("asked apps.index {\"refresh\":true}", StringComparison.Ordinal);
        Assert.IsTrue(rows >= 0 && rows < again, "the index was built again before the first rows were up:\n" + Tail(r.Log));
        int asked = r.Times("asked apps.index");
        r.Press(VirtualKeyShort.ESCAPE);
        r.Is(() => !r.Up_, "Esc did not close it");
        r.OpenIt();
        r.Is(() => r.Times("asked apps.index") == asked + 1, "the second open did not check the index");
        Thread.Sleep(600);
        Assert.AreEqual(1, r.Times("asked apps.index {\"refresh\":true}"), "the index was built again twice within 30 seconds");
    }

    [TestMethod]   // LAU-036
    public void A_theme_change_keeps_what_is_typed_and_the_next_open_is_in_the_new_theme()
    {
        using var r = Rig.Up("uitest-launcher-retheme", new() { ["apps.search"] = Found(Item("app:one", "app", "Zephyr One", "App"), Item("app:two", "app", "Zephyr Two", "App")) });
        r.Type("zep");
        r.Is(() => r.Names.Contains("Zephyr Two"), "no rows");
        r.Press(VirtualKeyShort.DOWN);
        string sel = r.Sel;
        Second(r.App, "--test-theme=dark");
        r.Said("launcher: theme dark reached it");
        r.Is(() => Host.Luminance(r.El("panel")!.BoundingRectangle) < 110, "the open launcher did not turn dark");
        Assert.AreEqual("zep", r.Typed);
        Assert.AreEqual(sel, r.Sel, "the theme moved the selection");
        Assert.IsTrue(r.Up_, "the theme closed it");
        r.Press(VirtualKeyShort.ESCAPE);
        r.Is(() => !r.Up_, "Esc did not close it");
        Second(r.App, "--test-theme=light");
        r.Is(() => r.Times("launcher: theme light reached it") >= 2 || r.Log.LastIndexOf("launcher: theme light", StringComparison.Ordinal) > r.Log.LastIndexOf("launcher: theme dark", StringComparison.Ordinal), "the theme did not reach a hidden launcher");
        r.OpenIt();
        Thread.Sleep(400);
        Assert.IsTrue(Host.Luminance(r.El("panel")!.BoundingRectangle) > 150, "the next open is not light");
    }

    [TestMethod]   // LAU-039
    public void A_wallpaper_that_cannot_be_pictured_is_said_in_the_footer()
    {
        var bad = Path.Combine(Path.GetTempPath(), "mantle-not-a-picture-" + Guid.NewGuid().ToString("N")[..6] + ".png");
        File.WriteAllText(bad, "this is not a picture");
        try {
            using var r = Rig.Up("uitest-launcher-flat", env: new() { ["MANTLE_TEST_WALLPAPER"] = bad });
            r.Type("zephyr");
            r.Is(() => r.Text("notice") == "The see-through effect is off: Mantle could not picture the screen behind this window.", "the footer says \"" + r.Text("notice") + "\"");
            r.Is(() => r.Names.Any(n => n.StartsWith("Zephyr", StringComparison.Ordinal)), "it finds nothing without its picture");
        } finally { File.Delete(bad); }
    }

    [TestMethod]   // LAU-040
    public void It_comes_up_from_nothing_in_steps_and_never_flashes_whole_first()
    {
        using var r = Rig.Up("uitest-launcher-in", theme: "dark");
        double full = Host.Luminance(r.El("panel")!.BoundingRectangle);
        var at = r.El("panel")!.BoundingRectangle;
        at.Inflate(-at.Width / 3, -at.Height / 3);
        r.Press(VirtualKeyShort.ESCAPE);
        r.Is(() => !r.Up_, "Esc did not close it");
        Thread.Sleep(300);
        double none = Host.Luminance(at);
        using var second = System.Diagnostics.Process.Start(Start(r.App.Profile, r.App.Ud, r.App.Fixture, r.App.Keys, "--test-surface=show:launcher"))!;   // not waited for: the way in is what is looked at
        var seen = new List<double>();
        Assert.IsTrue(Host.Until(() => r.Up_, 8000, 1), "it did not open");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 900) seen.Add(Host.Luminance(at));
        double end = seen[^1], whole = Math.Abs(end - none);
        string all = $"behind {none:0}, whole {end:0} (first open {full:0}): " + string.Join(" ", seen.Select(v => v.ToString("0", System.Globalization.CultureInfo.InvariantCulture)));
        Assert.IsTrue(whole > 12, "the test cannot tell the launcher from what is behind it: " + all);
        Assert.IsTrue(seen.Any(v => Math.Abs(v - none) > whole * 0.1 && Math.Abs(v - end) > whole * 0.1), "no step between nothing and the whole launcher was seen: " + all);
        int landed = seen.FindIndex(v => Math.Abs(v - end) <= whole * 0.05);
        Assert.IsTrue(seen.Skip(landed).All(v => Math.Abs(v - none) > whole * 0.5), "it was whole, then gone again: " + all);
    }

    [TestMethod]   // LAU-041
    public void What_is_typed_while_it_opens_is_all_there_when_it_has_landed()
    {
        using var r = Rig.Up("uitest-launcher-early");                        // once with a click, so the next open may take the keyboard
        r.Press(VirtualKeyShort.ESCAPE);
        r.Is(() => !r.Up_, "Esc did not close it");
        var bar = Host.Uia.FromHandle(Win32.WindowsOf(r.App.Proc.Id, BarApp.WindowTitle)[0]);
        var start = Mid(Host.Until(() => bar.FindFirstDescendant(cf => cf.ByAutomationId("bar.start")), 8000)!);
        Uncover(r, start);
        ZOrder.Click(start.X, start.Y);
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == r.H, 4000, 2), "Start did not give the launcher the keyboard:\n" + Tail(r.Log));
        Keyboard.Type("zephyr n");                                            // from its first moment on screen, during the way in
        r.Is(() => r.Typed == "zephyr n", "typed while it opened: \"" + r.Typed + "\"");
        r.Is(() => r.Names.Count > 0 && r.Names[0].StartsWith("Zephyr Notes", StringComparison.Ordinal), "the rows are not those of what was typed");
    }

    /// The runner's own taskbar can hold the foreground after a close and then lies over the bar, so a click on Start reaches it
    /// and not Mantle (QsClick and NotificationsTests.ClickOnBar have the same guard; theirs wait 350 ms after the click).
    static void Uncover(Rig r, System.Drawing.Point at)
    {
        bool Ours() { GetWindowThreadProcessId(GetAncestor(WindowFromPoint(at), 2), out uint pid); return pid == (uint)r.App.Proc.Id; }
        if (Host.Until(Ours, 1000, 50)) return;
        Console.WriteLine($"launcher click guard: {at} is under '{Win32.Title(GetAncestor(WindowFromPoint(at), 2))}': taking the runner's taskbar off the bar");
        Win32.TaskbarAutoHide(true);
        SetCursorPos(at.X, at.Y - 400);
        ZOrder.Foreground(FindWindowW("Progman", null));
        Assert.IsTrue(Host.Until(Ours, 3000, 100), $"Start at {at} is covered by '{Win32.Title(GetAncestor(WindowFromPoint(at), 2))}': the click would not reach the bar");
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr WindowFromPoint(System.Drawing.Point p);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string? title);

    [TestMethod]   // LAU-055, 057
    public void The_other_keys_belong_to_the_text_and_a_right_click_or_the_wheel_opens_nothing()
    {
        var many = Enumerable.Range(1, 6).Select(i => Item("app:" + i, "app", "Zephyr app " + i, "App"))
            .Concat(Enumerable.Range(1, 4).Select(i => Item("cmd:" + i, "command", "Zephyr command " + i, "Command")))
            .Concat(Enumerable.Range(1, 4).Select(i => Item("set:" + i, "setting", "Zephyr setting " + i, "Setting"))).ToArray();
        using var r = Rig.Up("uitest-launcher-other", new() { ["apps.search"] = Found(many), ["apps.launch"] = new { ok = true, result = new { ok = true } } });
        r.Type("zphyr");
        r.Is(() => r.Names.Count >= 14, "not all rows");
        string sel = r.Sel;
        r.Press(VirtualKeyShort.LEFT, 4);
        Keyboard.Type("e");
        r.Is(() => r.Typed == "zephyr", "the left arrow did not move the caret: \"" + r.Typed + "\"");
        r.Press(VirtualKeyShort.RIGHT, 2);
        r.Press(VirtualKeyShort.BACK);
        r.Is(() => r.Typed == "zepyr", "the right arrow did not move the caret: \"" + r.Typed + "\"");
        Assert.AreEqual(sel, r.Sel, "an arrow to the side moved the selection");

        var list = r.El("results")!;
        var first = Rows(r.Win)[0];
        int windows = Win32.WindowsOf(r.App.Proc.Id, null).Count;
        Mouse.RightClick(Mid(first));
        Thread.Sleep(500);
        Assert.AreEqual(windows, Win32.WindowsOf(r.App.Proc.Id, null).Count, "a right click on a row opened a window");
        Assert.AreEqual(0, r.Win.FindAllDescendants(cf => cf.ByControlType(ControlType.Menu)).Length + r.Win.FindAllDescendants(cf => cf.ByControlType(ControlType.MenuItem)).Length, "a right click on a row opened a menu");
        Assert.IsFalse(r.Log.Contains("Enter on "), "a right click opened a row");
        Assert.IsTrue(r.Up_, "a right click inside closed it");

        int top = first.BoundingRectangle.Top;
        PointTo(new(Mid(first).X + 8, Mid(first).Y + 4));                     // a real move: the wheel goes to what WinUI heard the pointer on
        Wheel(-5);
        r.Is(() => Rows(r.Win)[0].BoundingRectangle.Top < top || Rows(r.Win)[0].IsOffscreen, "the wheel did not scroll the list");
        Assert.IsTrue(r.Up_ && r.Typed == "zepyr", "the wheel did more than scroll");
        Assert.IsNotNull(list);
    }

    [TestMethod]   // LAU-045
    public void A_screen_reader_hears_the_search_line_the_list_its_rows_and_the_count()
    {
        using var r = Rig.Up("uitest-launcher-uia", new() { ["apps.search"] = Found(Item("app:one", "app", "Zephyr One", "App"), Item("app:two", "app", "Zephyr Two", "App")) });
        var q = r.El("q")!;
        Assert.AreEqual("Search apps, files, settings, commands, power actions, or a URL", q.Name);
        Assert.AreEqual(ControlType.Edit, q.ControlType);
        var list = r.El("results")!;
        Assert.AreEqual("Results", list.Name);
        Assert.AreEqual(ControlType.List, list.ControlType);
        r.Is(() => r.Names.Count == 2, "no rows");
        foreach (var row in Rows(r.Win)) Assert.AreEqual(ControlType.ListItem, row.ControlType);
        CollectionAssert.AreEqual(new[] { "selected", "" }, Rows(r.Win).Select(Status).ToArray(), "which row is selected is not said");
        var count = r.El("counts")!;
        Assert.AreEqual("2 results", count.Name);
        Assert.AreEqual(LiveSetting.Polite, count.Properties.LiveSetting.Value, "the count is not announced");
        r.Set("apps.search", Found(Item("app:one", "app", "Zephyr One", "App")));
        r.Type("one");
        r.Is(() => r.Text("counts") == r.Names.Count + (r.Names.Count == 1 ? " result" : " results"), "the count is \"" + r.Text("counts") + "\"");
    }

    [TestMethod]   // LAU-066, 008 (Win+X), 264
    public void Quick_links_come_up_in_their_own_mode_with_each_access_letter_underlined()
    {
        using var r = Rig.Up("uitest-launcher-letters", open: false);
        Second(r.App, "--test-chord=Win+X");
        r.Is(() => r.Up_, "Win+X did not open it");
        r.Is(() => r.Names.Count == 18, "not Windows' 18 rows");
        r.Said("ms after the open (quick links; 18 row(s))");                 // its first frame is already Quick links, never the search first
        r.Is(() => Placeholder(r) == "Quick links: press a letter", "the box says: " + Placeholder(r));
        var row = Rows(r.Win).First(e => e.Name.StartsWith("Device Manager", StringComparison.Ordinal));
        Assert.AreEqual("M", row.Properties.AccessKey.ValueOrDefault, "the row does not say its access letter");
        var name = row.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).First(t => t.Name == "Device Manager");
        Thread.Sleep(500);                                                    // landed
        Host.Screenshot("launcher-quick-links");
        var lines = Lines(name.BoundingRectangle);
        Assert.AreEqual(1, lines.Count, "not one line under one letter: " + string.Join(", ", lines));
        Assert.IsTrue(lines[0].From is > 34 and < 75 && lines[0].Long < 20, "the line is not under the M of Manager: " + lines[0]);
        Assert.AreEqual(1, AllWindows(r.App.Proc.Id, Title).Count, "Win+X made another window");
    }

    /// The level strokes of 9 DIP or longer in a line of text (no letter of the text has one that long), from its left edge, in DIP.
    static List<(double From, double Long)> Lines(System.Drawing.Rectangle at)
    {
        var px = Win32.Grab(at.X, at.Y, at.Width, at.Height);
        double s = at.Height >= 28 ? at.Height / 19.0 : 1;
        int L(int x, int y) { int i = (y * at.Width + x) * 4; return (px[i] * 11 + px[i + 1] * 59 + px[i + 2] * 30) / 100; }
        var found = new List<(double, double)>();
        for (int y = at.Height / 2; y < at.Height; y++)
        {
            int ground = L(at.Width - 1, y), from = -1;
            for (int x = 0; x <= at.Width; x++)
            {
                bool ink = x < at.Width && Math.Abs(L(x, y) - ground) > 40;
                if (ink && from < 0) from = x;
                if (!ink && from >= 0) { if (x - from >= 9 * s) found.Add((from / s, (x - from) / s)); from = -1; }
            }
        }
        return found.GroupBy(l => Math.Round(l.Item1 / 3)).Select(g => g.First()).ToList();   // a thick line is one line
    }
}
