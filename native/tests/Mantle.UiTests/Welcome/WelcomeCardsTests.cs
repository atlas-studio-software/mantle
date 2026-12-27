using System.Drawing;
using System.Text.Json;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Welcome;

/// <summary>
/// The first-start welcome (WelcomeSurface; Electron's ui/welcome/*) on the production path: a made-up new profile started with
/// --test --first-run, which is what makes a test run due. The runner's own first-run flag is never read.
/// <para>Contract: a top-level window titled "Welcome to Mantle", made for the opening and gone after it; ids welcome.title,
/// welcome.step.0..2, welcome.back / .next / .skip, welcome.count, welcome.key.&lt;n&gt;, welcome.corner.&lt;tl..|off&gt;,
/// welcome.way.&lt;n&gt;, welcome.restore. Its answer is kept in the profile's first-run.json.</para>
/// </summary>
[TestClass]
public class WelcomeCardsTests
{
    const string Title = "Welcome to Mantle";

    sealed class Rig : IDisposable
    {
        public required BarApp App;
        public required string Data;
        public required string Dir;
        public required string Profile;

        /// A new profile each time: a kept one would be judged as used.
        public static Rig Up(string name, string theme = "dark", bool keys = false, bool firstRun = true, string? again = null)
        {
            string profile = again ?? name + "-" + Guid.NewGuid().ToString("N")[..6];
            string dir = FrameProbe.NewDir(profile);
            var env = keys ? new Dictionary<string, string> { ["MANTLE_TEST_WELCOME_KEYS"] = "1" } : null;
            var args = new List<string> { "--bench-out=" + dir };
            if (firstRun) args.Add("--first-run");
            return new Rig { Dir = dir, Profile = profile, App = BarApp.Launch(profile, theme, env: env, extra: args),
                Data = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile) };
        }

        public string Log => FrameProbe.Log(Dir);
        public IntPtr Shown() => Win32.WindowsOf(App.Proc.Id, Title).FirstOrDefault(FrameProbe.Showing);
        public AutomationElement Card()
        {
            var h = Host.Until(() => Shown() is var x && x != IntPtr.Zero ? (object)x : null, 15000);
            Assert.IsNotNull(h, "no welcome in 15 s on a new profile. Log: " + string.Join("\n", Log.Split('\n').Where(l => l.Contains("welcome"))));
            return Host.Uia.FromHandle((IntPtr)h!);
        }
        public void Gone(string why) => Assert.IsTrue(Host.Until(() => Win32.WindowsOf(App.Proc.Id, Title).Count == 0, 4000), why);

        /// What the profile keeps: "pending", "finished", "skipped" ...
        public string? Kept()
        {
            try
            {
                var f = Directory.EnumerateFiles(Data, "first-run.json", SearchOption.AllDirectories).FirstOrDefault();
                if (f == null) return null;
                using var d = JsonDocument.Parse(File.ReadAllText(f));
                return d.RootElement.TryGetProperty("how", out var how) ? how.GetString() : d.RootElement.GetProperty("state").GetString();
            }
            catch (Exception e) when (e is IOException or JsonException or DirectoryNotFoundException) { return null; }
        }
        public void Keeps(string want) => Assert.IsTrue(Host.Until(() => Kept() == want, 4000), $"the profile keeps \"{Kept()}\", not \"{want}\"");

        public bool KeepProfile;
        public void Dispose()
        {
            App.Dispose();
            if (KeepProfile) return;
            foreach (var d in new[] { Data, Dir }) try { Directory.Delete(d, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    static AutomationElement? Try(AutomationElement w, string id) => w.FindFirstDescendant(cf => cf.ByAutomationId(id));
    static AutomationElement El(AutomationElement w, string id) =>
        Host.Until(() => Try(w, id), 3000) ?? throw new AssertFailedException($"no {id} in the welcome");
    static void Says(AutomationElement w, string id, string text) =>
        Assert.IsTrue(Host.Until(() => Try(w, id)?.Name is { } n && n.Contains(text), 3000), $"{id} says \"{Try(w, id)?.Name}\", not \"{text}\"");
    static void Click(AutomationElement e)
    {
        var r = e.BoundingRectangle;
        Mouse.Click(new Point(r.X + r.Width / 2, r.Y + r.Height / 2));
    }

    /// Everything the card shows lies inside it, and no line lies on the buttons.
    static void Fits(AutomationElement w, string card)
    {
        var panel = El(w, "welcome.panel").BoundingRectangle;
        var next = El(w, "welcome.next").BoundingRectangle;
        foreach (var e in w.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Text)))
        {
            if (e.IsOffscreen || e.BoundingRectangle.IsEmpty) continue;
            var r = e.BoundingRectangle;
            Assert.IsTrue(r.Left >= panel.Left && r.Right <= panel.Right && r.Top >= panel.Top && r.Bottom <= panel.Bottom, $"{card}: \"{e.Name}\" spills out of the card");
            Assert.IsFalse(r.IntersectsWith(next) && !next.Contains(r), $"{card}: \"{e.Name}\" lies on the button");
        }
    }

    void Walk(string theme)
    {
        using var r = Rig.Up("uitest-welcome-" + theme, theme);
        var w = r.Card();
        Assert.AreEqual("pending", r.Kept(), "a new profile is not marked as owed before the card is answered");

        // the middle of the first display, 560 px wide, the same height on every card
        double s = Win32.GetDpiForWindow(r.Shown()) / 96.0;
        var panel = El(w, "welcome.panel").BoundingRectangle;
        var mon = Win32.MonitorRect(r.App.Hwnd);
        Assert.AreEqual(560 * s, panel.Width, 2, "the card is not 560 px wide");
        Assert.AreEqual((mon.Left + mon.Right) / 2.0, panel.Left + panel.Width / 2.0, 3, "the card is not in the middle");

        Says(w, "welcome.count", "What changed");
        Assert.IsTrue(Try(w, "welcome.back") is not { } back || back.IsOffscreen, "Back can be pressed on the first card");
        Thread.Sleep(400);
        Fits(w, "card 1");
        Host.Screenshot("welcome-1-" + theme);

        Click(El(w, "welcome.next"));
        Says(w, "welcome.count", "The keys");
        for (int i = 0; i < 5; i++) Assert.IsFalse(string.IsNullOrWhiteSpace(El(w, "welcome.key." + i).Name), "key " + i + " has no name");
        Says(w, "welcome.key.1", "Alt+Tab: Switch windows");
        Says(w, "welcome.corner.tl", "Task view");
        Thread.Sleep(400);
        Fits(w, "card 2");
        Host.Screenshot("welcome-2-" + theme);

        Click(El(w, "welcome.step.2"));
        Says(w, "welcome.count", "Switching back");
        Says(w, "welcome.next", "Start using Mantle");
        Thread.Sleep(400);
        Fits(w, "card 3");
        Host.Screenshot("welcome-3-" + theme);
        Assert.AreEqual(panel.Height, El(w, "welcome.panel").BoundingRectangle.Height, 1, "the card changed its height between the cards");

        Click(El(w, "welcome.next"));
        r.Gone("the last card did not close it");
        r.Keeps("finished");
        Assert.IsFalse(r.App.Proc.HasExited, "the app exited during the test");
    }

    [TestMethod]
    public void The_three_cards_in_the_dark_theme() => Walk("dark");

    [TestMethod]
    public void The_three_cards_in_the_light_theme() => Walk("light");

    [TestMethod]
    public void The_keys_walk_it_and_Esc_skips_it()
    {
        using var r = Rig.Up("uitest-welcome-keys", keys: true);
        var w = r.Card();
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == r.Shown(), 3000), "the welcome did not get the keyboard");
        Keyboard.Type(VirtualKeyShort.ENTER);
        Says(w, "welcome.count", "The keys");
        Keyboard.Type(VirtualKeyShort.RIGHT);
        Says(w, "welcome.count", "Switching back");
        Keyboard.Type(VirtualKeyShort.RIGHT);                               // the last card needs Enter or the button
        Thread.Sleep(300);
        Says(w, "welcome.count", "Switching back");
        Keyboard.Type(VirtualKeyShort.LEFT);
        Says(w, "welcome.count", "The keys");
        Host.Screenshot("welcome-focus-ring-dark");
        Keyboard.Type(VirtualKeyShort.ESCAPE);
        r.Gone("Esc did not close it");
        r.Keeps("skipped");
    }

    [TestMethod]
    public void Left_unanswered_it_comes_back_and_once_answered_it_does_not()
    {
        string profile;
        using (var r = Rig.Up("uitest-welcome-again")) { r.Card(); r.Keeps("pending"); profile = r.Profile; r.KeepProfile = true; }
        using (var r = Rig.Up("", again: profile))
        {
            Click(El(r.Card(), "welcome.skip"));
            r.Gone("Skip did not close it");
            r.Keeps("skipped");
            r.KeepProfile = true;
        }
        using (var r = Rig.Up("", again: profile))
        {
            Assert.IsTrue(FrameProbe.LogHas(r.Dir, "welcome: not shown", 15000), "the third start does not say the welcome was answered");
            Thread.Sleep(2500);
            Assert.AreEqual(IntPtr.Zero, r.Shown(), "an answered welcome came back");
        }
    }

    [TestMethod]
    public void A_test_start_without_the_switch_shows_nothing_and_keeps_nothing()
    {
        using var r = Rig.Up("uitest-welcome-off", firstRun: false);
        Assert.IsTrue(FrameProbe.LogHas(r.Dir, "welcome: not shown", 15000), "the log does not say why there is no welcome");
        Thread.Sleep(2500);
        Assert.AreEqual(0, Win32.WindowsOf(r.App.Proc.Id, Title).Count, "a welcome in an ordinary test start");
        Assert.IsNull(r.Kept(), "an ordinary test start wrote the first-run flag");
    }
}
