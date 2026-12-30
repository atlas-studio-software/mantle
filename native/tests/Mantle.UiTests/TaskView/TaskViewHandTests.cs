using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using Mantle.UiTests.ScreenRec;
using Mantle.UiTests.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TaskView;

/// <summary>How Mantle's Task View looks and moves, read off the screen, and what the helper answers it: the rows a person used
/// to look at. The windows are the test's own; the press comes from the script file, as in TaskViewSurfaceTests.</summary>
[TestClass]
public class TaskViewHandTests
{
    internal const string Title = "Mantle task view";
    const string D1 = "11111111-1111-1111-1111-111111111111", D2 = "22222222-2222-2222-2222-222222222222";

    [DllImport("user32.dll")] static extern bool MoveWindow(IntPtr h, int x, int y, int w, int hh, bool paint);

    /// The file the app reads the press and the made-up list from.
    sealed class Script : IDisposable
    {
        public readonly string File = Path.Combine(Path.GetTempPath(), "mantle-taskview-uitest-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        int _n;
        public Dictionary<string, string> Env => new() { ["MANTLE_TEST_TASKVIEW"] = File, ["MANTLE_TEST_TASKVIEW_KEYS"] = "1" };
        public void Press(JsonObject? list = null)
        {
            var o = new JsonObject { ["n"] = ++_n, ["press"] = true };
            if (list != null) o["list"] = list.DeepClone();
            ScriptFile.Put(File, o.ToJsonString());
            JsonObject? got = null;
            Host.Until(() => (got = ScriptFile.Answer(File)) != null && (bool?)got["ok"] == true, 20000, 30);
            Assert.IsTrue(got != null && (bool?)got["ok"] == true, "the app did not take the press: " + (got?.ToJsonString() ?? "no answer"));
        }
        public void Dispose() { foreach (var f in new[] { File, File + ".out", File + ".tmp" }) try { System.IO.File.Delete(f); } catch (IOException) { } }
    }

    internal static IntPtr Shown(int pid) => Win32.WindowsOf(pid, Title).FirstOrDefault(h => FrameProbe.GetWindowRect(h, out var r) && r.Right > r.Left && r.Right > 0 && r.Left < FrameProbe.ScreenW && r.Bottom > 0 && r.Top < FrameProbe.ScreenH);

    static BarApp Launch(string tag, string theme, Script s)
    {
        Win32.DpiAware();
        Mouse.Position = new Point(5, 700);
        return BarApp.Launch("uitest-tvhand-" + tag + "-" + Guid.NewGuid().ToString("N")[..8], theme, env: s.Env);
    }

    static AutomationElement Up(BarApp app, string what)
    {
        Assert.IsTrue(Host.Until(() => Shown(app.Proc.Id) != IntPtr.Zero, 6000, 20), what + ": Task View did not come on screen in 6 s");
        var h = Shown(app.Proc.Id);
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == h, 3000, 30), what + ": Task View did not get the keyboard");
        Thread.Sleep(900);
        return Host.Uia.FromHandle(h);
    }
    static void Gone(BarApp app) => Assert.IsTrue(Host.Until(() => Shown(app.Proc.Id) == IntPtr.Zero, 3000, 20), "Task View stayed on screen");

    static JsonObject Win(string hwnd, string title) => new() { ["hwnd"] = hwnd, ["title"] = title, ["minimized"] = false, ["hung"] = false, ["desktop"] = D1 };
    static JsonObject Win(Host.Fixture f) => Win(f.Hwnd.ToInt64().ToString(CultureInfo.InvariantCulture), f.Title);
    static JsonObject Made(params JsonObject[] w) => new()
    {
        ["list"] = new JsonArray(w.Select(x => (JsonNode)x).ToArray()),
        ["others"] = new JsonArray(new JsonObject { ["hwnd"] = "9001", ["title"] = "Budget", ["desktop"] = D2 }),
        ["desktops"] = new JsonObject
        {
            ["ok"] = true, ["canWrite"] = true, ["writeReason"] = null, ["current"] = D1,
            ["list"] = new JsonArray(new JsonObject { ["id"] = D1, ["name"] = "Desktop 1", ["named"] = false }, new JsonObject { ["id"] = D2, ["name"] = "Plans", ["named"] = true }),
        },
    };

    internal static AutomationElement? El(AutomationElement w, string id) => w.FindFirstDescendant(cf => cf.ByAutomationId("taskview." + id)) is { } e && !e.IsOffscreen ? e : null;
    internal static AutomationElement Need(AutomationElement w, string id)
    {
        AutomationElement? e = null;
        Assert.IsTrue(Host.Until(() => (e = El(w, id)) != null, 3000, 50), $"taskview.{id} is not on screen");
        return e!;
    }

    sealed class Shot
    {
        readonly byte[] _px; public readonly Rectangle R;
        public Shot(Rectangle r) { R = r; _px = Win32.Grab(r.X, r.Y, r.Width, r.Height); }
        public Color At(int x, int y) { int i = ((y - R.Y) * R.Width + x - R.X) * 4; return Color.FromArgb(_px[i + 2], _px[i + 1], _px[i]); }
        /// The smallest and the greatest brightness, and the most common one, of the area.
        public (double Low, double High, double Ground) Tones()
        {
            var all = new List<double>();
            for (int y = R.Top; y < R.Bottom; y++) for (int x = R.Left; x < R.Right; x++) all.Add(Lum(At(x, y)));
            all.Sort();
            return (all[0], all[^1], all[all.Count / 2]);
        }
        /// The box around everything that is not the ground colour.
        public Rectangle Other(Color ground, int over)
        {
            int l = int.MaxValue, t = int.MaxValue, r = -1, b = -1;
            for (int y = R.Top; y < R.Bottom; y++) for (int x = R.Left; x < R.Right; x++)
                    if (FilmStrip.Off(At(x, y), ground) > over) { l = Math.Min(l, x); t = Math.Min(t, y); r = Math.Max(r, x); b = Math.Max(b, y); }
            return r < 0 ? Rectangle.Empty : Rectangle.FromLTRB(l, t, r + 1, b + 1);
        }
    }
    static double Lum(Color c)
    {
        static double L(int v) { double s = v / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
    }
    static double Contrast(double a, double b) => (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);

    /// TV-037, TV-089, TV-118, TV-126
    [DataTestMethod, DataRow("light"), DataRow("dark")]
    public void It_is_in_the_themes_colours_and_the_ring_the_picture_and_the_notice_are_where_the_design_puts_them(string theme)
    {
        using var s = new Script();
        using var wide = new Host.Fixture("Quarterly plan", 40, 60, exe: Host.Fixture.Native);
        using var tall = new Host.Fixture("Team notes", 700, 60, exe: Host.Fixture.NativeB);
        MoveWindow(wide.Hwnd, 40, 60, 620, 220, true);
        MoveWindow(tall.Hwnd, 700, 60, 260, 520, true);
        using var app = Launch(theme, theme, s);
        var parts = new Parts();
        s.Press(Made(Win(wide), Win(tall), Win("7001", "Music")));
        var w = Up(app, theme);
        Host.Screenshot("tv-hand-" + theme);
        var tiles = Enumerable.Range(0, 3).Select(i => Need(w, "tile." + i).BoundingRectangle).ToArray();
        // the cloud PC draws at 100 %, so a DIP is a pixel
        Rectangle Box(int i) => new(tiles[i].X + 8, tiles[i].Y + 8, tiles[i].Width - 16, tiles[i].Height - 8 - 36);

        parts.Do("colours", () => {
            foreach (var (what, r) in new[] {
                ("a tile's title", new Rectangle(tiles[0].X + 38, tiles[0].Bottom - 30, 110, 24)), ("another tile's title", new Rectangle(tiles[2].X + 38, tiles[2].Bottom - 30, 50, 24)),
                ("this desktop's name", Mid(Need(w, "desktop.0").BoundingRectangle, 30, 20)), ("the other desktop's name", Mid(Need(w, "desktop.1").BoundingRectangle, 30, 20)),
                ("this desktop's window count", Under(Need(w, "desktop.0").BoundingRectangle)), ("the other desktop's window count", Under(Need(w, "desktop.1").BoundingRectangle)),
                ("the filter's hint", Need(w, "filter").BoundingRectangle), ("the count of windows", Need(w, "count").BoundingRectangle) })
            {
                // The ground is the wallpaper behind a veil, and the card in use is a step darker still, so no fixed brightness
                // is right: the design asks 4.5:1 for the word on what is really under it. The word is looked for on the theme's
                // own side (dark in light, light in dark), so the other theme's words fail here as well.
                var t = new Shot(r).Tones();
                double word = theme == "light" ? t.Low : t.High;
                Console.WriteLine($"TONES {theme} {what}: ground {t.Ground:0.000} word {word:0.000} contrast {Contrast(word, t.Ground):0.0}");
                Assert.IsTrue(Contrast(word, t.Ground) >= 4.5, $"{what} cannot be read well in {theme}: contrast {Contrast(word, t.Ground):0.0} on a ground of {t.Ground:0.00}");
            }
        });

        parts.Do("picture", () => {
            foreach (var (i, f) in new[] { (0, wide), (1, tall) })
            {
                Win32.RECT r = default;
                FrameProbe.GetWindowRect(f.Hwnd, out var g); r.Left = g.Left; r.Top = g.Top; r.Right = g.Right; r.Bottom = g.Bottom;
                double shape = (r.Right - r.Left) / (double)(r.Bottom - r.Top);
                var box = Box(i);
                Assert.AreEqual(1.6, box.Width / (double)box.Height, 0.02, "the box is 16:10");
                // a wide window leaves the ground above and below it, a tall one on both sides
                var shot = new Shot(box);
                var ground = i == 0 ? shot.At(box.X + box.Width / 2, box.Y + 6) : shot.At(box.X + 6, box.Y + box.Height / 2);
                var pic = shot.Other(ground, 24);
                Console.WriteLine($"PICTURE {theme} {i}: window shape {shape:0.00}, box {box}, picture {pic} shape {pic.Width / (double)Math.Max(1, pic.Height):0.00}");
                Assert.IsFalse(pic.IsEmpty, $"no picture in tile {i}");
                Assert.AreEqual(1, pic.Width / (double)pic.Height / shape, 0.09, $"the picture of tile {i} is not the shape of its window");
                Assert.AreEqual(box.X + box.Width / 2.0, pic.X + pic.Width / 2.0, 4, $"the picture of tile {i} is in the middle across");
                Assert.AreEqual(box.Y + box.Height / 2.0, pic.Y + pic.Height / 2.0, 4, $"the picture of tile {i} is in the middle up and down");
                if (i == 0) Assert.IsTrue(pic.Width >= box.Width - 6, "a wide window fills the width"); else Assert.IsTrue(pic.Height >= box.Height - 6, "a tall window fills the height");
                Assert.IsTrue(Need(w, "close." + i).BoundingRectangle.Top >= box.Bottom, "the X lies over the picture");
            }
        });

        parts.Do("ring", () => {
            var card = Need(w, "desktop.0").BoundingRectangle;
            // the design: 2 px of ring, 2 px of ground between it and the card
            Color[] Edge(Rectangle r) => Enumerable.Range(0, 6).Select(i => Px(r.X + r.Width / 3, r.Bottom + i)).ToArray();
            Color Under(Rectangle r) => Px(r.X + r.Width / 3, r.Bottom + 9);
            Color[] TileEdge() => Enumerable.Range(0, 4).Select(i => Px(tiles[0].X + i, tiles[0].Y + tiles[0].Height / 2)).ToArray();
            int Rings(Color[] c, Color beside) => c.Count(x => FilmStrip.Off(x, beside) > 40);
            var insideTile = Px(tiles[0].X + 5, tiles[0].Y + tiles[0].Height / 2);
            int card0 = Rings(Edge(card), Under(card)), tile0 = Rings(TileEdge(), insideTile);
            FrameProbe.Tap(0x26);
            Thread.Sleep(500);
            Host.Screenshot("tv-hand-ring-" + theme);
            var free = Px(tiles[0].X + 5, tiles[0].Y + tiles[0].Height / 2);
            int card1 = Rings(Edge(card), Under(card)), tile1 = Rings(TileEdge(), free);
            Console.WriteLine($"RING {theme}: before, tile {tile0} px, desktop {card0} px; after Up, tile {tile1} px, desktop {card1} px");
            Assert.IsTrue(tile0 >= 2 && tile1 == 0, "the window's ring does not go when the strip has the keyboard");
            Assert.AreEqual(0, card0, "the desktop has a ring while the keyboard is on a window");
            Assert.IsTrue(card1 is 2 or 3, $"the desktop with the keyboard has no 2 px ring outside its edge ({card1} px)");
            FrameProbe.Tap(0x28);
            Thread.Sleep(300);
        });

        parts.Do("notice", () => {
            FrameProbe.Tap(0x26); Thread.Sleep(200); FrameProbe.Tap(0x28); Thread.Sleep(200);
            var x = Need(w, "close.0").BoundingRectangle;
            FrameProbe.MoveTo(tiles[0].X + 60, tiles[0].Y + 60); Thread.Sleep(150);
            Hand.Click(x.X + x.Width / 2, x.Y + x.Height / 2);
            Assert.IsTrue(Host.Until(() => El(w, "toast")?.Name.StartsWith("Could not do that. ", StringComparison.Ordinal) == true, 4000, 30), "a refused close says nothing");
            var sw = Stopwatch.StartNew();
            FrameProbe.MoveTo(5, 700);
            Thread.Sleep(500);
            Host.Screenshot("tv-hand-notice-" + theme);
            var t = El(w, "toast")!.BoundingRectangle;
            Console.WriteLine($"NOTICE {theme}: words {t}, screen {FrameProbe.ScreenW}x{FrameProbe.ScreenH}");
            // the pill: 16 px beside the words, 10 px under them, the sign and its gap before them
            Assert.AreEqual(FrameProbe.ScreenH - 44 - 10, t.Bottom, 3, "44 px above the lower edge");
            double left = FrameProbe.ScreenW - (t.Right + 16);
            Assert.IsTrue(FrameProbe.ScreenW - 2 * left <= 721, "wider than 720 px");
            int sign = (int)(t.Left - 10 - left - 16);
            Assert.IsTrue(sign is >= 10 and <= 24, $"it is not in the middle with a sign before the words (room for a sign: {sign} px)");
            var tones = new Shot(new Rectangle(t.Left - 10 - sign, t.Top, sign, t.Height)).Tones();
            Assert.IsTrue(Contrast(tones.Low, tones.High) > 1.8, "no warning sign before the words");
            Assert.IsTrue(Host.Until(() => El(w, "toast") == null, 8000, 30), "the notice never went away");
            Console.WriteLine($"NOTICE {theme}: gone after {sw.ElapsedMilliseconds} ms");
            Assert.IsTrue(sw.ElapsedMilliseconds is > 4000 and < 6500, $"it stood {sw.ElapsedMilliseconds} ms, not 5 s");
        });

        parts.Do("notice-next-open", () => {
            var x = Need(w, "close.0").BoundingRectangle;
            FrameProbe.MoveTo(tiles[0].X + 60, tiles[0].Y + 60); Thread.Sleep(150);
            Hand.Click(x.X + x.Width / 2, x.Y + x.Height / 2);
            Assert.IsTrue(Host.Until(() => El(w, "toast") != null, 4000, 30), "a refused close says nothing");
            s.Press(); Gone(app);
            s.Press(Made(Win(wide), Win(tall), Win("7001", "Music")));
            var again = Up(app, "the next time");
            Assert.IsNull(El(again, "toast"), "the old notice is still there");
            s.Press(); Gone(app);
        });
        parts.Judge();
    }

    /// The small words under a desktop card's name ("3 windows").
    static Rectangle Under(Rectangle r) => new(r.X + 11, r.Y + 55, 60, 16);
    static Rectangle Mid(Rectangle r, int inset, int half) => new(r.X + inset, r.Y + 28, r.Width - 2 * inset, half);
    static Color Px(int x, int y) { var b = Win32.Grab(x, y, 1, 1); return Color.FromArgb(b[2], b[1], b[0]); }

    /* ---- motion ---------------------------------------------------------------------------------- */

    /// What a film of the chosen tile's upper edge shows: how long the pictures changed by more than a trace, how far from its
    /// place the tile's ring was seen (0 = it never moved), and where it was last. The change of the whole picture is no measure
    /// of the lift: the wallpaper going under the veil is nearly all of it, and that is over long before the tiles stand still.
    static (double Took, int Away, int Last, string Say) Read(FilmStrip s, int place)
    {
        byte[] a = s.Frames[0].Px, z = s.Frames[^1].Px;
        double all = 0; for (int i = 0; i < a.Length; i += 4) all += Math.Abs(a[i] - z[i]);
        double took = 0; int away = 0, last = -1; var say = new StringBuilder();
        foreach (var f in s.Frames.Skip(1))
        {
            double left = 0;
            for (int i = 0; i < a.Length; i += 4) left += Math.Abs(f.Px[i] - z[i]);
            if (left / Math.Max(1, all) > 0.02) took = f.Ms - s.Frames[1].Ms;
            last = Line(s, f);
            if (last >= 0) away = Math.Max(away, Math.Abs(last - place));
            say.Append(CultureInfo.InvariantCulture, $" {f.Ms:0}:{(last < 0 ? "-" : (last - place).ToString(CultureInfo.InvariantCulture))}/{left / Math.Max(1, all):0.00}");
        }
        return (took, away, last, say.ToString());
    }

    /// The row of the ring's upper line in the middle of the strip: darker (light theme) than what is 4 px above and below it; -1 when it is not there yet.
    static int Line(FilmStrip s, FilmStrip.Frame f)
    {
        int x = s.Area.X + s.Area.Width / 2, best = -1; double most = 0.03;
        for (int y = s.Area.Top + 4; y < s.Area.Bottom - 4; y++)
        {
            double here = Lum(s.At(f, x, y)), less = Math.Min(Lum(s.At(f, x, y - 4)), Lum(s.At(f, x, y + 4))) - here;
            if (less > most) { most = less; best = y; }
        }
        return best;
    }

    /// TV-043
    [TestMethod]
    public void With_Windows_animations_off_it_only_fades_in_and_with_them_on_it_lifts_in()
    {
        using var s = new Script();
        using var app = Launch("motion", "light", s);
        // made-up windows: no live picture that Windows draws later, on top
        var list = Made(Win("7001", "Quarterly plan"), Win("7002", "Team notes"), Win("7003", "Photo library"));
        s.Press(list); var w = Up(app, "first");
        var t = Need(w, "tile.0").BoundingRectangle;                 // the chosen one: its ring is a sharp line to follow
        var strip = new Rectangle(t.X + t.Width / 2 - 100, t.Y - 12, 200, 60);
        s.Press(); Gone(app); Thread.Sleep(500);
        var got = new Dictionary<bool, List<(double Took, int Away, int Last, string Say)>> { [true] = new(), [false] = new() };
        foreach (bool on in new[] { true, false })
            using (new WindowsAnimations(on))
            {
                Thread.Sleep(400);
                for (int i = 0; i < 3; i++)
                {
                    var film = new FilmStrip(strip);
                    s.Press();
                    Up(app, "animations " + on);
                    film.Done(600, 5000);
                    if (i == 0) film.Save("tv-hand-opens-" + (on ? "moving" : "still"), 12);
                    var g = Read(film, t.Y);
                    Console.WriteLine($"OPEN animations {(on ? "on" : "off")} {i + 1}: {film.Frames.Count} pictures, {g.Took:0} ms, {g.Away} px away:{g.Say}");
                    Assert.IsTrue(Math.Abs(g.Last - t.Y) <= 1, $"the tile does not come to rest in its place ({t.Y}): {g.Last}");
                    got[on].Add(g);
                    s.Press(); Gone(app); Thread.Sleep(500);
                }
            }
        // The lift is 28 px and most of it is over in the first few pictures, which a busy PC may miss: once in three is proof.
        var lift = got[true].MaxBy(g => g.Away);
        Assert.IsTrue(lift.Away >= 3, "with animations on it does not lift in: " + string.Join(" |", got[true].Select(g => g.Say)));
        foreach (var g in got[false]) Assert.IsTrue(g.Away <= 1, "with animations off the tile still moves: " + g.Say);
        var fade = got[false].MinBy(g => g.Took);
        Assert.IsTrue(fade.Took < 260, "with animations off it is not a short fade: " + fade.Say);
    }

    /* ---- another scale ---------------------------------------------------------------------------- */

    /// TV-052
    [TestMethod]
    public void At_another_scale_the_tiles_and_the_strip_are_laid_out_again()
    {
        Win32.DpiAware();
        if (FrameProbe.PrimaryScale() != 100) Assert.Inconclusive("the cloud PC did not start at 100 %");
        using var s = new Script();
        using var a = new Host.Fixture("Quarterly plan", 40, 60, exe: Host.Fixture.Native);
        using var b = new Host.Fixture("Team notes", 480, 60, exe: Host.Fixture.NativeB);
        using var app = Launch("scale", "light", s);
        void Fits(string what, double scale)
        {
            IntPtr h = IntPtr.Zero;
            Assert.IsTrue(Host.Until(() => (h = Shown(app.Proc.Id)) != IntPtr.Zero && FrameProbe.GetWindowRect(h, out var q) && q.Left == 0 && q.Top == 0 && q.Right == FrameProbe.ScreenW && q.Bottom == FrameProbe.ScreenH, 6000, 50), what + ": it does not fill the screen");
            Thread.Sleep(1200);
            var w = Host.Uia.FromHandle(h);
            Host.Screenshot("tv-hand-" + what);
            var r = Enumerable.Range(0, 3).Select(i => Need(w, "tile." + i).BoundingRectangle).ToArray();
            var desks = new[] { Need(w, "desktop.0").BoundingRectangle, Need(w, "add").BoundingRectangle };
            Console.WriteLine($"SCALE {what}: dpi {Win32.GetDpiForWindow(h)} screen {FrameProbe.ScreenW}x{FrameProbe.ScreenH}, tiles {string.Join(' ', r)}, strip {desks[0].Left}..{desks[1].Right}");
            Assert.AreEqual(96 * scale, (double)Win32.GetDpiForWindow(h), 0.5, what + ": the window's scale");
            Assert.AreEqual(84 * scale, desks[0].Height, 2, what + ": a desktop's height");
            Assert.AreEqual(FrameProbe.ScreenW / 2.0, (desks[0].Left + desks[1].Right) / 2.0, 6, what + ": the strip is in the middle");
            Assert.IsTrue(r.All(t => t.Left >= 48 * scale - 2 && t.Right <= FrameProbe.ScreenW - 48 * scale + 2 && t.Bottom <= FrameProbe.ScreenH), what + ": a tile is off the screen");
            var row = r.Where(t => t.Y == r[0].Y).ToArray();
            Assert.AreEqual(FrameProbe.ScreenW / 2.0, (row.Min(t => t.Left) + row.Max(t => t.Right)) / 2.0, 4, what + ": the first row is in the middle");
            for (int i = 0; i < 2; i++)
            {
                var mid = Px(r[i].X + r[i].Width / 2, r[i].Y + (int)((r[i].Height - 36 * scale) / 2));
                Assert.IsTrue(mid.GetBrightness() > 0.6, $"{what}: tile {i} has no picture ({mid})");
                // just outside the tile there is no picture
                var beside = new Shot(new Rectangle(r[i].X - (int)(12 * scale), r[i].Y + 4, (int)(8 * scale), r[i].Height - 8)).Tones();
                Assert.IsTrue(Contrast(beside.Low, beside.High) < 1.35, $"{what}: something lies beside tile {i}");
            }
        }
        var list = Made(Win(a), Win(b), Win("7001", "Music"));
        try
        {
            s.Press(list); Up(app, "100 %"); Fits("100", 1); s.Press(); Gone(app);
            string ok = FrameProbe.SetScale(150);
            Assert.IsTrue(ok.StartsWith("ok", StringComparison.Ordinal), "the scale did not change: " + ok);
            Thread.Sleep(1500);
            s.Press(list); Up(app, "150 %"); Fits("150", 1.5);
            // and while it is open
            ok = FrameProbe.SetScale(100);
            Assert.IsTrue(ok.StartsWith("ok", StringComparison.Ordinal), "the scale did not go back: " + ok);
            Assert.IsTrue(Host.Until(() => FrameProbe.PrimaryScale() == 100, 5000, 50), "the display stayed at " + FrameProbe.PrimaryScale() + " %");
            Thread.Sleep(1500);
            if (Shown(app.Proc.Id) == IntPtr.Zero) { Console.WriteLine("SCALE: a change of scale closed it"); s.Press(list); Up(app, "100 % again"); }
            Console.WriteLine("SCALE log:\n" + string.Join("\n", Mantle.UiTests.AppLog.Of(app).Split('\n').Where(x => x.Contains("dpi", StringComparison.Ordinal)).TakeLast(20)));
            Fits("100-again", 1);
            s.Press(); Gone(app);
        }
        finally { FrameProbe.SetScale(100); }
    }

    /* ---- the window goes when the feature does ------------------------------------------------------ */

    /// TV-029, TV-032
    [TestMethod]
    public void Turned_off_or_at_rest_for_a_game_its_window_is_gone()
    {
        using var s = new Script();
        string profile = "uitest-tvhand-off-" + Guid.NewGuid().ToString("N")[..8];
        using var k = new SettingsRig(profile, "light", madeUp: false, env: s.Env);
        int Made_() => Win32.WindowsOf(k.App.Proc.Id, Title, hidden: true).Count;
        var list = Made(Win("7001", "Quarterly plan"), Win("7002", "Team notes"));
        void Rest(string how)
        {
            var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
            foreach (var a in new[] { "--test", $"--profile-name={profile}", $"--user-data={k.Ud}", "--test-rest=" + how }) psi.ArgumentList.Add(a);
            psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
            using var p = Process.Start(psi)!;
            Assert.IsTrue(p.WaitForExit(20000), "the second start did not exit in 20 s");
        }
        s.Press(list); Up(k.App, "before the rest");
        Assert.AreEqual(1, Made_(), "one Task View window while it is open");
        Rest("on:uitest-game runs");
        Assert.IsTrue(Host.Until(() => Made_() == 0, 8000, 50), "at rest for a game the Task View window is still there\n" + k.Tail());
        Rest("off:uitest-game ended");
        Host.LogContains(() => k.Log, "mantle: test-rest off: ok", "the rest did not end", 15000);
        s.Press(list); Up(k.App, "after the rest"); s.Press(); Gone(k.App);
        Assert.AreEqual(1, Made_(), "it is kept for the next time");

        k.Open();
        k.Press("settings.side.system"); k.Press("settings.page.system.multitasking");
        k.Press("settings.row.system.multitasking.mantleTaskView");
        k.Turns("settings.row.system.multitasking.mantleTaskView", false, "Task View off");
        Assert.IsTrue(Host.Until(() => Made_() == 0, 8000, 50), "turned off, its window is still there\n" + k.Tail());
        k.Press("settings.row.system.multitasking.mantleTaskView");
        k.Turns("settings.row.system.multitasking.mantleTaskView", true, "Task View on");
        s.Press(list); Up(k.App, "turned on again"); s.Press(); Gone(k.App);
    }

    /* ---- what the helper answers -------------------------------------------------------------------- */

    sealed class Helper : IDisposable
    {
        readonly Process _p;
        readonly System.Collections.Concurrent.BlockingCollection<string> _lines = new();
        int _id;
        public Helper()
        {
            var utf8 = new UTF8Encoding(false);
            var psi = new ProcessStartInfo(BuiltSidecar.Path) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardInputEncoding = utf8, StandardOutputEncoding = utf8 };
            psi.ArgumentList.Add("--passive"); psi.ArgumentList.Add("--parent-pid=" + Environment.ProcessId);
            _p = Host.Track(Process.Start(psi)!);
            _p.OutputDataReceived += (_, e) => { if (e.Data != null) _lines.Add(e.Data); };
            _p.BeginOutputReadLine();
            Assert.IsNotNull(Line(o => o.TryGetProperty("ev", out var v) && v.GetString() == "ready"), "the helper did not start in 20 s");
        }
        JsonElement? Line(Func<JsonElement, bool> want)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 20000)
                if (_lines.TryTake(out string? l, 100) && l.StartsWith('{')) { var o = JsonDocument.Parse(l).RootElement; if (want(o)) return o; }
            return null;
        }
        public JsonElement Ask(string cmd, JsonObject? more = null)
        {
            var q = more ?? new JsonObject(); q["id"] = ++_id; q["cmd"] = cmd;
            _p.StandardInput.WriteLine(q.ToJsonString()); _p.StandardInput.Flush();
            var r = Line(o => !o.TryGetProperty("ev", out _) && o.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number && i.GetInt32() == _id) ?? throw new AssertFailedException("the helper gave no answer in 20 s");
            Assert.IsTrue(r.GetProperty("ok").GetBoolean(), r.ToString());
            return r.GetProperty("result");
        }
        public void Dispose() => Host.Kill(_p);
    }

    /// TV-017: the trip there and back that an open waits for.
    [TestMethod]
    public void The_window_list_comes_back_in_time_for_an_open()
    {
        Host.Guard();
        using var a = new Host.Fixture("Quarterly plan", 40, 60, exe: Host.Fixture.Native);
        using var b = new Host.Fixture("Team notes", 480, 60, exe: Host.Fixture.NativeB);
        using var h = new Helper();
        h.Ask("taskview.list");
        var ms = new List<double>();
        for (int i = 0; i < 30; i++)
        {
            var sw = Stopwatch.StartNew();
            var r = h.Ask("taskview.list");
            ms.Add(sw.Elapsed.TotalMilliseconds);
            if (i == 0) Assert.IsTrue(r.GetProperty("list").EnumerateArray().Any(x => x.GetProperty("title").GetString() == "Quarterly plan"), r.ToString());
            Thread.Sleep(50);
        }
        ms.Sort();
        Console.WriteLine($"LIST round trip: middle {ms[15]:0.0} ms, slowest {ms[^1]:0.0} ms");
        Assert.IsTrue(ms[15] < 60, $"the warm list takes {ms[15]:0} ms, want under 60");
    }
}

/// <summary>Task View with Mantle as the shell of the cloud PC: Win+Tab pressed through Windows, real windows, a real second desktop.</summary>
[TestClass]
public class TaskViewLiveTests
{
    const string Dialog = """
        Add-Type -AssemblyName System.Windows.Forms
        $a = New-Object Windows.Forms.Form; $a.Text = 'Report'; $a.StartPosition = 'Manual'; $a.SetBounds(60, 420, 380, 240)
        $a.Add_Shown({ $d = New-Object Windows.Forms.Form; $d.Text = 'Keep the changes?'; $d.StartPosition = 'Manual'; $d.SetBounds(140, 480, 240, 120)
          $d.Add_Shown({ [Console]::Out.WriteLine("READY $($a.Handle) $($d.Handle)"); [Console]::Out.Flush() }); [void]$d.ShowDialog($a) })
        [Windows.Forms.Application]::Run($a)
        """;
    const byte Left = 0x25;

    /// TV-057, TV-067, TV-093, TV-133
    [TestMethod]
    [Timeout(420000)]
    public void Win_Tab_opens_Mantles_own_and_a_tile_goes_to_its_window_its_dialog_or_a_minimised_one()
    {
        Win32.DpiAware();
        string exe = MarkedKeys.App();
        string ps = Path.Combine(Path.GetTempPath(), "mantle-dialog-" + Guid.NewGuid().ToString("N")[..8] + ".ps1");
        File.WriteAllText(ps, Dialog);
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var x in new[] { "-NoProfile", "-STA", "-ExecutionPolicy", "Bypass", "-File", ps }) psi.ArgumentList.Add(x);
        var p = Host.Track(Process.Start(psi)!);
        var ready = (p.StandardOutput.ReadLine() ?? "").Split(' ');
        Assert.IsTrue(ready.Length == 3 && ready[0] == "READY", "the test's own dialog did not come");
        IntPtr main = (IntPtr)long.Parse(ready[1], CultureInfo.InvariantCulture), dialog = (IntPtr)long.Parse(ready[2], CultureInfo.InvariantCulture);
        using var a = new Host.Fixture("Alpha", 40, 160, exe: Host.Fixture.Native);
        using var b = new Host.Fixture("Bravo", 500, 160, exe: Host.Fixture.NativeB);
        using var m = new LiveShell("taskview", exe: exe);
        var parts = new Parts();
        IntPtr Shown() => TaskViewHandTests.Shown(m.Proc.Id);
        void WinTab() { MarkedKeys.Key(MarkedKeys.LWin, true); MarkedKeys.Tap(MarkedKeys.Tab); MarkedKeys.Key(MarkedKeys.LWin, false); }
        AutomationElement Open(string what)
        {
            if (Shown() == IntPtr.Zero) WinTab();
            Assert.IsTrue(Host.Until(() => Shown() is var h && h != IntPtr.Zero && Win32.GetForegroundWindow() == h, 8000, 20), what + ": Win+Tab did not bring Mantle's Task View with the keyboard; in front is " + Host.InFront(m.Proc));
            Thread.Sleep(900);
            return Host.Uia.FromHandle(Shown());
        }
        void Closed(string what)
        {
            if (Host.Until(() => Shown() == IntPtr.Zero, 4000, 20)) return;
            var said = m.Log.Split('\n').Where(l => l.Contains("taskview: ", StringComparison.Ordinal)).TakeLast(12).Select(l => l.TrimEnd());
            Assert.Fail(what + ": Task View stayed; in front is " + Host.InFront(m.Proc) + ". Its last lines:\n" + string.Join("\n", said));
        }
        AutomationElement Tile(AutomationElement w, string title)
        {
            AutomationElement? t = null;
            Assert.IsTrue(Host.Until(() => (t = w.FindFirstDescendant(cf => cf.ByName(title).And(cf.ByControlType(ControlType.ListItem)))) != null, 4000, 60), "no tile for " + title);
            return t!;
        }
        void ClickTile(AutomationElement w, string title) { var r = Tile(w, title).BoundingRectangle; Hand.Click(r.X + r.Width / 2, r.Y + r.Height / 2); }
        try
        {
            parts.Do("win-tab", () => {
                Hand.Click(700, 300);
                Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == b.Hwnd, 4000), "a click did not bring the test's window to the front");
                Host.Until(() => { WinTab(); return Host.Until(() => Shown() != IntPtr.Zero, 3000, 20); }, 30000);     // the hook is up a moment after the bar
                var w = Open("the first time");
                Host.Screenshot("tv-live-1");
                Thread.Sleep(2500);
                Host.Screenshot("tv-live-icons");
                WinTab();
                Closed("Win+Tab again");
                Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == b.Hwnd, 3000), "the keyboard did not go back: " + Host.InFront(m.Proc));
                FrameProbe.Tap(0x4B);
                Assert.IsTrue(Host.Until(() => b.Keys.Contains(0x4B), 3000), "the window in front does not get the keys");
            });
            parts.Do("icons", () => {
                var w = Open("icons");
                foreach (var t in new[] { "Alpha", "Report" })
                    Assert.IsTrue(Host.Until(() => (Tile(w, t).Properties.HelpText.ValueOrDefault ?? "") == "", 8000, 100), $"{t} has a letter, not its icon: {Tile(w, t).Properties.HelpText.ValueOrDefault}");
                MarkedKeys.Tap(MarkedKeys.Escape); Closed("Esc");
            });
            parts.Do("tile", () => {
                ClickTile(Open("tile"), "Alpha");
                Closed("a click on a tile");
                Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == a.Hwnd, 4000, 20), "the window clicked is not in front: " + Host.InFront(m.Proc));
            });
            parts.Do("dialog", () => {
                var w = Open("dialog");
                IntPtr view = Shown();
                string Who(IntPtr h) => h == IntPtr.Zero ? "none" : h == main ? "main" : h == dialog ? "dialog" : h == view ? "taskview" : $"{Win32.ClassOf(h)} of {Win32.PidOf(h)}{(Win32.PidOf(h) == p.Id ? " (the dialog's program)" : "")}";
                Console.WriteLine($"TV-DIALOG owner of the dialog: {Who(TaskViewLiveNative.GetAncestor(dialog, 3))}, last popup of its owner: {Who(TaskViewLiveNative.GetLastActivePopup(main))}, owner enabled: {TaskViewLiveNative.IsWindowEnabled(main)}, dialog enabled: {TaskViewLiveNative.IsWindowEnabled(dialog)}");
                var fronts = new System.Collections.Concurrent.ConcurrentQueue<string>();
                bool stop = false;
                var clock = Stopwatch.StartNew();
                var look = new Thread(() => {
                    IntPtr last = new(-1);
                    while (!Volatile.Read(ref stop)) { var h = Win32.GetForegroundWindow(); if (h != last) fronts.Enqueue($"{clock.ElapsedMilliseconds}:{Who(last = h)}"); Thread.Sleep(3); }
                }) { IsBackground = true };
                look.Start();
                try { ClickTile(w, "Report"); Closed("a click on a tile"); }
                finally { Volatile.Write(ref stop, true); look.Join(1000); Console.WriteLine("TV-DIALOG in front: " + string.Join(" ", fronts)); }
                Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == dialog, 4000, 20), $"the open dialog does not have the keyboard ({(Win32.GetForegroundWindow() == main ? "its owner has" : Host.InFront(m.Proc))})");
                var kept = Stopwatch.StartNew();
                Assert.IsFalse(Host.Until(() => Win32.GetForegroundWindow() != dialog, 1500, 20), $"the dialog lost the keyboard again after {kept.ElapsedMilliseconds} ms ({Who(Win32.GetForegroundWindow())} has it)");
            });
            parts.Do("minimised", () => {
                TaskViewLiveNative.ShowWindow(a.Hwnd, 6);
                Assert.IsTrue(Host.Until(() => Win32.IsIconic(a.Hwnd), 3000), "the test's window was not minimised");
                Thread.Sleep(400);
                ClickTile(Open("minimised"), "Alpha");
                Closed("a click on a tile");
                Assert.IsTrue(Host.Until(() => !Win32.IsIconic(a.Hwnd) && Win32.GetForegroundWindow() == a.Hwnd, 4000, 20), "the minimised window is not back in front");
            });
            parts.Do("desktops", () => {
                Hand.Keys(Hand.Ctrl, Hand.Win, Hand.D);
                Thread.Sleep(1500);
                Host.Fixture? c = null;
                try
                {
                    c = new Host.Fixture("Charlie", 300, 300, exe: Host.Fixture.Native);
                    Thread.Sleep(500);
                    var w = Open("on the new desktop");
                    var here = TaskViewHandTests.Need(w, "desktop.1");
                    Assert.AreEqual("Current desktop", here.Properties.ItemStatus.ValueOrDefault, "the new desktop is the current one");
                    Assert.AreEqual("1 window", here.Properties.HelpText.ValueOrDefault, "its one window");
                    MarkedKeys.Tap(MarkedKeys.Escape); Closed("Esc");
                    Hand.Keys(Hand.Ctrl, Hand.Win, Left);
                    Thread.Sleep(1500);
                    w = Open("back on the first");
                    Host.Screenshot("tv-live-desktops");
                    Assert.AreEqual("Current desktop", TaskViewHandTests.Need(w, "desktop.0").Properties.ItemStatus.ValueOrDefault, "back on the first desktop");
                    string first = TaskViewHandTests.Need(w, "desktop.0").Properties.HelpText.ValueOrDefault ?? "", other = TaskViewHandTests.Need(w, "desktop.1").Properties.HelpText.ValueOrDefault ?? "";
                    int tiles = 0; while (TaskViewHandTests.El(w, "tile." + tiles) != null) tiles++;
                    Console.WriteLine($"DESKTOPS: here \"{first}\" ({tiles} tiles), there \"{other}\"");
                    Assert.AreEqual("1 window", other, "the window on the other desktop is counted there");
                    Assert.AreEqual(tiles + " windows", first, "this desktop counts its own");
                    Assert.IsNull(w.FindFirstDescendant(cf => cf.ByName("Charlie").And(cf.ByControlType(ControlType.ListItem))), "the other desktop's window is among this one's");
                    MarkedKeys.Tap(MarkedKeys.Escape); Closed("Esc");
                }
                finally
                {
                    c?.Dispose();
                    if (Shown() != IntPtr.Zero) MarkedKeys.Tap(MarkedKeys.Escape);
                    Hand.Keys(Hand.Ctrl, Hand.Win, 0x27); Thread.Sleep(1200);
                    Hand.Keys(Hand.Ctrl, Hand.Win, Hand.F4); Thread.Sleep(1200);
                }
            });
        }
        finally { MarkedKeys.LetGo(); Host.Kill(p); try { File.Delete(ps); } catch (IOException) { } }
        parts.Judge();
    }
}

static class TaskViewLiveNative
{
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] public static extern IntPtr GetLastActivePopup(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr h);
}
