using System.Drawing;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Clipboard;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Project;

/// <summary>
/// The Win+P pop-up (ProjectSurface; Electron's ui/project/*) on the production path: Win+P comes as a second start's
/// --test-chord. The displays are made up (MANTLE_TEST_PROJECT), so the runner's own are never read and never changed; every
/// pick is a DRY RUN. A test pop-up takes the keyboard only when asked (MANTLE_TEST_PROJECT_KEYS=1).
/// <para>Contract: a top-level window titled "Mantle Project", made for each opening and gone after it; ids project.title,
/// project.count, project.row.&lt;internal|clone|extend|external&gt; (ItemStatus "Now" on the layout in use), project.text,
/// project.revert, project.keep, project.note, project.cast.</para>
/// </summary>
[TestClass]
public class ProjectPopupTests
{
    const string Title = "Mantle Project";
    const string Two = "{\"current\":\"extend\",\"available\":[\"internal\",\"clone\",\"extend\",\"external\"],\"unavailable\":{},\"connected\":2}";
    const string One = "{\"current\":\"internal\",\"available\":[\"internal\"],\"unavailable\":{\"clone\":\"needs two displays\",\"extend\":\"needs two displays\",\"external\":\"needs two displays\"},\"connected\":1}";

    sealed class Rig : IDisposable
    {
        public required BarApp App;
        public required string Dir;
        public string Log => FrameProbe.Log(Dir);
        public void Has(string needle, string why, int ms = 5000) => Host.LogContains(() => Log, needle, why, ms);

        public static Rig Up(string profile, string displays, string? keys, string theme = "dark", bool fail = false)
        {
            string dir = FrameProbe.NewDir(profile);
            var env = new Dictionary<string, string> { ["MANTLE_TEST_PROJECT"] = displays };
            if (keys != null) env["MANTLE_TEST_PROJECT_KEYS"] = keys;
            if (fail) env["MANTLE_TEST_PROJECT_FAIL"] = "1";
            var r = new Rig { Dir = dir, App = BarApp.Launch(profile, theme, env: env, extra: new[] { "--bench-out=" + dir }) };
            s_log = () => string.Join(" | ", r.Log.Split('\n').Where(l => l.Contains("project") || l.Contains("pop-up")).TakeLast(8).Select(l => l.Trim()));
            r.Has("told the Project feature the pop-up is ready", "the Project surface never said it was ready", 15000);
            return r;
        }

        public IntPtr Shown() => Win32.WindowsOf(App.Proc.Id, Title).FirstOrDefault(FrameProbe.Showing);
        public void Chord() => ClipboardSurfaceTests.Second(App, "--test-chord=Win+P");

        public AutomationElement Open()
        {
            Chord();
            var h = Host.Until(() => Shown() is var x && x != IntPtr.Zero ? (object)x : null, 5000);
            Assert.IsNotNull(h, "no Project pop-up in 5 s after Win+P");
            return Host.Uia.FromHandle((IntPtr)h!);
        }

        /// The window itself is gone, not only hidden: it is made for each opening.
        public void Gone(string why) => Assert.IsTrue(Host.Until(() => Win32.WindowsOf(App.Proc.Id, Title).Count == 0, 3000), why);
        public void Dispose() => App.Dispose();
    }

    static AutomationElement? Try(AutomationElement w, string id) => w.FindFirstDescendant(cf => cf.ByAutomationId(id));
    static AutomationElement El(AutomationElement w, string id) =>
        Host.Until(() => Try(w, id), 3000) ?? throw new AssertFailedException($"no {id} in the Project pop-up (title \"{TitleNow(w)}\"); the log ends: {s_log?.Invoke()}");
    static string? TitleNow(AutomationElement w) { try { return Try(w, "project.title")?.Name; } catch (Exception e) when (e is not OutOfMemoryException) { return "the pop-up is gone: " + e.GetType().Name; } }
    static Func<string>? s_log;   // the app under test's last lines, for a failure's words
    static AutomationElement Row(AutomationElement w, string id) => El(w, "project.row." + id);
    static bool Chosen(AutomationElement w, string id) => Row(w, id).Patterns.SelectionItem.Pattern.IsSelected.Value;
    static void Says(AutomationElement w, string id, string text) =>
        Assert.IsTrue(Host.Until(() => Try(w, id)?.Name is { } n && n.Contains(text), 3000), $"{id} says \"{Try(w, id)?.Name}\", not \"{text}\"");
    static void Click(AutomationElement e)
    {
        var r = e.BoundingRectangle;
        Mouse.Click(new Point(r.X + r.Width / 2, r.Y + r.Height / 2));
    }

    [TestMethod]
    public void Win_P_shows_the_four_choices_and_a_click_asks_before_keeping_it()
    {
        using var r = Rig.Up("uitest-project-pick", Two, keys: null);
        Assert.AreEqual(0, Win32.WindowsOf(r.App.Proc.Id, Title).Count, "a window before the first Win+P");
        var w = r.Open();
        Says(w, "project.title", "Project");
        var rows = new[] { "internal", "clone", "extend", "external" }.Select(id => Row(w, id)).ToArray();
        for (int i = 1; i < rows.Length; i++) Assert.IsTrue(rows[i].BoundingRectangle.Top >= rows[i - 1].BoundingRectangle.Bottom - 1, "the choices are not in Windows' order");
        Assert.IsTrue(rows.All(x => x.IsEnabled), "a choice is grey with two displays connected");
        Assert.AreEqual("Now", Row(w, "extend").Properties.ItemStatus.ValueOrDefault, "the layout in use is not marked");
        Host.Screenshot("project-choose-dark");

        // a pick asks first; put it back
        Click(Row(w, "clone"));
        Says(w, "project.title", "Keep these display settings?");
        Says(w, "project.text", "Test run: nothing on this PC changed.");
        string left = El(w, "project.count").Name;
        Assert.IsTrue(Host.Until(() => El(w, "project.count").Name != left, 4000), "the count stands still at " + left);
        Host.Screenshot("project-keep-dark");
        Click(El(w, "project.revert"));
        Says(w, "project.note", "Test run: put back (nothing changed)");
        r.Gone("the pop-up stayed after the answer");

        // and keep it, in a new window: a person sees it before he clicks (how soon after that a click counts:
        // A_click_counts_from_the_first_moment_the_pop_up_can_be_seen)
        int told = FrameProbe.Count(r.Dir, "project: opened (");
        w = r.Open();
        Assert.IsTrue(Host.Until(() => FrameProbe.Count(r.Dir, "project: opened (") > told, 5000), "the second pop-up was never painted; the log ends: " + s_log?.Invoke());
        Measured(r, w);
        Click(El(w, "project.keep"));
        Says(w, "project.note", "Test run: kept (nothing changed)");
        r.Gone("the pop-up stayed after Keep");
        Assert.IsFalse(r.App.Proc.HasExited, "the app exited during the test");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint how);

    /// MEASURE46: the click as the test makes it, and what it hit.
    static bool Measured(Rig r, AutomationElement w)
    {
        int picks = FrameProbe.Count(r.Dir, "project: internal was picked");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var row = Row(w, "internal");
        long found = sw.ElapsedMilliseconds;
        var at = row.BoundingRectangle;
        var p = new Point(at.X + at.Width / 2, at.Y + at.Height / 2);
        IntPtr under = GetAncestor(WindowFromPoint(p), 2), shown = r.Shown();
        long read = sw.ElapsedMilliseconds;
        Mouse.Click(p);
        long done = sw.ElapsedMilliseconds;
        var after = row.BoundingRectangle;
        var cur = Mouse.Position;
        bool took = Host.Until(() => FrameProbe.Count(r.Dir, "project: internal was picked") > picks, 1500);
        Console.WriteLine($"M46 {(took ? "counted" : "LOST")}: found {found} ms, rect {at} read {read} ms, click {p} over at {done} ms (cursor {cur}); under it {Win32.ClassOf(under)} {(under == shown ? "= the pop-up" : "NOT the pop-up")}; pop-up {Mantle.UiTests.Screenshot.ShotApp.RectOf(shown)}; rect after {after}; front {Win32.ClassOf(Win32.GetForegroundWindow())}");
        return took;
    }

    [TestMethod]
    public void Measure46()
    {
        using var r = Rig.Up("uitest-project-m46", Two, keys: null);
        int lost = 0;
        for (int i = 0; i < 14; i++)
        {
            int told = FrameProbe.Count(r.Dir, "project: opened (");
            var w = r.Open();
            Assert.IsTrue(Host.Until(() => FrameProbe.Count(r.Dir, "project: opened (") > told, 5000), "never painted");
            if (!Measured(r, w)) { lost++; Click(Row(w, "internal")); }
            Click(El(w, "project.revert"));
            r.Gone("stayed");
        }
        Assert.AreEqual(0, lost, "clicks lost");
    }

    /// A press right after the pop-up shows is never lost. Eight openings, each clicked a little later after the first
    /// change on the screen where the choice lies; the click itself uses the place the choice had the first time (it is
    /// always the same place), so nothing waits for the reading aid.
    [TestMethod]
    public void A_click_counts_from_the_first_moment_the_pop_up_can_be_seen()
    {
        using var r = Rig.Up("uitest-project-soon", Two, keys: null);
        var w = r.Open();
        Thread.Sleep(800);
        var at = Row(w, "internal").BoundingRectangle;
        var p = new Point(at.X + at.Width / 2, at.Y + at.Height / 2);
        var lost = new List<string>();
        void PutBack(AutomationElement x) { Click(El(x, "project.revert")); r.Gone("the pop-up stayed after Revert"); }
        Click(Row(w, "internal"));
        PutBack(w);
        foreach (int wait in new[] { 0, 0, 0, 15, 30, 60, 120, 250 })
        {
            FrameProbe.CursorAway();
            Thread.Sleep(400);
            var before = Win32.Grab(at.X, at.Y, at.Width, at.Height);
            int picks = FrameProbe.Count(r.Dir, "project: internal was picked");
            r.Chord();
            Assert.IsTrue(Host.Until(() => !Win32.Grab(at.X, at.Y, at.Width, at.Height).AsSpan().SequenceEqual(before), 8000, 1), "nothing was drawn after Win+P");
            var seen = System.Diagnostics.Stopwatch.StartNew();
            Thread.Sleep(wait);
            Mouse.Position = p;
            Mouse.Click(p);
            long done = seen.ElapsedMilliseconds;
            bool took = Host.Until(() => FrameProbe.Count(r.Dir, "project: internal was picked") > picks, 2500);
            string say = $"{wait} ms after the first change (the click was over at {done} ms): {(took ? "counted" : "LOST")}";
            Console.WriteLine("SOON " + say);
            if (!took) { lost.Add(say); Host.Screenshot("project-click-lost"); }
            var x = Host.Uia.FromHandle(r.Shown());
            if (!took) Click(Row(x, "internal"));
            PutBack(x);
        }
        Assert.AreEqual(0, lost.Count, "a click on a choice did nothing: " + string.Join("; ", lost) + "; the log ends: " + s_log?.Invoke());
    }

    [TestMethod]
    public void The_keys_move_choose_answer_and_close_and_Win_P_again_moves_on()
    {
        using var r = Rig.Up("uitest-project-keys", Two, keys: "1", theme: "light");
        var w = r.Open();
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == r.Shown(), 3000), "the pop-up did not get the keyboard");
        Assert.IsTrue(Host.Until(() => Chosen(w, "extend"), 2000), "the layout in use is not the one chosen first");
        Host.Screenshot("project-choose-light");

        Keyboard.Type(VirtualKeyShort.DOWN);
        Assert.IsTrue(Host.Until(() => Chosen(w, "external"), 2000), "Down did not move to Second screen only");
        Keyboard.Type(VirtualKeyShort.HOME);
        Assert.IsTrue(Host.Until(() => Chosen(w, "internal"), 2000), "Home did not move to the first choice");
        r.Chord();
        Assert.IsTrue(Host.Until(() => Chosen(w, "clone"), 3000), "Win+P again did not move the choice on");

        Keyboard.Type(VirtualKeyShort.ENTER);
        Says(w, "project.title", "Keep these display settings?");
        Keyboard.Type(VirtualKeyShort.ESCAPE);                              // Esc is "put it back" while it asks
        Says(w, "project.note", "Test run: put back (nothing changed)");
        r.Gone("the pop-up stayed after Esc put it back");

        w = r.Open();
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == r.Shown(), 3000), "the second pop-up did not get the keyboard");
        Keyboard.Type(VirtualKeyShort.ESCAPE);
        r.Gone("Esc did not close the pop-up");
    }

    [TestMethod]
    public void With_one_display_the_others_are_grey_and_it_says_why()
    {
        using var r = Rig.Up("uitest-project-one", One, keys: null);
        var w = r.Open();
        Says(w, "project.note", "Only one display is connected. Connect another display to duplicate or extend.");
        Assert.AreEqual(LiveSetting.Polite, El(w, "project.note").Properties.LiveSetting.ValueOrDefault, "a screen reader does not hear the note");
        foreach (string id in new[] { "clone", "extend", "external" }) Assert.IsFalse(Row(w, id).IsEnabled, id + " can be picked with one display");
        Click(Row(w, "clone"));
        Thread.Sleep(300);
        Says(w, "project.title", "Project");
        Host.Screenshot("project-one-display-dark");
    }

    [TestMethod]
    public void Refused_the_keyboard_it_says_so_and_a_click_outside_closes_it()
    {
        using var r = Rig.Up("uitest-project-refused", Two, keys: "refused");
        var w = r.Open();
        Says(w, "project.note", "Windows did not give this the keyboard. Click a choice, or click here first.");
        var b = w.BoundingRectangle;
        var mon = Win32.MonitorRect(r.App.Hwnd);
        Mouse.Click(new Point(Math.Max(mon.Left + 40, b.Left - 120), b.Top + b.Height / 2));
        r.Gone("a click outside did not close it");
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr WindowLong(IntPtr h, int index);

    [TestMethod]
    public void It_stands_under_the_bar_off_the_taskbar_and_says_what_each_choice_does()
    {
        using var r = Rig.Up("uitest-project-place", Two, keys: null);
        var w = r.Open();
        IntPtr h = r.Shown();
        long style = WindowLong(h, -16).ToInt64(), ex = WindowLong(h, -20).ToInt64();
        // both bits are a title bar; the presenter keeps WS_DLGFRAME alone, and the window answers that it has no frame
        Assert.AreNotEqual(0x00C00000L, style & 0x00C00000L, $"it has a title bar (style {style:X})");
        Assert.AreEqual(0L, style & 0x00070000L, $"it can be sized, minimised or maximised (style {style:X})");
        Assert.AreEqual(0x88L, ex & 0x88L, $"it is on the taskbar, or not on top (style {ex:X})");

        double scale = Win32.GetDpiForWindow(h) / 96.0;
        var card = El(w, "project.panel");
        var c = card.BoundingRectangle;
        var work = FrameProbe.WorkArea();
        Assert.AreEqual(340 * scale, c.Width, 2, "the card's width");
        Assert.AreEqual(work.Right - 12 * scale, c.Right, 2, "the card is not 12 in from the right");
        var pill = r.App.Find("bar.pill").BoundingRectangle;
        // under a bar at the top, else under the work area's top (ProjectCore.Place)
        if (pill.Bottom <= work.Top + 80 * scale)
            Assert.IsTrue(c.Top >= pill.Bottom && c.Top - pill.Bottom <= 24 * scale, $"the bar is at the top: the card's top {c.Top} is not just under the bar's {pill.Bottom}");
        else
            Assert.AreEqual(work.Top + 8 * scale, c.Top, 2, $"the bar is not at the top (its bottom is {pill.Bottom}): the card is not 8 under the work area's top {work.Top}");

        Assert.IsTrue(card.Properties.IsDialog.ValueOrDefault, "a screen reader is not told it is a dialog");
        Assert.AreEqual("Project", card.Name, "the dialog has no name");
        foreach (var (id, tip) in new[] {
            ("internal", "Show everything on this screen only"), ("clone", "Show the same thing on both screens"),
            ("extend", "Use both screens as one wide desktop"), ("external", "Show everything on the second screen only") })
            Assert.AreEqual(tip, Row(w, id).Properties.HelpText.ValueOrDefault, "the tooltip of " + id);
        var cast = El(w, "project.cast");
        Assert.AreEqual("Connect to a wireless display", cast.Name);
        Assert.AreEqual("Opens Windows' own Cast panel (Win+K)", cast.Properties.HelpText.ValueOrDefault);
        r.Has("opened (cold) via Win+P: shown ", "the opening is not logged with its times");

        Click(Row(w, "clone"));
        Says(w, "project.title", "Keep these display settings?");
        Assert.AreEqual(LiveSetting.Polite, El(w, "project.text").Properties.LiveSetting.ValueOrDefault, "a screen reader does not hear the question");
    }

    [TestMethod]
    public void Up_Left_Right_End_Space_and_Enter_on_Revert_and_Cast_do_what_Windows_does()
    {
        using var r = Rig.Up("uitest-project-allkeys", Two, keys: "1");
        var w = r.Open();
        void Front() => Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == r.Shown(), 3000), "the pop-up did not get the keyboard");
        void To(VirtualKeyShort key, string id) { Keyboard.Type(key); Assert.IsTrue(Host.Until(() => Chosen(w, id), 2000), $"{key} did not move to {id}"); }
        Front();
        Assert.IsTrue(Host.Until(() => Chosen(w, "extend"), 2000), "the layout in use is not the one chosen first");
        To(VirtualKeyShort.UP, "clone");
        To(VirtualKeyShort.LEFT, "internal");
        To(VirtualKeyShort.UP, "external");                                 // round the top
        To(VirtualKeyShort.RIGHT, "internal");                              // and the bottom
        To(VirtualKeyShort.END, "external");
        Keyboard.Type(VirtualKeyShort.SPACE);
        Says(w, "project.title", "Keep these display settings?");

        // the list and Cast are gone while it asks, Keep has the keyboard, and Enter on Revert is Revert
        Assert.IsTrue(Host.Until(() => Try(w, "project.cast") == null && Try(w, "project.row.clone") == null, 2000), "the list or the Cast button is still there while it asks");
        bool On(string id) => Host.Until(() => Try(w, id)?.Properties.HasKeyboardFocus.ValueOrDefault == true, 2000);
        Assert.IsTrue(On("project.keep"), "Keep does not have the keyboard");
        for (int i = 0; i < 3 && Try(w, "project.revert")?.Properties.HasKeyboardFocus.ValueOrDefault != true; i++) { Keyboard.Type(VirtualKeyShort.TAB); Host.Until(() => Try(w, "project.revert")?.Properties.HasKeyboardFocus.ValueOrDefault == true, 400); }
        Assert.IsTrue(On("project.revert"), "Tab does not reach Revert");
        Keyboard.Type(VirtualKeyShort.ENTER);
        Says(w, "project.note", "Test run: put back (nothing changed)");
        r.Gone("the pop-up stayed after Revert");

        w = r.Open();
        Front();
        // the opening is over (its last look at the keyboard comes before this line), so nothing moves the keyboard after the ask
        Assert.IsTrue(Host.Until(() => FrameProbe.Count(r.Dir, "project: opened (") >= 2, 5000), "the second opening is not logged");
        Assert.IsTrue(Host.Until(() => { El(w, "project.cast").Focus(); return Try(w, "project.cast")?.Properties.HasKeyboardFocus.ValueOrDefault == true; }, 3000), "the Cast button cannot take the keyboard");
        Keyboard.Type(VirtualKeyShort.ENTER);
        r.Has("would open Windows' Cast panel (Win+K)", "Enter on the Cast button did not ask for Windows' own panel");
        r.Gone("the pop-up stayed after Cast");
    }

    [TestMethod]
    public void The_pointer_on_a_row_chooses_it_and_a_grey_row_is_left_alone()
    {
        using var r = Rig.Up("uitest-project-hover", Two.Replace("\"clone\",", "").Replace("{},", "{\"clone\":\"made-up reason\"},"), keys: null);
        var w = r.Open();
        Assert.IsTrue(Host.Until(() => Chosen(w, "extend"), 2000), "the layout in use is not the one chosen first");
        void Over(string id) { var b = Row(w, id).BoundingRectangle; FrameProbe.MoveTo(b.X + b.Width / 2 - 4, b.Y + b.Height / 2); FrameProbe.MoveTo(b.X + b.Width / 2, b.Y + b.Height / 2); }
        Over("internal");
        Assert.IsTrue(Host.Until(() => Chosen(w, "internal"), 2000), "the pointer on PC screen only does not choose it");
        Assert.AreEqual("Made-up reason", Row(w, "clone").Properties.HelpText.ValueOrDefault, "the grey row does not say why");
        Over("clone");
        Over("external");
        Assert.IsTrue(Host.Until(() => Chosen(w, "external"), 2000), "the pointer on Second screen only does not choose it");
        Assert.IsFalse(Chosen(w, "clone"), "a grey row was chosen");
        Says(w, "project.title", "Project");
    }

    /// PKG-048: neither Mantle's pop-up nor Windows' own opened, so the small result pop-up says so. Both failures are made up; no key is pressed.
    [TestMethod]
    public void When_Windows_own_does_not_open_either_the_result_pop_up_says_so()
    {
        using var r = Rig.Up("uitest-project-neither", Two, keys: null, fail: true);
        r.Chord();
        var h = Host.Until(() => FrameProbe.Find(r.App.Proc.Id, "Mantle keep on top") is var x && FrameProbe.Showing(x) ? (object)x : null, 5000);
        Assert.IsNotNull(h, "nothing told the user that Win+P opened nothing");
        var pane = Host.Until(() => Try(Host.Uia.FromHandle((IntPtr)h!), "ontop.toast"), 3000);
        Assert.IsNotNull(pane, "the result pop-up has no pane");
        Assert.AreEqual("Project did not open", pane!.Name);
        Assert.AreEqual("Windows did not take the key press for its own Project panel either", pane.HelpText);
        Host.Screenshot("project-neither-dark");
        Assert.AreEqual(0, Win32.WindowsOf(r.App.Proc.Id, Title).Count, "the pop-up that failed is still there");
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing((IntPtr)h!), 7000), "the message stayed");
    }
}
