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
        // on a slow PC the card gives Next the keyboard a little after the window is in front; an Enter before that goes nowhere
        Assert.IsTrue(Host.Until(() => Try(w, "welcome.next")?.Properties.HasKeyboardFocus.ValueOrDefault == true, 5000), "Next did not get the keyboard");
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

    static string Focused()
    {
        try { return Host.Uia.FocusedElement()?.Properties.AutomationId.ValueOrDefault ?? ""; }
        catch (Exception e) when (BarApp.Gone(e)) { return ""; }
    }

    /// The mean brightness of a piece of the screen, 0 to 255.
    static double Bright(Rectangle r)
    {
        var px = Win32.Grab(r.X, r.Y, r.Width, r.Height);
        double sum = 0;
        for (int i = 0; i < px.Length; i += 4) sum += 0.114 * px[i] + 0.587 * px[i + 1] + 0.299 * px[i + 2];
        return sum / (px.Length / 4);
    }

    /// How many points of two grabs of one place are clearly not the same.
    static int Unlike(byte[] a, byte[] b)
    {
        int n = 0;
        for (int i = 0; i < a.Length; i += 4)
            if (Math.Abs(a[i] - b[i]) > 24 || Math.Abs(a[i + 1] - b[i + 1]) > 24 || Math.Abs(a[i + 2] - b[i + 2]) > 24) n++;
        return n;
    }

    static void Second(string profile, string data, params string[] more)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", "--profile-name=" + profile, "--user-data=" + data }.Concat(more)) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using var p = System.Diagnostics.Process.Start(psi)!;
        Assert.IsTrue(p.WaitForExit(20000), "the start with " + string.Join(" ", more) + " did not exit in 20 s");
    }

    /// WEL-011, 022, 024, 046, 047, 049: a message start keeps nothing; the ring after a key and gone with the mouse; Tab goes
    /// round every button; the open card takes a theme change; a refused save is said and the card stays; Alt+F4 is a skip.
    [TestMethod]
    public void Tab_reaches_every_button_a_refused_save_is_said_and_Alt_F4_is_a_skip()
    {
        using var r = Rig.Up("uitest-welcome-more", keys: true);
        string empty = r.Data + "-quit";
        try
        {
            Second(r.Profile + "-quit", empty, "--first-run", "--quit");
            Assert.IsFalse(Directory.Exists(empty) && Directory.EnumerateFiles(empty, "first-run.json", SearchOption.AllDirectories).Any(), "a --quit start wrote the first-run flag");
        }
        finally { try { Directory.Delete(empty, true); } catch (IOException) { } }

        var w = r.Card();
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == r.Shown(), 10000), "the welcome did not get the keyboard");
        Assert.IsTrue(Host.Until(() => Focused() == "welcome.next", 10000), "the keyboard starts on \"" + Focused() + "\", not on Next");

        // the ring: not at first sight, there after a key, gone with the mouse
        Mouse.Position = new Point(5, 700);
        Thread.Sleep(400);                                                  // the card's way in ends
        var next = El(w, "welcome.next").BoundingRectangle;
        next.Inflate(6, 6);
        byte[] Around() => Win32.Grab(next.X, next.Y, next.Width, next.Height);
        var plain = Around();
        Keyboard.Type(VirtualKeyShort.LEFT);                                // stays on the first card
        Assert.IsTrue(Host.Until(() => Unlike(plain, Around()) > 100, 2000), "no ring round Next after a key");
        Says(w, "welcome.count", "What changed");
        Click(El(w, "welcome.title"));
        Assert.IsTrue(Host.Until(() => Unlike(plain, Around()) < 20, 2000), "the ring stays after a press of the mouse: " + Unlike(plain, Around()) + " points");

        if (Focused() != "welcome.next") El(w, "welcome.next").Focus();
        Keyboard.Type(VirtualKeyShort.RIGHT);
        Says(w, "welcome.count", "The keys");
        Assert.IsTrue(Host.Until(() => Focused() == "welcome.next", 2000), "after a step the keyboard is on \"" + Focused() + "\"");
        Keyboard.Type(VirtualKeyShort.RIGHT);
        Says(w, "welcome.count", "Switching back");
        Assert.IsTrue(Host.Until(() => Focused() == "welcome.next", 2000), "after a step the keyboard is on \"" + Focused() + "\"");
        Assert.AreEqual("Current step", El(w, "welcome.step.2").Properties.ItemStatus.ValueOrDefault, "the third marker is not the current one");
        Assert.AreNotEqual("Current step", El(w, "welcome.step.0").Properties.ItemStatus.ValueOrDefault, "the first marker is still the current one");
        foreach (var id in new[] { "step.0", "step.1", "step.2", "skip", "restore", "back", "next" })
        {
            Keyboard.Type(VirtualKeyShort.TAB);
            Assert.IsTrue(Host.Until(() => Focused() == "welcome." + id, 2000), $"Tab went to \"{Focused()}\", not to welcome.{id}");
        }

        // the theme changes under the open card
        var panel = El(w, "welcome.panel").BoundingRectangle;
        double dark = Bright(panel);
        Second(r.Profile, r.Data, "--theme=light", "--test-theme=light");
        Assert.IsTrue(Host.Until(() => Bright(panel) > dark + 60, 5000), $"the open card did not take the light theme: {dark:0} before, {Bright(panel):0} after");
        Says(w, "welcome.count", "Switching back");

        // the flag cannot be written: said, and the card stays with the keyboard on Next
        string flag = Directory.EnumerateFiles(r.Data, "first-run.json", SearchOption.AllDirectories).Single();
        File.SetAttributes(flag, FileAttributes.ReadOnly);
        try
        {
            Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == r.Shown(), 3000), "the welcome lost the keyboard to the second start");
            Keyboard.Type(VirtualKeyShort.ESCAPE);
            Says(w, "welcome.error", "That could not be saved: ");
            Says(w, "welcome.error", "The welcome may show again next time.");
            Assert.AreNotEqual(IntPtr.Zero, r.Shown(), "the card closed on an answer that was not kept");
            Assert.IsTrue(Host.Until(() => Focused() == "welcome.next", 2000), "after the failure the keyboard is on \"" + Focused() + "\"");
            Fits(w, "card 3 with a failure");
            Host.Screenshot("welcome-not-saved-light");
        }
        finally { File.SetAttributes(flag, FileAttributes.Normal); }
        Assert.AreEqual("pending", r.Kept());

        Keyboard.TypeSimultaneously(VirtualKeyShort.ALT, VirtualKeyShort.F4);
        r.Gone("Alt+F4 did not close it");
        r.Keeps("skipped");
        StringAssert.Contains(File.ReadAllText(flag), "the window was closed");
    }

    /// WEL-009, 019, 025, 026, 027, 029, 031, 053: Settings > About > Show again in an ordinary test start.
    [TestMethod]
    public void Show_again_in_Settings_opens_it_once_says_when_it_is_open_and_keeps_nothing()
    {
        using var k = new Mantle.UiTests.Settings.SettingsRig("uitest-welcome-settings", "light", madeUp: false);
        List<IntPtr> Cards() => Win32.WindowsOf(k.App.Proc.Id, Title).Where(FrameProbe.Showing).ToList();
        k.Open();
        k.Press("settings.side.about");
        k.Heading("About Mantle");
        k.Press("settings.row.about.welcome");
        Assert.IsTrue(Host.Until(() => Cards().Count == 1, 8000), "Show again opened no welcome:\n" + k.Tail());
        var first = Cards()[0];

        // the card may lie over the row: a screen reader's press reaches it all the same
        k.El("settings.row.about.welcome").AsButton().Invoke();
        k.Says("about.welcome", "The welcome is already open");
        CollectionAssert.AreEqual(new[] { first }, Cards(), "a second press made another window");

        var w = Host.Uia.FromHandle(first);
        // what a screen reader is told of the card, and the first two cards' own words and pictures
        Says(w, "welcome.chip", "Test run");
        Assert.AreEqual("Skip the welcome (Esc)", El(w, "welcome.skip").Properties.HelpText.ValueOrDefault);
        Assert.AreEqual(El(w, "welcome.title").Name, El(w, "welcome.panel").Name, "the card is not named by its title");
        Assert.AreEqual(El(w, "welcome.lead").Name, El(w, "welcome.panel").Properties.HelpText.ValueOrDefault, "the card is not described by its lead");
        for (int i = 0; i < 3; i++) StringAssert.StartsWith(El(w, "welcome.step." + i).Name, $"Step {i + 1} of 3: ");
        Thread.Sleep(400);                                                  // the card's way in ends
        double s = Win32.GetDpiForWindow(first) / 96.0;
        foreach (var (icon, name) in new[] { ("bar", "The bar"), ("top", "The top bar"), ("launcher", "The launcher") })
        {
            Says(w, "welcome.item." + icon, name);
            var at = El(w, "welcome.item." + icon).BoundingRectangle;       // its picture is a 56 px plate, 14 px to the left
            var px = Win32.Grab(at.X - (int)(62 * s), at.Y, (int)(40 * s), (int)(36 * s));
            int lo = 255, hi = 0;
            for (int i = 0; i < px.Length; i += 4) { lo = Math.Min(lo, px[i + 1]); hi = Math.Max(hi, px[i + 1]); }
            Assert.IsTrue(hi - lo > 40, $"no picture beside \"{name}\": its points go from {lo} to {hi}");
        }
        Click(El(w, "welcome.next"));
        string[] keys = { "Win: Open the launcher. Alt+Space works too", "Alt+Tab: Switch windows",
            "Win+Shift+S: Screenshot an area. Copied to the clipboard; Save keeps a file", "Win+Tab: Task view", "Win+I: Mantle Settings" };
        for (int i = 0; i < keys.Length; i++) Says(w, "welcome.key." + i, keys[i]);

        Click(El(w, "welcome.step.2"));
        Says(w, "welcome.next", "Start using Mantle");
        Click(El(w, "welcome.next"));
        Assert.IsTrue(Host.Until(() => Win32.WindowsOf(k.App.Proc.Id, Title).Count == 0, 4000), "the last card did not close it");
        Assert.IsFalse(Directory.EnumerateFiles(k.Ud, "first-run.json", SearchOption.AllDirectories).Any(), "an ordinary test start wrote the first-run flag");
    }
}
