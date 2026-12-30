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
/// switcher.empty, switcher.foot and switcher.notice. The real key, the real switch and real desktops are in SwitcherRealKeysTests.</para>
/// </summary>
[TestClass]
public class SwitcherSurfaceTests
{
    const string Title = "Mantle switcher";
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int index);

    /// One app run with its script file.
    sealed class Run : IDisposable
    {
        public readonly BarApp App;
        readonly string _script, _tag;
        int _n;

        /// The profile is this run's own, so its folder, and with it Log(), holds this run and no other. `tag` names the artifact.
        public Run(string tag, string theme = "dark", bool wait = true, IDictionary<string, string>? env = null)
        {
            _tag = tag;
            _script = Path.Combine(Path.GetTempPath(), "mantle-switcher-uitest-" + Guid.NewGuid().ToString("N")[..8] + ".json");
            var all = new Dictionary<string, string>(env ?? new Dictionary<string, string>()) { ["MANTLE_TEST_SWITCHER"] = _script };
            App = BarApp.Launch("uitest-switcher-" + tag + "-" + Guid.NewGuid().ToString("N")[..8], theme, env: all);
            if (wait) Host.LogContains(Log, "the switcher window draws", "the switcher's own drawing check never passed", 30000);
        }

        public string Log()
        {
            string dir = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + App.Profile);
            var all = new System.Text.StringBuilder();
            foreach (var f in Directory.Exists(dir) ? Directory.GetFiles(dir, "*log*") : Array.Empty<string>())
                try { using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); all.Append(new StreamReader(s).ReadToEnd()); } catch (IOException) { }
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
            try { File.WriteAllText(Path.Combine(Host.OutDir, $"switcher-log-{_tag}.txt"), Log()); } catch (IOException) { }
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
    public void When_the_last_window_closes_it_says_so_and_one_that_opens_then_is_chosen()
    {
        using var a = new Host.Fixture("Alpha", 40, 60, exe: Host.Fixture.Native);
        using var b = new Host.Fixture("Bravo", 480, 60, exe: Host.Fixture.NativeB);
        using var run = new Run("last");
        JsonObject Now(int seq, int sel, JsonArray list) => new() { ["op"] = "windows", ["seq"] = seq, ["sel"] = sel, ["current"] = 0, ["list"] = list };
        run.Play(Open(1, 0, List(Win(a))));
        var w = run.Up("Alt+Tab with one window");
        string? Empty() => w.FindFirstDescendant(cf => cf.ByAutomationId("switcher.empty"))?.Name;
        run.Play(Now(1, -1, List()));
        Assert.IsTrue(Host.Until(() => Names(w).Count == 0 && Empty() == "No open windows", 3000), "the last window closed and the panel does not say so: " + string.Join(" | ", Names(w)));
        run.Play(Now(1, 0, List(Win(b))));
        Assert.IsTrue(Host.Until(() => Names(w).SequenceEqual(new[] { "Bravo" }), 3000), "a window that opened then has no tile: " + string.Join(" | ", Names(w)));
        WaitChosen(run, w, 0, "the window that opened");
        Assert.IsNull(Empty(), "it still says that no window is open");
        run.Play(Now(9, 0, List(Win(a))), Now(1, 1, List(Win(b), Win(a))));  // the first belongs to another Alt+Tab; the second shows both were read
        Assert.IsTrue(Host.Until(() => Names(w).Count == 2, 3000), "the update after a stranger's was not taken: " + string.Join(" | ", Names(w)));
        CollectionAssert.AreEqual(new[] { "Bravo", "Alpha" }, Names(w), "another Alt+Tab's list was put in this one");
        run.Play(Release(1));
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
        FrameProbe.MoveTo(r.X + r.Width / 2, r.Y + r.Height - 16);   // real input: a tile hears nothing of a SetCursorPos jump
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
    public void A_tile_is_washed_under_the_mouse_and_when_pressed_and_shows_its_whole_title_in_a_window_that_no_list_offers()
    {
        const string Long = "A very long title that no caption of a tile this small can ever show from its first word to its last";
        using var a = new Host.Fixture("Alpha", 40, 60, exe: Host.Fixture.Native);
        using var b = new Host.Fixture("Bravo", 480, 60, exe: Host.Fixture.NativeB);
        using var run = new Run("hover");
        run.Play(Open(1, 1, List(Win(b), Win("7", "Plain"), Win(a.Hwnd.ToInt64().ToString(), Long))));
        var w = run.Up("Alt+Tab");
        long ex = GetWindowLongPtr(run.Shown(), -20 /* GWL_EXSTYLE */).ToInt64();
        Assert.AreEqual(0x08000088L, ex & 0x08040088L, $"on top, a tool window, never active and never in the taskbar: 0x{ex:x}");
        var r = Tile(w, 2)!.BoundingRectangle;
        double Edge() { var px = Win32.Grab(r.X + 3, r.Y + r.Height / 2, 3, 12); return px.Where((_, i) => i % 4 != 3).Average(v => (double)v); }
        Thread.Sleep(400);
        double before = Edge();
        FrameProbe.MoveTo(r.X + r.Width / 2, r.Y + r.Height - 16);
        Assert.IsTrue(Host.Until(() => Math.Abs(Edge() - before) >= 2, 3000), $"the tile under the mouse looks as before: {before:0.0} then {Edge():0.0}");
        bool Tip() => Host.Uia.GetDesktop().FindAllChildren(cf => cf.ByProcessId(run.App.Proc.Id)).Append(w)
            .SelectMany(x => x.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.ToolTip)))
            .Any(t => t.Name.Contains(Long) || t.FindAllDescendants().Any(c => c.Name.Contains(Long)));
        Assert.IsTrue(Host.Until(Tip, 6000), "no tooltip with the whole title");
        double over = Edge();
        Mouse.Down();
        bool pressed = Host.Until(() => Math.Abs(Edge() - over) >= 1, 2000);
        FrameProbe.MoveTo(r.X + r.Width / 2, r.Bottom + 200);              // let go outside: a press taken back asks for nothing
        Mouse.Up();
        Assert.IsTrue(pressed, "a pressed tile looks like one with the mouse only over it");
        Assert.IsTrue(Host.Until(() => Math.Abs(Edge() - before) < 2, 3000), $"the wash stayed on after the mouse left: {before:0.0} then {Edge():0.0}");
        Assert.AreEqual("", Foot(w), "a press that was taken back asked for a switch");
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

    [TestMethod]
    public void A_runs_log_holds_that_run_only()
    {
        using (var first = new Run("log")) first.Play(Open(1, -1, List()), Esc(1));
        using var run = new Run("log");
        Assert.AreEqual(1, Regex.Matches(run.Log(), "the switcher window draws").Count, "the second run of a tag reads the first one's lines");
    }

    /// Win+N and Win+A from the hook's own event to the bar's pop-up (WinKeyTests starts one step later, at App.OnWinKey).
    [TestMethod]
    [DataRow("n", "Notifications")]
    [DataRow("a", "Quick settings")]
    public void The_hooks_Win_key_event_opens_the_bars_pop_up_and_closes_it(string key, string popup)
    {
        using var run = new Run("winkey-" + key, "light", env: new Dictionary<string, string>
        {
            ["MANTLE_TEST_NOTIFS"] = Notifications.NotificationsTests.Toasts(),
            ["MANTLE_TEST_QS"] = QuickSettings.QuickSettingsTests.Fixture,
        });
        Host.LogContains(run.Log, "notifs: the bar listens for Win+N and Win+A", "the bar never listened for the two keys", 15000);
        bool Up() => FrameProbe.Showing(FrameProbe.Find(run.App.Proc.Id, "Mantle pop-up: " + popup));
        JsonObject Press() => new() { ["op"] = "winkey", ["key"] = key };
        run.Play(Press());
        Assert.IsTrue(Host.Until(Up, 5000), $"the {key} key did not open {popup}\n" + run.Tail());
        run.Play(Press());
        Assert.IsTrue(Host.Until(() => !Up(), 5000), $"a second {key} did not close {popup}\n" + run.Tail());
        Assert.AreEqual(IntPtr.Zero, run.Shown(), "a Win key put the switcher on screen");
    }

    [TestMethod]
    [DataRow("dark")]
    [DataRow("light")]
    public void A_switch_that_failed_says_so_goes_by_itself_and_a_click_takes_it_away(string theme)
    {
        using var run = new Run("notice-" + theme, theme);
        var before = Win32.GetForegroundWindow();
        JsonObject Failed(long seq, string cause) => new() { ["op"] = "activated", ["seq"] = seq, ["ok"] = false, ["hwnd"] = 7, ["title"] = "Team notes", ["cause"] = cause };
        AutomationElement? Note(AutomationElement w) => w.FindFirstDescendant(cf => cf.ByAutomationId("switcher.notice"));

        run.Play(Failed(1, "refused"));
        var w = run.Up("a switch Windows refused");
        var sw = Stopwatch.StartNew();
        Host.Screenshot("switcher-notice-" + theme);
        StringAssert.StartsWith(Note(w)?.Name ?? "", "Windows wouldn't bring Team notes to the front.", "the notice's words");
        Assert.AreEqual(0, Names(w).Count, "tiles beside a notice");
        Assert.AreEqual(before, Win32.GetForegroundWindow(), "the notice took the focus");
        Assert.IsTrue(Host.Until(() => run.Shown() == IntPtr.Zero, 7000, 30), "the notice did not go by itself\n" + run.Tail());
        Assert.IsTrue(sw.ElapsedMilliseconds > 3000, $"the notice went after {sw.ElapsedMilliseconds} ms, too soon to read");

        run.Play(Failed(2, "closed"));
        w = run.Up("a window that closed first");
        var r = Note(w)!.BoundingRectangle;
        sw.Restart();
        Mouse.Click(new Point(r.X + r.Width / 2, r.Y + r.Height / 2));
        run.Gone("a click on the notice");
        Assert.IsTrue(sw.ElapsedMilliseconds < 3500, "the notice only went by itself, not for the click");

        // an Alt+Tab while a notice is up takes its place
        run.Play(Failed(3, "closed"));
        run.Up("a third notice");
        run.Play(Open(4, 0, List(Win("7", "After"))));
        Assert.IsTrue(Host.Until(() => run.Shown() is var h && h != IntPtr.Zero && Names(Host.Uia.FromHandle(h)).SequenceEqual(new[] { "After" }), 5000, 50), "the tiles did not replace the notice\n" + run.Tail());
        run.Play(Esc(4));
        run.Gone("Esc");
    }

    /// Electron promises about 100 ms from the key to the first frame on screen (SWI-048). The window is held back until
    /// 100 ms on purpose, so it is on time when it was painted by then. No opening may take more than 400 ms.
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
            List<int> Ms(string word) => lines.Select(l => Regex.Match(l, word + @" (\d+)")).Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value)).OrderBy(x => x).ToList();
            var painted = Ms("painted");
            var shown = Ms("shown");
            string all = $"painted ms: {string.Join(" ", painted)}; shown ms: {string.Join(" ", shown)}";
            Console.WriteLine($"SWITCHER-SPEED {all}; median painted {painted[painted.Count / 2]}, slowest shown {shown[^1]}");
            File.WriteAllLines(Path.Combine(Host.OutDir, "switcher-speed.txt"), lines);
            Assert.IsTrue(painted.Count == 12 && shown.Count == 12, "a round has no time in its line; " + all);
            Assert.IsTrue(painted[painted.Count / 2] <= 100, "the median Alt+Tab was not drawn by the 100 ms it is due on screen; " + all);
            Assert.IsTrue(shown[^1] <= 400, "the slowest Alt+Tab took more than 400 ms to come on screen; " + all);
        }
        finally { foreach (var f in fx) f.Dispose(); }
    }
}
