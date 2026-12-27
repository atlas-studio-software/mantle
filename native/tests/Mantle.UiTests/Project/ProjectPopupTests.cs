using System.Drawing;
using FlaUI.Core.AutomationElements;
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

        public static Rig Up(string profile, string displays, string? keys, string theme = "dark")
        {
            string dir = FrameProbe.NewDir(profile);
            var env = new Dictionary<string, string> { ["MANTLE_TEST_PROJECT"] = displays };
            if (keys != null) env["MANTLE_TEST_PROJECT_KEYS"] = keys;
            var r = new Rig { Dir = dir, App = BarApp.Launch(profile, theme, env: env, extra: new[] { "--bench-out=" + dir }) };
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
        Host.Until(() => Try(w, id), 3000) ?? throw new AssertFailedException($"no {id} in the Project pop-up");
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

        // and keep it, in a new window
        w = r.Open();
        Click(Row(w, "internal"));
        Click(El(w, "project.keep"));
        Says(w, "project.note", "Test run: kept (nothing changed)");
        r.Gone("the pop-up stayed after Keep");
        Assert.IsFalse(r.App.Proc.HasExited, "the app exited during the test");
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
}
