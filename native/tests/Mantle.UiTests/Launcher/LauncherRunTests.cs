using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Launcher;

/// <summary>
/// Run (Win+R) in the real app, LAU-101..107, 233, 242 and the Win+R part of 008. The chord comes in the way the keyboard
/// hook hands it over (--test-chord), the launcher Mantle already has opens in its Run mode, and every line here is made up.
/// The answers are the test's, so a failure and an administrator run can be shown; the last test asks the real feature,
/// which in --test only says what it would do.
/// </summary>
public partial class LauncherTests
{
    static object History(params string[] lines) => new { ok = true, result = new { items = lines } };
    static object Ran(bool ok, string reason = "", bool dry = false) => new { ok = true, result = new { ok, reason, dryRun = dry } };

    /// Win+R, then a click on the line: the runner may refuse SetForegroundWindow.
    static void OpenRun(Rig r, bool click = true)
    {
        int before = r.Times("launcher: shown (Win+R)");
        Second(r.App, "--test-chord=Win+R");
        r.Is(() => r.Times("launcher: shown (Win+R)") > before && r.Up_, "Win+R did not show the launcher", 8000);
        if (!click) return;
        Mouse.Click(Mid(r.El("q")!));
        r.Is(() => Win32.GetForegroundWindow() == r.H, "a click on the line did not give the launcher the keyboard");
        Thread.Sleep(200);
    }

    static string Marked(Rig r) => string.Join("", r.El("q")!.Patterns.Text.Pattern.GetSelection().Select(x => x.GetText(-1)));
    static bool Says(Rig r, string words) => r.Win.FindAllDescendants().Any(e => (e.Properties.Name.ValueOrDefault ?? "").Contains(words, StringComparison.Ordinal));

    [TestMethod]
    public void Win_R_opens_the_launchers_own_window_on_Run_with_the_last_line_marked_and_every_recent_line_below()
    {
        using var r = Rig.Up("uitest-launcher-run", new()
        {
            ["run.history"] = History("synthtool /a", "notes.example", "synthpad"),
            ["apps.search"] = Found(Item("app:one", "app", "Repair Shop", "App")),
            ["search.files"] = new { ok = true, result = new { ok = true, reason = "", items = Array.Empty<object>() } },
        }, open: false);
        int searched = r.Times("asked apps.search");
        OpenRun(r, click: false);
        r.Said("run: the history is in");
        r.Is(() => r.Typed == "synthtool /a", "the last line is not in the box: \"" + r.Typed + "\"");
        r.Is(() => Marked(r) == "synthtool /a", "the last line is not marked: \"" + Marked(r) + "\"");
        // the box is the last line, not a filter: all of Recent is there
        r.Is(() => r.Names.SequenceEqual(["synthtool /a", "notes.example", "synthpad"]), "the rows are not the line, then what else ran");
        CollectionAssert.AreEqual(new[] { "Run", "Recent" }, Heads(r).ToArray());
        Assert.AreEqual("synthtool /a", r.Sel);
        Assert.AreEqual(1, AllWindows(r.App.Proc.Id, Title).Count, "Win+R made another launcher window");
        Assert.IsFalse(r.Names.Contains("Repair Shop"), "Run lists apps");
        Assert.AreEqual(searched, r.Times("asked apps.search"), "Run asked for apps");
        Assert.AreEqual(0, r.Times("asked search.files"), "Run asked for files");
        Assert.AreEqual(1, r.Times("asked run.history"), "one open asks for the history once");
        Host.Screenshot("launcher-run");

        // typing filters Recent, and still asks for no apps
        Mouse.Click(Mid(r.El("q")!));
        r.Is(() => Win32.GetForegroundWindow() == r.H, "a click on the line did not give the launcher the keyboard");
        r.Type("synth");
        r.Is(() => r.Names.SequenceEqual(["synth", "synthtool /a", "synthpad"]), "Recent is not what starts with what is typed");
        Thread.Sleep(400);
        Assert.IsFalse(r.Names.Contains("Repair Shop"), "Run lists apps once something is typed");
        // nothing typed: every recent line, and no Run row
        r.Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        r.Press(VirtualKeyShort.BACK);
        r.Is(() => r.Names.SequenceEqual(["synthtool /a", "notes.example", "synthpad"]) && Heads(r).SequenceEqual(["Recent"]), "an empty box is not every recent line");
    }

    [TestMethod]
    public void A_folder_typed_in_Run_lists_what_is_in_it_and_Tab_puts_a_row_in_the_box()
    {
        using var r = Rig.Up("uitest-launcher-run-folder", new()
        {
            ["run.history"] = History("synthpad"),
            ["run.complete"] = new { ok = true, result = new { typed = @"C:\Synth\", items = new object[] { new { text = @"C:\Synth\Drafts", dir = true }, new { text = @"C:\Synth\draw.exe", dir = false }, new { text = @"C:\Synth\zeta.txt", dir = false } } } },
        }, open: false);
        OpenRun(r);
        r.Type(@"C:\Synth\d");
        r.Is(() => r.Names.SequenceEqual([@"C:\Synth\d", @"C:\Synth\Drafts", @"C:\Synth\draw.exe"]), "the folder's entries that start with what is typed are not there");
        CollectionAssert.AreEqual(new[] { "Run", "In this folder" }, Heads(r).ToArray());
        // eight of the letters typed name a folder; the 60 ms wait after each key keeps most of them from asking
        Assert.IsTrue(r.Times("asked run.complete") is > 0 and < 5, "the folder was asked for at each key: " + r.Times("asked run.complete"));
        StringAssert.Contains(r.Hint, "Enter Run");
        StringAssert.Contains(r.Hint, "Ctrl+Shift+Enter As administrator");
        Assert.IsFalse(r.Hint.Contains("Complete"), "the Run row offers Tab: " + r.Hint);
        r.Press(VirtualKeyShort.DOWN);
        r.Is(() => r.Sel == @"C:\Synth\Drafts", "Down did not go to the folder");
        r.Is(() => r.Hint.Contains("Enter Open") && r.Hint.Contains("Tab Complete") && r.Hint.Contains("Esc Close"), "a folder row's keys are: " + r.Hint);
        Host.Screenshot("launcher-run-folder");
        r.Press(VirtualKeyShort.TAB);
        r.Is(() => r.Typed == @"C:\Synth\Drafts", "Tab did not put the row in the box: \"" + r.Typed + "\"");
        r.Is(() => r.Sel == @"C:\Synth\Drafts" && r.Names.Count == 1, "the line Tab put there is not the one row");
        // Tab on the line itself keeps the box and the keyboard
        r.Press(VirtualKeyShort.TAB);
        Thread.Sleep(200);
        Keyboard.Type("x");
        r.Is(() => r.Typed == @"C:\Synth\Draftsx", "Tab on the Run row took the keyboard out of the box: \"" + r.Typed + "\"");
        // a line that names no folder lists none
        r.Type("synth");
        r.Is(() => r.Names.SequenceEqual(["synth", "synthpad"]), "a folder's entries stayed under another line");
        r.Press(VirtualKeyShort.ESCAPE);
        r.Is(() => !r.Up_, "Esc did not close Run");
    }

    [TestMethod]
    public void A_line_that_runs_closes_the_launcher_and_is_first_the_next_time_and_Ctrl_Shift_Enter_asks_for_an_administrator()
    {
        using var r = Rig.Up("uitest-launcher-run-ok", new() { ["run.history"] = History("synthpad"), ["run.exec"] = Ran(true) }, open: false);
        OpenRun(r);
        r.Type("synthtool /a");
        r.Press(VirtualKeyShort.RETURN);
        r.Said("run: Enter on \"synthtool /a\": ok");
        r.Is(() => !r.Up_, "a line that ran left the launcher open");
        // the next open has it first, before any history answer
        r.Set("run.history", new { ok = true, delay = 3000, result = new { items = new[] { "synthtool /a", "synthpad" } } });
        OpenRun(r, click: false);
        r.Is(() => r.Typed == "synthtool /a" && r.Names.SequenceEqual(["synthtool /a", "synthpad"]), "the line that ran is not first the next time", 2000);

        Mouse.Click(Mid(r.El("q")!));
        r.Is(() => Win32.GetForegroundWindow() == r.H, "a click on the line did not give the launcher the keyboard");
        r.Press(VirtualKeyShort.DOWN);
        r.Is(() => r.Sel == "synthpad", "Down did not go to the recent line");
        r.Set("run.exec", Ran(true, "Opened in File Explorer"));
        r.Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.RETURN);
        r.Said("run: Enter on \"synthpad\" as administrator: ok");
        // a success with something to say says it, then closes
        r.Is(() => r.Text("launcher.note") == "Opened in File Explorer", "what a success had to say is not said: " + r.Text("launcher.note"), 1200);
        var said = System.Diagnostics.Stopwatch.StartNew();
        r.Is(() => !r.Up_, "a line that ran left the launcher open", 4000);
        Assert.IsTrue(said.ElapsedMilliseconds >= 700, "the words were gone before they could be read: " + said.ElapsedMilliseconds + " ms");
    }

    [TestMethod]
    public void A_line_that_does_not_run_says_why_under_it_with_the_line_back_in_the_box()
    {
        using var r = Rig.Up("uitest-launcher-run-failed", new() { ["run.history"] = History("synthpad", "synthtool"), ["run.exec"] = Ran(false, "Windows cannot find 'synthtool'. Check the name, then try again.") }, open: false);
        OpenRun(r);
        r.Press(VirtualKeyShort.DOWN);
        r.Is(() => r.Sel == "synthtool", "Down did not go to the recent line");
        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => Status(r.El("launcher.note")) == "failed", "nothing said about a line that did not run");
        Assert.AreEqual("Windows cannot find 'synthtool'. Check the name, then try again.", r.Text("launcher.note"));
        Assert.AreEqual("synthtool", r.Typed, "the line is not back in the box");
        Assert.AreEqual("synthtool", r.Sel);
        Assert.IsTrue(r.El("launcher.note")!.BoundingRectangle.Top >= Rows(r.Win)[0].BoundingRectangle.Bottom - 1, "the reason is not under the line");
        Assert.IsTrue(r.Up_, "a line that did not run closed the launcher");
        Host.Screenshot("launcher-run-failed");

        // the same line runs once per 500 ms (FireOnce), so each Enter waits that out
        r.Set("run.exec", Ran(false));
        Thread.Sleep(600);
        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => r.Text("launcher.note") == "It didn't run, and no reason came back.", "a silent failure is not said: " + r.Text("launcher.note"));
        r.Set("run.exec", new { ok = false, error = "the pipe is closed" });
        Thread.Sleep(600);
        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => r.Text("launcher.note") == "The run request failed: the pipe is closed", "a failed request is not said: " + r.Text("launcher.note"));
        Keyboard.Type("z");                                                  // the line came back with the caret after it
        r.Is(() => r.Typed == "synthtoolz", "typing after a failed run did not go on at the end of the line: " + r.Typed);
        r.Type("synthto");
        r.Is(() => r.El("launcher.note") is null, "the reason stayed over a new line");
    }

    [TestMethod]
    public void A_run_that_fails_after_the_launcher_closed_opens_it_again_with_the_line_and_the_reason()
    {
        using var r = Rig.Up("uitest-launcher-run-late", new() { ["run.history"] = History("synthpad"), ["run.exec"] = new { ok = true, delay = 1500, result = new { ok = false, reason = "You said no to the administrator prompt" } } }, open: false);
        OpenRun(r);
        r.Type("synthtool");
        r.Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.RETURN);
        Thread.Sleep(200);
        r.Press(VirtualKeyShort.ESCAPE);
        r.Is(() => !r.Up_, "Esc did not close it", 1200);
        r.Is(() => r.Up_ && Status(r.El("launcher.note")) == "failed", "a run that failed after the launcher closed says nothing", 6000);
        Assert.AreEqual("You said no to the administrator prompt", r.Text("launcher.note"));
        Assert.AreEqual("synthtool", r.Typed);
        Assert.AreEqual("synthtool", r.Sel);
    }

    [TestMethod]
    public void A_history_that_cannot_be_read_is_said_and_what_is_typed_still_runs()
    {
        using var r = Rig.Up("uitest-launcher-run-nohistory", new() { ["run.history"] = new { ok = false, error = "the file is locked" }, ["run.exec"] = Ran(true) }, open: false);
        OpenRun(r);
        r.Is(() => Says(r, "Your Run history could not be read, so only what you type can run. (the file is locked)"), "an unreadable history is not said");
        r.Is(() => r.Text("launcher.none") == "Type the name of a program, folder, document or website, and Windows opens it.", "an empty Run says: " + r.Text("launcher.none"));
        Host.Screenshot("launcher-run-nohistory");
        r.Type("synthpad");
        r.Press(VirtualKeyShort.RETURN);
        r.Said("run: Enter on \"synthpad\": ok");
        r.Is(() => !r.Up_, "a line that ran left the launcher open");
        // the launcher itself does not carry Run's words, nor its line
        r.OpenIt(false);
        Assert.IsFalse(Says(r, "Your Run history could not be read"), "the launcher shows Run's words");
        Assert.AreEqual("", r.Typed);
    }

    [TestMethod]
    public void Win_R_over_the_open_launcher_keeps_what_is_typed_and_the_Run_row_of_Quick_links_opens_it_too()
    {
        using var r = Rig.Up("uitest-launcher-run-over", new() { ["run.history"] = History("synthpad"), ["apps.search"] = Found(Item("app:one", "app", "Repair Shop", "App")) });
        r.Type("rep");
        r.Is(() => r.Names.Contains("Repair Shop"), "no app row");
        int shown = r.Times("launcher: shown");
        Second(r.App, "--test-chord=Win+R");
        r.Said("run mode over the open launcher (Win+R)");
        r.Is(() => r.Names.SequenceEqual(["rep"]) && Heads(r).SequenceEqual(["Run"]), "Run does not have what was typed as its line");
        Assert.AreEqual("rep", r.Typed);
        Assert.AreEqual(shown, r.Times("launcher: shown"), "the launcher closed and opened again");
        Assert.AreEqual(1, AllWindows(r.App.Proc.Id, Title).Count, "Win+R made another launcher window");
        Thread.Sleep(600);
        Assert.IsFalse(r.Names.Contains("Repair Shop"), "a late apps answer replaced Run's rows");

        // Win+X, then the letter of its Run row
        Second(r.App, "--test-chord=Win+X");
        r.Is(() => r.Names.Contains("Installed apps"), "Win+X over Run did not show Quick links", 6000);
        r.Is(() => Win32.GetForegroundWindow() == r.H, "the launcher lost the keyboard");
        Keyboard.Type(VirtualKeyShort.KEY_R);
        r.Said("quick links: Run: the launcher's Run line");
        r.Is(() => r.Typed == "synthpad" && r.Names.SequenceEqual(["synthpad"]), "Quick links' Run did not open Run on the last line");
        Assert.AreEqual(1, AllWindows(r.App.Proc.Id, Title).Count, "Quick links' Run made another window");
    }

    [TestMethod]
    [DataRow("light")]
    [DataRow("dark")]
    public void The_real_Run_says_what_it_would_do_in_a_test_and_starts_nothing(string theme)
    {
        using var r = Rig.Up("uitest-launcher-run-real-" + theme, theme: theme, open: false);
        OpenRun(r);
        r.Said("run: the history is in");
        r.Type("cmd /c exit");
        int pids = System.Diagnostics.Process.GetProcessesByName("cmd").Length;
        r.Press(VirtualKeyShort.RETURN);
        r.Said("run: Enter on \"cmd /c exit\": dry run", 20000);
        r.Is(() => Status(r.El("launcher.note")) == "ok" && r.Text("launcher.note").Length > 0, "the rehearsal said nothing");
        Host.Screenshot("launcher-run-" + theme);
        Thread.Sleep(1800);
        Assert.IsTrue(r.Up_, "a rehearsal closed the launcher");
        Assert.IsTrue(System.Diagnostics.Process.GetProcessesByName("cmd").Length <= pids, "a rehearsal started the program");
    }
}
