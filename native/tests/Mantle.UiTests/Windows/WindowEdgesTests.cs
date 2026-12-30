using System.Drawing;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Clips;
using Mantle.UiTests.Files;
using Mantle.UiTests.Player;
using Mantle.UiTests.Screenshot;
using Mantle.UiTests.Settings;
using Mantle.UiTests.TaskManager;
using Mantle.UiTests.Wallpapers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests;

/// <summary>Every big window is made larger and smaller by its edges and corners, with the pointer's arrows for it (WindowEdges.cs):
/// only the sides that were taken move, it stops at the smallest size, the size is there again after closing, a window that fills
/// the screen has no edges, and what sits near an edge can still be clicked. The real mouse, on the runner's screen.</summary>
[TestClass]
public class WindowEdgesTests : ClipsKit
{
    const int ArrowNwse = 32642, ArrowWe = 32644, ArrowNs = 32645;

    [StructLayout(LayoutKind.Sequential)] struct CursorInfo { public int size, flags; public IntPtr cursor; public int x, y; }
    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CursorInfo i);
    [DllImport("user32.dll", EntryPoint = "LoadCursorW")] static extern IntPtr LoadCursor(IntPtr inst, IntPtr id);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int c, uint flags);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] static extern bool Ask(uint what, uint n, out int on, uint how);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] static extern bool Tell(uint what, uint n, IntPtr p, uint how);

    // A build runner shows an outline while a window is sized; a person's Windows shows the window. The tests size it as a person's does.
    static int _wasFull;
    [TestInitialize] public void WholeWindows() { Host.Guard(); Ask(0x26, 0, out _wasFull, 0); Tell(0x25, 1, IntPtr.Zero, 0); }
    [TestCleanup] public void AsItWas() => Tell(0x25, (uint)_wasFull, IntPtr.Zero, 0);

    /// One window: what it is called in the pictures, its smallest size (DIP), and how it is reached, closed and opened again.
    sealed record One(string Name, int MinW, int MinH, Func<IntPtr> Hwnd, Func<string, AutomationElement> El, string Close, string? Max, Action Open, Func<string> Log, bool Remembers = true);

    static double _s = 1;
    static int Px(double dip) => (int)Math.Round(dip * _s);
    static Rectangle At(IntPtr h) => ShotApp.RectOf(h);

    static void Is(Rectangle want, Rectangle got, string what) =>
        Assert.IsTrue(Math.Abs(want.Left - got.Left) <= 2 && Math.Abs(want.Top - got.Top) <= 2 && Math.Abs(want.Right - got.Right) <= 2 && Math.Abs(want.Bottom - got.Bottom) <= 2,
            $"{what}: wanted {want}, got {got}");

    static bool Arrow(int id)
    {
        var i = new CursorInfo { size = Marshal.SizeOf<CursorInfo>() };
        return GetCursorInfo(ref i) && i.cursor == LoadCursor(IntPtr.Zero, id);
    }

    /// Takes hold there, pulls by (dx, dy), lets go; the pointer must have shown the arrow for it.
    static void Pull(string what, Point from, int dx, int dy, int arrow)
    {
        FilesRun.MoveTo(from);
        bool shown = arrow == 0 || Host.Until(() => Arrow(arrow), 1500, 30);
        Mouse.Down(MouseButton.Left);
        try { FilesRun.MoveTo(new Point(from.X + dx, from.Y + dy), 14); Thread.Sleep(120); } finally { Mouse.Up(MouseButton.Left); }
        Assert.IsTrue(shown, what + ": the pointer did not turn into the arrow for it");
    }

    /// The window is drawn while it is sized: no moment of a slow pull at the corner shows a bare white band along the edge that moves.
    static void Drawn(One o, IntPtr h)
    {
        var a = At(h);
        var from = new Point(a.Right - 3, a.Bottom - 3);
        FilesRun.MoveTo(from);
        Thread.Sleep(150);
        double worst = 0; int sizes = 0, w = a.Width;
        Mouse.Down(MouseButton.Left);
        try
        {
            for (int i = 1; i <= 24; i++)
            {
                FilesRun.MoveTo(new Point(from.X + i * 6, from.Y + i * 4), 1);
                Thread.Sleep(16);
                var n = At(h);
                if (n.Width != w) { sizes++; w = n.Width; }
                var strip = Win32.Grab(n.Right - 60, n.Top + 60, 48, n.Height - 80);
                int white = 0;
                for (int k = 0; k + 3 < strip.Length; k += 4) if (strip[k] == 255 && strip[k + 1] == 255 && strip[k + 2] == 255) white++;
                worst = Math.Max(worst, white / (strip.Length / 4.0));
                if (i == 12) Host.Screenshot("edges-" + o.Name + "-while-sizing");
            }
        }
        finally { Mouse.Up(MouseButton.Left); }
        Console.WriteLine($"{o.Name}, while it is sized: {sizes} sizes seen, at most {worst:P0} white along the edge");
        string said = string.Join("; ", o.Log().Split('\n').Where(x => x.Contains("edges")).TakeLast(6).Select(x => x.Trim()));
        if (said != "") Console.WriteLine(o.Name + ", its log on the edges: " + said);
        Is(Rectangle.FromLTRB(a.Left, a.Top, a.Right + 24 * 6, a.Bottom + 24 * 4), At(h), $"{o.Name}, after a slow pull at the corner ({sizes} widths seen on the way; log: {said})");
        Assert.IsTrue(sizes >= 6, $"{o.Name}: the window was not drawn while it was sized ({sizes} sizes seen)");
        Assert.IsTrue(worst < .9, $"{o.Name}: a bare white band along the edge while it is sized ({worst:P0})");
        Thread.Sleep(300);
    }

    void Walk(One o)
    {
        IntPtr h = o.Hwnd();
        _s = Win32.GetDpiForWindow(h) / 96.0;
        Thread.Sleep(700);                                                 // the open motion ends
        SetWindowPos(h, IntPtr.Zero, 120, 80, Px(o.MinW + 160), Px(o.MinH + 120), 0x0014);   // no z-order, no activation
        Thread.Sleep(500);
        var a = At(h);
        Is(new Rectangle(120, 80, Px(o.MinW + 160), Px(o.MinH + 120)), a, o.Name + " at the start");

        Drawn(o, h);
        SetWindowPos(h, IntPtr.Zero, a.X, a.Y, a.Width, a.Height, 0x0014);
        Thread.Sleep(400);

        // the bottom right corner, out
        Pull(o.Name + ", the bottom right corner", new Point(a.Right - 3, a.Bottom - 3), 90, 70, ArrowNwse);
        Thread.Sleep(200);
        var b = At(h);
        var soon = Win32.Grab(b.X, b.Y, b.Width, b.Height);
        Host.Screenshot("edges-" + o.Name + "-larger");
        Is(Rectangle.FromLTRB(a.Left, a.Top, a.Right + 90, a.Bottom + 70), b, o.Name + ", its bottom right corner pulled out");
        Thread.Sleep(1200);
        Whole(o.Name, soon, Win32.Grab(b.X, b.Y, b.Width, b.Height), b.Width, b.Height);

        // the left edge, in; the top edge, down
        Pull(o.Name + ", the left edge", new Point(b.Left + 2, b.Top + b.Height / 2), 60, 25, ArrowWe);
        Thread.Sleep(200);
        var c = At(h);
        Is(Rectangle.FromLTRB(b.Left + 60, b.Top, b.Right, b.Bottom), c, o.Name + ", its left edge pushed in");
        Pull(o.Name + ", the top edge", new Point(c.Left + c.Width / 2, c.Top + 2), 25, 50, ArrowNs);
        Thread.Sleep(200);
        var d = At(h);
        Is(Rectangle.FromLTRB(c.Left, c.Top + 50, c.Right, c.Bottom), d, o.Name + ", its top edge pulled down");

        // far in: it stops at the smallest size and is not pushed along
        Pull(o.Name + ", far in", new Point(d.Right - 3, d.Bottom - 3), -(d.Width - 60), -(d.Height - 60), ArrowNwse);
        Thread.Sleep(300);
        var e = At(h);
        Is(new Rectangle(d.X, d.Y, Px(o.MinW), Px(o.MinH)), e, o.Name + " at its smallest");
        Host.Screenshot("edges-" + o.Name + "-smallest");

        // a size of its own, closed by a click in the middle of Close, and opened again
        Pull(o.Name + ", out again", new Point(e.Right - 3, e.Bottom - 3), 110, 80, ArrowNwse);
        Thread.Sleep(1200);                                                // the place is kept half a second after the last change
        var kept = At(h);
        Is(Rectangle.FromLTRB(e.Left, e.Top, e.Right + 110, e.Bottom + 80), kept, o.Name + " pulled out again");
        Reachable(o, h, false);
        Reachable(o, h, true);
        Mouse.Click(Middle(o.El(o.Close)));
        Assert.IsTrue(Host.Until(() => !Win32.IsWindowVisible(h), 5000), o.Name + ": a click in the middle of Close did not close it");
        o.Open();
        Thread.Sleep(900);
        h = o.Hwnd();
        if (o.Remembers) Is(kept, At(h), o.Name + " opened again");

        // it fills the screen: no edges
        if (o.Max != null) Mouse.Click(Middle(o.El(o.Max)));
        else { var r = At(h); Mouse.DoubleClick(new Point(r.X + Px(130), r.Y + Px(28))); }
        var before = At(h);
        Assert.IsTrue(Host.Until(() => At(h).Width > before.Width + 200, 4000), o.Name + " did not fill the screen");
        Thread.Sleep(500);
        var full = At(h);
        foreach (var from in new[] { new Point(full.Right - 3, full.Bottom - 3), new Point(full.Left + 2, full.Top + full.Height / 2) })
        {
            FilesRun.MoveTo(from);
            Thread.Sleep(150);
            Assert.IsFalse(Arrow(ArrowNwse) || Arrow(ArrowWe), o.Name + ": it fills the screen, and an edge still shows an arrow");
        }
        Pull(o.Name + ", full", new Point(full.Right - 3, full.Bottom - 3), -120, -90, 0);
        Thread.Sleep(300);
        Assert.AreEqual(full, At(h), o.Name + ": it fills the screen, and an edge still changed its size");

        // and back: the edges are there again
        if (o.Max != null) Mouse.Click(Middle(o.El(o.Max)));
        else Mouse.DoubleClick(new Point(full.X + Px(130), full.Y + Px(28)));
        Assert.IsTrue(Host.Until(() => At(h).Width < full.Width - 200, 4000), o.Name + " did not come back from filling the screen");
        Thread.Sleep(500);
        var back = At(h);
        Pull(o.Name + ", back from filling the screen", new Point(back.Right - 3, back.Bottom - 3), 40, 30, ArrowNwse);
        Thread.Sleep(300);
        Is(Rectangle.FromLTRB(back.Left, back.Top, back.Right + 40, back.Bottom + 30), At(h), o.Name + ", sized after filling the screen");
        Said(o);
    }

    static void Said(One o) => Assert.IsFalse(o.Log().Contains("has no smallest size"), o.Name + ": Windows refused the smallest size (see the log)");

    static Point Middle(AutomationElement e) { var r = e.BoundingRectangle; return new Point(r.X + r.Width / 2, r.Y + r.Height / 2); }

    /// No button and no scroll bar has its middle in the band that belongs to the edges. A list goes on under the window's bottom,
    /// so what the bottom cuts off counts only once the lists are at their end: then nothing may be left under the band.
    static void Reachable(One o, IntPtr h, bool atTheEnd)
    {
        if (atTheEnd)
        {
            foreach (var e in Host.Uia.FromHandle(h).FindAllDescendants(c => c.ByControlType(ControlType.Pane).Or(c.ByControlType(ControlType.List))))
                try { if (Goes(e)) e.Patterns.Scroll.Pattern.SetScrollPercent(-1, 100); }
                catch (Exception x) when (BarApp.Gone(x) || x is InvalidOperationException or COMException) { }
            Thread.Sleep(600);
            Host.Screenshot("edges-" + o.Name + "-lists-at-their-end");
        }
        var w = At(h);
        var free = Rectangle.Inflate(w, -Px(5), -Px(5));
        var bad = new List<string>();
        foreach (var e in Host.Uia.FromHandle(h).FindAllDescendants(c => c.ByControlType(ControlType.Button).Or(c.ByControlType(ControlType.ScrollBar))))
            try
            {
                var r = e.BoundingRectangle;
                if (r.Width < 1 || r.Height < 1 || e.Properties.IsOffscreen.ValueOrDefault) continue;
                var m = Middle(e);
                if (w.Contains(m) && !free.Contains(m) && !(r.Bottom >= w.Bottom - 1 && More(e))) bad.Add($"{e.Properties.AutomationId.ValueOrDefault} {r}");
            }
            catch (Exception x) when (BarApp.Gone(x)) { }
        Assert.AreEqual("", string.Join("; ", bad), $"{o.Name}: these lie under the edges of {w}{(atTheEnd ? ", the lists at their end" : "")}");
    }

    static bool Goes(AutomationElement e) => e.Patterns.Scroll.PatternOrDefault is { } s && s.VerticallyScrollable.ValueOrDefault;

    /// It stands in a list that can still go further down.
    static bool More(AutomationElement e)
    {
        for (var up = e.Parent; up != null; up = up.Parent)
            if (Goes(up) && up.Patterns.Scroll.Pattern.VerticalScrollPercent.ValueOrDefault < 99.5) return true;
        return false;
    }

    /// The picture 200 ms after the drag has no bare band along the edges that grew: it is not one flat white or black, and it is
    /// what the window still looks like a second later.
    static void Whole(string name, byte[] soon, byte[] later, int w, int h)
    {
        void Band(string which, int x0, int y0, int x1, int y1)
        {
            int n = 0, white = 0, black = 0, other = 0;
            for (int y = y0; y < y1; y += 2)
                for (int x = x0; x < x1; x += 2)
                {
                    int i = (y * w + x) * 4;
                    n++;
                    if (soon[i] == 255 && soon[i + 1] == 255 && soon[i + 2] == 255) white++;
                    if (soon[i] == 0 && soon[i + 1] == 0 && soon[i + 2] == 0) black++;
                    if (Math.Abs(soon[i] - later[i]) + Math.Abs(soon[i + 1] - later[i + 1]) + Math.Abs(soon[i + 2] - later[i + 2]) > 60) other++;
                }
            Console.WriteLine($"{name}, the {which} band: {n} points, {white} white, {black} black, {other} changed later");
            Assert.IsTrue(white < n * .9 && black < n * .9, $"{name}: a bare band along the {which} edge after the drag ({white} white and {black} black of {n})");
            Assert.IsTrue(other < n * .15, $"{name}: the {which} edge was not drawn yet 200 ms after the drag ({other} of {n} points changed later)");
        }
        Band("right", w - 60, 60, w - 12, h - 20);
        Band("bottom", 20, h - 50, w - 20, h - 12);
    }

    [TestMethod]
    public void Files_is_sized_by_its_edges()
    {
        using var r = new FilesRun("edges", make: f => { for (int i = 1; i <= 40; i++) f.File($"item {i:00}.txt"); });
        Walk(new One("files", 560, 380, () => r.Hwnd, id => r.El(id), "files-close", "files-max", r.Open, r.AppLog));
    }

    [TestMethod]
    public void Settings_is_sized_by_its_edges()
    {
        using var k = new SettingsRig("settings-edges", "dark");
        k.Open();
        Walk(new One("settings", 760, 520, () => k.Hwnd, id => k.El(id), "settings.close", null, k.Open, () => k.Log));
    }

    [TestMethod]
    public void Task_Manager_is_sized_by_its_edges()
    {
        using var r = new TaskRun("edges", "dark");
        Walk(new One("taskmgr", 560, 420, () => r.Hwnd, id => r.El(id), "taskmgr.close", "taskmgr.maximise", r.Open, r.Log));
    }

    [TestMethod]
    public void Wallpapers_is_sized_by_its_edges()
    {
        using var r = new WallsWindow("edges", items: WallsWindow.Pictures(6));
        r.Up.LayerAway();
        Walk(new One("wallpapers", 760, 480, () => r.Hwnd, id => r.El(id), "walls.close", "walls.maximise", r.Open, () => r.Up.Log));
    }

    [TestMethod]
    public void The_clips_gallery_is_sized_by_its_edges()
    {
        AddUsual();
        using BarApp app = Launch("clips-edges");
        OpenGallery(app);
        Walk(new One("clips", 640, 420, () => Handle(app, GalleryTitle), id => Need(app, GalleryTitle, id), "clips.gal.close", "clips.gal.max", () => OpenGallery(app), () => AppLog.Of(app), Remembers: false));
    }

    [TestMethod]
    public void The_player_is_sized_by_its_edges_but_not_the_small_one_and_not_on_the_full_screen()
    {
        string film = "";
        using var r = new PlayerRun("edges", x => film = x.Film("harbour.mp4"));
        r.Open(film);
        var o = new One("player", 420, 300, () => r.Hwnd, id => r.El(id), "player.close", "player.maximize", () => r.Open(film), r.Log);
        Walk(o);

        // the small player: by its edge it is moved, never sized
        Assert.IsTrue(Host.Until(() => At(r.Hwnd).Width < Px(420 + 300), 4000), "the player did not come back from filling the screen");
        r.Key(VirtualKeyShort.KEY_M, VirtualKeyShort.CONTROL);
        Assert.IsTrue(Host.Until(() => At(r.Hwnd).Width < Px(420), 4000), "the small player is no smaller than the window's smallest size: " + At(r.Hwnd));
        Thread.Sleep(500);
        var mini = At(r.Hwnd);
        Pull("the small player", new Point(mini.Left + 2, mini.Top + mini.Height / 2), -60, -40, 0);
        Thread.Sleep(300);
        Assert.AreEqual(mini.Size, At(r.Hwnd).Size, "an edge changed the small player's size");
        r.Key(VirtualKeyShort.KEY_M, VirtualKeyShort.CONTROL);
        Assert.IsTrue(Host.Until(() => At(r.Hwnd).Width >= Px(420), 4000), "the player did not come back from the small one");

        // the full screen
        r.Key(VirtualKeyShort.KEY_F);
        int wide = GetSystemMetrics(0);
        Assert.IsTrue(Host.Until(() => At(r.Hwnd).Width >= wide, 5000), "the film did not go to the full screen: " + At(r.Hwnd));
        Thread.Sleep(500);
        var full = At(r.Hwnd);
        Pull("the full screen", new Point(full.Left + 1, full.Top + full.Height / 2), 150, 0, 0);
        Thread.Sleep(300);
        Assert.AreEqual(full, At(r.Hwnd), "an edge changed the size of the full screen");
        Said(o);
    }
}
