using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Files;

/// <summary>"More" in the right-click menu (other apps' commands, read by a helper process) and "Keep Files ready". Cloud only:
/// the first loads whatever menu extensions the PC has.</summary>
[TestClass]
public class FilesLastTests
{
    static string MenuText(FilesRun r)
    {
        try { return string.Join("|", r.Try("files-menu")?.FindAllDescendants().Select(e => e.Properties.Name.ValueOrDefault ?? "").Where(n => n.Length > 0).Distinct() ?? []); }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or TimeoutException) { return ""; }
    }

    /// The app's own helper processes: same program, started by it, so any pid beside the app's.
    static int Helpers(FilesRun r) => Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Host.ExePath)).Count(p => { using (p) return p.Id != r.App.Proc.Id; });

    /// FILES-202
    [TestMethod]
    public void More_lists_the_other_apps_commands_and_its_helper_is_gone_after()
    {
        int at = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Host.ExePath)).Length;
        using var r = new FilesRun("more", make: x => x.File("one.txt"), plain: true);
        Assert.AreEqual(at, Helpers(r), "a helper runs before anybody asked");
        Mouse.RightClick(r.On("one.txt"));
        r.Click("files-menu-more");
        if (FilesPlainStart.Elevated(r.App.Proc)) {
            // This PC gives even the plain start administrator rights, and then the list is refused on purpose. Check that much; the list stays unproven.
            r.Until(() => MenuText(r).Contains("Not available while Mantle runs as administrator: other apps' commands would run with those rights too"), "no reason in the menu: " + MenuText(r));
            Assert.IsFalse(r.AppLog().Contains("menu helper: "), "a helper was started all the same");
            Assert.AreEqual(at, Helpers(r), "a helper runs although the list was refused");
            Assert.Inconclusive("the list itself was not tested: this PC started the app with administrator rights although it was started plain");
        }
        r.Until(() => Regex.IsMatch(r.AppLog(), @"menu helper: \d+ rows in \d+ ms"), "the other apps were never read: " + MenuText(r), 15000);
        r.Until(() => MenuText(r) is { Length: > 0 } now && !now.Split('|').Contains("Copy"), "More opened no list");
        string words = MenuText(r);
        r.Shot2("dark-more");
        Console.WriteLine("FILES-MORE rows: " + words.Split('|').Length + "; " + Regex.Match(r.AppLog(), @"menu helper: \d+ rows in \d+ ms").Value);
        StringAssert.DoesNotMatch(words, new Regex("administrator|Asking the other apps|did not answer|failed while"), "More shows a reason and no list");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Try("files-menu") == null, "the menu stayed");
        r.Until(() => Helpers(r) == at, "the helper still runs 8 s after its menu closed", 8000);
        Assert.IsFalse(r.App.Proc.HasExited, "Mantle ended");
    }

    /// FILES-203: a test run lists the commands and never runs one, but it refuses an old menu as a real run does.
    [TestMethod]
    [Timeout(300000)]
    public void A_command_of_another_app_goes_through_its_row_and_an_old_menu_says_it_did_not_run()
    {
        using var r = new FilesRun("moreold", make: x => x.File("one.txt"), plain: true);
        AutomationElement Row(int turn)
        {
            Mouse.RightClick(r.On("one.txt"));
            r.Click("files-menu-more");
            if (FilesPlainStart.Elevated(r.App.Proc)) Assert.Inconclusive("no list here: this PC started the app with administrator rights although it was started plain");
            r.Until(() => Regex.Matches(r.AppLog(), @"menu helper: \d+ rows in \d+ ms").Count >= turn, "the other apps were never read: " + MenuText(r), 15000);
            r.Until(() => MenuText(r) is { Length: > 0 } now && !now.Split('|').Contains("Copy"), "More opened no list");
            // one with a list of its own shows an arrow after its words, so it has more than one text
            var one = r.Try("files-menu")!.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.MenuItem))
                .FirstOrDefault(e => e.IsEnabled && !e.IsOffscreen && e.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Text)).Length == 1);
            if (one == null) Assert.Inconclusive("no other app has a command of its own on this PC: " + MenuText(r));
            return one!;
        }
        Mouse.Click(Row(1).GetClickablePoint());
        r.Until(() => r.Toast().Contains("would run that app's command"), "the row asked for nothing: \"" + r.Toast() + "\"");
        r.Click("files-toast-close");

        var old = Row(2);
        string words = old.Name;
        Thread.Sleep(61000);                                                  // a menu's commands are good for a minute
        Mouse.Click(old.GetClickablePoint());
        r.Until(() => r.Toast() == $"\"{words}\" did not run", "nothing said it did not run: \"" + r.Toast() + "\"");
        StringAssert.Contains(r.Text("files-toast-sub"), "right-click", "it does not say what to do");
    }

    /// The build runner is an administrator, so the app started as it is says why, and starts nothing.
    [TestMethod]
    public void More_says_why_not_while_Mantle_runs_as_administrator()
    {
        if (!Environment.IsPrivilegedProcess) Assert.Inconclusive("only where the test itself is an administrator");
        using var r = new FilesRun("moreadmin", "light", x => x.File("one.txt"));
        Mouse.RightClick(r.On("one.txt"));
        r.Click("files-menu-more");
        r.Until(() => MenuText(r).Contains("Not available while Mantle runs as administrator"), "no reason in the menu: " + MenuText(r));
        r.Shot2("light-more-admin");
        Assert.IsFalse(r.AppLog().Contains("menu helper: "), "a helper was started all the same");
    }

    sealed record Took(bool Warm, int Shown, int Painted);

    static List<Took> Times(FilesRun r) => Regex.Matches(r.AppLog(), @"opened \((cold|warm)\) via [^\n:]*: shown (\d+) ms, painted (\d+) ms")
        .Select(m => new Took(m.Groups[1].Value == "warm", int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture))).ToList();
    static int Made(FilesRun r) => Regex.Matches(r.AppLog(), "made ahead and kept hidden: keep ready is on").Count;
    static double Mb(FilesRun r) { r.App.Proc.Refresh(); return r.App.Proc.PrivateMemorySize64 / 1048576.0; }

    static void Close(FilesRun r)
    {
        r.Click("files-close");
        r.Until(() => r.Windows().Count == 0, "the window did not close");
    }

    static void Said(string how, List<Took> all)
    {
        foreach (var t in all) Console.WriteLine($"FILES-SPEED {how} {(t.Warm ? "warm" : "cold")}: shown {t.Shown} ms, painted {t.Painted} ms");
        var p = all.Skip(1).Select(t => t.Painted).Order().ToList();
        var s = all.Skip(1).Select(t => t.Shown).Order().ToList();
        if (p.Count > 0) Console.WriteLine($"FILES-SPEED {how} after the first: shown p50 {s[s.Count / 2]} ms, worst {s[^1]} ms; painted p50 {p[p.Count / 2]} ms, worst {p[^1]} ms");
    }

    /// FILES-017: measured, not judged by a number: what "Keep Files ready" saves on an open, and what it holds.
    [TestMethod]
    [Timeout(900000)]
    public void Keep_ready_measured_opening_time_with_and_without_it_and_its_memory()
    {
        const int opens = 6;
        List<Took> cold, warm;
        using (var r = new FilesRun("keepoff", make: x => x.File("one.txt"), open: false))
        {
            for (int i = 0; i < opens; i++) { r.Open(); Thread.Sleep(5000); Close(r); Thread.Sleep(1500); }
            r.Until(() => Times(r).Count == opens, "not every open wrote its times");
            cold = Times(r);
            Assert.AreEqual(0, Made(r), "a window was made ahead with the switch off");
        }
        using (var r = new FilesRun("keepon", make: x => x.File("one.txt"), open: false,
            profile: ud => File.WriteAllText(Path.Combine(ud, "keep-ready.json"), "{\"keepReady.files\": true}")))
        {
            Thread.Sleep(40000);
            Assert.AreEqual(0, Made(r), "it was made before the first minute was over");
            double before = Mb(r);
            r.Until(() => Made(r) == 1, "no window was made ahead: " + string.Join(" / ", r.AppLog().Split('\n').Where(l => l.Contains("keep ready"))), 300000);
            Thread.Sleep(5000);
            Assert.AreEqual(0, r.Windows().Count, "the window kept ready is on screen");
            Console.WriteLine($"FILES-SPARE memory: the first one {Mb(r) - before:0.0} MB of private memory ({before:0.0} MB before)");
            for (int i = 0; i < opens; i++)
            {
                int n = i + 1;
                r.Open();
                Assert.AreEqual(1, r.Windows().Count, "one key press, one window");
                double open = Mb(r);
                r.Until(() => Made(r) == n + 1, "no new window was made after opening " + n, 240000);
                Thread.Sleep(3000);
                Console.WriteLine($"FILES-SPARE memory: another one beside an open window {Mb(r) - open:0.0} MB");
                Close(r);
                Thread.Sleep(1500);
            }
            r.Until(() => Times(r).Count == opens, "not every open wrote its times");
            warm = Times(r);
            r.Open();
            r.Shot("dark-kept-ready");                                       // it looks like any other
        }
        Said("without", cold);
        Said("with", warm);
        Assert.IsTrue(cold.All(t => !t.Warm), "an open without the switch says it was kept ready");
        Assert.IsTrue(warm.All(t => t.Warm), "an open with a window ready did not take it");
    }
}
