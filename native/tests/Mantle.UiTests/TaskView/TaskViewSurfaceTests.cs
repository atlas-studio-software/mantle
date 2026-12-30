using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TaskView;

/// <summary>
/// Mantle's Task View (Win+Tab). A --test run has no keyboard hook, so each test writes the windows and desktops it made up,
/// and the press, into the file MANTLE_TEST_TASKVIEW names (taskview.lab); every later key and click is a real one on the
/// throwaway desktop (MANTLE_TEST_TASKVIEW_KEYS=1 lets the window take the keyboard). No real desktop is asked for, and a
/// close is always refused in a test run: what the page asked Windows for is read back as a count per call.
/// <para>Contract: a top-level window titled "Mantle task view" that is on the monitor only while Task View is open; ids
/// taskview.list, taskview.tile.&lt;n&gt; (a selectable list item, Name = the title), taskview.close.&lt;n&gt;,
/// taskview.desktop.&lt;n&gt; (ItemStatus "Current desktop"), taskview.remove.&lt;n&gt;, taskview.add, taskview.rename,
/// taskview.filter, taskview.count, taskview.empty, taskview.foot (which rows), taskview.foot.warning.&lt;n&gt; and
/// taskview.toast. The real key, the real close and real desktops are not covered here.</para>
/// </summary>
[TestClass]
public class TaskViewSurfaceTests
{
    const string Title = "Mantle task view";
    const string D1 = "11111111-1111-1111-1111-111111111111", D2 = "22222222-2222-2222-2222-222222222222", D3 = "33333333-3333-3333-3333-333333333333";

    /// One app run with its script file.
    sealed class Run : IDisposable
    {
        public readonly BarApp App;
        readonly string _script, _tag;
        int _n;

        public Run(string tag, string theme = "dark", bool keys = true, bool electron = false)
        {
            _tag = tag;
            _script = Path.Combine(Path.GetTempPath(), "mantle-taskview-uitest-" + Guid.NewGuid().ToString("N")[..8] + ".json");
            Mouse.Position = new Point(5, 700);
            var env = new Dictionary<string, string> { ["MANTLE_TEST_TASKVIEW"] = _script };
            if (keys) env["MANTLE_TEST_TASKVIEW_KEYS"] = "1";
            if (electron) env["MANTLE_TEST_GLASS"] = "electron";
            App = BarApp.Launch("uitest-taskview-" + tag + "-" + Guid.NewGuid().ToString("N")[..8], theme, env: env);
        }

        public string Log()
        {
            string dir = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + App.Profile);
            var all = new System.Text.StringBuilder();
            foreach (var f in Directory.Exists(dir) ? Directory.GetFiles(dir, "*log*") : Array.Empty<string>())
                try { using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); all.Append(new StreamReader(s).ReadToEnd()); } catch (IOException) { }
            return all.ToString();
        }
        public string Tail() { var l = Log(); return l.Length > 2500 ? l[^2500..] : l; }

        /// Gives the app a list and/or a press; answers {open, asked} as they were then.
        public JsonObject Lab(JsonObject? list = null, bool press = false)
        {
            var o = new JsonObject { ["n"] = ++_n, ["press"] = press };
            if (list != null) o["list"] = list;
            string ans = _script + ".out", tmp = _script + ".tmp";
            JsonObject? got = null;
            Assert.IsTrue(Host.Until(() => { try { File.Delete(ans); File.WriteAllText(tmp, o.ToJsonString()); File.Move(tmp, _script, true); return true; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; } }, 3000, 20), "the script file could not be written");
            Host.Until(() =>
            {
                try { got = File.Exists(ans) ? JsonNode.Parse(File.ReadAllText(ans)) as JsonObject : null; }
                catch (Exception e) when (e is IOException or JsonException) { got = null; }
                return got != null && (bool?)got["ok"] == true;
            }, 20000, 30);
            Assert.IsTrue(got != null && (bool?)got["ok"] == true, "the app did not take the press: " + (got?.ToJsonString() ?? "no answer") + "\n" + Tail());
            return got!;
        }

        public int Asked(string verb) => (int?)Lab()["asked"]![verb] ?? 0;
        public void WaitAsked(string verb, int n, string what)
        {
            int last = 0;
            Assert.IsTrue(Host.Until(() => (last = Asked(verb)) == n, 4000, 100), $"{what}: {verb} was asked for {last} times, want {n}\n" + Tail());
        }

        const string DragEnded = "drag ended: ";
        public int DragEnds() => Log().Split(DragEnded).Length - 1;
        /// The n-th drag of this run ended as wanted. Apart from what was asked for, so a failure says which half broke:
        /// the page never heard the button come up, or it heard it somewhere else.
        public void WaitDragEnd(int n, string want)
        {
            Assert.IsTrue(Host.Until(() => DragEnds() >= n, 8000, 100), $"the page never said how drag {n} ended (want: {want})\n" + Tail());
            string how = Log().Split(DragEnded)[n].Split('\n')[0].Trim();
            Assert.AreEqual(want, how, $"drag {n} ended another way\n" + Tail());
        }

        /// The Task View window while it is on the bar's monitor, else zero.
        public IntPtr Shown()
        {
            var mon = Win32.MonitorRect(App.Hwnd);
            foreach (var h in Win32.WindowsOf(App.Proc.Id, Title))
            {
                var r = Host.Uia.FromHandle(h).BoundingRectangle;
                if (r.Width > 0 && r.Right > mon.Left && r.Left < mon.Right && r.Bottom > mon.Top && r.Top < mon.Bottom) return h;
            }
            return IntPtr.Zero;
        }

        /// Win+Tab, and the window once it is up, has the keyboard and has landed.
        public AutomationElement Open(string what, JsonObject? list = null)
        {
            Lab(list, press: true);
            Assert.IsTrue(Host.Until(() => Shown() != IntPtr.Zero, 6000, 20), what + ": Task View did not come on screen in 6 s\n" + Tail());
            var h = Shown();
            Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == h, 3000, 30), what + ": Task View did not get the keyboard\n" + Tail());
            Thread.Sleep(600);
            return Host.Uia.FromHandle(h);
        }

        public void Gone(string what) => Assert.IsTrue(Host.Until(() => Shown() == IntPtr.Zero, 3000, 30), what + ": Task View stayed on screen\n" + Tail());

        public void Dispose()
        {
            App.Dispose();
            try { File.WriteAllText(Path.Combine(Host.OutDir, $"taskview-log-{_tag}.txt"), Log()); } catch (IOException) { }
            foreach (var f in new[] { _script, _script + ".out", _script + ".tmp" }) try { File.Delete(f); } catch (IOException) { }
        }
    }

    /* ---- made-up windows and desktops --------------------------------------------------------------- */

    static JsonObject Win(string hwnd, string title, bool min = false, bool hung = false, string desk = D1) =>
        new() { ["hwnd"] = hwnd, ["title"] = title, ["minimized"] = min, ["hung"] = hung, ["desktop"] = desk };
    static JsonObject Win(Host.Fixture f, bool min = false) => Win(f.Hwnd.ToInt64().ToString(CultureInfo.InvariantCulture), f.Title, min);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);

    static JsonObject Desks(bool write = true, params (string Id, string Name)[] d)
    {
        if (d.Length == 0) d = new[] { (D1, "Desktop 1"), (D2, "Plans"), (D3, "Desktop 3") };
        return new()
        {
            ["ok"] = true, ["canWrite"] = write, ["writeReason"] = write ? null : "this Windows is one Mantle has not been tried on", ["current"] = D1,
            ["list"] = new JsonArray(d.Select(x => (JsonNode)new JsonObject { ["id"] = x.Id, ["name"] = x.Name, ["named"] = !x.Name.StartsWith("Desktop ", StringComparison.Ordinal) }).ToArray()),
        };
    }

    static JsonObject Made(JsonObject? desks, params JsonObject[] w) => new()
    {
        ["list"] = new JsonArray(w.Select(x => (JsonNode)x).ToArray()),
        ["others"] = new JsonArray(new JsonObject { ["hwnd"] = "9001", ["title"] = "Budget", ["desktop"] = D2 }),
        ["desktops"] = desks ?? Desks(),
    };

    static JsonObject Five() => Made(null, Win("7001", "Quarterly plan"), Win("7002", "Team notes"), Win("7003", "Photo library", min: true), Win("7004", "Music", hung: true), Win("7005", "Notes for Monday"));

    /* ---- reading the page --------------------------------------------------------------------------- */

    static AutomationElement? El(AutomationElement w, string id) => w.FindFirstDescendant(cf => cf.ByAutomationId("taskview." + id)) is { } e && !e.IsOffscreen ? e : null;
    static AutomationElement Need(Run run, AutomationElement w, string id)
    {
        AutomationElement? e = null;
        Assert.IsTrue(Host.Until(() => (e = El(w, id)) != null, 3000, 50), $"taskview.{id} is not on screen\n" + run.Tail());
        return e!;
    }
    static List<string> Names(AutomationElement w, string kind)
    {
        var l = new List<string>();
        for (int i = 0; i < 80; i++) if (El(w, kind + "." + i) is { } t) l.Add(t.Name); else if (i > l.Count) break;
        return l;
    }
    static string Text(AutomationElement w, string id) => El(w, id)?.Name ?? "";
    static int Chosen(AutomationElement w)
    {
        for (int i = 0; i < 80 && El(w, "tile." + i) is { } t; i++) if (t.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true) return i;
        return -1;
    }
    static void WaitChosen(Run run, AutomationElement w, int i, string what)
    {
        int last = -1;
        Assert.IsTrue(Host.Until(() => (last = Chosen(w)) == i, 2500, 40), $"{what}: tile {last} is chosen, want {i}\n" + run.Tail());
    }
    static void WaitTiles(Run run, AutomationElement w, string what, params string[] want)
    {
        List<string> last = new();
        Assert.IsTrue(Host.Until(() => (last = Names(w, "tile")).SequenceEqual(want), 3000, 60), $"{what}: tiles [{string.Join(" | ", last)}], want [{string.Join(" | ", want)}]\n" + run.Tail());
    }
    static void WaitText(Run run, AutomationElement w, string id, Func<string, bool> ok, string what)
    {
        string last = "";
        Assert.IsTrue(Host.Until(() => ok(last = Text(w, id)), 3500, 50), $"{what}: taskview.{id} says \"{last}\"\n" + run.Tail());
    }
    static Point Mid(AutomationElement e) { var r = e.BoundingRectangle; return new(r.Left + r.Width / 2, r.Top + r.Height / 2); }
    /// Real input: a tile hears nothing of a SetCursorPos jump (Mouse.MoveTo).
    static void Hover(Point p) => FrameProbe.MoveTo(p.X, p.Y);
    static void Click(AutomationElement e) => Click(Mid(e));
    static void Click(Point p) { Mouse.MoveTo(p); Thread.Sleep(80); Mouse.Click(p); }

    static void Key(VirtualKeyShort k, int times = 1) { for (int i = 0; i < times; i++) { Keyboard.Type(k); Thread.Sleep(90); } }
    static void Chord(VirtualKeyShort with, VirtualKeyShort k)
    {
        Keyboard.Press(with);
        try { Keyboard.Type(k); } finally { Keyboard.Release(with); }
        Thread.Sleep(120);
    }
    static void Type(string letters) { foreach (char c in letters) { Keyboard.Type(c == ' ' ? VirtualKeyShort.SPACE : (VirtualKeyShort)char.ToUpperInvariant(c)); Thread.Sleep(40); } }

    /// The middle of a tile's preview box, from the real screen.
    static double Light(AutomationElement tile)
    {
        var r = tile.BoundingRectangle;
        return Host.Luminance(new Rectangle(r.X + r.Width / 4, r.Y + r.Height / 4, r.Width / 2, r.Height / 4));
    }

    /* ---- the tests ----------------------------------------------------------------------------------- */

    /// TV-008, TV-045..047, TV-054, TV-063, TV-064, TV-090..092, TV-125: full screen, the right tiles and desktops, live
    /// pictures of real windows, and none of it left after a second Win+Tab. A screenshot of each look is kept.
    [DataTestMethod, DataRow("dark"), DataRow("light")]
    public void Win_Tab_shows_every_window_with_a_live_picture_and_the_desktops(string theme)
    {
        using var a = new Host.Fixture("Quarterly plan", 40, 60, exe: Host.Fixture.Native);
        using var b = new Host.Fixture("Team notes", 480, 60, exe: Host.Fixture.NativeB);
        // a real minimised window: a made-up handle has no picture, and its tile says that instead of "Minimized"
        using var c = new Host.Fixture("Photo library", 260, 300, exe: Host.Fixture.Native);
        ShowWindow(c.Hwnd, 6);                                                     // SW_MINIMIZE
        Assert.IsTrue(Host.Until(() => Win32.IsIconic(c.Hwnd), 3000, 30), "the stand-in window did not minimise");
        using var run = new Run("main-" + theme, theme);
        var w = run.Open("Win+Tab", Made(null, Win(a), Win(b), Win(c, min: true), Win("7004", "Music", hung: true)));
        Host.Screenshot("taskview-" + theme);

        var mon = Win32.MonitorRect(run.App.Hwnd);
        var r = w.BoundingRectangle;
        Assert.IsTrue(r.Left <= mon.Left && r.Top <= mon.Top && r.Right >= mon.Right && r.Bottom >= mon.Bottom, $"Task View covers {r}, not the whole display {mon.Left},{mon.Top},{mon.Right},{mon.Bottom}");
        WaitTiles(run, w, "the windows", "Quarterly plan", "Team notes", "Photo library", "Music");
        WaitChosen(run, w, 0, "the first window");
        WaitText(run, w, "count", s => s == "4 windows", "the count");
        CollectionAssert.AreEqual(new[] { "Desktop 1", "Plans", "Desktop 3" }, Names(w, "desktop"), "the desktops");
        Assert.AreEqual("Current desktop", Need(run, w, "desktop.0").Properties.ItemStatus.ValueOrDefault, "the desktop in use is not marked");
        Assert.AreNotEqual("Current desktop", Need(run, w, "desktop.1").Properties.ItemStatus.ValueOrDefault, "a second desktop is marked as in use");
        Assert.AreEqual("Not responding", Need(run, w, "tile.3").Properties.ItemStatus.ValueOrDefault, "the hung window's words");
        Assert.AreEqual("Minimized", Need(run, w, "tile.2").Properties.ItemStatus.ValueOrDefault, "the minimised window's words");
        Assert.IsTrue(w.FindFirstDescendant(cf => cf.ByName("Minimized")) != null, "the minimised window does not say so");
        double lit = 0;
        Assert.IsTrue(Host.Until(() => (lit = Light(Need(run, w, "tile.0"))) > 150, 3000, 80), $"tile 0 shows no live picture of its light window (mean {lit:0})\n" + run.Tail());

        run.Lab(press: true);
        run.Gone("a second Win+Tab");
        Host.LogContains(run.Log, "Win+Tab again", "the close's reason");
    }

    /// TV-014, TV-024, TV-071..075, TV-077: typing filters, the words for no match, Backspace, Ctrl+Backspace, Esc, and the
    /// keyboard is back with the window that had it.
    [TestMethod]
    public void Typing_filters_the_windows_and_Esc_gives_the_keyboard_back()
    {
        using var run = new Run("filter");
        using var a = new Host.Fixture("Alpha", 300, 200, exe: Host.Fixture.Native);
        // put in front, not waited for: Windows keeps a window started after the app behind the one in front
        Assert.IsTrue(ZOrder.Foreground(a.Hwnd), "the stand-in window is not in front, so nothing can be handed back to it");
        var w = run.Open("Win+Tab", Five());
        Key(VirtualKeyShort.SPACE);                                                 // a leading space is not a filter
        Type("notes");
        WaitTiles(run, w, "typed notes", "Team notes", "Notes for Monday");
        WaitText(run, w, "count", s => s == "2 of 5", "the count while filtering");
        WaitChosen(run, w, 0, "the first match");
        Type(" mon");
        WaitTiles(run, w, "every word must match", "Notes for Monday");
        Key(VirtualKeyShort.BACK, 4);
        WaitTiles(run, w, "Backspace", "Team notes", "Notes for Monday");
        Type("zz");
        WaitTiles(run, w, "no match");
        WaitText(run, w, "empty", s => s.Contains("No window matches \"noteszz\"", StringComparison.Ordinal), "the words for no match");
        Host.Screenshot("taskview-no-match");
        Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.BACK);
        WaitTiles(run, w, "Ctrl+Backspace", "Quarterly plan", "Team notes", "Photo library", "Music", "Notes for Monday");
        Key(VirtualKeyShort.ESCAPE);
        run.Gone("Esc");
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == a.Hwnd, 2000, 30), "the keyboard did not go back to the window that had it\n" + run.Tail());
        Assert.AreEqual(0, a.Keys.Length, "typed letters reached the window behind");

        w = run.Open("Win+Tab after a filter");
        WaitTiles(run, w, "a new Task View starts with no filter", "Quarterly plan", "Team notes", "Photo library", "Music", "Notes for Monday");
    }

    /// TV-080..086: the arrows, Home, End, Tab into the desktops and back, Enter on a window.
    [TestMethod]
    public void The_arrows_choose_a_window_and_Enter_switches_to_it()
    {
        using var run = new Run("arrows");
        var w = run.Open("Win+Tab", Five());
        Key(VirtualKeyShort.LEFT);
        WaitChosen(run, w, 0, "Left on the first");
        Key(VirtualKeyShort.RIGHT, 2);
        WaitChosen(run, w, 2, "Right twice");
        Key(VirtualKeyShort.END);
        WaitChosen(run, w, 4, "End");
        Key(VirtualKeyShort.HOME);
        WaitChosen(run, w, 0, "Home");
        Key(VirtualKeyShort.TAB);
        Assert.IsTrue(Host.Until(() => Chosen(w) == -1, 1500, 40), "with the desktops focused the windows still show a chosen one");
        Host.Screenshot("taskview-desktops-focused");
        Key(VirtualKeyShort.DOWN);
        WaitChosen(run, w, 0, "Down from the desktops");
        Key(VirtualKeyShort.RIGHT);
        Key(VirtualKeyShort.ENTER);
        run.Gone("Enter");
        run.WaitAsked("taskview.activate", 1, "Enter on a window");

        w = run.Open("Win+Tab again");
        Click(Need(run, w, "tile.3"));
        run.Gone("a click on a window");
        run.WaitAsked("taskview.activate", 2, "a click on a window");
    }

    /// TV-060, TV-118, TV-025: a tile's X asks for the polite close; the refusal is said on the page, which stays; a click
    /// on the words does nothing; a click on the empty page closes it.
    [TestMethod]
    public void The_X_asks_for_a_close_and_a_refusal_is_said_in_words()
    {
        using var run = new Run("close");
        var w = run.Open("Win+Tab", Five());
        Hover(Mid(Need(run, w, "tile.1")));
        Thread.Sleep(200);
        Click(Need(run, w, "close.1"));
        WaitText(run, w, "toast", s => s.StartsWith("Could not do that.", StringComparison.Ordinal) && s.Contains("never closes your windows", StringComparison.Ordinal), "the refusal");
        Host.Screenshot("taskview-toast");
        Assert.AreEqual(5, Names(w, "tile").Count, "a refused close took a tile away");
        Click(Need(run, w, "toast"));
        Thread.Sleep(400);
        Assert.AreNotEqual(IntPtr.Zero, run.Shown(), "a click on the words closed Task View");
        Assert.IsTrue(Host.Until(() => El(w, "toast") == null, 7000, 100), "the words never went away");

        var r = w.BoundingRectangle;
        var t = Need(run, w, "tile.0").BoundingRectangle;
        Mouse.Click(new Point(r.Left + 12, t.Top + t.Height / 2));
        run.Gone("a click on the empty page");
        run.WaitAsked("taskview.activate", 0, "only closed");
    }

    /// TV-094..101, TV-110..114: add, rename, remove, move a window by dragging it, and switch.
    [TestMethod]
    public void The_desktops_are_added_named_removed_filled_and_switched_to()
    {
        using var run = new Run("desktops");
        var w = run.Open("Win+Tab", Five());
        Click(Need(run, w, "add"));
        run.WaitAsked("desktops.create", 1, "the +");

        var card = Mid(Need(run, w, "desktop.1"));
        Mouse.MoveTo(card);
        Mouse.DoubleClick(card);
        var box = Need(run, w, "rename");
        Host.Screenshot("taskview-rename");
        Assert.AreEqual("Plans", box.AsTextBox().Text, "the name box does not start with the desktop's own name");
        Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        Type("trip");
        Key(VirtualKeyShort.ESCAPE);
        Assert.IsTrue(Host.Until(() => El(w, "rename") == null, 2000, 50), "Esc did not close the name box");
        Assert.AreNotEqual(IntPtr.Zero, run.Shown(), "Esc in the name box closed Task View");
        Assert.AreEqual(0, run.Asked("desktops.rename"), "Esc renamed the desktop");
        Mouse.DoubleClick(card);
        Need(run, w, "rename");
        Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        Type("trip");
        Key(VirtualKeyShort.ENTER);
        run.WaitAsked("desktops.rename", 1, "Enter in the name box");
        Assert.AreEqual(0, run.Asked("desktops.switch"), "a double-click switched desktop");

        // a window dragged onto another desktop; one dropped on nothing goes nowhere and does not count as a click
        var from = Mid(Need(run, w, "tile.1"));
        int ends = run.DragEnds();
        Drag(from, new Point(from.X + 60, from.Y + 30), null);
        run.WaitDragEnd(ends + 1, "let go on nothing");
        Assert.AreNotEqual(IntPtr.Zero, run.Shown(), "a drag that was dropped on nothing closed Task View");
        Assert.AreEqual(0, run.Asked("desktops.move"), "a drop on nothing moved the window");
        Drag(from, Mid(Need(run, w, "desktop.2")), "taskview-drag");
        run.WaitDragEnd(ends + 2, "let go on another desktop");
        run.WaitAsked("desktops.move", 1, "a drop on a desktop");
        Assert.AreEqual(0, run.Asked("taskview.activate"), "a drag switched to the window");

        Hover(card);
        Thread.Sleep(200);
        Click(Need(run, w, "remove.1"));
        run.WaitAsked("desktops.remove", 1, "a desktop's X");

        Mouse.MoveTo(card);
        Mouse.Click(card);
        run.Gone("a click on a desktop");
        run.WaitAsked("desktops.switch", 1, "a click on a desktop");
    }

    /// Real moves between press and release: the page hears no SetCursorPos jump, so with those nothing is dragged.
    static void Drag(Point a, Point b, string? shot)
    {
        Hover(a);
        Mouse.Down(MouseButton.Left);
        try
        {
            Hover(b);
            // a slow PC draws the first moves late: a few more over the target, as a hand does before it lets go
            for (int i = 0; i < 4; i++) { Thread.Sleep(100); Hover(new Point(b.X + (i % 2 == 0 ? 2 : 0), b.Y)); }
            Thread.Sleep(150);
            if (shot != null) Host.Screenshot(shot);
        }
        finally { Mouse.Up(MouseButton.Left); }
        Thread.Sleep(250);
    }

    /// TV-105, TV-076: with desktops that cannot be changed the +, the X and the name box are gone and the reason is said;
    /// a desktop with no window says so.
    [TestMethod]
    public void Desktops_that_cannot_be_changed_say_why_and_no_windows_says_so()
    {
        using var run = new Run("readonly");
        var w = run.Open("Win+Tab", Made(Desks(false)));
        WaitText(run, w, "empty", s => s == "No windows open on this desktop. Pick another desktop above.", "the empty page");
        WaitText(run, w, "desktops.words", s => s.Contains("has not been tried on", StringComparison.Ordinal), "why the desktops cannot be changed");
        Assert.IsNull(El(w, "add"), "a + that cannot work is shown");
        Mouse.DoubleClick(Mid(Need(run, w, "desktop.1")));
        Thread.Sleep(200);
        Assert.IsNull(El(w, "rename"), "a name box that cannot work is shown");
        Host.Screenshot("taskview-readonly");
    }

    /// TV-062, TV-083, TV-085..088, TV-009: everything the desktops can do from the keyboard, from Up on the first row to
    /// Enter on another desktop; Ctrl+Delete asks to close the chosen window. The window has no frame, is above the rest
    /// and has no taskbar button.
    [TestMethod]
    public void The_desktops_are_worked_from_the_keyboard()
    {
        using var run = new Run("deskkeys");
        var w = run.Open("Win+Tab", Five());
        var h = run.Shown();
        long ex = GetWindowLongPtrW(h, -20).ToInt64();
        Assert.AreEqual(0x88L, ex & 0x88L, $"not above the rest without a taskbar button (extended style 0x{ex:X})");
        Assert.AreEqual(0L, GetWindowLongPtrW(h, -16).ToInt64() & 0x40000L, "the edges can be dragged");
        Assert.IsTrue(GetClientRect(h, out var inner), "no client area");
        var outer = w.BoundingRectangle;
        Assert.AreEqual((outer.Width, outer.Height), (inner.Right - inner.Left, inner.Bottom - inner.Top), "a frame is drawn round the page");

        Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.DELETE);
        WaitText(run, w, "toast", s => s.Contains("never closes your windows", StringComparison.Ordinal), "Ctrl+Delete on a window");
        Assert.AreEqual(5, Names(w, "tile").Count, "a refused close took a tile away");

        WaitChosen(run, w, 0, "before Up");
        Key(VirtualKeyShort.UP);
        WaitChosen(run, w, -1, "Up from the first row");
        Key(VirtualKeyShort.RIGHT);
        Key(VirtualKeyShort.F2);
        Assert.AreEqual("Plans", Need(run, w, "rename").AsTextBox().Text, "F2 names another desktop than the chosen one");
        Key(VirtualKeyShort.ESCAPE);
        Assert.IsTrue(Host.Until(() => El(w, "rename") == null, 2000, 50), "Esc did not close the name box");
        Assert.AreNotEqual(IntPtr.Zero, run.Shown(), "Esc in the name box closed Task View");
        Key(VirtualKeyShort.DELETE);
        run.WaitAsked("desktops.remove", 1, "Delete on a desktop");
        Key(VirtualKeyShort.RIGHT, 2);
        Host.Screenshot("taskview-keys-plus");
        Key(VirtualKeyShort.ENTER);
        run.WaitAsked("desktops.create", 1, "Enter on the +");
        Assert.AreEqual(0, run.Asked("desktops.switch"), "Enter on the + switched desktop");
        Key(VirtualKeyShort.LEFT);
        Key(VirtualKeyShort.ENTER);
        run.Gone("Enter on a desktop");
        run.WaitAsked("desktops.switch", 1, "Enter on a desktop");
        run.WaitAsked("taskview.activate", 0, "no window was switched to");
    }

    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtrW(IntPtr h, int i);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out Win32.RECT r);

    /// TV-113: a window let go on the + asks for a new desktop, and is not switched to.
    [TestMethod]
    public void A_window_dropped_on_the_plus_asks_for_a_new_desktop()
    {
        using var run = new Run("plus");
        var w = run.Open("Win+Tab", Five());
        int ends = run.DragEnds();
        Drag(Mid(Need(run, w, "tile.1")), Mid(Need(run, w, "add")), "taskview-drag-plus");
        run.WaitDragEnd(ends + 1, "let go on the +");
        run.WaitAsked("desktops.create", 1, "a drop on the +");
        Assert.AreEqual(0, run.Asked("taskview.activate"), "a drag switched to the window");
        Assert.AreNotEqual(IntPtr.Zero, run.Shown(), "a drop on the + closed Task View");
    }

    /// TV-054, TV-065, TV-106, TV-109: one window is "1 window"; a missing picture says why, on its tile or once in the foot
    /// when several share the reason; desktops that could not be read, or whose windows could not be counted, say why.
    [TestMethod]
    public void What_could_not_be_read_is_said_on_the_page_with_its_reason()
    {
        using var run = new Run("words");
        var desks = Desks();
        desks["windowsReason"] = "The windows of the other desktops could not be counted";
        var w = run.Open("one window", Made(desks, Win("7001", "Quarterly plan")));
        WaitText(run, w, "count", s => s == "1 window", "one window");
        WaitText(run, w, "foot.warning.0", s => s == "The windows of the other desktops could not be counted", "windows that could not be counted");
        string said = "";
        Assert.IsTrue(Host.Until(() => Regex.IsMatch(said = Status(w, 0), @"^No preview: \S"), 3000, 60), $"the tile says \"{said}\"\n" + run.Tail());
        Host.Screenshot("taskview-words");
        Key(VirtualKeyShort.ESCAPE);
        run.Gone("Esc");

        w = run.Open("five windows", Five());
        WaitText(run, w, "foot.warning.0", s => Regex.IsMatch(s, @"^No preview for \d windows: \S"), "a reason several windows share");
        Assert.AreEqual("No preview", Status(w, 0), "the shared reason is on the tile as well");
        Key(VirtualKeyShort.ESCAPE);
        run.Gone("Esc");

        w = run.Open("no desktops", Made(new JsonObject { ["ok"] = false, ["reason"] = "Windows did not answer" }));
        WaitText(run, w, "desktops.words", s => s == "Desktops are unavailable: Windows did not answer", "desktops that could not be read");
        WaitText(run, w, "empty", s => s == "No windows open on this desktop", "no window");
        Assert.AreEqual("", Text(w, "count"), "a count of no windows");
        Assert.AreEqual(0, Names(w, "desktop").Count, "desktops that could not be read are drawn");
    }

    static string Status(AutomationElement w, int tile) => El(w, "tile." + tile)?.Properties.ItemStatus.ValueOrDefault ?? "";

    /// TV-070, TV-055: a right click asks for nothing and opens nothing (the arrows still move the choice, which a menu would
    /// take); the X is drawn on the tile under the mouse and not on the others.
    [TestMethod]
    public void A_right_click_does_nothing_and_the_X_shows_on_the_tile_under_the_mouse()
    {
        using var run = new Run("rightclick");
        var w = run.Open("Win+Tab", Five());
        foreach (var id in new[] { "tile.1", "desktop.1" })
        {
            var at = Mid(Need(run, w, id));
            Hover(at);
            Mouse.Click(at, MouseButton.Right);
            Thread.Sleep(400);
            Assert.AreNotEqual(IntPtr.Zero, run.Shown(), $"a right click on {id} closed Task View");
            Assert.IsNull(w.FindFirstDescendant(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.MenuItem)), $"a right click on {id} opened a menu");
            Assert.IsNull(El(w, "rename"), $"a right click on {id} opened the name box");
        }
        Key(VirtualKeyShort.RIGHT);
        WaitChosen(run, w, 1, "Right after the right clicks");
        run.WaitAsked("taskview.activate", 0, "a right click on a window");
        run.WaitAsked("desktops.switch", 0, "a right click on a desktop");

        Hover(Mid(Need(run, w, "tile.3")));
        var x = Need(run, w, "close.3").BoundingRectangle;
        Assert.IsTrue(Host.Until(() => Contrast(x) > 60, 2000, 60), $"no X on the tile under the mouse (contrast {Contrast(x)})");
        Hover(Mid(Need(run, w, "tile.4")));
        Assert.IsTrue(Host.Until(() => Contrast(x) < 25, 2000, 60), $"the X stays on a tile the mouse has left (contrast {Contrast(x)})");
    }

    /// The span from the darkest to the lightest pixel of a small box on the real screen.
    static int Contrast(Rectangle r)
    {
        var px = Win32.Grab(r.X, r.Y, r.Width, r.Height);
        int lo = 255, hi = 0;
        for (int i = 0; i + 3 < px.Length; i += 4) { int g = (px[i] + px[i + 1] + px[i + 2]) / 3; lo = Math.Min(lo, g); hi = Math.Max(hi, g); }
        return hi - lo;
    }

    /// TV-010, TV-041: Task View has the keyboard before it is on screen (or was waited for), so what is typed right behind
    /// the press, through the whole opening motion, is all in the filter.
    [TestMethod]
    public void Letters_typed_while_it_opens_are_all_in_the_filter()
    {
        using var run = new Run("typeahead");
        run.Lab(Five(), press: true);
        IntPtr h = IntPtr.Zero;
        Assert.IsTrue(Host.Until(() => (h = Win32.GetForegroundWindow()) != IntPtr.Zero && Win32.WindowsOf(run.App.Proc.Id, Title).Contains(h), 6000, 5), "Task View never got the keyboard\n" + run.Tail());
        Type("note");
        Assert.IsTrue(Host.Until(() => run.Shown() != IntPtr.Zero, 6000, 20), "Task View did not come on screen\n" + run.Tail());
        var w = Host.Uia.FromHandle(h);
        WaitText(run, w, "filter", s => s == "note", "letters typed while it opened");
        WaitTiles(run, w, "letters typed while it opened", "Team notes", "Notes for Monday");
        Match m = Match.Empty;
        Assert.IsTrue(Host.Until(() => (m = Regex.Match(run.Log(), @"opened \(\w+\) via .*painted (\d+) ms, shown (\d+) ms, keyboard (\d+) ms")).Success, 4000, 60), "no line says when it opened\n" + run.Tail());
        int painted = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), shown = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), kb = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        Assert.IsTrue(kb <= shown || shown - painted >= 340, "it was shown without the keyboard and without waiting for it: " + m.Value);
    }

    /// TV-048..051, TV-127: 60 windows scroll by whole rows with the keys and the wheel, and the foot says which rows.
    [TestMethod]
    public void Sixty_windows_scroll_by_whole_rows()
    {
        using var run = new Run("sixty");
        var w = run.Open("Win+Tab", Made(null, Enumerable.Range(0, 60).Select(i => Win((8000 + i).ToString(CultureInfo.InvariantCulture), "Window " + (i + 1))).ToArray()));
        WaitText(run, w, "count", s => s == "60 windows", "the count");
        WaitText(run, w, "foot", s => s.StartsWith("Rows 1-", StringComparison.Ordinal), "the rows");
        Host.Screenshot("taskview-sixty");
        Hover(Mid(Need(run, w, "tile.0")));
        FrameProbe.Wheel(-1);                                                      // FlaUI's Mouse.Scroll sends nothing for a scroll down
        WaitText(run, w, "foot", s => s.StartsWith("Rows 2-", StringComparison.Ordinal), "one notch is one row");
        Key(VirtualKeyShort.END);
        WaitText(run, w, "foot", s => Regex.Match(s, @"^Rows \d+-(\d+) of (\d+)") is { Success: true } m && m.Groups[1].Value == m.Groups[2].Value, "End shows the last row");
        List<string> shown = new();                                                // tile ids count the tiles on screen, not the windows
        Assert.IsTrue(Host.Until(() => (shown = Names(w, "tile")).LastOrDefault() == "Window 60", 3000, 60), $"End does not show the last window: tiles [{string.Join(" | ", shown)}]\n" + run.Tail());
        var last = Need(run, w, "tile." + (shown.Count - 1)).BoundingRectangle;
        Assert.IsTrue(last.Bottom < w.BoundingRectangle.Bottom, "the last window is cut off");
        Key(VirtualKeyShort.HOME);
        WaitText(run, w, "foot", s => s.StartsWith("Rows 1-", StringComparison.Ordinal), "Home");
        Key(VirtualKeyShort.ESCAPE);
        run.Gone("Esc");
    }

    /// TV-043: with Windows' animations off it opens, works and closes the same.
    [TestMethod]
    public void With_animations_off_it_opens_and_closes()
    {
        using var still = new WindowsAnimations(false);
        using var run = new Run("reduced");
        var w = run.Open("Win+Tab", Five());
        Assert.AreEqual(5, Names(w, "tile").Count, "the tiles");
        Key(VirtualKeyShort.ESCAPE);
        run.Gone("Esc");
    }

    /// TV-027, TV-042, UNF-104: a Win+Tab right behind the one that closed it (inside the way out) leaves it open and
    /// clickable, past the time the old close would have parked it; then it closes for good. In both looks: the lift, and the hinge.
    [DataTestMethod, DataRow(false), DataRow(true)]
    public void A_Win_Tab_during_the_way_out_opens_it_again(bool electron)
    {
        using var run = new Run(electron ? "again-hinge" : "again-lift", electron: electron);
        run.Open("Win+Tab", Five());
        run.Lab(press: true);
        run.Lab(press: true);
        Assert.IsTrue(Host.Until(() => run.Shown() != IntPtr.Zero, 3000, 20), "the second press did not open it again\n" + run.Tail());
        Thread.Sleep(900);                                                         // the old close's own limit is 400 ms, the hinge's timer 490 ms
        var h = run.Shown();
        Assert.AreNotEqual(IntPtr.Zero, h, "the old close took the new Task View away\n" + run.Tail());
        var w = Host.Uia.FromHandle(h);
        Assert.AreEqual(5, Names(w, "tile").Count, "the tiles");
        Host.Screenshot("taskview-again-" + (electron ? "hinge" : "lift"));
        Click(Need(run, w, "tile.1"));                                             // a click reaches it, so it is not click-through
        run.Gone("a click on a tile");
    }

    /// TV-030, TV-031: a window that takes the front once is answered by taking the keyboard back; Task View stays up.
    [TestMethod]
    public void A_window_that_opens_by_itself_does_not_end_Task_View()
    {
        using var run = new Run("stolen");
        var w = run.Open("Win+Tab", Five());
        using var a = new Host.Fixture("Alpha", 300, 200, exe: Host.Fixture.Native);
        Thread.Sleep(700);
        var h = run.Shown();
        Assert.AreNotEqual(IntPtr.Zero, h, "a window that opened by itself closed Task View\n" + run.Tail());
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == h || Text(w, "toast").Contains("Another window took the keyboard", StringComparison.Ordinal), 2500, 50),
            "the keyboard was neither taken back nor said to be gone\n" + run.Tail());
        Assert.IsTrue(Win32.IsWindow(a.Hwnd), "the other window was closed");
    }

    /// Task View's own tooltip, or none: a small window beside the page, or a part of it.
    static bool Tip(Run run, AutomationElement w, params string[] words) => Host.Uia.GetDesktop().FindAllChildren(cf => cf.ByProcessId(run.App.Proc.Id)).Append(w)
        .SelectMany(x => x.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.ToolTip)))
        .Any(t => { var said = t.Name + "\n" + string.Join("\n", t.FindAllDescendants().Select(c => c.Name)); return words.All(x => said.Contains(x, StringComparison.Ordinal)); });

    /// TV-067, TV-069: a title too long for its tile is whole in the tooltip; a program without an icon has its first letter
    /// there, and the letter says why.
    [TestMethod]
    public void A_tile_says_its_whole_title_and_why_it_has_no_icon()
    {
        const string Long = "Quarterly plan with every number of every team for the whole of next year and the year after it, second draft";
        using var run = new Run("tips");
        var w = run.Open("Win+Tab", Made(null, Win("7001", Long), Win("7002", "Team notes")));
        var r = Need(run, w, "tile.0").BoundingRectangle;
        var title = w.FindAllDescendants(cf => cf.ByName(Long)).First(e => e.BoundingRectangle.Height < 30).BoundingRectangle;
        Assert.IsTrue(title.Right <= r.Right, $"the long title runs out of its tile ({title} in {r})");
        Hover(new Point(r.X + r.Width / 2, r.Bottom - 18));
        Assert.IsTrue(Host.Until(() => Tip(run, w, Long), 5000, 100), "no tooltip with the whole title");
        Hover(new Point(r.X + 19, r.Bottom - 18));
        Assert.IsTrue(Host.Until(() => Tip(run, w, "no icon"), 5000, 100), "the letter does not say why there is no icon");
        Assert.IsTrue(w.FindAllDescendants(cf => cf.ByName("Q")).Length > 0, "no letter in the icon's place");
        Host.Screenshot("taskview-tips");
    }

    /// TV-091, TV-092, TV-104, TV-025: what is on each desktop's card, the mark on the one in use, its tooltip; cards that do
    /// not fit are cut off inside the page; a click between two cards closes Task View.
    [TestMethod]
    public void The_desktop_cards_show_what_is_on_them_and_those_that_do_not_fit_are_cut_off()
    {
        using var run = new Run("cards");
        var w = run.Open("Win+Tab", Five());
        foreach (var (i, meta) in new[] { (0, "5 windows"), (1, "1 window") })
            Assert.IsTrue(Need(run, w, "desktop." + i).FindFirstDescendant(cf => cf.ByName(meta)) != null, $"desktop {i} does not say \"{meta}\"");
        Hover(new Point(5, 700));
        Rectangle Card(int i) => Need(run, w, "desktop." + i).BoundingRectangle;
        Rectangle Bars(int i) { var c = Card(i); return new(c.X + 10, c.Y + 12, 100, 20); }
        Assert.IsTrue(Host.Until(() => Contrast(Bars(0)) > Contrast(Bars(2)) + 4 && Contrast(Bars(1)) > Contrast(Bars(2)) + 4, 2000, 60),
            $"no marks for the windows: {Contrast(Bars(0))}, {Contrast(Bars(1))}, and {Contrast(Bars(2))} on the empty desktop");
        int Tick(int i) { var c = Card(i); return Contrast(new(c.X + c.Width / 2 - 3, c.Bottom - 12, 6, 10)); }
        Assert.IsTrue(Tick(0) > Tick(1) + 15, $"the desktop in use has no mark ({Tick(0)}, another has {Tick(1)})");
        Hover(Mid(Need(run, w, "desktop.1")));
        Assert.IsTrue(Host.Until(() => Tip(run, w, "Plans", "Budget"), 5000, 100), "the card's tooltip does not name its window");
        Host.Screenshot("taskview-cards");
        var one = Card(0);
        Click(new Point(one.Right + 6, one.Y + one.Height / 2));
        run.Gone("a click between two desktops");
        run.WaitAsked("desktops.switch", 0, "a click between two desktops");

        var many = Enumerable.Range(1, 20).Select(i => (i == 1 ? D1 : $"44444444-4444-4444-4444-4444444444{i:00}", "Desktop " + i)).ToArray();
        w = run.Open("twenty desktops", Made(Desks(true, many), Win("7001", "Quarterly plan")));
        var page = w.BoundingRectangle;
        var cards = Enumerable.Range(0, 20).Select(i => El(w, "desktop." + i)).Where(e => e != null).Select(e => e!.BoundingRectangle).ToArray();
        Assert.IsTrue(cards.Length is > 2 and < 20, $"{cards.Length} of twenty desktops are on screen");
        Assert.IsTrue(cards.All(c => c.Y == cards[0].Y && c.X >= page.X && c.X < page.Right), "the desktops wrap or run out of the page: " + string.Join(" ", cards));
        Assert.AreEqual("Current desktop", Need(run, w, "desktop.0").Properties.ItemStatus.ValueOrDefault, "the desktop in use is the one cut off");
        Host.Screenshot("taskview-cards-many");

        // The one in use far to the right: the row stands so that it is whole on the page, wherever it is in it.
        Key(VirtualKeyShort.ESCAPE); run.Gone("Escape");
        var far = Desks(true, many); far["current"] = many[14].Item1;
        w = run.Open("the fifteenth of twenty", Made(far, Win("7001", "Quarterly plan")));
        page = w.BoundingRectangle;
        var used = Need(run, w, "desktop.14");
        Assert.AreEqual("Current desktop", used.Properties.ItemStatus.ValueOrDefault, "the fifteenth is not the desktop in use");
        Assert.IsTrue(used.BoundingRectangle is { Width: > 0 } u && page.Contains(u), $"the desktop in use is cut off ({used.BoundingRectangle} in {page})");
        Host.Screenshot("taskview-cards-far");
    }

    /// TV-030: a window that takes the keyboard a second time leaves Task View up, and the page says what that means.
    [TestMethod]
    public void A_window_that_takes_the_keyboard_twice_is_said_on_the_page()
    {
        using var run = new Run("stolen2");
        var w = run.Open("Win+Tab", Five());
        var h = run.Shown();
        // Each window is a new one, which comes in front as it opens: Windows refused to put one that had already been there
        // in front again, so nothing was taken the second time. Each taking is checked before what it leads to is.
        using var a = new Host.Fixture("Alpha", 300, 200, exe: Host.Fixture.Native);
        Assert.IsTrue(Host.Until(() => a.LostFront > 0, 1500, 20) || ZOrder.Foreground(a.Hwnd) || a.LostFront > 0, "the first window never had the keyboard\n" + run.Tail());
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == h, 3000, 30), "Task View did not take the keyboard back the first time\n" + run.Tail());
        Assert.AreEqual("", Text(w, "toast"), "it speaks of a keyboard it has taken back");
        using var b = new Host.Fixture("Beta", 360, 260, exe: Host.Fixture.NativeB);
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == b.Hwnd, 1500, 20) || ZOrder.Foreground(b.Hwnd), "the second window never had the keyboard\n" + run.Tail());
        WaitText(run, w, "toast", s => s.StartsWith("Another window took the keyboard, so typing won't reach Task View.", StringComparison.Ordinal), "the second time");
        Assert.AreEqual(h, run.Shown(), "it closed");
    }

    /// TV-013, TV-023: how fast it opens, cold once and warm ten times, by the app's own clock. Electron shows the page at
    /// 450 ms at the latest; no opening here may be later than that plus one slow frame.
    [TestMethod]
    public void It_opens_inside_the_time_Electron_allows()
    {
        using var run = new Run("speed");
        run.Open("the first", Five());
        for (int i = 0; i < 10; i++)
        {
            Key(VirtualKeyShort.ESCAPE);
            run.Gone("Esc");
            Thread.Sleep(500);
            run.Open("opening " + (i + 2));
        }
        var got = Regex.Matches(run.Log(), @"opened \((cold|warm)\)[^\n]*?painted (\d+) ms, shown (\d+) ms, keyboard (\d+) ms").Select(m => (Cold: m.Groups[1].Value == "cold",
            Painted: int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), Shown: int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), Keys: int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture))).ToList();
        foreach (var g in got) Console.WriteLine($"TASKVIEW-SPEED {(g.Cold ? "cold" : "warm")}: painted {g.Painted} ms, shown {g.Shown} ms, keyboard {g.Keys} ms");
        Assert.AreEqual(11, got.Count, "not every opening wrote its times\n" + run.Tail());
        var warm = got.Where(g => !g.Cold).Select(g => g.Shown).Order().ToList();
        if (warm.Count > 0) Console.WriteLine($"TASKVIEW-SPEED warm shown p50 {warm[warm.Count / 2]} ms, worst {warm[^1]} ms");
        Assert.IsTrue(got.Where(g => !g.Cold).All(g => g.Shown <= 480), "a warm opening came on screen later than Electron allows");
    }
}
