using System.Drawing;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Screenshot;

/// <summary>
/// The frozen capture overlay (native/docs/parity/apps.md, SHOT-001..077) on the production path: the chord, Core's
/// ScreenshotFeature, the sidecar's grab (synthetic in --test), the overlay, the real mouse and keyboard, and the saved
/// picture checked pixel for pixel against the frozen frame. See <see cref="ShotApp"/>.
/// </summary>
[TestClass]
public class ShotOverlayTests
{
    const uint ToolWindow = 0x80, Topmost = 0x8;

    static string Text(AutomationElement w, string id) => ShotApp.El(w, id).Name;
    static bool Pressed(AutomationElement w, string id) => ShotApp.El(w, id).Patterns.Toggle.Pattern.ToggleState.Value == ToggleState.On;
    static Point Mid(AutomationElement e) { var r = e.BoundingRectangle; return new Point(r.X + r.Width / 2, r.Y + r.Height / 2); }

    static void DragTo(Point a, Point b)
    {
        Mouse.Position = a; Thread.Sleep(80);
        Mouse.Down(MouseButton.Left); Thread.Sleep(60);
        for (int i = 1; i <= 8; i++) { Mouse.Position = new Point(a.X + (b.X - a.X) * i / 8, a.Y + (b.Y - a.Y) * i / 8); Thread.Sleep(16); }
        Thread.Sleep(220);
    }

    [TestMethod]
    public void The_chord_brings_up_the_frozen_picture_at_the_screens_exact_size_under_the_dim_and_Esc_puts_it_away()
    {
        using var app = new ShotApp("shot-open");
        var s = app.Screen;
        Mouse.Position = new Point(s.X + 600, s.Y + 700);
        var w = app.Open();
        var h = app.Shown();
        Thread.Sleep(300);
        Host.Screenshot("shot-area-dark");

        Assert.AreEqual(s, ShotApp.RectOf(h), "the overlay is the screen's exact physical rect");
        long ex = ShotApp.ExStyle(h);
        Assert.AreNotEqual(0L, ex & ToolWindow, "a tool window: not in Alt+Tab");
        Assert.AreNotEqual(0L, ex & Topmost, "on top");
        Assert.AreEqual(h, ShotApp.At(s.X + s.Width / 2, s.Y + s.Height / 2), "the window at the middle of the screen");

        // The picture is pixel-exact under the dim: nothing is scaled, shifted or colour-managed on the way. Away from the bar,
        // the hint and the guides (which cross at the pointer).
        foreach (var r in new[] { new Rectangle(s.X, s.Y + 200, 500, 300), new Rectangle(s.Right - 500, s.Bottom - 300, 500, 300), new Rectangle(s.X, s.Y, 300, 8) })
            Assert.AreEqual(0, ShotApp.Off(r, dim: true, tol: 2), $"pixels of {r} that are not the frozen picture under the dim");

        Assert.AreEqual("Mantle Screenshot, screen 1", ShotApp.El(w, "shot.overlay.1").Name);
        Assert.AreEqual("Screenshot mode", Text(w, "shot.bar"));
        foreach (var (id, name) in new[] { ("shot.mode.rect", "Rectangle"), ("shot.mode.window", "Window"), ("shot.mode.full", "Full screen"), ("shot.mode.text", "Copy text"), ("shot.record", "Record"), ("shot.close", "Cancel") })
            StringAssert.StartsWith(Text(w, id), name);
        Assert.IsTrue(Pressed(w, "shot.mode.rect"), "Rectangle is on");
        Assert.AreEqual("Drag to capture an area \u00B7 Esc to cancel", Text(w, "shot.hint"));

        app.ClickAway(s.X + 600, s.Y + 700);                       // a click takes nothing in Rectangle (SHOT-026)
        Assert.AreEqual(h, app.Shown(), "a click in Rectangle leaves the overlay up");
        Keyboard.Type(VirtualKeyShort.ESCAPE);
        app.Gone("Esc");
        app.Says("cancelled (Esc)", "the feature hears why");
        Assert.AreEqual(0, Directory.GetFiles(app.Out).Length, "nothing was saved");
        Console.WriteLine($"SHOT-CHORD in front {string.Join(", ", app.InFront())} ms after the chord");
    }

    [TestMethod]
    public void Dragging_an_area_shows_it_clear_with_its_size_and_takes_exactly_those_pixels()
    {
        using var app = new ShotApp("shot-area");
        var s = app.Screen;
        Mouse.Position = new Point(s.X + 700, s.Y + 500);
        var w = app.Open();
        var hint = ShotApp.El(w, "shot.hint");
        DragTo(new Point(s.X + 300, s.Y + 300), new Point(s.X + 700, s.Y + 500));
        Host.Screenshot("shot-area-drag-dark");
        var size = Regex.Match(Text(w, "shot.size"), @"^(\d+)\D+(\d+)$");
        Assert.IsTrue(size.Success, "the size readout: " + Text(w, "shot.size"));
        var want = new Rectangle(s.X + 300, s.Y + 300, int.Parse(size.Groups[1].Value), int.Parse(size.Groups[2].Value));
        Assert.IsTrue(Math.Abs(want.Width - 400) <= 1 && Math.Abs(want.Height - 200) <= 1, $"the pick is {want.Width}x{want.Height}, the drag was 400x200");
        var inside = want; inside.Inflate(-2, -2);
        Assert.AreEqual(0, ShotApp.Off(inside, dim: false, tol: 0), "pixels in the hole that are not the frozen picture, undimmed");
        Assert.AreEqual(0, ShotApp.Off(new Rectangle(want.X - 120, want.Y, 100, 150), dim: true, tol: 2), "pixels beside the pick that are not dimmed");

        Mouse.Up(MouseButton.Left);
        app.Gone("letting go");
        ShotApp.SameAsFrame(app.Saved(), want);
        app.Says($"saved {want.Width}x{want.Height}", "the feature's line");
        app.Says("(rect, pointer)", "the mode and how");
    }

    [TestMethod]
    public void Window_mode_rings_the_window_under_the_pointer_and_a_click_takes_the_whole_of_it()
    {
        using var fix = new Host.Fixture("Shot fixture window", 420, 260, Host.Fixture.Native);
        using var app = new ShotApp("shot-window", "light");
        var s = app.Screen;
        var f = ShotApp.FrameOf(fix.Hwnd);
        Mouse.Position = new Point(s.X + 1300, s.Y + 800);
        var w = app.Open();
        Mouse.Click(Mid(ShotApp.El(w, "shot.mode.window")));
        Assert.IsTrue(Host.Until(() => Text(w, "shot.hint").StartsWith("Click a window to capture it", StringComparison.Ordinal), 2000), "the hint follows the mode: " + Text(w, "shot.hint"));
        Assert.IsTrue(Pressed(w, "shot.mode.window") && !Pressed(w, "shot.mode.rect"), "one mode is on");
        var mid = new Point(f.X + f.Width / 2, f.Y + f.Height / 2);
        Mouse.Position = new Point(mid.X - 9, mid.Y); Thread.Sleep(50); Mouse.Position = mid; Thread.Sleep(250);
        Host.Screenshot("shot-window-light");
        var inside = f; inside.Inflate(-6, -6);
        Assert.AreEqual(0, ShotApp.Off(inside, dim: false, tol: 0), "pixels of the window under the pointer that are dimmed");
        Assert.AreEqual(0, ShotApp.Off(new Rectangle(f.Right + 40, f.Y, 200, 150), dim: true, tol: 2), "pixels beside it that are not dimmed");
        Mouse.Click(mid);
        app.Gone("a click on a window");
        ShotApp.SameAsFrame(app.Saved(), f);
        app.Says("(window, pointer)", "the mode and how");
    }

    [TestMethod]
    public void Full_screen_takes_the_whole_screen_and_the_mode_is_remembered()
    {
        using var app = new ShotApp("shot-full");
        var s = app.Screen;
        Mouse.Position = new Point(s.X + 900, s.Y + 640);
        var w = app.Open();
        app.ClickAway(s.X + 900, s.Y + 640);
        Keyboard.Type(VirtualKeyShort.KEY_F);
        Assert.IsTrue(Host.Until(() => Pressed(w, "shot.mode.full"), 2000), "F turns Full screen on");
        Assert.AreEqual("Click to capture this screen \u00B7 Esc to cancel", Text(w, "shot.hint"));
        Mouse.Position = new Point(s.X + 910, s.Y + 640); Thread.Sleep(250);
        Host.Screenshot("shot-full-dark");
        Keyboard.Type(VirtualKeyShort.RETURN);
        app.Gone("Enter in Full screen");
        ShotApp.SameAsFrame(app.Saved(), s);
        app.Says("(full, keyboard)", "the mode and how");
        w = app.Open("PrintScreen");
        Assert.IsTrue(Host.Until(() => Pressed(w, "shot.mode.full"), 2000), "the next capture opens in the mode last used");
        Mouse.Click(Mid(ShotApp.El(w, "shot.close")));
        app.Gone("the X");
        app.Says("cancelled (the close button)", "the feature hears why");
    }

    [TestMethod]
    public void The_arrows_and_Enter_pick_an_area_without_the_mouse()
    {
        using var app = new ShotApp("shot-keys");
        var s = app.Screen;
        Mouse.Position = new Point(s.X + 500, s.Y + 400);
        var w = app.Open();
        app.ClickAway(s.X + 500, s.Y + 400);
        for (int i = 0; i < 4; i++) Keyboard.Type(VirtualKeyShort.RIGHT);
        Keyboard.Type(VirtualKeyShort.RETURN);                     // anchors here
        using (Keyboard.Pressing(VirtualKeyShort.SHIFT))
        {
            for (int i = 0; i < 6; i++) Keyboard.Type(VirtualKeyShort.RIGHT);
            for (int i = 0; i < 4; i++) Keyboard.Type(VirtualKeyShort.DOWN);
        }
        Thread.Sleep(200);
        Host.Screenshot("shot-keys-dark");
        double k = Win32.GetDpiForWindow(app.Shown()) / 96.0;
        var m = Regex.Match(Text(w, "shot.size"), @"^(\d+)\D+(\d+)$");
        Assert.IsTrue(m.Success, "the size readout: " + Text(w, "shot.size"));
        var want = new Rectangle(s.X + 500 + (int)Math.Round(4 * k), s.Y + 400, int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
        Assert.IsTrue(Math.Abs(want.Width - 60 * k) <= 1 && Math.Abs(want.Height - 40 * k) <= 1, $"6 and 4 big steps are {want.Width}x{want.Height}");
        Keyboard.Type(VirtualKeyShort.RETURN);
        app.Gone("the second Enter");
        ShotApp.SameAsFrame(app.Saved(), want);
        app.Says("(rect, keyboard)", "the mode and how");
    }

    [TestMethod]
    public void The_right_button_drops_a_drag_and_with_no_drag_it_closes()
    {
        using var app = new ShotApp("shot-right");
        var s = app.Screen;
        Mouse.Position = new Point(s.X + 700, s.Y + 500);
        var w = app.Open();
        DragTo(new Point(s.X + 400, s.Y + 400), new Point(s.X + 640, s.Y + 560));
        Assert.IsTrue(w.FindFirstDescendant(cf => cf.ByAutomationId("shot.size")) != null, "a pick is on");
        Mouse.Click(MouseButton.Right);
        Thread.Sleep(150);
        Assert.AreNotEqual(IntPtr.Zero, app.Shown(), "the right button in a drag leaves the overlay up");
        Mouse.Up(MouseButton.Left);
        Thread.Sleep(300);
        Assert.AreNotEqual(IntPtr.Zero, app.Shown(), "letting go of the dropped drag takes nothing");
        Assert.AreEqual(0, ShotApp.Off(new Rectangle(s.X + 420, s.Y + 420, 150, 100), dim: true, tol: 2), "the dropped pick is dimmed again");
        Assert.AreEqual(0, Directory.GetFiles(app.Out).Length, "nothing was saved");
        Mouse.Click(MouseButton.Right);
        app.Gone("the right button");
        app.Says("cancelled (right-click)", "the feature hears why");
    }

    [TestMethod]
    public void The_bar_is_not_the_picture_Record_and_Copy_text_say_why_they_cannot_and_Tab_walks_the_buttons()
    {
        using var app = new ShotApp("shot-bar");
        var s = app.Screen;
        Mouse.Position = new Point(s.X + 700, s.Y + 600);
        var w = app.Open();
        // A press that starts on the bar and ends over the picture picks nothing (SHOT-041).
        DragTo(Mid(ShotApp.El(w, "shot.mode.rect")), new Point(s.X + 500, s.Y + 500));
        Mouse.Up(MouseButton.Left);
        Thread.Sleep(300);
        Assert.AreNotEqual(IntPtr.Zero, app.Shown(), "a press on the bar let go over the picture took something");

        app.ClickAway(s.X + 700, s.Y + 600);
        Keyboard.Type(VirtualKeyShort.KEY_V);
        Assert.IsTrue(Host.Until(() => Text(w, "shot.hint").StartsWith("Recording is unavailable: ", StringComparison.Ordinal), 2000), "V says why: " + Text(w, "shot.hint"));
        Assert.IsFalse(Pressed(w, "shot.record"), "Record is not on");
        Host.Screenshot("shot-record-why-dark");

        Keyboard.Type(VirtualKeyShort.KEY_T);
        bool text = Host.Until(() => Text(w, "shot.hint").StartsWith("Drag over text", StringComparison.Ordinal) || Text(w, "shot.hint").StartsWith("Copy text is unavailable: ", StringComparison.Ordinal), 2000);
        Assert.IsTrue(text, "T turns Copy text on or says why not: " + Text(w, "shot.hint"));
        Console.WriteLine("SHOT-TEXT " + Text(w, "shot.hint"));

        // Tab goes over the buttons in the order they stand.
        Keyboard.Type(VirtualKeyShort.KEY_R);
        var seen = new List<string>();
        for (int i = 0; i < 6; i++)
        {
            Keyboard.Type(VirtualKeyShort.TAB); Thread.Sleep(90);
            seen.Add(Host.Uia.FocusedElement()?.Properties.AutomationId.ValueOrDefault ?? "");
        }
        CollectionAssert.AreEqual(new[] { "shot.mode.rect", "shot.mode.window", "shot.mode.full", "shot.mode.text", "shot.record", "shot.close" }, seen, string.Join(" ", seen));
        Host.Screenshot("shot-focus-dark");
        Keyboard.Type(VirtualKeyShort.RETURN);                     // Enter on the focused X is the X's, not a pick
        app.Gone("Enter on the X");
        app.Says("cancelled (the close button)", "the feature hears why");
    }

    [TestMethod]
    public void A_screen_without_a_picture_says_so_and_Esc_closes_it()
    {
        using var app = new ShotApp("shot-failed", env: new Dictionary<string, string> { ["MANTLE_SHOT_TEST_NOPICTURE"] = "1" });
        var s = app.Screen;
        Mouse.Position = new Point(s.X + 700, s.Y + 700);
        var w = app.Open();
        Assert.AreEqual("Screenshot unavailable", Text(w, "shot.failed"));
        Assert.AreNotEqual("", Text(w, "shot.failed.why"), "why");
        Thread.Sleep(250);
        Host.Screenshot("shot-failed-dark");
        app.Says("the frozen frame of this screen could not be decoded", "the reason is told");
        Assert.IsFalse(app.Log.Contains(".gone", StringComparison.Ordinal), "no path in the log");
        DragTo(new Point(s.X + 300, s.Y + 300), new Point(s.X + 500, s.Y + 420));   // there is nothing to take
        Mouse.Up(MouseButton.Left);
        Thread.Sleep(300);
        Assert.AreNotEqual(IntPtr.Zero, app.Shown(), "a drag over a screen with no picture took something");
        Assert.AreEqual(0, Directory.GetFiles(app.Out).Length, "nothing was saved");
        Keyboard.Type(VirtualKeyShort.ESCAPE);
        app.Gone("Esc");
    }

    /// The choice of how the windows wait (ShotOverlaySurface.Parking), measured: CPU at rest over 10 s, and the time from the
    /// chord to the overlay in front, for each way. "fresh" has no window at rest, so it is the baseline for the CPU.
    [TestMethod]
    [DataRow("hidden")]
    [DataRow("cloaked")]
    [DataRow("fresh")]
    public void Measure_what_the_waiting_overlay_costs_and_how_fast_it_comes(string park)
    {
        using var app = new ShotApp("shot-park-" + park, env: new Dictionary<string, string> { ["MANTLE_SHOT_TEST_PARK"] = park }, save: false);
        var s = app.Screen;
        Mouse.Position = new Point(s.X + 900, s.Y + 700);
        Thread.Sleep(8000);
        var before = FrameProbe.CpuThreads(app.App.Proc, 10000);
        for (int i = 0; i < 5; i++)
        {
            app.Open();
            Thread.Sleep(250);
            Mouse.Click(MouseButton.Right);
            app.Gone("the right button");
            Thread.Sleep(700);
        }
        Thread.Sleep(3000);
        var after = FrameProbe.CpuThreads(app.App.Proc, 10000);
        app.App.Proc.Refresh();
        var ms = app.InFront();
        Console.WriteLine($"SHOT-PARK {park}: at rest {before.App} % of a core (cycles {before.Threads.CyclePct}, dwm {before.Dwm}), after 5 captures {after.App} % (cycles {after.Threads.CyclePct}, dwm {after.Dwm}); "
            + $"chord to in front {string.Join(" ", ms)} ms; working set {app.App.Proc.WorkingSet64 / 1048576} MB");
        foreach (Match m in Regex.Matches(app.Log, @"#\d+(: screen 1| Win\+Shift\+S: froze)[^\n]*")) Console.WriteLine("  " + m.Value.Trim());
        Assert.AreEqual(5, ms.Count);
        Assert.IsTrue(ms.Skip(1).All(x => x < 1500), "a capture took " + ms.Max() + " ms to come up");
    }
}
