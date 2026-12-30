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

    void Walk(One o)
    {
        IntPtr h = o.Hwnd();
        _s = Win32.GetDpiForWindow(h) / 96.0;
        Thread.Sleep(700);                                                 // the open motion ends
        SetWindowPos(h, IntPtr.Zero, 120, 80, Px(o.MinW + 160), Px(o.MinH + 120), 0x0014);   // no z-order, no activation
        Thread.Sleep(500);
        var a = At(h);
        Is(new Rectangle(120, 80, Px(o.MinW + 160), Px(o.MinH + 120)), a, o.Name + " at the start");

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
        Reachable(o, h);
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
        Said(o);
    }

    static void Said(One o) => Assert.IsFalse(o.Log().Contains("edges no smallest size"), o.Name + ": Windows refused the smallest size (see the log)");

    static Point Middle(AutomationElement e) { var r = e.BoundingRectangle; return new Point(r.X + r.Width / 2, r.Y + r.Height / 2); }

    /// No button and no scroll bar has its middle in the band that belongs to the edges.
    static void Reachable(One o, IntPtr h)
    {
        var w = At(h);
        var free = Rectangle.Inflate(w, -Px(5), -Px(5));
        var bad = new List<string>();
        foreach (var e in Host.Uia.FromHandle(h).FindAllDescendants(c => c.ByControlType(ControlType.Button).Or(c.ByControlType(ControlType.ScrollBar))))
            try
            {
                var r = e.BoundingRectangle;
                if (r.Width < 1 || r.Height < 1 || e.Properties.IsOffscreen.ValueOrDefault) continue;
                var m = Middle(e);
                if (w.Contains(m) && !free.Contains(m)) bad.Add($"{e.Properties.AutomationId.ValueOrDefault} {r}");
            }
            catch (Exception x) when (BarApp.Gone(x)) { }
        Assert.AreEqual("", string.Join("; ", bad), $"{o.Name}: these lie under the edges of {w}");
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

        // back from filling the screen, then the small player: by its edge it is moved, never sized
        r.Click("player.maximize");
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
