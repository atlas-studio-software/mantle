using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Downloads;

/// <summary>
/// The shelf's keyboard, Esc, one open per double click, and the resting words (BAR-888/889/890/882/897), over a temp
/// folder (MANTLE_DOWNLOADS_DIR), never the user's Downloads. MANTLE_TEST_DL_KEYS=1 lets the test shelf take the
/// keyboard (a CI runner only); every open is a dry run that is logged, not done.
/// </summary>
[TestClass]
public class DownloadsKeysTests
{
    static void ClickEl(AutomationElement e) { var r = e.BoundingRectangle; ZOrder.Click(r.Left + r.Width / 2, r.Top + r.Height / 2); Thread.Sleep(350); }
    static string Status(AutomationElement e) => e.Properties.ItemStatus.ValueOrDefault ?? "";
    static void Has(string dir, string needle, string why, int ms = 8000) => Host.LogContains(() => FrameProbe.Log(dir), needle, why, ms);
    static int Count(string s, string what) { int n = 0, i = 0; while ((i = s.IndexOf(what, i, StringComparison.Ordinal)) >= 0) { n++; i += what.Length; } return n; }
    static AutomationElement El(AutomationElement w, string id, int ms = 3000)
    {
        var e = Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId(id)), ms);
        Assert.IsNotNull(e, $"no {id} in the Downloads shelf");
        return e!;
    }

    static AutomationElement Shelf(BarApp app, string dir)
    {
        IntPtr h = IntPtr.Zero;
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(h = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Downloads")), 3000), "the shelf did not open");
        return Host.Uia.FromHandle(h);
    }

    /// Whether the shelf is on screen, and all the log says of it, its pop-up and the rest: a wake writes far more than the last lines.
    static string Story(BarApp app, string dir) => $"the shelf is {(FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Downloads")) ? "" : "not ")}on screen. The log on it and the rest:\n"
        + string.Join("\n", FrameProbe.Log(dir).Split('\n').Where(l => new[] { "downloads: ", "pop-up", "surfaces: ", "rest", "keyboard", "the front" }.Any(k => l.Contains(k, StringComparison.Ordinal))).TakeLast(40));

    /// A second start of the same test profile (the host's test hooks), as RestTests does.
    static void Second(string profile, string arg)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", $"--profile-name={profile}", "--user-data=" + Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile), arg }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using var p = Process.Start(psi)!;
        Assert.IsTrue(p.WaitForExit(15000), "the second start (" + arg + ") did not exit");
    }

    [TestMethod]
    public void Arrows_walk_the_rows_Enter_opens_a_double_click_opens_once_Esc_closes_and_resting_is_said()
    {
        string folder = Path.Combine(Path.GetTempPath(), "mantle-dl-keys-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        foreach (var (n, age) in new[] { ("old.txt", 3), ("mid.txt", 2), ("new.txt", 1) })
        {
            var f = Path.Combine(folder, n);
            File.WriteAllText(f, n);
            File.SetLastWriteTime(f, DateTime.Now.AddMinutes(-age)); File.SetCreationTime(f, DateTime.Now.AddMinutes(-age));
        }
        try
        {
            const string profile = "downloads-keys";
            string dir = FrameProbe.NewDir(profile);
            var env = new Dictionary<string, string> { ["MANTLE_DOWNLOADS_DIR"] = folder, ["MANTLE_TEST_DL_KEYS"] = "1" };
            using var app = BarApp.Launch(profile, "light", env: env, extra: new[] { "--bench-out=" + dir });
            Has(dir, "downloads: 3 items", "the first read did not happen", 15000);
            var btn = app.Find("bar.downloads");
            ClickEl(btn);
            var w = Shelf(app, dir);
            Has(dir, "downloads: the shelf has the keyboard", "the test shelf did not take the keyboard");
            Assert.IsTrue(Host.Until(() => El(w, "dl.row.2").Name.StartsWith("old.txt", StringComparison.Ordinal), 5000), "the rows are not newest first");

            // BAR-888: the first Down is the newest; Down walks; End / Home; clamped, never wraps; the first Up from none is the oldest
            Keyboard.Type(VirtualKeyShort.DOWN);
            Has(dir, "downloads: key Down: row 1 of 3 (from none)", "the first Down did not reach the newest row");
            Keyboard.Type(VirtualKeyShort.DOWN);
            Has(dir, "downloads: key Down: row 2 of 3", "Down did not walk");
            Keyboard.Type(VirtualKeyShort.END);
            Has(dir, "downloads: key End: row 3 of 3", "End did not reach the last row");
            Keyboard.Type(VirtualKeyShort.DOWN);
            Assert.IsTrue(Host.Until(() => Count(FrameProbe.Log(dir), "downloads: key Down: row 3 of 3") == 1, 3000), "Down on the last row did not stay there");
            Assert.IsTrue(Host.Until(() => El(w, "dl.row.2").Properties.HasKeyboardFocus.ValueOrDefault, 3000), "the last row does not have the focus");
            Keyboard.Type(VirtualKeyShort.HOME);
            Has(dir, "downloads: key Home: row 1 of 3", "Home did not reach the first row");

            // BAR-889: Enter on a row opens it (a dry run here, said in the panel)
            Keyboard.Type(VirtualKeyShort.RETURN);
            Has(dir, "downloads: open was a dry run", "Enter did not open the row as a dry run");
            Thread.Sleep(600);

            // BAR-882: a double click opens once
            int before = Count(FrameProbe.Log(dir), "downloads: open was a dry run");
            var row = El(w, "dl.row.1");
            var r = row.BoundingRectangle;
            Mouse.DoubleClick(new System.Drawing.Point(r.Left + r.Width / 2, r.Top + r.Height / 2));
            // the first press repaints the rows (busy), so the second press often never becomes a click at all (run
            // 43822746706); either way it is one open. The press keeps the Enter's note, so the panel (standing on the bar)
            // keeps its height and the rows stay under the pointer: when the press took the note away, the rows dropped
            // and the second press opened the row above as well (stage 11 run 3: "expected 2, got 3")
            Assert.IsTrue(Host.Until(() => Count(FrameProbe.Log(dir), "downloads: open was a dry run") == before + 1, 5000), "the double click did not open the row");
            Thread.Sleep(600);
            string dbl = FrameProbe.Log(dir);
            string tail = string.Join("\n", dbl.Split('\n').TakeLast(25));
            Assert.AreEqual(before + 1, Count(dbl, "downloads: open was a dry run"), "a double click opened more than once; the log's end:\n" + tail);
            Assert.AreEqual(1, Count(dbl, "downloads: open was a dry run (row 2 of 3)"), "the double click did not open the row it was on (row 2 of 3); the log's end:\n" + tail);

            // BAR-882: two Enters on the focused row within 0.5 s are one decision: the second is held back and said
            // the double click's presses repaint the rows under the pointer, so the keyboard is first put back on a row
            // by a walk (Home), as a user would, and the Enters go to that row (run 43847520444: neither was held back)
            int homes = Count(FrameProbe.Log(dir), "downloads: key Home: row 1 of 3");
            Keyboard.Type(VirtualKeyShort.HOME);
            Assert.IsTrue(Host.Until(() => Count(FrameProbe.Log(dir), "downloads: key Home: row 1 of 3") == homes + 1, 3000), "Home after the double click did not reach the first row");
            Assert.IsTrue(Host.Until(() => El(w, "dl.row.0").Properties.HasKeyboardFocus.ValueOrDefault, 3000), "the first row does not have the focus after Home");
            int ignored = Count(FrameProbe.Log(dir), "downloads: a second open on the same row was ignored (one decision)");
            Keyboard.Type(VirtualKeyShort.RETURN);
            Keyboard.Type(VirtualKeyShort.RETURN);
            Assert.IsTrue(Host.Until(() => Count(FrameProbe.Log(dir), "downloads: a second open on the same row was ignored (one decision)") == ignored + 1, 5000),
                "the second Enter was not held back; the log's end:\n" + string.Join("\n", FrameProbe.Log(dir).Split('\n').TakeLast(25)));
            Thread.Sleep(600);
            Assert.AreEqual(before + 2, Count(FrameProbe.Log(dir), "downloads: open was a dry run"), "two quick Enters opened more than once");
            // the press's repaint (busy) and its answer's (the note) fill the rows in place: the keyboard stays on row 1
            Assert.IsTrue(El(w, "dl.row.0").Properties.HasKeyboardFocus.ValueOrDefault, "the first row lost the keyboard focus to the repaints after the Enters");

            // BAR-890: Esc closes the shelf and hands the keyboard back
            Keyboard.Type(VirtualKeyShort.ESCAPE);
            Has(dir, "downloads: the shelf closed", "Esc did not close the shelf");
            Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Downloads")), 3000), "the shelf is still on screen after Esc");

            // BAR-897: a game starts over an open shelf (game mode's host.rest): it says "Paused while you play"
            Mantle.UiTests.Notifications.NotificationsTests.ClickOnBar(app, btn);   // the runner taskbar may have the foreground back after Esc
            w = Shelf(app, dir);
            Second(profile, "--test-rest=on:uitest-game runs");
            Assert.IsTrue(Host.Until(() => Status(btn) == "resting", 10000), $"the button did not go resting ({Status(btn)})");
            Assert.IsTrue(Host.Until(() => El(w, "dl.empty.big").Name == "Paused while you play", 5000), $"the shelf does not say it is paused but \"{El(w, "dl.empty.big").Name}\". Log:\n" + string.Join("\n", FrameProbe.Log(dir).Split('\n').TakeLast(25)));
            Assert.AreEqual("resting", Status(El(w, "dl.empty")));
            Host.Screenshot("downloads-resting-light");
            // changed for native only (the user, 2026-11-16): a press on the button during the rest reads and lists the folder
            Mantle.UiTests.Notifications.NotificationsTests.ClickOnBar(app, btn);
            Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Downloads")), 5000), "a press did not close the paused shelf; the log's end:\n" + string.Join("\n", FrameProbe.Log(dir).Split('\n').TakeLast(25)));
            Mantle.UiTests.Notifications.NotificationsTests.ClickOnBar(app, btn);
            w = Shelf(app, dir);
            Assert.IsTrue(Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId("dl.row.2")) != null, 8000), "a press during the rest did not list the folder");
            // and a shelf that was opened before a game started lists the folder by itself once the game is over
            Second(profile, "--test-rest=off:uitest-game exited");
            Assert.IsTrue(Host.Until(() => Status(btn) != "resting", 10000), "the button is still resting after the game");
            // a shelf the user opened during a game stays awake for as long as it is open, the next game too: close it, open it anew
            Has(dir, "downloads: stays up; its rest is over", "the shelf opened during the game did not outlast its rest");
            Mantle.UiTests.Notifications.NotificationsTests.ClickOnBar(app, btn);
            Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Downloads")), 5000), "a press did not close the shelf after the game; the log's end:\n" + string.Join("\n", FrameProbe.Log(dir).Split('\n').TakeLast(40)));
            Mantle.UiTests.Notifications.NotificationsTests.ClickOnBar(app, btn);
            w = Shelf(app, dir);
            Assert.IsTrue(Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId("dl.row.2")) != null, 8000), "the shelf opened after the game did not list the folder");
            Second(profile, "--test-rest=on:uitest-game runs");
            Assert.IsTrue(Host.Until(() => El(w, "dl.empty.big").Name == "Paused while you play", 10000), "the open shelf does not say it is paused; " + Story(app, dir));
            Second(profile, "--test-rest=off:uitest-game exited");
            Assert.IsTrue(Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId("dl.row.2")) != null, 8000), "the open shelf did not list the folder again after the game; " + Story(app, dir));
            string log = FrameProbe.Log(dir);
            Assert.IsFalse(log.Contains("old.txt") || log.Contains(folder, StringComparison.OrdinalIgnoreCase), "a file name or the folder reached the log");
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    [TestMethod]
    public void A_repaint_keeps_the_row_and_the_scroll_Space_opens_Tab_reaches_Show_in_folder_a_right_click_opens_and_the_ages_move()
    {
        // BAR-865 (right click), 878 (the 30 s ages), 889 (Space, Tab to Show in folder), 892 (focus and scroll), 905 (366, then 300 with a note)
        string folder = Path.Combine(Path.GetTempPath(), "mantle-dl-keep-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        for (int i = 1; i <= 11; i++)
        {
            var f = Path.Combine(folder, $"f{i:00}.txt");
            File.WriteAllText(f, "x");
            var at = DateTime.Now.AddSeconds(-60 * i - 5);
            File.SetLastWriteTime(f, at); File.SetCreationTime(f, at);
        }
        try
        {
            const string profile = "downloads-keep";
            string dir = FrameProbe.NewDir(profile);
            var env = new Dictionary<string, string> { ["MANTLE_DOWNLOADS_DIR"] = folder, ["MANTLE_TEST_DL_KEYS"] = "1" };
            using var app = BarApp.Launch(profile, "light", env: env, extra: new[] { "--bench-out=" + dir });
            Has(dir, "downloads: 11 items", "the first read did not happen", 15000);
            var b = app.Find("bar.downloads").BoundingRectangle;
            Mouse.RightClick(new System.Drawing.Point(b.Left + b.Width / 2, b.Top + b.Height / 2));
            var w = Shelf(app, dir);
            Has(dir, "downloads: the shelf has the keyboard", "the test shelf did not take the keyboard");
            double Tall() => El(w, "dl.list").BoundingRectangle.Height * 96.0 / Win32.GetDpiForWindow(app.Hwnd);
            double Scrolled() => El(w, "dl.list").Patterns.Scroll.Pattern.VerticalScrollPercent.ValueOrDefault;
            Assert.IsTrue(Host.Until(() => Math.Abs(Tall() - 366) <= 2, 3000), $"the list is {Tall():0} DIP tall without a note");

            Keyboard.Type(VirtualKeyShort.DOWN);
            Has(dir, "downloads: key Down: row 1 of 11", "the first Down did not reach the newest row");
            Keyboard.Type(VirtualKeyShort.END);
            Has(dir, "downloads: key End: row 11 of 11", "End did not reach the last row");
            Assert.IsTrue(Host.Until(() => Scrolled() > 50, 3000), $"End did not scroll the list ({Scrolled():0} %)");

            // the ages move by themselves (the 30 s ticker), and neither the row nor the scroll does
            string first = El(w, "dl.row.0").Name;
            Assert.IsTrue(Host.Until(() => El(w, "dl.row.0").Name != first, 100_000), "after 100 s the newest row still says \"" + first + "\"");
            StringAssert.EndsWith(El(w, "dl.row.0").Name, " min ago");
            Assert.IsTrue(El(w, "dl.row.10").Properties.HasKeyboardFocus.ValueOrDefault, "the ages' repaint took the keyboard off the last row");
            Assert.IsTrue(Scrolled() > 50, $"the ages' repaint scrolled the list back ({Scrolled():0} %)");

            // a new file: every row is made again, and the keyboard stays on the same file, one row further down
            File.WriteAllText(Path.Combine(folder, "just-in.txt"), "x");
            Has(dir, "downloads: 12 items", "the watch did not pick the new file up", 10000);
            Assert.IsTrue(Host.Until(() => El(w, "dl.row.11").Name.StartsWith("f11.txt", StringComparison.Ordinal), 5000), "the open shelf did not take the new file");
            Assert.IsTrue(Host.Until(() => El(w, "dl.row.11").Properties.HasKeyboardFocus.ValueOrDefault, 3000), "the keyboard did not stay on the same file");
            Assert.IsTrue(Scrolled() > 50, $"the new file scrolled the list back to the top ({Scrolled():0} %)");

            // Tab goes from the row to its Show in folder; Enter there reveals and does not open; Space on a row opens
            Keyboard.Type(VirtualKeyShort.TAB);
            Assert.IsTrue(Host.Until(() => El(w, "dl.reveal.11").Properties.HasKeyboardFocus.ValueOrDefault, 3000), "Tab did not reach Show in folder");
            Keyboard.Type(VirtualKeyShort.RETURN);
            Has(dir, "downloads: reveal was a dry run", "Enter on Show in folder did not reveal");
            Assert.AreEqual(0, Count(FrameProbe.Log(dir), "downloads: open was a dry run"), "Enter on Show in folder opened the file as well");
            Assert.IsTrue(Host.Until(() => Math.Abs(Tall() - 300) <= 2, 3000), $"the list is {Tall():0} DIP tall with a note");
            Keyboard.Type(VirtualKeyShort.HOME);
            Has(dir, "downloads: key Home: row 1 of 12", "Home did not reach the first row");
            Keyboard.Type(VirtualKeyShort.SPACE);
            Has(dir, "downloads: open was a dry run (row 1 of 12)", "Space did not open the row");
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }
}
