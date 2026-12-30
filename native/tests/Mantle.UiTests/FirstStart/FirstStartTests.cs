using System.Diagnostics;
using System.Drawing;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.QuickSettings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.FirstStart;

/// The first-start question on the screen, in a test copy: it starts nothing and keeps its answer in the test folder.
/// What an installed copy does with the same window is installer/ci-install-test.ps1's part.
[TestClass]
public class FirstStartTests
{
    const string Title = "Mantle", Consent = "installed-consent.json";

    [TestCleanup] public void Cleanup() => Host.KillAll();

    sealed record Asked(Process Proc, string Folder, IntPtr Hwnd, AutomationElement Window)
    {
        public string Log() => LogOf(Folder);
        public AutomationElement? Find(string id) => Window.FindFirstDescendant(c => c.ByAutomationId(id));
        public AutomationElement Get(string id) => Host.Until(() => Find(id), 5000) ?? throw new AssertFailedException(id + " is not in the first-start window");
        public string ConsentFile => Path.Combine(Folder, Consent);

        /// One real click, aimed only once the window is ready for it: the app has said the question is shown (its last step of
        /// opening), and the element lies whole inside the window with both rectangles still for 150 ms, under no other app's
        /// window. Never a second click: a click that landed on the settled window and did nothing is the app's fault and must fail.
        public void Press(string id)
        {
            Host.LogContains(Log, "first start: the question is shown", "the first-start window did not finish opening", 10000);
            var e = Get(id);
            Rectangle at = default, win = default;
            var still = Stopwatch.StartNew();
            bool settled = Host.Until(() => {
                Rectangle r = e.BoundingRectangle, w = Window.BoundingRectangle;
                if (r != at || w != win) { at = r; win = w; still.Restart(); }
                return at.Width > 0 && at.Height > 0 && win.Contains(at) && still.ElapsedMilliseconds >= 150;
            }, 5000, 30);
            if (!settled) Assert.Fail($"{id} did not come to rest inside the first-start window in 5 s: it is at {at}, the window at {win}\n{Log()}");
            var p = new Point(at.X + at.Width / 2, at.Y + at.Height / 2);
            QsClick.Clear(p, Proc.Id, id);
            Console.WriteLine($"first start: one click on {id} at {p} ({at} in the window at {win})");
            Mouse.Click(p);
        }
    }

    static string LogOf(string folder)
    {
        string f = Path.Combine(folder, "first-start", "mantle-native.log");
        if (!File.Exists(f)) return "";
        using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new StreamReader(s).ReadToEnd();
    }

    /// Everything a failed run needs to say why: the process's end (or that it still runs) and the app's own words.
    static string Why(Process p, string folder)
    {
        string end = p.HasExited ? "the process ended with code " + p.ExitCode : "the process is still running";
        string log = LogOf(folder);
        return end + "\n" + (log.Length > 0 ? log : "(the app wrote no log)");
    }

    static Asked Open(string profile, string theme = "light", string flag = "--test-first-start")
    {
        Host.Guard();
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile);
        if (Directory.Exists(ud)) Directory.Delete(ud, true);
        Directory.CreateDirectory(ud);
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", flag, $"--profile-name={profile}", $"--user-data={ud}", $"--theme={theme}" }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        var p = Host.Track(Process.Start(psi)!);
        IntPtr h = IntPtr.Zero;
        // A process that ended will never show it: stop waiting then, and say its code and its log.
        Host.Until(() => { var w = Win32.WindowsOf(p.Id, Title); if (w.Count > 0) h = w[0]; return h != IntPtr.Zero || p.HasExited; }, 30000);
        if (h == IntPtr.Zero) Assert.Fail("the first-start question was not shown (up to 30 s): " + Why(p, ud));
        var asked = new Asked(p, ud, h, Host.Uia.FromHandle(h));
        asked.Get("first.start");
        return asked;
    }

    static void Ends(Asked a, int code)
    {
        Assert.IsTrue(a.Proc.WaitForExit(15000), "the question's process did not end\n" + a.Log());
        Assert.AreEqual(code, a.Proc.ExitCode, a.Log());
    }

    [DataTestMethod]
    [DataRow("light")]
    [DataRow("dark")]
    public void PKG005_the_question_is_whole_on_the_screen_and_the_tick_is_off(string theme)
    {
        var a = Open("first-look-" + theme, theme);
        Host.Screenshot("first-start-" + theme);
        var window = a.Window.BoundingRectangle;
        foreach (string id in new[] { "first.question", "first.back", "first.back.0", "first.autostart", "first.status", "first.notnow", "first.start" }) {
            var r = a.Get(id).BoundingRectangle;
            Assert.IsTrue(r.Width > 0 && r.Height > 0 && window.Contains(r), $"{id} at {r} is not whole inside the window at {window}");
        }
        Assert.IsTrue(a.Get("first.notnow").BoundingRectangle.Right <= a.Get("first.start").BoundingRectangle.Left, "the two buttons are over each other");
        Assert.IsFalse(a.Get("first.autostart").AsCheckBox().IsChecked == true);
        Assert.IsFalse(File.Exists(a.ConsentFile), "an answer was kept before anything was pressed");
    }

    [DataTestMethod]
    [DataRow("button")]
    [DataRow("esc")]
    [DataRow("close")]
    public void PKG006_not_now_esc_and_closing_it_keep_nothing_and_start_nothing(string how)
    {
        var a = Open("first-no-" + how);
        if (how == "button") a.Press("first.notnow");
        else if (how == "esc") { Assert.IsTrue(ZOrder.Foreground(a.Hwnd), "the window is in front"); Keyboard.Press(VirtualKeyShort.ESCAPE); Keyboard.Release(VirtualKeyShort.ESCAPE); }
        else Win32.PostMessageW(a.Hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);        // WM_CLOSE
        Ends(a, 0);
        Assert.IsFalse(File.Exists(a.ConsentFile));
        StringAssert.Contains(a.Log(), "not now; nothing was changed");
        Assert.IsFalse(a.Log().Contains("a test run starts nothing"), "it went as far as the start");
    }

    [TestMethod]
    public void PKG006_start_mantle_keeps_the_answer_and_goes_on_to_the_start()
    {
        var a = Open("first-yes");
        a.Press("first.start");
        Ends(a, 0);
        string kept = File.ReadAllText(a.ConsentFile);
        StringAssert.Contains(kept, "\"accepted\": true");
        StringAssert.Contains(kept, "\"autostart\": false");
        StringAssert.Contains(a.Log(), "a test run starts nothing (--live)");
    }

    [TestMethod]
    public void BOOT009_a_start_at_sign_in_Windows_refused_is_said_with_its_reason_until_OK()
    {
        var a = Open("first-refused", flag: "--test-first-start=no-autostart");
        a.Press("first.autostart");
        Assert.IsTrue(Host.Until(() => a.Get("first.autostart").AsCheckBox().IsChecked == true, 3000), "a click on the box did not tick it");
        a.Press("first.start");
        Assert.IsTrue(Host.Until(() => a.Find("first.said.title") is { IsOffscreen: false } t && t.Name == "Mantle will not start by itself", 10000), "the refusal was not said\n" + a.Log());
        StringAssert.Contains(a.Get("first.said.text").Name, "Windows did not allow the task");
        Host.Screenshot("first-start-refused");
        Assert.IsFalse(a.Proc.HasExited, "it closed before the reason could be read");
        a.Press("first.ok");
        Assert.IsTrue(a.Proc.WaitForExit(15000), "OK did not close it");
        StringAssert.Contains(File.ReadAllText(a.ConsentFile), "\"accepted\": true");
    }

    [TestMethod]
    public void PKG007_a_second_start_brings_the_open_question_to_the_front_and_ends()
    {
        var a = Open("first-twice");
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var x in new[] { "--test", "--test-first-start", "--profile-name=first-twice", $"--user-data={a.Folder}", "--theme=light" }) psi.ArgumentList.Add(x);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        var second = Host.Track(Process.Start(psi)!);
        Assert.IsTrue(second.WaitForExit(20000), "the second start did not end");
        Assert.AreEqual(0, second.ExitCode);
        Assert.IsFalse(a.Proc.HasExited);
        Assert.AreEqual(1, Win32.WindowsOf(a.Proc.Id, Title).Count);
        StringAssert.Contains(a.Log(), "the question is already open");
    }
}
