using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Mantle.UiTests.Files;
using Mantle.UiTests.WindowClose;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Wallpapers;

/// <summary>What was looked at by hand in the wallpapers (docs/parity/shell.md WALL-102, WALL-245; apps.md SHOT-419): files dragged in, the window of a quiet run, and the still of a moving GIF.</summary>
[TestClass]
public class WallsHandTests
{
    [TestMethod]
    public void A_picture_and_a_folder_dragged_in_are_added_and_stay_where_they_were()
    {
        string mine = Path.Combine(Path.GetTempPath(), "mantle-walls-drag-" + Guid.NewGuid().ToString("N")[..8]);
        string pic = Path.Combine(mine, "Zephyr hills.png"), late = Path.Combine(mine, "Zephyr lake.png"), page = Path.Combine(mine, "Zephyr page"), index = Path.Combine(page, "index.html");
        Directory.CreateDirectory(page);
        File.WriteAllBytes(pic, WallsWindow.Scene(5));
        File.WriteAllBytes(late, WallsWindow.Scene(6));
        File.WriteAllText(index, "<!doctype html><title>Zephyr page</title><body style=\"background:#406080\">");
        try
        {
            using var w = new WallsWindow("hand-drag", plain: true, items: WallsWindow.Pictures(2));
            w.Until(() => w.Cards().Count == 2, "the two it starts with");
            var b = w.Win.BoundingRectangle;
            var mid = new Point(b.X + b.Width / 2, b.Y + b.Height / 2);
            var off = new Point(b.X - 60 > 60 ? b.X - 60 : 30, Math.Max(20, b.Y - 30));
            Assert.IsFalse(b.Contains(off), $"no place beside the window {b}");
            string[] Drags() => w.Up.Log.Split('\n').Where(l => l.Contains("a drag came in (")).Select(l => l.Trim()).ToArray();
            using (var d = FilesDragSource.Words())
            {
                d.CarryTo(mid);
                w.Until(() => Drags().Length == 1, "words dragged over the window are not in the log");
                StringAssert.Contains(Drags()[0], "(no files; ");
                Assert.IsFalse(Drags()[0].Contains("Zephyr"), "the log says what is carried: " + Drags()[0]);
                Assert.IsFalse(w.Has("walls.drop"), "a drag without files is offered a drop");
                d.Drop();
                Assert.AreEqual(0u, d.Effect, "a drag without files was taken");
            }
            using (var d = FilesDragSource.From(mine, pic, page))
            {
                d.CarryTo(mid);
                w.Until(() => w.Has("walls.drop"), "files over the window: no card says where they go");
                Assert.AreEqual("Drop to add to your library", w.Text("walls.drop"));
                Assert.IsNotNull(w.El("walls.drop").FindFirstDescendant(cf => cf.ByName("Videos, GIFs and pictures are copied in. A folder or .zip is added as an HTML wallpaper.")), "what may be dropped is not said");
                Thread.Sleep(500);
                Host.Screenshot("walls-hand-drop");
                Assert.AreEqual(2, Drags().Length, "one line for each drag: " + string.Join(" / ", Drags()));
                StringAssert.EndsWith(Drags()[1], "a drag came in (files)");
                d.Over(off);
                w.Until(() => !w.Has("walls.drop"), "the drop card stays after the files have left the window");
                d.Over(mid);
                w.Until(() => w.Has("walls.drop"), "back over the window");
                d.Drop();
                Assert.AreEqual(1u, d.Effect, "a drop here copies");
            }
            w.Until(() => !w.Has("walls.drop"), "the drop card stayed");
            w.Until(() => w.Library["items"]!.AsArray().Count == 4, "the two did not come into the library", 20000);
            var types = w.Library["items"]!.AsArray().OfType<JsonObject>().Where(i => ((string?)i["title"] ?? "").StartsWith("Zephyr")).ToDictionary(i => (string)i["title"]!, i => (string?)i["type"]);
            Assert.AreEqual("picture", types.GetValueOrDefault("Zephyr hills"), "the picture: " + string.Join(", ", types));
            Assert.AreEqual("web", types.GetValueOrDefault("Zephyr page"), "the folder: " + string.Join(", ", types));
            w.Until(() => w.Card("Zephyr hills") != null && w.Card("Zephyr page") != null, "their cards");
            w.Shot("hand-dropped");

            w.Click("walls.tab.builtin");
            w.Until(() => w.Has("walls.shuffle"), "the built-in photos did not come");
            using (var d = FilesDragSource.From(mine, late))
            {
                d.CarryTo(mid);
                w.Until(() => w.Has("walls.drop"), "files over the built-in photos: no card says where they go");
                d.Drop();
                Assert.AreEqual(1u, d.Effect, "a drop over the built-in photos copies");
            }
            w.Until(() => !w.Has("walls.drop"), "the drop card stayed over the built-in photos");
            w.Until(() => w.Library["items"]!.AsArray().Count == 5, "a drop over the built-in photos did not come into the library", 20000);
            Assert.IsTrue(File.Exists(pic) && File.Exists(late) && File.Exists(index), "what was dragged is gone from its folder");
        }
        finally { try { Directory.Delete(mine, true); } catch (IOException) { } }
    }

    [TestMethod]
    public void In_a_quiet_test_run_the_window_is_not_seen_takes_no_click_and_leaves_the_keys_where_they_were()
    {
        Win32.DpiAware();
        int sw = GetSystemMetrics(0), sh = GetSystemMetrics(1);
        IntPtr front = IntPtr.Zero;
        byte[] was = [];
        int mantle = 0;
        var fronts = new HashSet<uint>();
        bool done = false;
        using var other = new PlainWindow(Color.SeaGreen, new Rectangle(20, 300, 80, 80), topmost: true);
        var watch = new Thread(() => { while (!Volatile.Read(ref done)) { GetWindowThreadProcessId(Win32.GetForegroundWindow(), out uint p); lock (fronts) fronts.Add(p); Thread.Sleep(10); } }) { IsBackground = true };
        try
        {
            using var w = new WallsWindow("hand-quiet", "light", new Dictionary<string, string> { ["MANTLE_TEST_VISIBLE"] = "0" }, up =>
            {
                mantle = up.Proc.Id;
                other.Show();
                FlaUI.Core.Input.Mouse.Click(new Point(60, 340));
                Host.Until(() => Win32.GetForegroundWindow() == other.Hwnd, 3000);
                FlaUI.Core.Input.Mouse.MoveTo(new Point(4, 4));
                front = Win32.GetForegroundWindow();
                was = Win32.Grab(0, 0, sw, sh);
                watch.Start();
            }, items: WallsWindow.Pictures(3));
            Assert.AreEqual(3, w.Cards().Count, "the window is there and works, for a test to read");
            Thread.Sleep(1500);
            Volatile.Write(ref done, true); watch.Join();
            Assert.AreEqual(other.Hwnd, front, "the test's own window was not in front to begin with");
            Assert.AreEqual(front, Win32.GetForegroundWindow(), "another window is in front now");
            Assert.IsFalse(fronts.Contains((uint)mantle), "Mantle was in front for a moment");
            Host.Screenshot("walls-hand-quiet");

            Assert.IsTrue(GetLayeredWindowAttributes(w.Hwnd, out _, out byte alpha, out uint how) && (how & 2) != 0, "the window has no transparency of its own");
            Assert.AreEqual(0, alpha, "the window can be seen");
            long ex = GetWindowLongPtrW(w.Hwnd, -20);
            Assert.AreEqual(0x08000020L, ex & 0x08000020L, $"the window takes clicks or the keys (style 0x{ex:X})");
            var b = Rectangle.Intersect(w.Win.BoundingRectangle, new Rectangle(0, 0, sw, sh));
            Assert.IsTrue(b.Width > 300 && b.Height > 200, $"the window is not on the screen: {b}");
            GetWindowThreadProcessId(WindowFromPoint(new Point(b.X + b.Width / 2, b.Y + b.Height / 2)), out uint under);
            Assert.AreNotEqual((uint)mantle, under, "a click in the middle of it goes to Mantle");

            byte[] now = Win32.Grab(0, 0, sw, sh);
            int differ = 0;
            for (int y = b.Y; y < b.Bottom; y++)
                for (int x = b.X; x < b.Right; x++) { int i = (y * sw + x) * 4; if (Math.Abs(now[i] - was[i]) + Math.Abs(now[i + 1] - was[i + 1]) + Math.Abs(now[i + 2] - was[i + 2]) > 24) differ++; }
            double part = 100.0 * differ / (b.Width * b.Height);
            Console.WriteLine($"WALL-QUIET {part:0.00} % of the pixels where the window is have changed");
            Assert.IsTrue(part < 1, $"{part:0.0} % of the screen where the window is looks different");
        }
        finally { Volatile.Write(ref done, true); }
    }

    [TestMethod]
    public void The_still_of_a_moving_GIF_is_its_first_picture_whole_and_every_time()
    {
        Color first = Color.FromArgb(200, 40, 40), second = Color.FromArgb(40, 60, 200);
        using var w = Walls.Up("hand-gif", ("g1", "gif", "a.gif", Walls.Gif(first, second)));
        w.Do("set g1");
        w.Is("gif running g1 loaded 1", "the GIF is on the desktop");
        var at = w.Spot();
        Assert.IsTrue(Walls.Colours(at, 2000) >= 2, "the GIF does not move on the desktop");
        foreach (var shown in new[] { first, second, first })
        {
            Walls.Sees(at, shown, "the picture that is on the desktop as the still is taken");
            string file = w.RoadFile(w.Do("still", 30000) + ".jpg");
            using var jpg = new Bitmap(file);
            // a covering picture smaller than the screen keeps its own size, as Electron's did (WallDraw.Still): whoever paints it covers the screen with it
            Assert.AreEqual(new Size(64, 36), jpg.Size, "the still is the whole GIF, no smaller and no larger");
            for (int i = 0; i < 25; i++)
            {
                Color c = jpg.GetPixel((i % 5 * 2 + 1) * jpg.Width / 10, (i / 5 * 2 + 1) * jpg.Height / 10);
                Assert.IsTrue(Walls.Near(c, first, 20), $"the still is not the GIF's first picture at point {i}: {c}");
            }
        }
    }

    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr h, out uint key, out byte alpha, out uint how);
    [DllImport("user32.dll")] static extern long GetWindowLongPtrW(IntPtr h, int i);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
}
