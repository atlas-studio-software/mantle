using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Launcher;

/// The launcher's window: where it is, how it closes, and what it does with the mouse and the keyboard around it.
public partial class LauncherTests
{
    [TestMethod]   // LAU-001, 002
    public void The_window_is_on_top_frameless_off_the_taskbar_and_centred_at_each_open()
    {
        using var r = Rig.Up("uitest-launcher-window", open: false);
        SetWindowPos(r.H, IntPtr.Zero, 5, 5, 0, 0, 0x1 | 0x4 | 0x10);        // parked somewhere else
        r.OpenIt();
        long style = GetWindowLongPtrW(r.H, -16).ToInt64(), ex = GetWindowLongPtrW(r.H, -20).ToInt64();
        Assert.IsTrue(ZOrder.IsTopmost(r.H), "not topmost");
        Assert.AreNotEqual(0x00C00000, style & 0x00C00000, "it has a title bar");   // both bits are a caption; the presenter keeps WS_DLGFRAME, which draws nothing here
        Assert.AreEqual(0, style & 0x00040000, "it can be resized");
        Assert.AreNotEqual(0, ex & 0x80, "it is not a tool window, so it would be on the taskbar and in Alt+Tab");
        var mon = Win32.MonitorRect(r.H);
        var at = Rect(r.H);
        var pane = Mid(r.El("panel")!);                                      // the pane is centred; the window round it has more room below, for the shadow
        Assert.IsTrue(Math.Abs(pane.X - (mon.Left + mon.Right) / 2) <= 2, $"not centred across: {pane.X}");
        Assert.IsTrue(Math.Abs(pane.Y - (mon.Top + mon.Bottom) / 2) <= 2, $"not centred down: {pane.Y}");

        // the display changes under an open launcher: back to the middle, at once (LAU-266)
        SetWindowPos(r.H, IntPtr.Zero, 5, 5, 0, 0, 0x1 | 0x4 | 0x10);
        Win32.PostMessageW(r.H, 0x007E, new IntPtr(32), IntPtr.Zero);
        r.Said("launcher: re-centred: the display changed");
        r.Is(() => Rect(r.H).L == at.L && Rect(r.H).T == at.T, "a display change did not put it back in the middle");
    }

    [TestMethod]   // LAU-004, 260
    public void The_Start_button_and_a_toggle_open_it_and_close_it()
    {
        using var r = Rig.Up("uitest-launcher-start", open: false);
        var bar = Host.Uia.FromHandle(Win32.WindowsOf(r.App.Proc.Id, BarApp.WindowTitle)[0]);
        var start = Host.Until(() => bar.FindFirstDescendant(cf => cf.ByAutomationId("bar.start")), 8000);
        Assert.IsNotNull(start, "no Start button on the bar");
        QuickSettings.QsClick.Clear(Mid(start!), r.App.Proc.Id, "the Start button");
        SayUnder("Start", Mid(start!));
        Mouse.Click(Mid(start!));
        r.Is(() => r.Up_, "the Start button did not open the launcher", 8000);
        Thread.Sleep(600);
        Mouse.Click(Mid(start!));
        r.Is(() => !r.Up_, "the Start button did not close the open launcher", 8000);
        Thread.Sleep(600);
        Assert.IsFalse(r.Up_, "it came back by itself");
        Second(r.App, "--test-surface=toggle:launcher");
        r.Is(() => r.Up_, "the toggle did not open it", 8000);
        Second(r.App, "--test-surface=toggle:launcher");
        r.Is(() => !r.Up_, "the toggle did not close it", 8000);
    }

    [TestMethod]   // LAU-260
    public void A_tap_on_the_Start_button_closes_the_open_launcher_and_it_stays_closed()
    {
        using var r = Rig.Up("uitest-launcher-tap", open: false);
        var bar = Host.Uia.FromHandle(Win32.WindowsOf(r.App.Proc.Id, BarApp.WindowTitle)[0]);
        var start = Mid(Host.Until(() => bar.FindFirstDescendant(cf => cf.ByAutomationId("bar.start")), 8000)!);
        for (int i = 1; i <= 8; i++) {                                       // down and up at once: the close and the click race
            r.OpenIt();
            ZOrder.Click(start.X, start.Y);
            r.Is(() => !r.Up_, $"tap {i} on Start did not close the open launcher");
            Thread.Sleep(500);
            Assert.IsFalse(r.Up_, $"after tap {i} it came back by itself:\n" + Tail(r.App.Log));
        }
    }

    [TestMethod]   // LAU-025, 029, 271
    public void A_click_in_another_window_closes_it_and_Esc_hands_the_keyboard_back()
    {
        using var other = new Host.Fixture("Launcher neighbour", 20, 20, Host.Fixture.Native);
        using var r = Rig.Up("uitest-launcher-blur", open: false);
        var o = Rect(other.Hwnd);
        ZOrder.Click(o.L + 60, o.T + 12);
        r.Is(() => Win32.GetForegroundWindow() == other.Hwnd, "the fixture never got the keyboard");
        r.OpenIt();
        r.Press(VirtualKeyShort.ESCAPE);
        r.Said("launcher: hidden (Esc)");
        r.Said("launcher: gave the keyboard back to the window that had it");
        r.Is(() => Win32.GetForegroundWindow() == other.Hwnd, "Esc did not hand the keyboard back to the window that had it");
        Thread.Sleep(700);

        r.OpenIt();
        ZOrder.Click(o.L + 60, o.T + 12);
        r.Said("launcher: hidden (blur)");
        r.Is(() => !r.Up_, "it is still up after a click in another window");
        Assert.AreEqual(1, r.Times("launcher: gave the keyboard back"), "it took the keyboard away from the window that was just clicked");

        // a launch: the new app gets the keyboard, nothing is handed back
        Thread.Sleep(700);
        r.OpenIt();
        r.Type("zephyr notes");
        r.Is(() => r.Sel == "Zephyr Notes", "no app row");
        r.Press(VirtualKeyShort.RETURN);
        r.Said("launcher: hidden (launched)");
        Assert.AreEqual(1, r.Times("launcher: gave the keyboard back"), "a launch handed the keyboard back");
    }

    [TestMethod]   // LAU-026, 042, 273
    public void The_fold_lets_clicks_through_and_an_open_inside_it_stays_open()
    {
        using var r = Rig.Up("uitest-launcher-fold");
        Assert.IsFalse(ClickThrough(r.H), "an open launcher lets clicks through");
        bool sawFold = false;
        r.Press(VirtualKeyShort.ESCAPE);
        Host.Until(() => { if (r.Up_ && ClickThrough(r.H)) sawFold = true; return !r.Up_; }, 3000, 5);
        Assert.IsFalse(r.Up_, "the fold never ended");
        Assert.IsTrue(sawFold, "no moment where the folding launcher let clicks through");

        // opened again while it folds: the Start button twice, faster than the fold
        var bar = Host.Uia.FromHandle(Win32.WindowsOf(r.App.Proc.Id, BarApp.WindowTitle)[0]);
        var start = Mid(Host.Until(() => bar.FindFirstDescendant(cf => cf.ByAutomationId("bar.start")), 8000)!);
        r.OpenIt();
        int hidden = r.Times(": launcher: hidden ("), shown = r.Times(": launcher: shown (");
        PointTo(start);
        QuickSettings.QsClick.Clear(start, r.App.Proc.Id, "the Start button");
        SayUnder("Start", start);
        ZOrder.Click(start.X, start.Y);
        Thread.Sleep(30);
        ZOrder.Click(start.X, start.Y);
        r.Is(() => r.Times(": launcher: hidden (") > hidden && r.Times(": launcher: shown (") > shown, "two quick clicks on Start did not close it and open it again");
        r.Is(() => r.Up_ && !ClickThrough(r.H), "a reopen inside the fold did not stay, or it stayed click-through");
        Thread.Sleep(600);
        Assert.IsTrue(r.Up_ && !ClickThrough(r.H), "the old fold's end hid the launcher that was opened again");
    }

    [TestMethod]   // LAU-043
    public void With_Windows_animations_off_it_opens_closes_and_asks_without_moving()
    {
        using var still = new WindowsAnimations(false);
        using var r = Rig.Up("uitest-launcher-still", new() { ["apps.search"] = Found(Restart) });
        r.Is(() => r.Names.Contains("Restart"), "no rows with the animations off");
        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => r.Sel == "Restart now?", "the ask is not there with the animations off");
        r.Press(VirtualKeyShort.ESCAPE);
        r.Press(VirtualKeyShort.ESCAPE);
        r.Is(() => !r.Up_, "it did not close with the animations off", 1500);
    }

    [TestMethod]   // LAU-022, 023, 024, 268
    public void Without_the_keyboard_it_says_so_and_a_click_outside_or_Esc_still_closes_it()
    {
        using var other = new Host.Fixture("Launcher keeper", 20, 20, Host.Fixture.Native);
        using var r = Rig.Up("uitest-launcher-nokeys", new() { ["keyboard"] = new { ok = false } }, open: false);
        var o = Rect(other.Hwnd);
        ZOrder.Click(o.L + 60, o.T + 12);
        r.Is(() => Win32.GetForegroundWindow() == other.Hwnd, "the fixture never got the keyboard");

        r.OpenIt(click: false);
        r.Is(() => r.Text("notice").StartsWith("No keyboard: Windows refused the foreground change. Click here to type;"), "no note about the keyboard: \"" + r.Text("notice") + "\"");
        Host.Screenshot("launcher-no-keyboard");
        Assert.AreEqual(other.Hwnd, Win32.GetForegroundWindow(), "the app in front lost the keyboard");
        r.Press(VirtualKeyShort.ESCAPE);                                     // goes to the app in front: the watch sees it
        r.Is(() => !r.Up_, "Esc did not close a launcher without the keyboard");
        Thread.Sleep(500);

        r.OpenIt(click: false);
        r.Is(() => r.Text("notice").StartsWith("No keyboard:"), "no note at the second open");
        ZOrder.Click(o.L + 60, o.T + 12);
        r.Said("launcher: hidden (a click outside)");
        r.Is(() => !r.Up_, "a click outside did not close it");
        Thread.Sleep(500);

        r.OpenIt(click: false);
        r.Is(() => r.Text("notice").StartsWith("No keyboard:"), "no note at the third open");
        Mouse.Click(Mid(r.El("q")!));
        r.Said("launcher: the keyboard arrived");
        r.Is(() => !r.Text("notice").StartsWith("No keyboard:"), "the note stayed after a click gave it the keyboard");
        r.Type("zephyr");
        Assert.IsTrue(r.Up_, "it closed on the click inside");
    }

    [TestMethod]   // LAU-007, 009, 010, 060
    public void Win_S_opens_search_mode_and_over_an_open_launcher_keeps_what_was_typed()
    {
        using var r = Rig.Up("uitest-launcher-wins");
        r.Is(() => Placeholder(r) == "Apps, files, settings, commands, or a URL", "the box says: " + Placeholder(r));
        r.Type("zephyr");
        Second(r.App, "--test-chord=Win+S");
        r.Said("launcher: search mode over the open launcher");
        Assert.AreEqual("zephyr", r.Typed, "Win+S over an open launcher lost what was typed");
        r.Is(() => r.Names.Count(n => n.StartsWith("Zephyr ")) == 3, "the rows went with the mode change");
        r.Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        r.Press(VirtualKeyShort.DELETE);
        r.Is(() => Placeholder(r) == "Search apps, files, settings and the web", "the box does not say it searches: " + Placeholder(r));
        r.Type("zep");
        r.Set("apps.search", Found());                                       // an index with nothing for an empty line: the words stand in for the rows
        r.Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        r.Press(VirtualKeyShort.DELETE);
        r.Is(() => r.Text("launcher.none").StartsWith("Type to search apps, files, settings and the web."), "search mode with nothing typed says: " + r.Text("launcher.none"));
        Host.Screenshot("launcher-search-mode");
        r.Drop("apps.search");
        r.Press(VirtualKeyShort.ESCAPE);
        r.Is(() => !r.Up_, "Esc did not close search mode");
        Thread.Sleep(600);
        // the next plain open is the apps mode again; Win+S from closed is search mode at once
        r.OpenIt();
        r.Is(() => Placeholder(r) == "Apps, files, settings, commands, or a URL", "the box says: " + Placeholder(r));
        r.Press(VirtualKeyShort.ESCAPE);
        r.Is(() => !r.Up_, "Esc did not close it");
        Second(r.App, "--test-chord=Win+S");
        r.Is(() => r.Up_ && Placeholder(r) == "Search apps, files, settings and the web", "Win+S did not open search mode: " + Placeholder(r), 8000);
    }

    /// The empty box's grey text: the box's help text, or the text drawn in it.
    static string Placeholder(Rig r)
    {
        var q = r.El("q");
        if (q == null) return "(no box)";
        var help = q.Properties.HelpText.ValueOrDefault;
        return !string.IsNullOrEmpty(help) ? help : q.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Text)).Select(e => e.Name).FirstOrDefault(n => n.Length > 5) ?? "(none)";
    }
}
