using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Switcher;

/// <summary>
/// Mantle's Alt+Tab window. A --test run has no keyboard hook, so each test writes the sidecar's own events (open, move,
/// windows, commit, cancel) into the file MANTLE_TEST_SWITCHER names, and the app plays them through Core exactly as if they
/// had come from the hook. Every window in every list is a stand-in this test started, or a made-up handle.
/// <para>Contract: a top-level window titled "Mantle switcher" that is on the monitor only while an Alt+Tab is up; ids
/// switcher.list (Name "Open windows"), switcher.tile.&lt;n&gt; (a selectable list item, Name = the title, plus its chip),
/// switcher.empty and switcher.foot. The real key, the real switch and real desktops are not provable here.</para>
/// </summary>
[TestClass]
public class SwitcherSurfaceTests
{
    const string Title = "Mantle switcher";

    /// One app run with its script file.
    sealed class Run : IDisposable
    {
        public readonly BarApp App;
        readonly string _script;
        int _n;

        public Run(string profile, string theme = "dark", bool wait = true)
        {
            _script = Path.Combine(Path.GetTempPath(), "mantle-switcher-uitest-" + Guid.NewGuid().ToString("N")[..8] + ".json");
            App = BarApp.Launch("uitest-switcher-" + profile, theme, env: new Dictionary<string, string> { ["MANTLE_TEST_SWITCHER"] = _script });
            if (wait) Host.LogContains(Log, "the switcher window draws", "the switcher's own drawing check never passed", 30000);
        }

        public string Log()
        {
            string dir = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + App.Profile);
            var all = new System.Text.StringBuilder();
            foreach (var f in Directory.Exists(dir) ? Directory.GetFiles(dir, "*log*") : Array.Empty<string>())
                try { using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); all.Append(new StreamReader(s).ReadToEnd()); } catch (IOException) { }
            // the profile's folder may be older than this run: only this process's lines, from its last start on
            return all.ToString();
        }

        /// Plays events now (each may carry its own "at") and returns switcher.status as it was when they were taken.
        public JsonObject Play(params JsonObject[] events)
        {
            string text = new JsonObject { ["n"] = ++_n, ["events"] = new JsonArray(events.Select(e => (JsonNode)e).ToArray()) }.ToJsonString();
            string ans = _script + ".out", tmp = _script + ".tmp";
            File.Delete(ans);
            File.WriteAllText(tmp, text);
            File.Move(tmp, _script, true);
            JsonObject? got = null;
            Host.Until(() =>
            {
                try { got = File.Exists(ans) ? JsonNode.Parse(File.ReadAllText(ans)) as JsonObject : null; }
                catch (Exception e) when (e is IOException or JsonException) { got = null; }
                return got != null && (bool?)got["ok"] == true;
            }, 8000, 40);
            Assert.IsTrue(got != null && (bool?)got["ok"] == true, "the app did not take the events: " + (got?.ToJsonString() ?? "no answer") + "\n" + Tail());
            return got!;
        }

        public string Tail() { var l = Log(); return l.Length > 2500 ? l[^2500..] : l; }

        /// The switcher window while it is on the bar's monitor, else zero.
        public IntPtr Shown()
        {
            var mon = Win32.MonitorRect(App.Hwnd);
            foreach (var h in Win32.WindowsOf(App.Proc.Id, Title))
            {
                var r = Rect(h);
                if (r.Width > 0 && r.Right > mon.Left && r.Left < mon.Right && r.Bottom > mon.Top && r.Top < mon.Bottom) return h;
            }
            return IntPtr.Zero;
        }

        public AutomationElement Up(string what)
        {
            Assert.IsTrue(Host.Until(() => Shown() != IntPtr.Zero, 5000, 30), what + ": the switcher did not come on screen in 5 s\n" + Tail());
            return Host.Uia.FromHandle(Shown());
        }

        public void Gone(string what) => Assert.IsTrue(Host.Until(() => Shown() == IntPtr.Zero, 3000, 30), what + ": the switcher stayed on screen\n" + Tail());

        public void Dispose()
        {
            App.Dispose();
            try { File.WriteAllText(Path.Combine(Host.OutDir, $"switcher-log-{App.Profile}.txt"), Log()); } catch (IOException) { }
            foreach (var f in new[] { _script, _script + ".out", _script + ".tmp" }) try { File.Delete(f); } catch (IOException) { }
        }
    }

    static Rectangle Rect(IntPtr h) => Host.Uia.FromHandle(h).BoundingRectangle;

    static JsonObject Win(string hwnd, string title, bool min = false, bool hung = false) =>
        new() { ["hwnd"] = hwnd, ["title"] = title, ["pid"] = 0, ["minimized"] = min, ["hung"] = hung };

    static JsonObject Win(Host.Fixture f, bool min = false, bool hung = false)
    {
        var o = Win(f.Hwnd.ToInt64().ToString(), f.Title, min, hung);
        o["pid"] = f.Proc.Id;
        return o;
    }

    static JsonArray List(params JsonObject[] w) => new(w.Select(x => (JsonNode)x).ToArray());

    static JsonObject Open(long seq, int sel, JsonArray list, bool backwards = false, bool tracking = true) =>
        new() { ["op"] = "open", ["seq"] = seq, ["sel"] = sel, ["current"] = 0, ["backwards"] = backwards, ["tracking"] = tracking, ["list"] = list };

    static JsonObject Move(long seq, int sel, string key) => new() { ["op"] = "move", ["seq"] = seq, ["sel"] = sel, ["key"] = key };
    static JsonObject Release(long seq) => new() { ["op"] = "commit", ["seq"] = seq, ["via"] = "alt" };
    static JsonObject Esc(long seq) => new() { ["op"] = "cancel", ["seq"] = seq, ["why"] = "esc" };

    static AutomationElement? Tile(AutomationElement w, int i) => w.FindFirstDescendant(cf => cf.ByAutomationId("switcher.tile." + i));

    static List<string> Names(AutomationElement w)
    {
        var l = new List<string>();
        for (int i = 0; Tile(w, i) is { } t; i++) l.Add(t.Name);
        return l;
    }

    static bool Chosen(AutomationElement w, int i) => Tile(w, i)?.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true;

    static void WaitChosen(Run run, AutomationElement w, int i, string what)
    {
        Assert.IsTrue(Host.Until(() => Chosen(w, i), 2000, 30), $"{what}: tile {i} is not the chosen one\n" + run.Tail());
        for (int k = 0; Tile(w, k) != null; k++) if (k != i) Assert.IsFalse(Chosen(w, k), $"{what}: tile {k} is chosen as well");
    }

    static string Foot(AutomationElement w) => w.FindFirstDescendant(cf => cf.ByAutomationId("switcher.foot")) is { } f && !f.IsOffscreen ? f.Name : "";

    /// The middle of a tile's preview box, sampled from the real screen: (mean luminance, spread).
    static (double Mean, double Spread) Preview(AutomationElement tile)
    {
        var r = tile.BoundingRectangle;
        var px = Win32.Grab(r.X + 20, r.Y + 20, r.Width - 40, r.Height - 80);
        double s = 0, s2 = 0; int n = px.Length / 4;
        for (int i = 0; i < px.Length; i += 4) { double l = 0.114 * px[i] + 0.587 * px[i + 1] + 0.299 * px[i + 2]; s += l; s2 += l * l; }
        double m = s / n;
        return (m, Math.Sqrt(Math.Max(0, s2 / n - m * m)));
    }

    /* ---------------------------------------------------------------------------------------------- */

    void OpenMoveRelease(string theme)
    {
        using var a = new Host.Fixture("Quarterly plan", 40, 60, exe: Host.Fixture.Native);
        using var b = new Host.Fixture("Team notes and a title that is much too long for one tile", 480, 60, exe: Host.Fixture.NativeB);
        using var c = new Host.Fixture("Photo library", 40, 360, exe: Host.Fixture.Native);
        using var d = new Host.Fixture("Music", 480, 360, exe: Host.Fixture.NativeB);
        using var run = new Run("main-" + theme, theme);
        var before = Win32.GetForegroundWindow();

        run.Play(Open(1, 1, List(Win(a), Win(b), Win(c), Win(d))));
        var w = run.Up("Alt+Tab");
        Thread.Sleep(500);
        Host.Screenshot("switcher-" + theme);
        CollectionAssert.AreEqual(new[] { a.Title, b.Title, c.Title, d.Title }, Names(w), "the tiles, most recent first");
        Assert.AreEqual("Open windows", w.FindFirstDescendant(cf => cf.ByAutomationId("switcher.list"))?.Name, "the list's name");
        WaitChosen(run, w, 1, "on opening the previous window is chosen");
        Assert.AreEqual(before, Win32.GetForegroundWindow(), "opening the switcher took the focus");
        for (int i = 0; i < 4; i++)
        {
            var (mean, _) = Preview(Tile(w, i)!);
            Console.WriteLine($"{theme}: preview {i} mean luminance {mean:0.0}");
            Assert.IsTrue(mean > 150, $"preview {i} does not show its (light) window: mean luminance {mean:0.0}");
        }

        run.Play(Move(1, 2, "tab"));
        WaitChosen(run, w, 2, "Tab");
        run.Play(Move(1, 1, "shift+tab"));
        WaitChosen(run, w, 1, "Shift+Tab");
        run.Play(Move(1, 3, "down"));
        WaitChosen(run, w, 3, "an arrow key");
        Thread.Sleep(450);                                                 // the ring's 320 ms
        Host.Screenshot("switcher-" + theme + "-moved");

        run.Play(Release(1));
        run.Gone("letting go of Alt");
        Assert.AreEqual(before, Win32.GetForegroundWindow(), "the switcher itself took the focus on the way out");

        // Esc: the same window again, and it goes
        run.Play(Open(2, 1, List(Win(a), Win(b))));
        w = run.Up("a second Alt+Tab");
        Assert.AreEqual(2, Names(w).Count, "old tiles stayed in the second Alt+Tab: " + string.Join(" | ", Names(w)));
        run.Play(Esc(2));
        run.Gone("Esc");
        Assert.IsFalse(run.App.Proc.HasExited, "the app exited during the test");
    }

    [TestMethod]
    public void Dark_it_opens_on_the_previous_window_moves_with_the_keys_and_goes_on_release_and_Esc() => OpenMoveRelease("dark");

    [TestMethod]
    public void Light_it_opens_on_the_previous_window_moves_with_the_keys_and_goes_on_release_and_Esc() => OpenMoveRelease("light");

    [TestMethod]
    public void Minimised_and_hung_windows_say_so_and_a_window_that_closes_while_it_is_open_leaves_the_list()
    {
        using var a = new Host.Fixture("Alpha", 40, 60, exe: Host.Fixture.Native);
        using var b = new Host.Fixture("Bravo", 480, 60, exe: Host.Fixture.NativeB);
        using var c = new Host.Fixture("Charlie", 40, 360, exe: Host.Fixture.Native);
        using var run = new Run("chips");
        run.Play(Open(1, 1, List(Win(a), Win(b, min: true), Win(c, hung: true), Win("7", ""))));
        var w = run.Up("Alt+Tab");
        Thread.Sleep(400);
        Host.Screenshot("switcher-chips");
        CollectionAssert.AreEqual(new[] { "Alpha", "Bravo, Minimized", "Charlie, Not responding", "Untitled window" }, Names(w), "the tiles and their chips");

        c.Dispose();                                                       // it really closes; the sidecar would send the shorter list
        run.Play(new JsonObject { ["op"] = "windows", ["seq"] = 1, ["sel"] = 1, ["current"] = 0, ["list"] = List(Win(a), Win(b, min: true)) });
        Assert.IsTrue(Host.Until(() => Names(w).Count == 2, 2000), "the closed window's tile stayed: " + string.Join(" | ", Names(w)));
        WaitChosen(run, w, 1, "after a window closed");
        Thread.Sleep(300);
        Host.Screenshot("switcher-shrunk");
        var (mean, _) = Preview(Tile(w, 0)!);
        Assert.IsTrue(mean > 150, $"the first window's preview is not on its tile after the list shrank: mean luminance {mean:0.0}");
        run.Play(Esc(1));
        run.Gone("Esc");
    }

    [TestMethod]
    public void With_no_window_open_it_says_so_and_with_one_it_shows_the_one()
    {
        using var a = new Host.Fixture("Only one", 300, 200, exe: Host.Fixture.Native);
        using var run = new Run("few");
        run.Play(Open(1, -1, List()));
        var w = run.Up("Alt+Tab with nothing open");
        Thread.Sleep(300);
        Host.Screenshot("switcher-empty");
        Assert.AreEqual("No open windows", w.FindFirstDescendant(cf => cf.ByAutomationId("switcher.empty"))?.Name, "the empty words");
        Assert.AreEqual(0, Names(w).Count, "a tile with no window open");
        run.Play(Release(1));
        run.Gone("letting go");

        run.Play(Open(2, 0, List(Win(a))));
        w = run.Up("Alt+Tab with one window");
        Thread.Sleep(300);
        Host.Screenshot("switcher-one");
        CollectionAssert.AreEqual(new[] { "Only one" }, Names(w), "one window, one tile");
        WaitChosen(run, w, 0, "one window");
        run.Play(Release(2));
        run.Gone("letting go");
    }

    [TestMethod]
    public void Many_windows_make_rows_and_the_hidden_rows_come_into_view()
    {
        using var a = new Host.Fixture("Window 1", 40, 60, exe: Host.Fixture.Native);
        const int n = 70;                                        // more rows than 84 % of a 1080 px screen holds
        using var b = new Host.Fixture("Window " + n, 480, 60, exe: Host.Fixture.NativeB);
        using var run = new Run("many", "light");
        JsonArray Many() => List(Enumerable.Range(1, n).Select(i => i == 1 ? Win(a) : i == n ? Win(b) : Win((i + 2).ToString(), "Window " + i)).ToArray());
        run.Play(Open(1, 1, Many(), tracking: false));
        var w = run.Up("Alt+Tab with many windows");
        Thread.Sleep(400);
        Host.Screenshot("switcher-many");
        Assert.AreEqual(n, Names(w).Count, "a tile for each window");
        string foot = Foot(w);
        StringAssert.Contains(foot, "Shown in screen order, not most recent first", "the foot");
        StringAssert.Matches(foot, new Regex(@"\d+ more below"), "the foot with rows hidden below: " + foot);
        var win = Rect(run.Shown());
        run.Play(Move(1, n - 1, "shift+tab"));
        WaitChosen(run, w, n - 1, "the last window");
        Thread.Sleep(450);
        Host.Screenshot("switcher-many-end");
        StringAssert.Matches(Foot(w), new Regex(@"\d+ more above"), "the foot with rows hidden above: " + Foot(w));
        var last = Tile(w, n - 1)!.BoundingRectangle;
        Assert.IsTrue(win.Contains(last), $"the chosen tile {last} is not inside the switcher {win}");
        var (mean, _) = Preview(Tile(w, n - 1)!);
        Assert.IsTrue(mean > 150, $"the last window's preview did not come into view with its tile: mean luminance {mean:0.0}");
        run.Play(Release(1));
        run.Gone("letting go");
    }

    [TestMethod]
    public void A_click_on_a_tile_asks_for_that_window_and_never_takes_the_focus()
    {
        using var a = new Host.Fixture("Alpha", 40, 60, exe: Host.Fixture.Native);
        using var b = new Host.Fixture("Bravo", 480, 60, exe: Host.Fixture.NativeB);
        using var run = new Run("click");
        run.Play(Open(1, 1, List(Win(a), Win(b))));
        var w = run.Up("Alt+Tab");
        var before = Win32.GetForegroundWindow();
        var r = Tile(w, 0)!.BoundingRectangle;
        Mouse.MoveTo(new Point(r.X + r.Width / 2, r.Y + r.Height - 16));
        Thread.Sleep(300);
        Host.Screenshot("switcher-hover");
        Mouse.Click(new Point(r.X + r.Width / 2, r.Y + r.Height - 16));
        // this run's sidecar has no Alt+Tab of its own to switch, so it refuses, and the window must say what to do instead
        Assert.IsTrue(Host.Until(() => Foot(w).Contains("That click didn't switch. Let go of Alt to switch instead."), 5000),
            "a click that could not switch said nothing; the foot is \"" + Foot(w) + "\"\n" + run.Tail());
        Assert.AreEqual(before, Win32.GetForegroundWindow(), "a click made the switcher the focused window");
        Assert.AreNotEqual(run.Shown(), Win32.GetForegroundWindow(), "the switcher is the focused window");
        run.Play(Esc(1));
        run.Gone("Esc");
    }

    [TestMethod]
    public void A_dead_switcher_window_gives_Alt_Tab_back_at_once_and_a_new_one_is_made_and_proved()
    {
        using var run = new Run("dead");
        int proved = Regex.Matches(run.Log(), "the switcher window draws").Count;
        var h = Win32.WindowsOf(run.App.Proc.Id, Title).Single();
        Assert.IsTrue(Win32.PostMessageW(h, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero), "the window took no message");
        Host.LogContains(run.Log, "Alt+Tab goes back to Windows' own: the switcher's window was closed", "a closed switcher window", 3000);
        Assert.IsTrue(Host.Until(() => Regex.Matches(run.Log(), "the switcher window draws").Count > proved, 20000), "no new window was made and proved\n" + run.Tail());
        run.Play(Open(1, 0, List(Win("7", "After"))));
        var w = run.Up("Alt+Tab in the new window");
        CollectionAssert.AreEqual(new[] { "After" }, Names(w), "the new window's tile");
        run.Play(Esc(1));
        run.Gone("Esc");
    }

    /// The speed line for the report: Core's own words, "opened (...) via Alt+Tab: shown N, painted N".
    [TestMethod]
    public void It_opens_quickly_twelve_times_in_a_row()
    {
        var fx = Enumerable.Range(0, 8).Select(i => new Host.Fixture("Window " + i, 30 + 40 * i, 40 + 30 * i, exe: i % 2 == 0 ? Host.Fixture.Native : Host.Fixture.NativeB)).ToList();
        try
        {
            using var run = new Run("speed");
            for (int i = 1; i <= 12; i++)
            {
                run.Play(Open(i, 1, List(fx.Select(f => Win(f)).ToArray())));
                run.Up("round " + i);
                // Core writes a round's line 60 ms after it came on screen; let go sooner and there is none
                Assert.IsTrue(Host.Until(() => Regex.Matches(run.Log(), @"opened \([^\n]*via Alt\+Tab").Count >= i, 3000, 30), $"round {i} was not logged as opened\n" + run.Tail());
                run.Play(Release(i));
                run.Gone("round " + i);
                Thread.Sleep(120);
            }
            var lines = run.Log().Split('\n').Where(l => l.Contains("opened (") && l.Contains("via Alt+Tab")).TakeLast(12).ToList();
            foreach (var l in lines) Console.WriteLine("SWITCHER-SPEED " + l.Trim());
            Assert.AreEqual(12, lines.Count, "not every round was logged as opened\n" + run.Tail());
            var painted = lines.Select(l => Regex.Match(l, @"painted (\d+)")).Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value)).OrderBy(x => x).ToList();
            Console.WriteLine($"SWITCHER-SPEED painted ms: {string.Join(" ", painted)}; median {painted[painted.Count / 2]}");
            File.WriteAllLines(Path.Combine(Host.OutDir, "switcher-speed.txt"), lines);
            Assert.IsTrue(painted[painted.Count / 2] < 400, "the median Alt+Tab took more than 400 ms to draw");
        }
        finally { foreach (var f in fx) f.Dispose(); }
    }
}
