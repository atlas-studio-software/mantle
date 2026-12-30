using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Desktop;

/// <summary>How the desktop's widgets and its menu look and move, read off the screen: the rows a person used to look at.</summary>
[TestClass]
public class DesktopHandTests
{
    const string Title = "Mantle desktop", MenuTitle = "Mantle desktop menu";
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);

    sealed class App : IDisposable
    {
        public Process Proc = null!;
        public string Ud = "", Profile = "";
        public string Log { get { try { using var fs = new FileStream(Path.Combine(Ud, "mantle-native.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return new StreamReader(fs, Encoding.UTF8).ReadToEnd(); } catch (IOException) { return ""; } } }
        public IntPtr Layer => Win32.WindowsOf(Proc.Id, Title).FirstOrDefault();
        public IntPtr Menu => Win32.WindowsOf(Proc.Id, MenuTitle).FirstOrDefault();
        public void Dispose() => Host.Kill(Proc);
    }

    static ProcessStartInfo Start(string profile, string ud, string theme, string desk, params string[] extra)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", $"--profile-name={profile}", $"--user-data={ud}", $"--theme={theme}" }.Concat(extra)) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        psi.Environment["MANTLE_TEST_DESKTOP"] = desk;
        psi.Environment["MANTLE_TEST_COVER"] = "1";
        return psi;
    }

    static App Launch(string profile, string theme, string? desk = null)
    {
        Win32.DpiAware();
        Host.Guard();
        var ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile + "-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(ud);
        var app = new App { Proc = Host.Track(Process.Start(Start(profile, ud, theme, desk ?? DesktopSurfaceTests.Fixture))!), Ud = ud, Profile = profile };
        Host.Started(() => app.Log);
        Host.LogContains(() => app.Log, "desktop: shown as an ordinary window", "the layer is up", 15000);
        Host.LogContains(() => app.Log, "topbar: shown (", "the start never finished", 15000);
        Host.LogContains(() => app.Log, "desktop: panes (physical px", "the widgets were measured", 10000);
        return app;
    }

    static void Second(App app, params string[] extra)
    {
        using var p = Process.Start(Start(app.Profile, app.Ud, "light", DesktopSurfaceTests.Fixture, extra))!;
        Assert.IsTrue(p.WaitForExit(15000), "the second start did not exit in 15 s");
        Assert.AreEqual(0, p.ExitCode, "the second start");
    }

    static Rectangle Pane(App app, string key)
    {
        var l = Regex.Matches(app.Log, @"desktop: panes \(physical px on screen\): [^\r\n]*").Last().Value;
        var g = Regex.Match(l, key + @"=(-?\d+),(-?\d+),(\d+),(\d+)");
        Assert.IsTrue(g.Success, $"the log does not say where the {key} is: {l}");
        int N(int i) => int.Parse(g.Groups[i].Value, CultureInfo.InvariantCulture);
        return new Rectangle(N(1), N(2), N(3), N(4));
    }

    /// Is a somewhere over b, as Windows stacks them?
    static bool Above(IntPtr a, IntPtr b)
    {
        for (IntPtr h = GetWindow(b, 3 /* GW_HWNDPREV */); h != IntPtr.Zero; h = GetWindow(h, 3)) if (h == a) return true;
        return false;
    }

    /// Puts a window of the test's own right under the layer and waits until it stays there: a new window is brought to the
    /// front by Windows a moment after it is shown, which can come after the first call here.
    static void PutUnder(IntPtr plate, IntPtr layer, Rectangle at)
    {
        int calls = 0, steady = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (steady < 6 && sw.ElapsedMilliseconds < 8000)
        {
            if (Above(layer, plate) && calls > 0) steady++;
            else { SetWindowPos(plate, layer, at.X, at.Y, at.Width, at.Height, 0x10); calls++; steady = 0; }
            Thread.Sleep(100);
        }
        if (steady < 6)
        {
            Console.WriteLine($"PLATE refused; plate topmost {ZOrder.IsTopmost(plate)}, layer topmost {ZOrder.IsTopmost(layer)}, layer visible {Win32.IsWindowVisible(layer)}, from the top: {Order(plate, layer)}");
            void Try(string what, IntPtr h, IntPtr after)
            {
                bool ok = SetWindowPos(h, after, 0, 0, 0, 0, 0x13);
                int err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                bool now = Above(layer, plate); Thread.Sleep(300);
                Console.WriteLine($"PLATE {what}: returned {ok}, error {err}; under at once {now}, 300 ms later {Above(layer, plate)}; from the top: {Order(plate, layer)}");
            }
            Try("after the layer", plate, layer);
            Try("plate not topmost", plate, -2);
            Try("after the layer again", plate, layer);
            Try("layer to the top", layer, IntPtr.Zero);
            Try("after the layer again", plate, layer);
            Try("plate to the bottom", plate, 1);
            Try("layer topmost", layer, -1);
            Try("layer not topmost", layer, -2);
        }
        Console.WriteLine($"PLATE under the layer after {calls} call(s), {sw.ElapsedMilliseconds} ms");
        Assert.IsTrue(steady >= 6, $"the test's plain window does not stay under the layer ({calls} calls in {sw.ElapsedMilliseconds} ms)");
    }

    /// Windows' order from the top down to the lower of the two: class names, never titles.
    static string Order(IntPtr plate, IntPtr layer)
    {
        var l = new List<string>(); int left = 2, n = 0;
        IntPtr h = GetWindow(layer, 0 /* GW_HWNDFIRST */), front = Win32.GetForegroundWindow();
        for (; h != IntPtr.Zero && left > 0 && n++ < 3000; h = GetWindow(h, 2 /* GW_HWNDNEXT */))
        {
            bool mine = h == plate || h == layer;
            if (mine) left--;
            if (!mine && !Win32.IsWindowVisible(h)) continue;
            l.Add($"{(h == plate ? "THE PLATE " : h == layer ? "THE LAYER " : "")}{Win32.ClassOf(h)}{(ZOrder.IsTopmost(h) ? " (topmost)" : "")}{(h == front ? " (in front)" : "")}");
        }
        return string.Join(", ", l);
    }

    static Color Px(int x, int y) { var b = Win32.Grab(x, y, 1, 1); return Color.FromArgb(b[2], b[1], b[0]); }

    /// What one text on the screen is set in, as Windows' reading aid hears it.
    static string Type(AutomationElement t)
    {
        try
        {
            var r = t.Patterns.Text.Pattern.DocumentRange;
            var a = t.Automation.TextAttributeLibrary;
            return $"{r.GetAttributeValue(a.FontName)} {Convert.ToDouble(r.GetAttributeValue(a.FontSize), CultureInfo.InvariantCulture):0.#} px weight {r.GetAttributeValue(a.FontWeight)}";
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return "?" + e.GetType().Name; }
    }

    /// The letters a text is drawn with (its name may be another spelling).
    static string Drawn(IntPtr h, string name) =>
        Host.Uia.FromHandle(h).FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).First(t => t.Name == name).Patterns.Text.Pattern.DocumentRange.GetText(-1);

    static List<(string Text, string Type, Rectangle At)> Texts(IntPtr h) =>
        Host.Uia.FromHandle(h).FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).Select(t => (t.Name, Type(t), t.BoundingRectangle)).ToList();

    /// How far each picture is from the last one, 0..1 of the first: a fade read off the screen.
    static List<(double Ms, double Left)> Way(FilmStrip s)
    {
        double Far(byte[] a, byte[] b) { double d = 0; for (int i = 0; i < a.Length; i++) d += Math.Abs(a[i] - b[i]); return d; }
        double all = Math.Max(1, Far(s.Frames[0].Px, s.Frames[^1].Px));
        return s.Frames.Select(f => (f.Ms, Far(f.Px, s.Frames[^1].Px) / all)).ToList();
    }
    static string Say(List<(double Ms, double Left)> w) => string.Join(" ", w.Select(p => $"{p.Ms:0}:{p.Left:0.00}"));
    /// From the last picture before anything changed to the first within 2 % of the end.
    static double Took(List<(double Ms, double Left)> w) => w.Count < 2 ? 0 : w.First(p => p.Left <= 0.02).Ms - w[1].Ms;

    [DataTestMethod]
    [DataRow("light")]
    [DataRow("dark")]
    public void The_widgets_and_the_menu_are_drawn_as_the_design_says(string theme)
    {
        using var app = Launch("desk-look-" + theme, theme);
        var parts = new Parts();
        IntPtr h = app.Layer;
        SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, 0x13);
        Thread.Sleep(600);
        FrameProbe.CursorAway();
        Host.Screenshot("desk-look-" + theme);
        double k = Win32.GetDpiForWindow(h) / 96.0;
        var texts = Texts(h);
        foreach (var t in texts) Console.WriteLine($"TEXT {theme} '{t.Text}' {t.Type} at {t.At}");
        var panes = new[] { "clock", "stats", "strip" }.ToDictionary(x => x, x => Pane(app, x));
        // a plain window right under the layer (never over it, so it hides no widget): the ground is one colour round every pane
        using var plate = new Host.Fixture("Plain ground", 300, 300, Host.Fixture.Native);
        var all = panes.Values.Aggregate(Rectangle.Union);
        PutUnder(plate.Hwnd, h, new Rectangle(all.X - 90, all.Y - 130, all.Width + 180, all.Height + 230));
        FrameProbe.CursorAway();
        Thread.Sleep(900);
        Assert.IsTrue(Above(h, plate.Hwnd), "the test's plain window came over the layer again before the picture");
        Host.Screenshot("desk-look-plain-" + theme);
        foreach (var (name, r) in panes)
            parts.Do($"pane-{name}-{theme}", () => {
                var ground = Px(r.Right + (int)(76 * k), r.Y + r.Height / 2);
                var inside = Px(r.X + (int)(9 * k), r.Y + (int)(9 * k));
                Assert.IsTrue(FilmStrip.Off(ground, inside) >= 5, $"the pane {inside} cannot be told from the ground {ground} here");
                // round corners of 16 px: on the slant the pane begins 4.7 px in
                int begins = Enumerable.Range(0, 40).First(i => { var c = Px(r.X + i, r.Y + i); return FilmStrip.Off(c, inside) < FilmStrip.Off(c, ground); });
                // the hairline: one line at the very edge that is neither the ground nor the pane under it
                var edge = Px(r.X + r.Width / 2, r.Y); var under = Px(r.X + r.Width / 2, r.Y + (int)Math.Ceiling(3 * k));
                // the soft shadow on the ground: below the lowest pane (between two panes there is only the gap), and beside every one
                double Dark(int x, int y) { var c = Px(x, y); return (ground.R + ground.G + ground.B - c.R - c.G - c.B) / 3.0; }
                double below = Dark(r.X + r.Width / 2, r.Bottom + (int)(5 * k)), far = Dark(r.X + r.Width / 2, r.Bottom + (int)(14 * k));
                Console.WriteLine($"LOOK {theme} {name}: corner begins {begins} px in, edge {edge} over {under}, shadow {below:0.0} at 5 px and {far:0.0} at 14 px below");
                Console.WriteLine($"PANE {theme} {name} {r}: ground {ground}, corner {string.Join(' ', Enumerable.Range(0, 20).Select(i => FilmStrip.Off(Px(r.X + i, r.Y + i), inside)))}; outside to the left {string.Join(' ', Enumerable.Range(1, 24).Select(i => FilmStrip.Off(Px(r.X - i, r.Y + r.Height / 2), ground)))}; under it {string.Join(' ', Enumerable.Range(0, 30).Select(i => FilmStrip.Off(Px(r.X + r.Width / 2, r.Bottom + i), ground)))}");
                Console.WriteLine($"EDGE {theme} {name}: across the top {string.Join(' ', Enumerable.Range(-3, 9).Select(i => Px(r.X + r.Width / 2, r.Y + i).ToArgb().ToString("X8")[2..]))}");
                Assert.IsTrue(begins >= 3 * k && begins <= 7 * k, $"the corner begins {begins} px in, not about 5: it is not 16 px round");
                Assert.IsTrue(FilmStrip.Off(edge, under) >= 2, $"no thin line round the pane ({edge} on {under})");
                Assert.IsTrue(below >= 6, $"no soft shadow under the pane ({below:0.0} levels darker than the ground)");
                if (name == "strip") Assert.IsTrue(far < below, "the shadow does not get weaker further out");
            });
        SetWindowPos(plate.Hwnd, IntPtr.Zero, FrameProbe.ScreenW - 440, FrameProbe.ScreenH - 340, 300, 200, 0x14);
        parts.Do("headings-" + theme, () => {
            foreach (var word in new[] { "System", "Needs attention" })
            {
                var t = texts.FirstOrDefault(x => string.Equals(x.Text, word, StringComparison.OrdinalIgnoreCase));
                Assert.IsNotNull(t.Text, $"no heading '{word}' on the desktop: {string.Join(" / ", texts.Select(x => x.Text))}");
                StringAssert.Contains(t.Type, theme == "dark" ? " 11 px weight 600" : " 11 px weight 500", $"the heading '{word}'");
                StringAssert.StartsWith(Drawn(h, word), word.ToUpperInvariant(), "capitals");
            }
        });
        parts.Do("menu-" + theme, () => {
            Second(app, "--test-surface=show:deskmenu");
            Assert.IsTrue(Host.Until(() => app.Menu != IntPtr.Zero && Win32.IsWindowVisible(app.Menu), 5000), "the menu is shown");
            Thread.Sleep(700);
            var menu = Host.Uia.FromHandle(app.Menu);
            var row = menu.FindFirstDescendant(cf => cf.ByAutomationId("deskmenu.wallpaper"))!;
            var next = menu.FindFirstDescendant(cf => cf.ByAutomationId("deskmenu.display"))!;
            var last = menu.FindFirstDescendant(cf => cf.ByAutomationId("deskmenu.settings"))!;
            var r = row.BoundingRectangle; var n = next.BoundingRectangle; var z = last.BoundingRectangle;
            FrameProbe.GetWindowRect(app.Menu, out var w);
            Console.WriteLine($"MENU {theme} window {w.Left},{w.Top} {w.Right - w.Left}x{w.Bottom - w.Top}, rows {r} {n} {z}; {string.Join(" | ", Texts(app.Menu).Select(t => $"'{t.Text}' {t.Type}"))}");
            int inset = (int)Math.Round(20 * k), wide = w.Right - w.Left - 2 * inset;
            Assert.IsTrue(wide >= 224 * k - 1 && wide <= 320 * k + 1, $"the panel is {wide / k:0} wide, not 224 to 320");
            Assert.AreEqual(32, r.Height / k, 0.6, "a row's height");
            Assert.AreEqual(w.Left + inset + 5 * k, r.X, 1.5, "5 px between the panel's edge and its rows");
            Assert.AreEqual(w.Top + inset + 5 * k, r.Y, 1.5, "and above the first one");
            Assert.IsTrue(Texts(app.Menu).Any(t => t.Text == "Change wallpaper" && t.Type.Contains(" 13 px")), "a row's words are 13 px");
            Host.Screenshot("desk-look-menu-" + theme);
            // the row under the mouse is filled, and more so while pressed
            int sx = r.Right - (int)(10 * k), sy = n.Y + n.Height / 2;
            var plain = Px(sx, sy);
            FrameProbe.MoveTo(sx, sy);
            Thread.Sleep(400);
            var over = Px(sx, sy - 6);
            Host.Screenshot("desk-look-menu-over-" + theme);
            Console.WriteLine($"MENU {theme} plain {plain} over {over}");
            Assert.IsTrue(FilmStrip.Off(plain, over) >= 3, "the row under the mouse is not marked");
            Second(app, "--test-surface=hide:deskmenu");
            FrameProbe.CursorAway();
        });
        parts.Judge();
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void The_menu_drops_in_and_goes_at_once_and_a_covered_widget_fades(bool moving)
    {
        using var _ = new WindowsAnimations(moving);
        string way = moving ? "moving" : "still";
        using var app = Launch("desk-move-" + way, "light");
        var parts = new Parts();
        GetRect(app.Layer, out var lr);
        double k = Win32.GetDpiForWindow(app.Layer) / 96.0;
        FrameProbe.CursorAway();

        parts.Do("menu-" + way, () => {
            // once, so that everything is warm
            Second(app, "--test-surface=show:deskmenu");
            Assert.IsTrue(Host.Until(() => app.Menu != IntPtr.Zero && Win32.IsWindowVisible(app.Menu), 5000), "the menu is shown");
            Thread.Sleep(600);
            var label = Host.Uia.FromHandle(app.Menu).FindFirstDescendant(cf => cf.ByName("Change wallpaper").And(cf.ByControlType(ControlType.Text)))!.BoundingRectangle;
            FrameProbe.GetWindowRect(app.Menu, out var mw);
            Second(app, "--test-surface=hide:deskmenu");
            Assert.IsTrue(Host.Until(() => app.Menu == IntPtr.Zero, 3000), "the menu closes");
            // a plain window under the menu's place: what is behind the glass does not come into the measure
            using var plate = new Host.Fixture("Plain ground", 300, 300, Host.Fixture.Native);
            SetWindowPos(plate.Hwnd, IntPtr.Zero, mw.Left - 40, mw.Top - 60, mw.Right - mw.Left + 80, mw.Bottom - mw.Top + 100, 0x10);
            Thread.Sleep(900);

            var area = new Rectangle(label.X - 6, label.Y - 14, Math.Min(label.Width + 6, 120), label.Height + 28);
            var open = new FilmStrip(area);
            Second(app, "--test-surface=show:deskmenu");
            Host.Until(() => app.Menu != IntPtr.Zero, 4000);
            open.Done();
            open.Save("desk-menu-opens-" + way, 12);
            var w = Way(open);
            var ink = open.Frames.Select(f => (f.Ms, Y: InkAt(open, f))).ToList();
            Console.WriteLine($"MENU-IN {way}: {Say(w)}; words at {string.Join(' ', ink.Select(i => $"{i.Ms:0}:{i.Y:0.0}"))}; took {Took(w):0} ms");
            Assert.IsTrue(open.Frames.Count >= 2, "nothing was drawn");
            double end = ink[^1].Y, high = ink.Where(i => i.Y > 0).Min(i => i.Y - end);
            if (moving)
            {
                Assert.IsTrue(open.Frames.Count >= 4, $"the menu came in {open.Frames.Count - 1} step(s), not little by little");
                Assert.IsTrue(high <= -0.7, $"the menu does not drop into place (its words were never more than {-high:0.0} px higher)");
                Assert.IsTrue(Took(w) <= 700, $"it took {Took(w):0} ms");
            }
            else Assert.IsTrue(high > -0.7, $"with animations off in Windows the menu still moves ({-high:0.0} px)");

            var shut = new FilmStrip(area);
            Second(app, "--test-surface=hide:deskmenu");
            Host.Until(() => app.Menu == IntPtr.Zero, 4000);
            shut.Done();
            Console.WriteLine($"MENU-OUT {way}: {Say(Way(shut))}");
            Assert.IsTrue(shut.Frames.Count <= 3 && Took(Way(shut)) <= 60, $"closing is not at once: {Say(Way(shut))}");
        });

        parts.Do("cover-" + way, () => {
            var clock = Pane(app, "clock");
            // parked beside the widgets, over none of them
            var park = new Point(clock.Right + 60, lr.Top + 300);
            using var fx = new Host.Fixture("Cover fixture", park.X, park.Y, Host.Fixture.Native);
            Thread.Sleep(900);
            var others = Pane(app, "stats");
            FilmStrip Move(bool over)
            {
                // the widget's left quarter stays in sight beside the window
                var s = new FilmStrip(new Rectangle(clock.X, clock.Y, clock.Width / 4, clock.Height));
                if (over) SetWindowPos(fx.Hwnd, IntPtr.Zero, clock.X + clock.Width / 3, clock.Y + 4, clock.Width / 2, clock.Height - 8, 0x10);
                else SetWindowPos(fx.Hwnd, IntPtr.Zero, park.X, park.Y, 300, 200, 0x10);
                Assert.IsTrue(Host.Until(() => s.Frames.Count > 1, 5000), over ? "the covered widget stays" : "the widget does not come back");
                return s.Done(700, 6000);
            }
            var off = Move(true); var gone = Way(off);
            off.Save("desk-cover-out-" + way, 10);
            Host.Screenshot("desk-cover-gone-" + way);
            var on = Move(false); var back = Way(on);
            on.Save("desk-cover-in-" + way, 10);
            Console.WriteLine($"COVER {way}: out {Say(gone)} took {Took(gone):0} ms; in {Say(back)} took {Took(back):0} ms");
            Assert.AreEqual(clock, Pane(app, "clock"), "the clock's place");
            Assert.AreEqual(others, Pane(app, "stats"), "the widget under it did not move");
            CollectionAssert.AreEqual(off.Frames[0].Px, on.Frames[^1].Px, "the widget is not the picture it was before");
            if (moving)
            {
                Assert.IsTrue(gone.Count >= 4 && Took(gone) is > 120 and < 480, $"out: {gone.Count} pictures in {Took(gone):0} ms (260 meant)");
                Assert.IsTrue(back.Count >= 5 && Took(back) is > 200 and < 850, $"in: {back.Count} pictures in {Took(back):0} ms (560 meant)");
                Assert.IsTrue(Down(gone) && Down(back), "a fade went back on its way");
            }
            else Assert.IsTrue(gone.Count <= 3 && back.Count <= 3, $"with animations off in Windows the widget still fades: {gone.Count} and {back.Count} pictures");
        });
        parts.Judge();
    }

    static bool Down(List<(double Ms, double Left)> w) { for (int i = 1; i < w.Count; i++) if (w[i].Left > w[i - 1].Left + 0.03) return false; return true; }

    /// Where the words stand: the middle of their ink, from the top of the strip; 0 with no ink yet.
    static double InkAt(FilmStrip s, FilmStrip.Frame f)
    {
        double sum = 0, at = 0;
        for (int y = 0; y < s.Area.Height; y++)
        {
            var bare = s.At(f, s.Area.X, s.Area.Y + y);
            double row = 0;
            for (int x = 6; x < s.Area.Width; x++) row += Math.Max(0, FilmStrip.Off(s.At(f, s.Area.X + x, s.Area.Y + y), bare) - 10);
            sum += row; at += row * y;
        }
        return sum < 200 ? 0 : at / sum;
    }

    static void GetRect(IntPtr h, out Win32.RECT r) => FrameProbe.GetWindowRect(h, out r);

    /// The clock with its seconds on, really ticking: the digits change, the line stays where it is.
    [TestMethod]
    public void The_ticking_clock_does_not_move_sideways()
    {
        using var app = Launch("desk-tick", "light", "{\"stats\":{\"cpu\":7,\"memUsed\":20830591385,\"memTotal\":34359738368},\"strip\":[]}");
        IntPtr h = app.Layer;
        SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, 0x13);
        FrameProbe.CursorAway();
        var el = Host.Until(() => Host.Uia.FromHandle(h).FindFirstDescendant(cf => cf.ByAutomationId("desktop.clock")), 5000);
        Assert.IsNotNull(el, "no clock on the desktop");
        var clock = Pane(app, "clock");
        Host.Screenshot("desk-clock");
        Console.WriteLine($"CLOCK pane {clock}, text '{el!.Name}' {Type(el)} at {el.BoundingRectangle}; words: {string.Join(" | ", Texts(h).Select(t => $"'{t.Text}' {t.Type} {t.At}"))}");
        // the column where the line's ink starts and where it ends, on every tick
        var box = el.BoundingRectangle;
        var strip = new FilmStrip(new Rectangle(clock.X + 4, box.Y, clock.Width - 8, box.Height));
        strip.Done(13000, 12500);
        strip.Save("desk-clock-ticks", 12);
        var ends = strip.Frames.Select(f => Ends(strip, f)).ToList();
        Console.WriteLine($"CLOCK ink {string.Join(' ', ends.Select(e => $"{e.Left}..{e.Right}"))} in {strip.Frames.Count} pictures; now '{el.Name}'");
        Assert.IsTrue(strip.Frames.Count >= 10, $"the clock showed {strip.Frames.Count} pictures in 12 s: its seconds are not on");
        Assert.IsTrue(ends.Max(e => e.Left) - ends.Min(e => e.Left) <= 2, "the start of the line moved with the digits");
        Assert.IsTrue(ends.Max(e => e.Right) - ends.Min(e => e.Right) <= 2, "the end of the line moved with the digits");
    }

    static (int Left, int Right) Ends(FilmStrip s, FilmStrip.Frame f)
    {
        int l = -1, r = -1;
        for (int x = s.Area.Left; x < s.Area.Right; x++)
        {
            int hit = 0;
            for (int y = s.Area.Top + 2; y < s.Area.Bottom - 2; y++) if (FilmStrip.Off(s.At(f, x, y), s.At(f, s.Area.Left, y)) > 60) hit++;
            if (hit < 2) continue;
            if (l < 0) l = x;
            r = x;
        }
        return (l, r);
    }
}
