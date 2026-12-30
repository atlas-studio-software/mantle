using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Launcher;

/// What typing brings that is not an app: what is kept between opens, files, sums and the web.
public partial class LauncherTests
{
    static string Picked(Rig r) => r.El("q")!.Patterns.Text.Pattern.GetSelection() is { Length: > 0 } s ? s[0].GetText(200) : "";
    static string Under(Rig r, string rowName) => string.Join(" ", Rows(r.Win).First(e => e.Name == rowName).FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).Select(t => t.Name));
    static List<string> Heads(Rig r) => r.El("results")!.FindAllChildren(cf => cf.ByControlType(ControlType.Text)).Select(t => t.Name).ToList();
    static object Files(string reason, params Dictionary<string, object>[] items) => new { ok = true, result = new { ok = true, items, reason } };
    static Dictionary<string, object> FileRow(string name, int score = 50) { var f = Item("file:" + name, "file", name, @"D:\Shelf\Papers", path: @"D:\Shelf\Papers\" + name); f["score"] = score; return f; }

    [TestMethod]   // LAU-058, 059, 027, 028, 270
    public void What_was_typed_comes_back_selected_and_after_a_launch_the_box_is_empty()
    {
        using var r = Rig.Up("uitest-launcher-keeps");
        r.Type("zephyr");
        r.Is(() => r.Names.Count(n => n.StartsWith("Zephyr")) == 3, "not the three Zephyr apps");
        r.Press(VirtualKeyShort.ESCAPE);
        r.Is(() => !r.Up_, "Esc did not close it");
        Assert.AreEqual(1, r.Times("launcher: hidden ("), "one close, not one line\n" + Tail(r.Log));

        r.OpenIt(click: false);
        r.Is(() => r.Typed == "zephyr" && r.Names.Count(n => n.StartsWith("Zephyr")) == 3, "what was typed did not come back with its rows");
        r.Is(() => Picked(r) == "zephyr", "what came back is not selected: \"" + Picked(r) + "\"");
        if (Win32.GetForegroundWindow() != r.H) Mouse.Click(Mid(r.El("hint")!));       // the footer: the keyboard goes to the search line, its text untouched
        r.Is(() => Win32.GetForegroundWindow() == r.H, "it did not get the keyboard");
        Keyboard.Type("quill");
        r.Is(() => r.Typed == "quill", "typing did not replace what came back: \"" + r.Typed + "\"");
        r.Is(() => r.Sel == "Quill Writer", "the new text's row is not selected");

        r.Press(VirtualKeyShort.RETURN);
        r.Said("launcher: Enter on \"Quill Writer\": ok");
        r.Is(() => !r.Up_, "it stayed after the launch", 6000);
        r.OpenIt(click: false);
        r.Is(() => r.Typed == "" && r.Sel == "Zephyr Notes" || r.Typed == "" && r.Names.Count > 1, "the box is not empty after a launch");
        r.Press(VirtualKeyShort.ESCAPE);
        if (r.Up_) { r.OpenIt(); r.Press(VirtualKeyShort.ESCAPE); }
        r.Is(() => !r.Up_, "Esc did not close it again");

        // Win+X and out again: the next plain open is the plain launcher
        Second(r.App, "--test-chord=Win+X");
        r.Is(() => r.Up_ && Placeholder(r) == "Quick links: press a letter", "no Quick links on Win+X (" + Placeholder(r) + ")");
        Second(r.App, "--test-chord=Win+X");
        r.Is(() => !r.Up_, "Win+X again did not close it");
        r.OpenIt(click: false);
        r.Is(() => Placeholder(r) == "Apps, files, settings, commands, or a URL" && r.Typed == "", "Quick links left something behind: \"" + Placeholder(r) + "\" / \"" + r.Typed + "\"");
    }

    [TestMethod]   // LAU-053, 065, 069, 070, 083, 084, 085
    public void Files_come_in_their_own_time_say_their_state_and_open_or_show_in_their_folder()
    {
        const string Asked = "launcher: asked search.files";
        using var r = Rig.Up("uitest-launcher-files", new()
        {
            ["apps.search"] = Found(Item("app:one", "app", "Repair Shop", "App")),
            ["search.files"] = new { ok = true, delay = 1500, result = new { ok = true, reason = "", items = new[] { FileRow("Report one.txt"), FileRow("Repeat.md") } } },
        });
        // one letter: no question and no group
        r.Type("r");
        Thread.Sleep(400);
        Assert.AreEqual(0, r.Times(Asked), "one letter asked for files\n" + Tail(r.Log));
        Assert.IsFalse(Heads(r).Contains("Files"), "one letter has a Files group");

        // on its way: the group is there, below the app, and says so; the app does not wait
        r.Type("rep");
        r.Is(() => Status(r.El("launcher.status-files")) == "pending" && r.Text("launcher.status-files").StartsWith("Searching your files"), "nothing says the files are being searched");
        r.Is(() => r.Names.Contains("Search the web for “rep”"), "the web row is not for what was typed");   // not the row of two letters
        CollectionAssert.AreEqual(new[] { "Repair Shop", "Search the web for “rep”" }, r.Names.ToArray(), "the app waited for the files");
        Host.Screenshot("launcher-files-pending");
        r.Is(() => r.Names.Contains("Report one.txt") && r.Names.Contains("Repeat.md"), "the files never came");
        Assert.AreEqual(1, r.Times(Asked), "three letters in one go asked more than once\n" + Tail(r.Log));
        Assert.IsNull(r.El("launcher.status-files"), "a group with its rows still has a line");
        StringAssert.Contains(Under(r, "Report one.txt"), @"D:\Shelf\Papers");
        CollectionAssert.AreEqual(new[] { "Repair Shop", "Report one.txt", "Repeat.md" }, r.Names.Take(3).ToArray(), "the files do not stand by their score");
        Host.Screenshot("launcher-files");

        // typing on: what still fits stays while the next answer is on its way
        r.Type("repo");
        r.Is(() => r.Names.Contains("Report one.txt") && !r.Names.Contains("Repeat.md") && r.Text("launcher.status-files").StartsWith("Still searching"), "typing on did not narrow the files it has", 1300);
        r.Is(() => r.Names.Contains("Repeat.md"), "the next answer never came");

        // a better match goes above the app
        r.Set("search.files", Files("", FileRow("Reports 2.txt", 400)));
        r.Type("reports");
        r.Is(() => r.Names[0] == "Reports 2.txt", "a file that matches better than the app is not above it");
        r.Is(() => r.Sel == "Reports 2.txt", "the first row is not the selected one");
        Assert.AreEqual("Enter Open  Ctrl+Enter Show in folder  Tab Next group  Esc Close", r.Hint);

        // the full path is the row's tooltip
        PointTo(Mid(Rows(r.Win)[1]));
        Thread.Sleep(100);
        PointTo(Mid(Rows(r.Win)[0]));
        r.Is(() => Host.Uia.GetDesktop().FindAllChildren(cf => cf.ByProcessId(r.App.Proc.Id)).SelectMany(w => w.FindAllDescendants(cf => cf.ByControlType(ControlType.ToolTip))).Concat(
            r.Win.FindAllDescendants(cf => cf.ByControlType(ControlType.ToolTip))).Any(t => t.Name.Contains(@"Papers\Reports 2.txt") || t.FindAllDescendants().Any(c => c.Name.Contains(@"Papers\Reports 2.txt"))), "no tooltip with the file's whole path", 6000);

        // opening: Enter opens, Ctrl+Enter and Ctrl+click show it in its folder; a failure is said and it stays
        r.Set("search.openFile", new { ok = true, result = new { ok = false, reason = "" } });
        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => Status(r.El("launcher.note")) == "failed", "nothing said about a file that did not open");
        Assert.AreEqual("It did not open, and no reason came back", r.Text("launcher.note"));
        Assert.AreEqual(1, r.Times("asked search.openFile"));
        Assert.IsTrue(Regex.IsMatch(r.Log, @"asked search\.openFile .*""reveal"":false"), "Enter did not ask to open it\n" + Tail(r.Log));
        r.Set("search.openFile", new { ok = false, thrown = true, error = "the pipe is closed" });
        r.Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.RETURN);
        r.Is(() => r.Text("launcher.note").Contains("the pipe is closed", StringComparison.OrdinalIgnoreCase), "the request's own failure is not said: " + r.Text("launcher.note"));
        Assert.AreEqual(1, Regex.Matches(r.Log, @"asked search\.openFile .*""reveal"":true").Count, "Ctrl+Enter did not ask for the folder\n" + Tail(r.Log));
        r.Set("search.openFile", new { ok = true, result = new { ok = true, dryRun = true, reason = "would show it in its folder" } });
        Thread.Sleep(600);                                                    // past the half second in which the same ask again is the same decision (LAU-095)
        Keyboard.Press(VirtualKeyShort.CONTROL);
        try { Mouse.Click(Mid(Rows(r.Win)[0])); Thread.Sleep(80); } finally { Keyboard.Release(VirtualKeyShort.CONTROL); }
        r.Is(() => Regex.Matches(r.Log, @"asked search\.openFile .*""reveal"":true").Count == 2, "Ctrl+click did not ask for the folder");
        r.Is(() => Status(r.El("launcher.note")) == "ok", "the rehearsal said nothing");
        Thread.Sleep(1700);
        Assert.IsTrue(r.Up_, "a rehearsal closed it");
        r.Set("search.openFile", new { ok = true, result = new { ok = true } });
        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => !r.Up_, "it stayed after the file opened");
    }

    [TestMethod]   // LAU-070, 083
    public void The_files_group_says_when_it_failed_found_nothing_or_knows_only_part()
    {
        using var r = Rig.Up("uitest-launcher-filestates", new()
        {
            ["apps.search"] = Found(Item("app:one", "app", "Repair Shop", "App")),
            ["search.files"] = new { ok = true, result = new { ok = false, reason = "The Windows Search service is stopped, so files cannot be searched." } },
        });
        string Line() => Status(r.El("launcher.status-files")) + ": " + r.Text("launcher.status-files");
        r.Type("rep");
        r.Is(() => Line() == "error: The Windows Search service is stopped, so files cannot be searched.", "the index's own reason is not shown: " + Line());
        r.Press(VirtualKeyShort.DOWN, 2);
        r.Is(() => r.Sel == "Repair Shop", "Down stopped on the files' line, which is not a row");
        Host.Screenshot("launcher-files-error");

        r.Set("search.files", new { ok = false, thrown = true, error = "the pipe is closed" });
        r.Type("repa");
        r.Is(() => Line() == "error: The file search request failed: the pipe is closed", "a request that failed is not said: " + Line());

        r.Set("search.files", Files(""));
        r.Type("repai");
        r.Is(() => Line() == "empty: No files match", "an empty answer is not said: " + Line());

        r.Set("search.files", Files("Your own folder is not indexed, so some files are missing.", FileRow("Repair list.txt")));
        r.Type("repair");
        r.Is(() => r.Names.Contains("Repair list.txt") && Line() == "note: Your own folder is not indexed, so some files are missing.", "the note does not ride along with the rows: " + Line());

        // an answer that was overtaken adds nothing and takes nothing away that still fits
        r.Set("search.files", new { ok = true, result = new { ok = true, superseded = true, reason = "", items = new[] { FileRow("Repair wrong.txt") } } });
        r.Type("repair l");
        Thread.Sleep(900);
        Assert.IsFalse(r.Names.Contains("Repair wrong.txt"), "an overtaken answer's rows were shown");
        Assert.IsTrue(r.Names.Contains("Repair list.txt"), "an overtaken answer took the rows away");

        // two answers out of order: the older one, slower, never lands
        r.Set("search.files", new { ok = true, delay = 1500, result = new { ok = true, reason = "", items = new[] { FileRow("Slow old.txt") } } });
        r.Type("slow");
        r.Is(() => Regex.IsMatch(r.Log, @"asked search\.files .*slow"), "slow was never asked");
        r.Set("search.files", Files("", FileRow("Slow new.txt")));
        r.Type("slow n");
        r.Is(() => r.Names.Contains("Slow new.txt"), "the newer answer is not shown");
        Thread.Sleep(1800);
        Assert.IsTrue(r.Names.Contains("Slow new.txt") && !r.Names.Contains("Slow old.txt"), "the older answer landed over the newer: " + string.Join(" / ", r.Names));
    }

    [TestMethod]   // LAU-086, 089, 090, 091
    public void A_sum_is_answered_first_copied_by_Enter_and_a_sum_with_no_answer_says_why()
    {
        using var r = Rig.Up("uitest-launcher-calc", new()
        {
            ["search.files"] = Files("", FileRow("Never.txt")),
            ["search.copy"] = new { ok = true, result = new { ok = true, dryRun = true, reason = "would copy 14" } },
        });
        r.Type("2*(3+4)");
        r.Is(() => r.Sel == "= 14", "the sum's answer is not the first row, selected: " + r.Sel);
        StringAssert.Contains(Under(r, "= 14"), "2*(3+4)");
        Assert.AreEqual("Calculator", Heads(r).FirstOrDefault(), "the sum has no heading of its own");
        StringAssert.StartsWith(r.Hint, "Enter Copy answer");
        Thread.Sleep(500);
        Assert.AreEqual(0, r.Times("asked search.files"), "a sum asked for files\n" + Tail(r.Log));
        Assert.IsNull(r.El("launcher.status-files"), "a sum has a files line");
        Host.Screenshot("launcher-calc");

        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => r.Text("launcher.note") == "Would copy 14", "the rehearsal did not say what it would copy: " + r.Text("launcher.note"));
        StringAssert.Contains(r.Log, "asked search.copy {\"expr\":\"2*(3");
        Thread.Sleep(1000);
        Assert.IsTrue(r.Up_, "a rehearsal closed it");

        r.Type("12345*1000");
        r.Is(() => r.Sel == "= 12,345,000", "the digits are not grouped: " + r.Sel);
        r.Type("sin(90)");
        r.Is(() => r.Sel.StartsWith("= ") && Under(r, r.Sel).Contains("(angles in radians)"), "a sine does not say what its angles are");

        r.Type("5/0");
        r.Is(() => r.Sel.Contains("divide by zero"), "a sum with no answer does not say why: " + r.Sel);
        StringAssert.Contains(Under(r, r.Sel), "5/0 · no answer");
        Assert.IsFalse(r.Hint.Contains("Enter"), "Enter is offered on a sum with nothing to copy: " + r.Hint);
        int asked = r.Times("asked search.copy");
        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => Status(r.El("launcher.note")) == "failed" && r.Text("launcher.note").StartsWith("There is no answer to copy: "), "Enter there says nothing: " + r.Text("launcher.note"));
        Assert.AreEqual(asked, r.Times("asked search.copy"), "Enter there asked to copy");
        Host.Screenshot("launcher-calc-bad");

        r.Set("search.copy", new { ok = true, result = new { ok = true, copied = "14" } });
        r.Type("7*2");
        r.Is(() => r.Sel == "= 14", "not the new answer");
        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => r.Text("launcher.note") == "Copied 14", "a copy is not said: " + r.Text("launcher.note"), 1000);
        r.Is(() => !r.Up_, "it stayed after the copy", 3000);
        r.OpenIt(click: false);
        r.Is(() => r.Typed == "", "the box is not empty after a copy");
    }

    [TestMethod]   // LAU-075, 092
    public void When_nothing_matches_the_web_row_is_the_way_on()
    {
        using var r = Rig.Up("uitest-launcher-web", new()
        {
            ["search.files"] = Files(""),
            ["search.web"] = new { ok = true, delay = 300, result = new { ok = true, dryRun = true, reason = "would open a search for it" } },
        });
        r.Type("qqxxqq");
        r.Is(() => r.Names.Count == 1 && r.Sel.Contains("qqxxqq"), "not only the web row");
        r.Is(() => r.Text("launcher.none") == "No apps, settings or commands match ‘qqxxqq’.", "no line says nothing matched: " + r.Text("launcher.none"));
        Assert.IsTrue(r.El("launcher.none")!.BoundingRectangle.Bottom <= Rows(r.Win)[0].BoundingRectangle.Top + 1, "the line is not above the row");
        Assert.AreEqual("1 result", r.Text("counts"));
        StringAssert.StartsWith(r.Hint, "Enter Search the web");
        Host.Screenshot("launcher-web-only");

        // the text as typed now goes out, not the text the rows were drawn for
        Keyboard.Type("z");
        r.Press(VirtualKeyShort.RETURN);
        r.Said("asked search.web {\"q\":\"qqxxqqz\"}");
        r.Is(() => r.Text("launcher.note") == "Would open a search for it", "the rehearsal said nothing: " + r.Text("launcher.note"));
        Thread.Sleep(1700);
        Assert.IsTrue(r.Up_, "a rehearsal closed it");

        r.Set("search.web", new { ok = true, result = new { ok = false } });
        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => r.Text("launcher.note") == "The search did not open, and no reason came back", "a silent failure is not said: " + r.Text("launcher.note"));
        Thread.Sleep(550);                                                   // the same Enter again within half a second is one decision (LAU-095)
        r.Set("search.web", new { ok = false, thrown = true, error = "the pipe is closed" });
        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => r.Text("launcher.note") == "The web search request failed: the pipe is closed", "a failed request is not said: " + r.Text("launcher.note"));
        Thread.Sleep(550);
        r.Set("search.web", new { ok = true, result = new { ok = true } });
        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => !r.Up_, "it stayed after the search opened");
    }

    [TestMethod]   // LAU-114: no answer here is the test's: the keys, the launcher, the index and the rehearsals are the app's own
    public void From_the_key_to_the_real_answer_a_sum_a_setting_and_a_web_search_are_found_and_only_rehearsed()
    {
        using var r = Rig.Up("uitest-launcher-real");
        r.Type("6*7");
        r.Is(() => r.Sel == "= 42", "the real sum is not the first row: " + r.Sel, 10000);
        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => r.Text("launcher.note").Contains("would copy 42", StringComparison.OrdinalIgnoreCase), "Enter on the real sum said: " + r.Text("launcher.note"));
        r.Type("night light");
        r.Is(() => r.Names.Contains("Night light"), "the real index has no Night light setting", 15000);
        r.Type("qqxxqq");
        r.Is(() => r.Sel.Contains("qqxxqq"), "no web row", 10000);
        r.Press(VirtualKeyShort.RETURN);
        r.Is(() => r.Text("launcher.note").Contains("would open", StringComparison.OrdinalIgnoreCase), "Enter on the real web row said: " + r.Text("launcher.note"), 10000);
        Assert.IsTrue(r.Up_, "a rehearsal closed it");
        // "launcher: asked" is the line of an answer a test made up; the icon line of the real rows ends in "(0 asked in 6 ms)"
        Assert.AreEqual(0, r.Times("launcher: asked "), "an answer was the test's");
    }
}
