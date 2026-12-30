using System.Drawing;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mantle.UiTests.Clipboard;
using Mantle.UiTests.Desktop;
using Mantle.UiTests.QuickSettings;

namespace Mantle.UiTests;

/// <summary>
/// A press on one of Mantle's pop-ups while Mantle's own bar is the window in front (Shell/Windows/NeverFront.cs): the press
/// does its work and the bar has the front again. With another app in front WS_EX_NOACTIVATE alone holds, so the other
/// surfaces' tests cannot see this. One kind a test. The layouts pop-up's is in LayoutsTests, the recording card's in
/// ScreenRecTests.
/// </summary>
[TestClass]
public class NeverFrontTests
{
    sealed class Rig : IDisposable
    {
        public required BarApp App;
        public required string Dir;
        public required ForegroundGuard Guard;
        public string Tail => string.Join("\n", FrameProbe.Log(Dir).Split('\n').TakeLast(30));

        public static Rig Up(string profile, params (string Key, string Value)[] env)
        {
            Win32.DpiAware();
            string dir = FrameProbe.NewDir(profile);
            var app = BarApp.Launch(profile, "light", env: env.ToDictionary(e => e.Key, e => e.Value), extra: new[] { "--bench-out=" + dir });
            FrameProbe.CursorAway();
            return new Rig { App = app, Dir = dir, Guard = new ForegroundGuard(profile, app.Proc.Id) };
        }

        public void BarInFront() => Guard.Front(App.Hwnd, "Mantle's bar was not given the front");
        public void Show(string surface) => ClipboardSurfaceTests.Second(App, "--test-surface=show:" + surface);

        public AutomationElement Window(string title)
        {
            IntPtr h = IntPtr.Zero;
            Assert.IsTrue(Host.Until(() => FrameProbe.Showing(h = FrameProbe.Find(App.Proc.Id, title)), 8000), $"\"{title}\" is not on screen:\n{Tail}");
            return Host.Uia.FromHandle(h);
        }

        public AutomationElement Part(AutomationElement w, string id)
        {
            var e = Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId(id)), 5000);
            Assert.IsNotNull(e, $"no {id}:\n{Tail}");
            return e!;
        }

        /// A real press on `part`, from the bar in front to the bar in front, with its work done (`did`).
        public void Press(AutomationElement part, string what, Func<bool> did)
        {
            var r = part.BoundingRectangle;
            var at = new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
            Guard.Require(Win32.GetForegroundWindow() == App.Hwnd, what + ": it took the front by being shown");
            QsClick.Clear(at, App.Proc.Id, what);
            FrameProbe.MoveTo(at.X, at.Y);
            Thread.Sleep(150);
            ZOrder.Click(at.X, at.Y);
            Assert.IsTrue(Host.Until(did, 5000), $"{what}: the press did nothing:\n{Tail}");
            Host.Until(() => Win32.GetForegroundWindow() == App.Hwnd, 2000);
            // and it stays there: the front is not taken a moment after the press
            for (int i = 0; i < 10; i++) {
                Guard.Require(Win32.GetForegroundWindow() == App.Hwnd, $"{what}: the press left something else in front:\n{Tail}");
                Thread.Sleep(50);
            }
        }

        public void Dispose() { Guard.Dispose(); App.Dispose(); }
    }

    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void Cleanup()
    {
        if (TestContext.CurrentTestOutcome != UnitTestOutcome.Passed && Host.Allowed) Host.Screenshot(TestContext.TestName ?? "test");
        Host.KillAll();
    }

    [TestMethod]
    public void A_press_on_the_volume_pill_leaves_the_front_with_the_bar()
    {
        using var rig = Rig.Up("front-osd", ("MANTLE_TEST_QS", QuickSettingsTests.Fixture), ("MANTLE_TEST_OSD", "{\"level\":62,\"ms\":8000}"));
        Assert.IsTrue(FrameProbe.LogHas(rig.Dir, "surface osd: made at start, hidden and parked", 20000), "the pill was not made at start:\n" + rig.Tail);
        rig.BarInFront();
        rig.Show("osd");
        var w = rig.Window("Mantle volume");
        var num = rig.Part(w, "num");
        Assert.AreEqual("62", num.Name);
        var track = rig.Part(w, "level");
        rig.Press(track, "the volume pill", () => num.Name != "62");
    }

    [TestMethod]
    public void A_press_on_a_notification_card_leaves_the_front_with_the_bar()
    {
        using var rig = Rig.Up("front-toasts", ("MANTLE_TEST_TOASTS",
            "[{\"cmd\":\"testOwn\",\"key\":\"upd\",\"dnd\":0,\"quns\":5,\"title\":\"Mantle v0.2.0 is out\",\"body\":\"Update downloads it and restarts Mantle.\"," +
            "\"actions\":[{\"id\":\"later\",\"label\":\"Later\"},{\"id\":\"go\",\"label\":\"Update\",\"primary\":true}]}]"));
        Assert.IsTrue(FrameProbe.LogHas(rig.Dir, "toasts: listening; the window is made on the first banner", 20000), "the cards did not start:\n" + rig.Tail);
        rig.BarInFront();
        rig.Show("toasts");
        var w = rig.Window("Mantle notifications");
        var later = rig.Part(w, "act--1-later");
        Thread.Sleep(700);   // the card has slid in
        rig.Press(later, "a notification card", () => FrameProbe.LogHas(rig.Dir, "card -1: \"later\" answered ok=true", 0));
    }

    [TestMethod]
    public void A_press_on_the_desktop_menu_leaves_the_front_with_the_bar()
    {
        using var rig = Rig.Up("front-deskmenu", ("MANTLE_TEST_DESKTOP", DesktopSurfaceTests.Fixture));
        Assert.IsTrue(FrameProbe.LogHas(rig.Dir, "desktop: shown as an ordinary window", 20000), "the desktop is not up:\n" + rig.Tail);
        rig.BarInFront();
        rig.Show("deskmenu");
        var w = rig.Window("Mantle desktop menu");
        var widgets = rig.Part(w, "deskmenu.widgets");
        Thread.Sleep(400);   // it has come in
        rig.Press(widgets, "the desktop menu", () => FrameProbe.LogHas(rig.Dir, "desktop: widgets hidden (the desktop menu)", 0));
    }

    /// Every pop-up of the bar is the same window (PopupWindow): quick settings stands for them.
    [TestMethod]
    public void A_press_in_a_pop_up_of_the_bar_leaves_the_front_with_the_bar()
    {
        using var rig = Rig.Up("front-popup", ("MANTLE_TEST_QS", QuickSettingsTests.Fixture));
        rig.BarInFront();
        QsClick.Click(rig.App.Find("bar.volume"));
        var w = rig.Window("Mantle pop-up: Quick settings");
        var mute = rig.Part(w, "qs.mute");
        Thread.Sleep(400);
        rig.Press(mute, "quick settings", () => (rig.Part(w, "qs.mute").Properties.ItemStatus.ValueOrDefault ?? "") == "muted");
        Assert.IsTrue(FrameProbe.Showing(FrameProbe.Find(rig.App.Proc.Id, "Mantle pop-up: Quick settings")), "the press closed quick settings:\n" + rig.Tail);
    }
}
