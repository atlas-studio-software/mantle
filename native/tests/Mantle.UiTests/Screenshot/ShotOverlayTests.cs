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

    static readonly string[] Modes = ["shot.mode.rect", "shot.mode.window", "shot.mode.full", "shot.mode.text"];

    /// This mode is on and no other one is.
    static void OnlyOn(AutomationElement w, string id, string why)
    {
        Assert.IsTrue(Host.Until(() => Pressed(w, id), 2000), $"{why}: {id} is not on");
        Assert.AreEqual(id, string.Join(" ", Modes.Where(m => Pressed(w, m))), why + ": one mode is on");
    }

    static void Hint(AutomationElement w, string want, string why) =>
        Assert.IsTrue(Host.Until(() => Text(w, "shot.hint") == want, 2000), $"{why}: the hint is \"{Text(w, "shot.hint")}\", not \"{want}\"");

    static string Tip(AutomationElement w, string id) => ShotApp.El(w, id).HelpText;

    /// The tooltip that comes up when a real pointer rests on this button (WinUI may give it a window of its own).
    static string Hover(AutomationElement w, string id)
    {
        int pid = w.Properties.ProcessId.Value;
        string said = "";
        ShotApp.MoveTo(Mid(ShotApp.El(w, id)));
        Host.Until(() =>
        {
            foreach (var root in new[] { w }.Concat(Host.Uia.GetDesktop().FindAllChildren(cf => cf.ByProcessId(pid))))
                if (root.FindFirstDescendant(cf => cf.ByControlType(ControlType.ToolTip)) is { } t) { said = t.Properties.Name.ValueOrDefault ?? ""; return true; }
            return false;
        }, 4000);
        return said;
    }

    /// The bar's pill: its buttons and the 4 px round them (the island's own UIA rectangle takes its soft shadow in).
    static Rectangle BarOf(AutomationElement w, double k)
    {
        var r = Rectangle.Union(ShotApp.El(w, "shot.mode.rect").BoundingRectangle, ShotApp.El(w, "shot.close").BoundingRectangle);
        r.Inflate((int)Math.Round(4 * k), (int)Math.Round(4 * k));
        return r;
    }

    static bool Picking(AutomationElement w) => w.FindFirstDescendant(cf => cf.ByAutomationId("shot.size")) is { } e && !e.IsOffscreen;

    /// Three places of the frozen picture, away from the bar, the hint and the guides, all under the dim and nothing else.
    static void WholeDimmed(Rectangle s, string why)
    {
        // only the runner's own taskbar is waited for (it takes the foreground whenever a window goes away)
        Win32.TaskbarAutoHide(true);
        Assert.IsTrue(Host.Until(() => !Win32.TaskbarUp(), 5000), $"{why}: the runner's own taskbar stays up over the overlay");
        foreach (var r in new[] { new Rectangle(s.X, s.Y + 200, 500, 300), new Rectangle(s.Right - 500, s.Bottom - 300, 500, 300), new Rectangle(s.X, s.Y, 300, 8) })
            Assert.AreEqual(0, ShotApp.Off(r, dim: true, tol: 2), $"{why}: pixels of {r} that are not the frozen picture under the dim");
    }

    /// The pointer Windows shows after a real move to this place.
    static IntPtr Over(Point p) { ShotApp.MoveTo(new Point(p.X - 3, p.Y)); Thread.Sleep(60); ShotApp.MoveTo(p); Thread.Sleep(200); return ShotApp.Cursor(); }

    /// A --test overlay never takes the foreground itself, and a click on the picture takes a window here: the keyboard comes
    /// with a click on the mode that is on already, which changes nothing.
    static void KeysByWindowButton(AutomationElement w, string why)
    {
        Mouse.Click(Mid(ShotApp.El(w, "shot.mode.window")));
        Thread.Sleep(150);
        OnlyOn(w, "shot.mode.window", why);
    }

    static void DragTo(Point a, Point b)
    {
        ShotApp.MoveTo(a); Thread.Sleep(80);
        Mouse.Down(MouseButton.Left); Thread.Sleep(60);
        ShotApp.MoveTo(b);
        Thread.Sleep(220);
    }

    [TestMethod]
    public void The_chord_brings_up_the_frozen_picture_at_the_screens_exact_size_under_the_dim_and_Esc_puts_it_away()
    {
        using var app = new ShotApp("shot-open");
        var s = app.Screen;
        ShotApp.MoveTo(new Point(s.X + 600, s.Y + 700));
        var w = app.Open();
        var h = app.Shown();
        Thread.Sleep(300);
        Host.Screenshot("shot-area-dark");

        Assert.AreEqual(s, ShotApp.RectOf(h), "the overlay is the screen's exact physical rect");
        long ex = ShotApp.ExStyle(h);
        Assert.AreNotEqual(0L, ex & ToolWindow, "a tool window: not in Alt+Tab");
        Assert.AreNotEqual(0L, ex & Topmost, "on top");
        Assert.AreEqual(h, ShotApp.At(s.X + s.Width / 2, s.Y + s.Height / 2), "the window at the middle of the screen");
        // No resize zone at any edge or corner: a drag that starts in a corner of the screen is a pick (SHOT-327).
        int r1 = s.Right - 1, b1 = s.Bottom - 1, mx = s.X + s.Width / 2, my = s.Y + s.Height / 2;
        foreach (var (x, y) in new[] { (s.X, s.Y), (mx, s.Y), (r1, s.Y), (s.X, my), (r1, my), (s.X, b1), (mx, b1), (r1, b1) })
            Assert.AreEqual(1L, ShotApp.HitTest(h, x, y), $"the overlay's place at {x},{y} is content, not an edge to resize by");
        Assert.AreEqual(0u, ShotApp.Protection(h), "the overlay may be seen in a picture of the screen (SHOT-328)");

        // The picture is pixel-exact under the dim: nothing is scaled, shifted or colour-managed on the way. Away from the bar,
        // the hint and the guides (which cross at the pointer).
        WholeDimmed(s, "dark");

        // The guides cross at the pointer before the mouse has moved over the overlay (SHOT-013, 018).
        Assert.AreEqual(300, ShotApp.Off(new Rectangle(s.X + 600, s.Y + 250, 1, 300), dim: true, tol: 8), "the upright guide at the pointer");
        Assert.AreEqual(300, ShotApp.Off(new Rectangle(s.X + 100, s.Y + 700, 300, 1), dim: true, tol: 8), "the level guide at the pointer");

        Assert.AreEqual("Mantle Screenshot, screen 1", ShotApp.El(w, "shot.overlay.1").Name);
        Assert.AreEqual("Screenshot mode", Text(w, "shot.bar"));
        foreach (var (id, name) in new[] { ("shot.mode.rect", "Rectangle"), ("shot.mode.window", "Window"), ("shot.mode.full", "Full screen"), ("shot.mode.text", "Copy text"), ("shot.record", "Record"), ("shot.close", "Cancel") })
            StringAssert.StartsWith(Text(w, id), name);
        Assert.IsTrue(Pressed(w, "shot.mode.rect"), "Rectangle is on");
        Assert.AreEqual("Drag to capture an area \u00B7 Esc to cancel", Text(w, "shot.hint"));

        // A cross over the picture in Rectangle, an arrow over the bar and in Window (SHOT-023).
        var at = new Point(s.X + 600, s.Y + 700);
        var cross = Over(at);
        var arrow = Over(Mid(ShotApp.El(w, "shot.mode.rect")));
        Assert.AreNotEqual(cross, arrow, "the pointer over the picture is not the one over the bar");
        foreach (var (id, want) in new[] { ("shot.mode.window", arrow), ("shot.mode.full", arrow), ("shot.mode.text", cross), ("shot.mode.rect", cross) })
        {
            Mouse.Click(Mid(ShotApp.El(w, id)));
            if (id == "shot.mode.text" && !Host.Until(() => Pressed(w, id), 2000)) { Console.WriteLine("SHOT-TEXT not here: " + Text(w, "shot.hint")); continue; }
            OnlyOn(w, id, "a click on its button");
            Assert.AreEqual(want, Over(at), "the pointer over the picture in " + id);
            // the mode that is already on, pressed again: a toggle button flips itself, and must not be left reading "off"
            Mouse.Click(Mid(ShotApp.El(w, id)));
            Thread.Sleep(400);
            OnlyOn(w, id, "a second click on the button that is on");
        }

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
        ShotApp.MoveTo(new Point(s.X + 700, s.Y + 500));
        var w = app.Open();
        Rectangle bar = ShotApp.El(w, "shot.bar").BoundingRectangle, hint = ShotApp.El(w, "shot.hint").BoundingRectangle;
        DragTo(new Point(s.X + 300, s.Y + 300), new Point(s.X + 700, s.Y + 500));
        Host.Screenshot("shot-area-drag-dark");
        var size = Regex.Match(Text(w, "shot.size"), @"^(\d+) \u00D7 (\d+)$");
        Assert.IsTrue(size.Success, "the size readout: " + Text(w, "shot.size"));
        var want = new Rectangle(s.X + 300, s.Y + 300, int.Parse(size.Groups[1].Value), int.Parse(size.Groups[2].Value));
        Assert.IsTrue(Math.Abs(want.Width - 400) <= 1 && Math.Abs(want.Height - 200) <= 1, $"the pick is {want.Width}x{want.Height}, the drag was 400x200");
        var inside = want; inside.Inflate(-2, -2);
        Assert.AreEqual(0, ShotApp.Off(inside, dim: false, tol: 0), "pixels in the hole that are not the frozen picture, undimmed");
        Assert.AreEqual(0, ShotApp.Off(new Rectangle(want.X - 120, want.Y, 100, 150), dim: true, tol: 2), "pixels beside the pick that are not dimmed");
        // One white pixel right outside the pick, then one of the accent (SHOT-016: a 2 px ring under a 1 px one); the bar and the hint are out of the way (SHOT-022).
        Assert.IsTrue(ShotApp.White(ShotApp.One(new Rectangle(want.X - 1, want.Y + 20, 1, 100), "the white edge", 8)), "the pick's edge is white");
        Assert.IsFalse(ShotApp.White(ShotApp.One(new Rectangle(want.X - 2, want.Y + 20, 1, 100), "the accent ring")), "the ring round it is the accent");
        Assert.AreEqual(0, ShotApp.Off(bar, dim: true, tol: 2) + ShotApp.Off(hint, dim: true, tol: 2), "pixels of the bar and the hint still there in a drag");
        Assert.AreEqual(0, ShotApp.Off(new Rectangle(want.X - 12, want.Y + 20, 10, 100), dim: true, tol: 2), "pixels outside the ring that are not the dimmed picture");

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
        ShotApp.MoveTo(new Point(s.X + 1300, s.Y + 640));
        var w = app.Open();
        Thread.Sleep(300);
        WholeDimmed(s, "light");                                   // the same dim in both themes (SHOT-015)
        Mouse.Click(Mid(ShotApp.El(w, "shot.mode.window")));
        Hint(w, "Click a window to capture it \u00B7 Esc to cancel", "Window");
        OnlyOn(w, "shot.mode.window", "a click on Window");
        var mid = new Point(f.X + f.Width / 2, f.Y + f.Height / 2);
        ShotApp.MoveTo(new Point(mid.X - 9, mid.Y)); Thread.Sleep(50); ShotApp.MoveTo(mid); Thread.Sleep(250);
        Host.Screenshot("shot-window-light");
        var inside = f; inside.Inflate(-6, -6);
        Assert.AreEqual(0, ShotApp.Off(inside, dim: false, tol: 0), "pixels of the window under the pointer that are dimmed");
        var beside = new Rectangle(f.Right + 40, f.Y, 200, 150);
        Assert.AreEqual(0, ShotApp.Off(beside, dim: true, tol: 2), "pixels beside it that are not dimmed");
        string size = $"{f.Width} \u00D7 {f.Height}";
        Assert.AreEqual(size, Text(w, "shot.size"), "the window's size");
        // The ring stands inside the window's edge: two pixels of the accent, then a white one (SHOT-017: a 3 px ring under a 2 px one).
        Assert.IsFalse(ShotApp.White(ShotApp.One(new Rectangle(f.X, f.Y + 40, 2, 100), "the accent ring")), "the outer ring is the accent");
        Assert.IsTrue(ShotApp.White(ShotApp.One(new Rectangle(f.X + 2, f.Y + 40, 1, 100), "the white ring", 16)), "the inner ring is white");
        Mouse.DoubleClick(mid);                                    // one picture, however often it is clicked (SHOT-042)
        app.Gone("a click on a window");
        ShotApp.SameAsFrame(app.Saved(), f);
        Thread.Sleep(600);
        Assert.AreEqual(1, Directory.GetFiles(app.Out, "*.png").Length, "a double-click takes one picture");
        app.Says("(window, pointer)", "the mode and how");

        // By the keys: the crosshair walks from the pointer, beside the window, into it; the highlight goes with it (SHOT-049, 051).
        ShotApp.MoveTo(new Point(f.Right + 24, mid.Y));
        w = app.Open();
        KeysByWindowButton(w, "the second capture");
        ShotApp.MoveTo(new Point(f.Right + 25, mid.Y)); Thread.Sleep(250);
        Assert.AreNotEqual(size, Text(w, "shot.size"), "the window is not the one under the pointer yet");
        using (Keyboard.Pressing(VirtualKeyShort.SHIFT)) for (int i = 0; i < 6; i++) Keyboard.Type(VirtualKeyShort.LEFT);
        Thread.Sleep(250);
        Assert.AreEqual(size, Text(w, "shot.size"), "the highlight followed the keys into the window");
        Assert.AreEqual(0, ShotApp.Off(inside, dim: false, tol: 0) + ShotApp.Off(beside, dim: true, tol: 2), "pixels of the window that are dimmed, or beside it that are not");
        Keyboard.Type(VirtualKeyShort.SPACE);
        app.Gone("Space on a window");
        ShotApp.SameAsFrame(app.Saved(2), f);
        app.Says("(window, keyboard)", "the mode and how");
        w = app.Open();
        KeysByWindowButton(w, "the third capture");
        ShotApp.MoveTo(new Point(mid.X + 3, mid.Y)); Thread.Sleep(200);
        Keyboard.Type(VirtualKeyShort.RETURN);
        app.Gone("Enter with the pointer over a window");
        ShotApp.SameAsFrame(app.Saved(3), f);
    }

    [TestMethod]
    public void Full_screen_takes_the_whole_screen_and_the_mode_is_remembered()
    {
        using var app = new ShotApp("shot-full");
        var s = app.Screen;
        ShotApp.MoveTo(new Point(s.X + 900, s.Y + 640));
        var w = app.Open();
        app.ClickAway(s.X + 900, s.Y + 640);
        foreach (bool upper in new[] { false, true })              // either case (SHOT-047)
            foreach (var (key, id) in new[] { (VirtualKeyShort.KEY_W, "shot.mode.window"), (VirtualKeyShort.KEY_T, "shot.mode.text"), (VirtualKeyShort.KEY_R, "shot.mode.rect"), (VirtualKeyShort.KEY_F, "shot.mode.full") })
            {
                if (upper) using (Keyboard.Pressing(VirtualKeyShort.SHIFT)) Keyboard.Type(key); else Keyboard.Type(key);
                if (id == "shot.mode.text" && !Host.Until(() => Pressed(w, id), 2000)) { Console.WriteLine("SHOT-TEXT not here: " + Text(w, "shot.hint")); continue; }
                OnlyOn(w, id, key + (upper ? " with Shift" : ""));
            }
        Hint(w, "Click to capture this screen \u00B7 Esc to cancel", "Full screen");
        ShotApp.MoveTo(new Point(s.X + 910, s.Y + 640)); Thread.Sleep(250);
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
        app.Open();
        Mouse.Click(new Point(s.X + 900, s.Y + 640));              // a click anywhere takes the screen (SHOT-029)
        app.Gone("a click in Full screen");
        ShotApp.SameAsFrame(app.Saved(2), s);
        app.Says("(full, pointer)", "the mode and how");
    }

    [TestMethod]
    public void Record_has_its_own_words_and_a_red_ring_and_leaves_Copy_text_alone()
    {
        using var app = new ShotApp("shot-record", env: new Dictionary<string, string> { ["MANTLE_SHOT_TEST_RECORDER"] = "1" });
        var s = app.Screen;
        ShotApp.MoveTo(new Point(s.X + 700, s.Y + 600));
        var w = app.Open();
        app.ClickAway(s.X + 700, s.Y + 600);
        Assert.IsFalse(Pressed(w, "shot.record"), "Record is off at first");
        Keyboard.Type(VirtualKeyShort.KEY_V);
        Hint(w, "Drag an area to record \u00B7 Esc to cancel", "V turns Record on");
        Assert.IsTrue(Pressed(w, "shot.record"), "Record is on");
        Keyboard.Type(VirtualKeyShort.KEY_T);
        Hint(w, "Copy text is for screenshots: turn Record off (V) to use it", "Copy text says why it cannot");
        OnlyOn(w, "shot.mode.rect", "the mode stays");
        Keyboard.Type(VirtualKeyShort.KEY_W);
        Hint(w, "Click a window to record it \u00B7 Esc to cancel", "Window with Record on");
        Keyboard.Type(VirtualKeyShort.KEY_F);
        Hint(w, "Click to record this screen \u00B7 Esc to cancel", "Full screen with Record on");
        Keyboard.Type(VirtualKeyShort.KEY_V);
        Hint(w, "Click to capture this screen \u00B7 Esc to cancel", "V turns Record off again");
        Assert.AreEqual("Record instead of a screenshot (V)", Tip(w, "shot.record"));
        Keyboard.Type(VirtualKeyShort.KEY_T);                      // Record on while in Copy text goes to Rectangle (SHOT-072)
        if (Host.Until(() => Pressed(w, "shot.mode.text"), 2000))
        {
            Keyboard.Type(VirtualKeyShort.KEY_V);
            Hint(w, "Drag an area to record \u00B7 Esc to cancel", "V while in Copy text");
            OnlyOn(w, "shot.mode.rect", "V while in Copy text");
            Assert.IsTrue(Pressed(w, "shot.record"), "V while in Copy text turns Record on");
            Keyboard.Type(VirtualKeyShort.KEY_V);
        }
        else Console.WriteLine("SHOT-TEXT not here: " + Text(w, "shot.hint"));
        Keyboard.Type(VirtualKeyShort.KEY_R);
        Mouse.Click(Mid(ShotApp.El(w, "shot.record")));
        Hint(w, "Drag an area to record \u00B7 Esc to cancel", "the button turns it on too");
        DragTo(new Point(s.X + 300, s.Y + 300), new Point(s.X + 700, s.Y + 500));
        Host.Screenshot("shot-record-on-dark");
        var ring = ShotApp.One(new Rectangle(s.X + 298, s.Y + 320, 1, 100), "the ring");
        Assert.IsTrue(ring.R > ring.G + 60 && ring.R > ring.B + 60, $"the ring is red: B{ring.B} G{ring.G} R{ring.R}");
        Mouse.Up(MouseButton.Left);
        app.Gone("letting go with Record on");
        app.Says("to the screen recorder", "the area is handed over");
        Assert.AreEqual(0, Directory.GetFiles(app.Out).Length, "a recording saves no picture");
    }

    [TestMethod]
    public void The_arrows_and_Enter_pick_an_area_without_the_mouse()
    {
        using var app = new ShotApp("shot-keys");
        var s = app.Screen;
        ShotApp.MoveTo(new Point(s.X + 500, s.Y + 400));
        var w = app.Open();
        app.ClickAway(s.X + 500, s.Y + 400);
        for (int i = 0; i < 4; i++) Keyboard.Type(VirtualKeyShort.RIGHT);
        Thread.Sleep(200);
        int gx = s.X + 500 + (int)Math.Round(4 * Win32.GetDpiForWindow(app.Shown()) / 96.0);
        Assert.AreEqual(100, ShotApp.Off(new Rectangle(gx, s.Y + 250, 1, 100), dim: true, tol: 8), "the upright guide went with the keys");
        Keyboard.Type(VirtualKeyShort.RETURN);                     // a pick, and a mode change that drops it (SHOT-037)
        using (Keyboard.Pressing(VirtualKeyShort.SHIFT)) { Keyboard.Type(VirtualKeyShort.RIGHT); Keyboard.Type(VirtualKeyShort.DOWN); }
        Assert.IsTrue(Host.Until(() => Picking(w), 2000), "a pick is on");
        Keyboard.Type(VirtualKeyShort.KEY_F);
        OnlyOn(w, "shot.mode.full", "F in the middle of a pick");
        Keyboard.Type(VirtualKeyShort.KEY_R);
        OnlyOn(w, "shot.mode.rect", "R");
        Assert.IsTrue(Host.Until(() => !Picking(w), 2000), "the mode change dropped the pick");
        Thread.Sleep(200);
        Assert.AreEqual(0, ShotApp.Off(new Rectangle(gx + 1, s.Y + 401, 8, 8), dim: true, tol: 2), "the dropped pick is dimmed again");
        using (Keyboard.Pressing(VirtualKeyShort.SHIFT)) { Keyboard.Type(VirtualKeyShort.LEFT); Keyboard.Type(VirtualKeyShort.UP); }   // back where the pick began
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
        Keyboard.Type(VirtualKeyShort.SPACE);                      // Space is Enter's twin
        app.Gone("Space after Enter");
        ShotApp.SameAsFrame(app.Saved(), want);
        app.Says("(rect, keyboard)", "the mode and how");
    }

    [TestMethod]
    public void The_right_button_drops_a_drag_and_with_no_drag_it_closes()
    {
        using var app = new ShotApp("shot-right");
        var s = app.Screen;
        ShotApp.MoveTo(new Point(s.X + 700, s.Y + 500));
        var w = app.Open();
        DragTo(new Point(s.X + 400, s.Y + 400), new Point(s.X + 640, s.Y + 560));
        Assert.IsTrue(w.FindFirstDescendant(cf => cf.ByAutomationId("shot.size")) != null, "a pick is on");
        Rectangle bar = BarOf(w, Win32.GetDpiForWindow(app.Shown()) / 96.0), hint = ShotApp.El(w, "shot.hint").BoundingRectangle;
        Mouse.Down(MouseButton.Right);
        Assert.IsTrue(Host.Until(() => !Picking(w), 2000), "the press drops the pick, before the button is let go");
        Mouse.Up(MouseButton.Right);
        Thread.Sleep(300);
        Assert.AreNotEqual(IntPtr.Zero, app.Shown(), "the right button in a drag leaves the overlay up");
        Assert.IsNull(w.FindFirstDescendant(cf => cf.ByControlType(ControlType.Menu)), "no menu opens");
        Assert.IsTrue(ShotApp.Off(bar, dim: true, tol: 2) > bar.Width * bar.Height / 2 && ShotApp.Off(hint, dim: true, tol: 2) > 0, "the bar and the hint are back");
        Mouse.Up(MouseButton.Left);
        Thread.Sleep(300);
        Assert.AreNotEqual(IntPtr.Zero, app.Shown(), "letting go of the dropped drag takes nothing");
        Assert.AreEqual(0, ShotApp.Off(new Rectangle(s.X + 420, s.Y + 420, 150, 100), dim: true, tol: 2), "the dropped pick is dimmed again");
        Assert.AreEqual(0, Directory.GetFiles(app.Out).Length, "nothing was saved");
        DragTo(new Point(s.X + 420, s.Y + 420), new Point(s.X + 600, s.Y + 520));
        Mouse.Up(MouseButton.Left);
        app.Gone("the next drag");                                 // still captures (SHOT-053)
        using (var bmp = new Bitmap(app.Saved())) Assert.IsTrue(Math.Abs(bmp.Width - 180) <= 1 && Math.Abs(bmp.Height - 100) <= 1, $"the next drag took {bmp.Width}x{bmp.Height}");

        // Every way out is one cancel, Esc in the middle of a drag too (SHOT-046, 057).
        int Cancels() => Regex.Matches(app.Log, @": cancelled \(").Count;
        Assert.AreEqual(0, Cancels(), "nothing was cancelled so far");
        foreach (var (why, act) in new (string, Action<AutomationElement>)[]
        {
            ("right-click", _ => Mouse.Click(MouseButton.Right)),
            ("Esc", _ => { Keyboard.Type(VirtualKeyShort.ESCAPE); Keyboard.Type(VirtualKeyShort.ESCAPE); }),
            ("the close button", o => Mouse.Click(Mid(ShotApp.El(o, "shot.close")))),
            ("Esc", _ => { DragTo(new Point(s.X + 400, s.Y + 400), new Point(s.X + 640, s.Y + 560)); Keyboard.Type(VirtualKeyShort.ESCAPE); }),
        })
        {
            int before = Cancels();
            ShotApp.MoveTo(new Point(s.X + 1500, s.Y + 700));
            w = app.Open();
            app.ClickAway(s.X + 1500, s.Y + 700);
            act(w);
            app.Gone(why);
            Mouse.Up(MouseButton.Left);
            app.Says($"cancelled ({why})", "the feature hears why");
            Thread.Sleep(400);
            Assert.AreEqual(before + 1, Cancels(), $"{why} is said once");
        }
        Assert.AreEqual(1, Directory.GetFiles(app.Out).Length, "a cancel saves nothing");
    }

    [TestMethod]
    public void Alt_F4_is_one_cancel_and_the_next_capture_still_comes_up()
    {
        using var app = new ShotApp("shot-altf4");
        var s = app.Screen;
        ShotApp.MoveTo(new Point(s.X + 700, s.Y + 500));
        app.Open();
        var h = app.Shown();
        app.ClickAway(s.X + 700, s.Y + 500);
        using (Keyboard.Pressing(VirtualKeyShort.ALT)) Keyboard.Type(VirtualKeyShort.F4);
        app.Gone("Alt+F4");
        app.Says("cancelled (Alt+F4)", "the feature hears why");
        app.Open();                                                // it was the window's end: every later press went to Windows' own snip
        Assert.AreEqual(h, app.Shown(), "the ready-made window was kept");
        app.ClickAway(s.X + 700, s.Y + 500);
        Keyboard.Type(VirtualKeyShort.ESCAPE);
        app.Gone("Esc after it");
    }

    [TestMethod]
    public void The_bar_is_not_the_picture_Record_and_Copy_text_say_why_they_cannot_and_Tab_walks_the_buttons()
    {
        using var app = new ShotApp("shot-bar", off: "screenrec");     // the tray switch of Screen recording is off
        var s = app.Screen;
        ShotApp.MoveTo(new Point(s.X + 700, s.Y + 600));
        var w = app.Open();
        // Top centre, 16 px down, and every button says what it is and its key (SHOT-038).
        double k = Win32.GetDpiForWindow(app.Shown()) / 96.0;
        var bar = BarOf(w, k);
        Assert.IsTrue(Math.Abs(bar.Y - s.Y - 16 * k) <= 1 && Math.Abs(bar.X + bar.Width / 2.0 - s.X - s.Width / 2.0) <= 1.5, $"the bar is at {bar} on {s}");
        Assert.AreEqual("Screenshot mode", Text(w, "shot.bar"));
        foreach (var (id, tip) in new[] { ("shot.mode.rect", "Rectangle (R)"), ("shot.mode.window", "Window (W)"), ("shot.mode.full", "Full screen (F)"), ("shot.close", "Cancel (Esc)") })
            Assert.AreEqual(tip, Tip(w, id));
        StringAssert.StartsWith(Tip(w, "shot.record"), "Recording is unavailable: ");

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
        Keyboard.Type(VirtualKeyShort.KEY_W);
        Hint(w, "Click a window to capture it \u00B7 Esc to cancel", "the next key takes the reason away");
        Mouse.Click(Mid(ShotApp.El(w, "shot.record")));
        Assert.IsTrue(Host.Until(() => Text(w, "shot.hint").StartsWith("Recording is unavailable: ", StringComparison.Ordinal), 2000), "a click on Record says why: " + Text(w, "shot.hint"));
        Assert.IsFalse(Pressed(w, "shot.record"), "Record is still not on");
        ShotApp.MoveTo(new Point(s.X + 700, s.Y + 600));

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
        // Space and Enter on a focused button press it and take nothing (SHOT-044).
        void On(string id, VirtualKeyShort key) { ShotApp.El(w, id).Focus(); Thread.Sleep(120); Keyboard.Type(key); OnlyOn(w, id, key + " on it"); }
        On("shot.mode.window", VirtualKeyShort.SPACE); On("shot.mode.full", VirtualKeyShort.RETURN);
        On("shot.mode.rect", VirtualKeyShort.SPACE); On("shot.mode.window", VirtualKeyShort.RETURN);
        Thread.Sleep(300);
        Assert.AreNotEqual(IntPtr.Zero, app.Shown(), "a key on a button took something");
        Assert.AreEqual(0, Directory.GetFiles(app.Out).Length, "nothing was saved");
        ShotApp.El(w, "shot.close").Focus(); Thread.Sleep(120);
        Keyboard.Type(VirtualKeyShort.RETURN);                     // Enter on the focused X is the X's, not a pick
        app.Gone("Enter on the X");
        app.Says("cancelled (the close button)", "the feature hears why");
    }

    [TestMethod]
    public void Copy_text_that_is_not_there_says_why_and_the_other_modes_go_on()
    {
        const string why = "Copy text is unavailable: Windows has no text reader for this language";
        using var app = new ShotApp("shot-notext", env: new Dictionary<string, string> { ["MANTLE_SHOT_TEST_NOTEXT"] = "1" });
        var s = app.Screen;
        ShotApp.MoveTo(new Point(s.X + 700, s.Y + 600));
        var w = app.Open();
        app.ClickAway(s.X + 700, s.Y + 600);
        Assert.AreEqual(why, Tip(w, "shot.mode.text"), "a screen reader is told why");
        Assert.AreEqual(why, Hover(w, "shot.mode.text"), "the tooltip says why (SHOT-031)");
        Thread.Sleep(300);
        Host.Screenshot("shot-tooltip-dark");
        Keyboard.Type(VirtualKeyShort.KEY_T);
        Hint(w, why, "T");
        OnlyOn(w, "shot.mode.rect", "T changes nothing");
        Keyboard.Type(VirtualKeyShort.KEY_W);
        Hint(w, "Click a window to capture it \u00B7 Esc to cancel", "another mode takes the reason away");
        Mouse.Click(Mid(ShotApp.El(w, "shot.mode.text")));
        Hint(w, why, "a click on Copy text");
        OnlyOn(w, "shot.mode.window", "the click changes nothing");
        Thread.Sleep(300);
        Host.Screenshot("shot-notext-dark");
        Keyboard.Type(VirtualKeyShort.KEY_R);
        ShotApp.El(w, "shot.mode.text").Focus(); Thread.Sleep(120);
        Assert.AreEqual("shot.mode.text", Host.Uia.FocusedElement()?.Properties.AutomationId.ValueOrDefault, "the button takes the keyboard");
        Keyboard.Type(VirtualKeyShort.SPACE);
        Hint(w, why, "Space on it");
        OnlyOn(w, "shot.mode.rect", "Space changes nothing");
        DragTo(new Point(s.X + 300, s.Y + 300), new Point(s.X + 500, s.Y + 420));
        var size = Text(w, "shot.size").Split(" \u00D7 ");
        Mouse.Up(MouseButton.Left);
        app.Gone("a drag after it");
        ShotApp.SameAsFrame(app.Saved(), new Rectangle(s.X + 300, s.Y + 300, int.Parse(size[0]), int.Parse(size[1])));
    }

    /// Pixels of this place on the screen that pass.
    static int Count(Rectangle r, Func<byte, byte, byte, bool> bgr)
    {
        var p = Win32.Grab(r.X, r.Y, r.Width, r.Height);
        int n = 0;
        for (int i = 0; i + 3 < p.Length; i += 4) if (bgr(p[i], p[i + 1], p[i + 2])) n++;
        return n;
    }

    static int Red(Rectangle r) => Count(r, (b, g, red) => red > g + 60 && red > b + 60);
    static int Amber(Rectangle r) => Count(r, (b, g, red) => red > 150 && red > b + 60 && g > b + 30 && red > g);

    /// The brightest a button's icon and word get (in the dark theme: its ink).
    static int Ink(AutomationElement w, string id)
    {
        var r = ShotApp.El(w, id).BoundingRectangle;
        var p = Win32.Grab(r.X, r.Y, r.Width, r.Height);
        int most = 0;
        for (int i = 0; i + 3 < p.Length; i += 4) most = Math.Max(most, (p[i] + p[i + 1] + p[i + 2]) / 3);
        return most;
    }

    /// SHOT-017, SHOT-018, SHOT-030, SHOT-050 (Copy text needs Windows' own reader on the machine; without it that part is said and left out).
    [TestMethod]
    public void The_lines_go_while_an_area_is_dragged_and_in_Full_screen_whose_ring_is_inside_the_screen()
    {
        using var app = new ShotApp("shot-lines");
        var s = app.Screen;
        ShotApp.MoveTo(new Point(s.X + 700, s.Y + 600));
        var w = app.Open();
        app.ClickAway(s.X + 700, s.Y + 600);
        int Off(int x, int y) => ShotApp.Off(new Rectangle(s.X + x, s.Y + 250, 1, 100), dim: true, tol: 8) + ShotApp.Off(new Rectangle(s.X + 100, s.Y + y, 100, 1), dim: true, tol: 8);
        Assert.IsTrue(Host.Until(() => Off(700, 600) == 200, 2000), $"both lines cross the screen at the pointer: {Off(700, 600)} of 200 pixels");
        DragTo(new Point(s.X + 400, s.Y + 400), new Point(s.X + 800, s.Y + 620));
        Assert.AreEqual(0, Off(800, 620) + Off(400, 400), "pixels of a line still there in a drag");
        Mouse.Down(MouseButton.Right); Mouse.Up(MouseButton.Right); Mouse.Up(MouseButton.Left);
        ShotApp.MoveTo(new Point(s.X + 820, s.Y + 640));
        Assert.IsTrue(Host.Until(() => Off(820, 640) == 200, 2000), "the lines are back after a dropped drag");

        Keyboard.Type(VirtualKeyShort.KEY_F);
        OnlyOn(w, "shot.mode.full", "F");
        var clear = new Rectangle(s.X + 750, s.Y + 560, 160, 160);
        Assert.IsTrue(Host.Until(() => ShotApp.Off(clear, dim: false, tol: 0) == 0, 2000), $"{ShotApp.Off(clear, dim: false, tol: 0)} pixels round the pointer that are not the clear picture: a line or the dim is there");
        Assert.IsFalse(ShotApp.White(ShotApp.One(new Rectangle(s.X, s.Y + 300, 2, 100), "the accent ring")), "the outer ring, on the screen's own edge, is the accent");
        Assert.IsTrue(ShotApp.White(ShotApp.One(new Rectangle(s.X + 2, s.Y + 300, 1, 100), "the white ring", 16)), "the inner ring is white");

        Keyboard.Type(VirtualKeyShort.KEY_T);
        if (!Host.Until(() => Pressed(w, "shot.mode.text"), 2000)) { Console.WriteLine("SHOT-TEXT not here: " + Text(w, "shot.hint")); Keyboard.Type(VirtualKeyShort.ESCAPE); app.Gone("Esc"); return; }
        Assert.AreEqual("Copy text (T)", Tip(w, "shot.mode.text"));
        for (int i = 0; i < 4; i++) Keyboard.Type(VirtualKeyShort.RIGHT);
        int gx = 820 + (int)Math.Round(4 * Win32.GetDpiForWindow(app.Shown()) / 96.0);
        Assert.IsTrue(Host.Until(() => Off(gx, 640) == 200, 2000), "in Copy text the lines go with the keys");
        Keyboard.Type(VirtualKeyShort.RETURN);
        using (Keyboard.Pressing(VirtualKeyShort.SHIFT)) for (int i = 0; i < 6; i++) { Keyboard.Type(VirtualKeyShort.RIGHT); Keyboard.Type(VirtualKeyShort.DOWN); }
        Assert.IsTrue(Host.Until(() => Picking(w), 2000), "a pick by the keys in Copy text");
        Keyboard.Type(VirtualKeyShort.RETURN);
        app.Gone("Enter in Copy text");
        Assert.AreEqual(0, Directory.GetFiles(app.Out).Length, "Copy text saves no picture");
    }

    /// SHOT-045, SHOT-066, SHOT-067, SHOT-069.
    [TestMethod]
    public void Record_is_red_in_its_button_round_the_screen_and_by_the_size()
    {
        using var app = new ShotApp("shot-red", env: new Dictionary<string, string> { ["MANTLE_SHOT_TEST_RECORDER"] = "1" });
        var s = app.Screen;
        ShotApp.MoveTo(new Point(s.X + 700, s.Y + 600));
        var w = app.Open();
        app.ClickAway(s.X + 700, s.Y + 600);
        double k = Win32.GetDpiForWindow(app.Shown()) / 96.0;

        // a button under the pointer, and a pressed one, each has its own ground
        var b = ShotApp.El(w, "shot.mode.full").BoundingRectangle;
        var ground = new Rectangle(b.X + (int)(5 * k), b.Y + b.Height / 2, 2, 2);
        (byte, byte, byte) At() => ShotApp.Px(ground.X, ground.Y);
        var rest = At();
        ShotApp.MoveTo(Mid(ShotApp.El(w, "shot.mode.full")));
        Assert.IsTrue(Host.Until(() => At() != rest, 2000), "the button under the pointer looks as it did");
        Thread.Sleep(200);
        var over = At();
        Mouse.Down(MouseButton.Left);
        bool down = Host.Until(() => At() != over, 2000);
        ShotApp.MoveTo(new Point(s.X + 700, s.Y + 600)); Mouse.Up(MouseButton.Left);
        Assert.IsTrue(down, "a pressed button looks like one that is only under the pointer");

        Keyboard.Type(VirtualKeyShort.KEY_F);
        OnlyOn(w, "shot.mode.full", "F");
        var button = ShotApp.El(w, "shot.record").BoundingRectangle;
        // The dot stands 14 to 7 left of the number. With Record off the pill ends 12 left of it, so there the same place shows
        // the picture, which is red itself: "no red before" was never true of it. What is ground is read inside the pill.
        Rectangle Left(int from, int wide) { var z = ShotApp.El(w, "shot.size").BoundingRectangle; return new Rectangle(z.X - (int)(from * k), z.Y, (int)(wide * k), z.Height); }
        int Dot() => Red(Left(15, 9));
        int Inside() => Red(Left(9, 8));       // the pill's own ground with Record off
        int Beside() => Red(Left(20, 4));      // and with Record on: the pill has grown to hold the dot
        Thread.Sleep(250);
        int no = Red(button), noDot = Dot();
        Assert.IsTrue(Inside() <= 2, $"red by the size with Record off: {Inside()} pixels");
        Keyboard.Type(VirtualKeyShort.KEY_V);
        Assert.IsTrue(Host.Until(() => Red(button) >= no + 20, 2000), $"Record's dot is not red: {no} red pixels before, {Red(button)} now");
        Assert.IsTrue(Host.Until(() => Dot() >= 20 && Beside() <= 2, 2000), $"no red dot in the pill by the size: {Dot()} red pixels where it belongs, {Beside()} left of it");
        Host.Screenshot("shot-record-full-dark");
        var ring = ShotApp.One(new Rectangle(s.X, s.Y + 300, 2, 100), "the ring on the screen's edge");
        Assert.IsTrue(ring.R > ring.G + 60 && ring.R > ring.B + 60, $"the ring inside the screen's edge is red: B{ring.B} G{ring.G} R{ring.R}");
        Assert.IsTrue(ShotApp.White(ShotApp.One(new Rectangle(s.X + 2, s.Y + 300, 1, 100), "the white ring", 16)), "with the white one inside it");
        Keyboard.Type(VirtualKeyShort.KEY_V);
        Assert.IsTrue(Host.Until(() => Red(button) <= no + 4 && Math.Abs(Dot() - noDot) <= 4 && Inside() <= 2, 2000), $"with Record off it is not as before: the button {no} and {Red(button)}, the dot's place {noDot} and {Dot()}, by the size {Inside()}");
        ring = ShotApp.One(new Rectangle(s.X, s.Y + 300, 2, 100), "the ring with Record off");
        Assert.IsFalse(ring.R > ring.G + 60 && ring.R > ring.B + 60, "the ring is still red with Record off");
        Keyboard.Type(VirtualKeyShort.ESCAPE);
        app.Gone("Esc");
    }

    /// SHOT-031, SHOT-032, SHOT-071, SHOT-074: a button that cannot work is fainter, under the pointer too, and the reason is in the warning's colour.
    [TestMethod]
    public void A_button_that_cannot_work_is_faint_and_its_reason_is_in_the_warnings_colour()
    {
        using var app = new ShotApp("shot-faint", env: new Dictionary<string, string> { ["MANTLE_SHOT_TEST_NOTEXT"] = "1" }, off: "screenrec");
        var s = app.Screen;
        ShotApp.MoveTo(new Point(s.X + 700, s.Y + 600));
        var w = app.Open();
        app.ClickAway(s.X + 700, s.Y + 600);
        Thread.Sleep(250);
        // the hint's pill is 72 down and at least 28 high, its words in the middle of it
        var words = ShotApp.El(w, "shot.hint").BoundingRectangle;
        Assert.AreEqual(72 + 14, (words.Top + words.Height / 2.0 - s.Y) / (Win32.GetDpiForWindow(app.Shown()) / 96.0), 3, "how far down the hint is");
        int works = Ink(w, "shot.mode.window");
        foreach (var id in new[] { "shot.mode.text", "shot.record" })
        {
            Assert.IsTrue(Ink(w, id) < works - 15, $"{id} is as bright ({Ink(w, id)}) as a button that works ({works})");
            ShotApp.MoveTo(Mid(ShotApp.El(w, id)));
            Thread.Sleep(250);
            Assert.IsTrue(Ink(w, id) < works - 15, $"{id} under the pointer is as bright ({Ink(w, id)}) as a button that works ({works})");
        }
        ShotApp.MoveTo(new Point(s.X + 700, s.Y + 600));
        foreach (var (key, start) in new[] { (VirtualKeyShort.KEY_T, "Copy text is unavailable: "), (VirtualKeyShort.KEY_V, "Recording is unavailable: ") })
        {
            Keyboard.Type(VirtualKeyShort.KEY_R);
            Hint(w, "Drag to capture an area \u00B7 Esc to cancel", "Rectangle");
            Thread.Sleep(150);
            int plain = Amber(ShotApp.El(w, "shot.hint").BoundingRectangle);
            Keyboard.Type(key);
            Assert.IsTrue(Host.Until(() => Text(w, "shot.hint").StartsWith(start, StringComparison.Ordinal), 2000), Text(w, "shot.hint"));
            Assert.IsTrue(Host.Until(() => Amber(ShotApp.El(w, "shot.hint").BoundingRectangle) >= plain + 40, 2000), $"the reason is not in the warning's colour: {plain} such pixels in a plain hint, {Amber(ShotApp.El(w, "shot.hint").BoundingRectangle)} now");
        }
        Keyboard.Type(VirtualKeyShort.ESCAPE);
        app.Gone("Esc");
    }

    [TestMethod]
    public void A_screen_without_a_picture_says_so_and_Esc_closes_it()
    {
        using var app = new ShotApp("shot-failed", env: new Dictionary<string, string> { ["MANTLE_SHOT_TEST_NOPICTURE"] = "1" });
        var s = app.Screen;
        ShotApp.MoveTo(new Point(s.X + 700, s.Y + 700));
        var w = app.Open();
        Assert.AreEqual("Screenshot unavailable", Text(w, "shot.failed"));
        Assert.AreEqual("Mantle could not show the picture of this screen. Press Esc and take the screenshot again.", Text(w, "shot.failed.why"));
        Assert.IsNotNull(w.FindFirstDescendant(cf => cf.ByName("Esc closes this")), "the way out is said");
        Assert.IsTrue(w.FindFirstDescendant(cf => cf.ByAutomationId("shot.bar")) == null && w.FindFirstDescendant(cf => cf.ByAutomationId("shot.hint")) == null, "no bar and no hint with nothing to take");
        Thread.Sleep(250);
        Host.Screenshot("shot-failed-dark");
        app.Says("the frozen frame of this screen could not be decoded", "the reason is told");
        Assert.IsFalse(app.Log.Contains(".gone", StringComparison.Ordinal), "no path in the log");
        DragTo(new Point(s.X + 300, s.Y + 300), new Point(s.X + 500, s.Y + 420));   // there is nothing to take
        Mouse.Up(MouseButton.Left);
        Thread.Sleep(300);
        Assert.AreNotEqual(IntPtr.Zero, app.Shown(), "a drag over a screen with no picture took something");
        DragTo(Mid(ShotApp.El(w, "shot.failed")), new Point(s.X + 500, s.Y + 420));
        Mouse.Up(MouseButton.Left);
        foreach (var key in new[] { VirtualKeyShort.KEY_F, VirtualKeyShort.KEY_W, VirtualKeyShort.KEY_V, VirtualKeyShort.RIGHT, VirtualKeyShort.SPACE, VirtualKeyShort.RETURN }) Keyboard.Type(key);
        Thread.Sleep(300);
        Assert.AreNotEqual(IntPtr.Zero, app.Shown(), "a press on the panel or a key took something");
        Assert.IsNull(w.FindFirstDescendant(cf => cf.ByAutomationId("shot.bar")), "still no bar");
        Assert.AreEqual(0, Directory.GetFiles(app.Out).Length, "nothing was saved");
        Assert.AreEqual(ShotApp.Arrow, Over(new Point(s.X + 400, s.Y + 700)), "the arrow over the dimmed picture");
        Assert.AreEqual(ShotApp.Arrow, Over(Mid(ShotApp.El(w, "shot.failed"))), "the arrow over the panel");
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
        ShotApp.MoveTo(new Point(s.X + 900, s.Y + 700));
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
