using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.BarFrame;

/// <summary>
/// The Mantle mark opens the launcher and closes it again (ui/bar/bar.js el.start; BAR-044, BAR-045), and a click Mantle
/// cannot answer says so on the "more" pip instead of doing nothing (BAR-070). A --test launcher never takes the keyboard.
/// </summary>
[TestClass]
public class StartMarkTests
{
    // guarded: the runner's own taskbar over the bar would take the click, and Mantle would hear nothing
    static void ClickEl(AutomationElement e) => QuickSettings.QsClick.Click(e);

    /// An empty Start Menu: the launcher indexes this folder, never the machine's.
    static Dictionary<string, string> Env(params (string K, string V)[] more)
    {
        string fx = Path.Combine(Path.GetTempPath(), "mantle-startmark-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(Path.Combine(fx, "pd", "Microsoft", "Windows", "Start Menu", "Programs"));
        var env = new Dictionary<string, string> { ["MANTLE_TEST_LAUNCHER_DIR"] = fx };
        foreach (var (k, v) in more) env[k] = v;
        return env;
    }

    static int Count(string s, string what) => s.Split(what).Length - 1;

    [TestCleanup]
    public void Cleanup() => Host.KillAll();

    [TestMethod]
    public void The_mark_opens_the_launcher_and_a_second_click_closes_it()
    {
        string dir = FrameProbe.NewDir("start-mark");
        using var app = BarApp.Launch("start-mark", "dark", env: Env(), extra: new[] { "--bench-out=" + dir }, started: false);
        Host.LogContains(() => FrameProbe.Log(dir), "surface launcher: made at start", "the launcher was never made", 15000);
        var mark = app.Find("bar.start");
        Assert.AreEqual("Open the Mantle launcher", mark.Name);
        ClickEl(mark);
        Host.LogContains(() => FrameProbe.Log(dir), "surface launcher: shown (the Start button)", "a click on the mark did not open the launcher", 8000);
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, "Mantle launcher")), 5000), "the launcher said it was shown, but no window is on screen");
        ClickEl(mark);
        Host.LogContains(() => FrameProbe.Log(dir), "surface launcher: hidden (", "a second click did not close the launcher", 8000);
        Thread.Sleep(600);
        Assert.AreEqual(1, Count(FrameProbe.Log(dir), "surface launcher: shown ("), "the click that closed the launcher opened it again");
        // a click asks surface.show, one on an open launcher surface.hide (StartClick); no surface command may be refused
        Assert.IsFalse(FrameProbe.Log(dir).Split('\n').Any(l => l.Contains("bar: surface.", StringComparison.Ordinal) && l.Contains(" failed", StringComparison.Ordinal)), "a click was refused");
    }

    [TestMethod]
    public void A_click_before_Mantle_is_up_says_so_and_the_next_one_that_works_clears_it()
    {
        string dir = FrameProbe.NewDir("start-early");
        using var app = BarApp.Launch("start-early", "light", env: Env(("MANTLE_TEST_HOST_LATE", "4000")), extra: new[] { "--bench-out=" + dir }, started: false);
        Host.LogContains(() => FrameProbe.Log(dir), "mantle: test: the host thread starts 4000 ms late (MANTLE_TEST_HOST_LATE)", "the host was not held");
        ClickEl(app.Find("bar.start"));
        Host.LogContains(() => FrameProbe.Log(dir), "bar: surface.show failed: Mantle is still starting; try again in a moment", "the early click was swallowed", 3000);
        string Help() => app.TryFind("bar.more.pip", 500)?.Properties.HelpText.ValueOrDefault ?? "";
        Assert.IsTrue(Host.Until(() => Help().Contains("Launcher did not open: Mantle is still starting; try again in a moment", StringComparison.Ordinal), 4000), "the pip says: " + Help());

        Host.LogContains(() => FrameProbe.Log(dir), "surface launcher: made at start", "the launcher was never made", 20000);
        ClickEl(app.Find("bar.start"));
        Host.LogContains(() => FrameProbe.Log(dir), "surface launcher: shown (the Start button)", "a click on the mark did not open the launcher", 8000);
        Assert.IsTrue(Host.Until(() => !Help().Contains("Launcher did not open", StringComparison.Ordinal), 4000), "the pip still says: " + Help());
    }
}
