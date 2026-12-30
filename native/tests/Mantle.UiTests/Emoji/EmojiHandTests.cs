using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Clipboard;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Emoji;

/// <summary>What the emoji panel does under a hand: where it opens, what a click with Shift does, how it moves and how it
/// looks over a colourful window. The way in and the ids are <see cref="EmojiPanelTests"/>'.</summary>
[TestClass]
public class EmojiHandTests
{
    [DllImport("user32.dll")] static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool paint);
    [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr h, IntPtr r, IntPtr rgn, uint flags);

    sealed class Rig : IDisposable
    {
        public readonly BarApp App;
        readonly string _dir;
        public AutomationElement Win = null!;
        public string Log => FrameProbe.Log(_dir);
        public Rig(string profile, string theme = "dark", bool closeAfter = false, bool keys = true)
        {
            _dir = FrameProbe.NewDir(profile);
            var features = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile, "features");
            Directory.CreateDirectory(features);
            File.WriteAllText(Path.Combine(features, "emoji.json"), closeAfter ? "{\"closeAfterInsert\":true}" : "{}");
            App = BarApp.Launch(profile, theme, env: new Dictionary<string, string> { ["MANTLE_TEST_EMOJI_KEYS"] = keys ? "1" : "0" }, extra: ["--bench-out=" + _dir]);
            Host.LogContains(() => Log, "told the emoji feature the panel is ready", "the emoji surface never said it was ready", 15000);
        }
        public IntPtr Shown() => Win32.WindowsOf(App.Proc.Id, "Mantle emoji").FirstOrDefault(FrameProbe.Showing);
        public void Chord() => ClipboardSurfaceTests.Second(App, "--test-chord=Win+.");
        public void Open()
        {
            Chord();
            Is(() => Shown() != IntPtr.Zero, "no emoji panel after Win+.");
            Win = Host.Uia.FromHandle(Shown());
            Is(() => El("emoji.cell.0") != null, "no cells");
            Thread.Sleep(500);
        }
        public void Gone(string why) { Is(() => Shown() == IntPtr.Zero, why); Thread.Sleep(300); }
        public AutomationElement? El(string id) => Win.FindFirstDescendant(cf => cf.ByAutomationId(id));
        public Rectangle Box(string id)
        {
            Is(() => El(id) is { } e && e.BoundingRectangle.Width > 0, "no " + id);
            return El(id)!.BoundingRectangle;
        }
        public bool Chosen(int n) => El("emoji.cell." + n) is { } e && e.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault;
        public int Picks => Regex.Matches(Log, "pick: dry run").Count;
        public void Is(Func<bool> f, string what, int ms = 5000) => Assert.IsTrue(Host.Until(f, ms, 40), what + "\n" + string.Join("\n", Log.Split('\n').TakeLast(12)));
        public void Dispose() => App.Dispose();
    }

    static Point Mid(Rectangle b) => new(b.X + b.Width / 2, b.Y + b.Height / 2);
    static void At(int x, int y) { Files.FilesRun.MoveTo(new Point(x, y)); Thread.Sleep(80); }

    [TestMethod]   // EMO-007, 009, 019, 026
    public void It_opens_at_the_pointer_over_or_under_it_and_a_click_with_Shift_is_the_other_way_round()
    {
        using (var r = new Rig("uitest-emoji-hand-place", keys: false))
        {
            double s = Win32.GetDpiForWindow(r.App.Hwnd) / 96.0;
            var work = FrameProbe.WorkArea();
            At(work.Left + 200, work.Top + 120);
            r.Open();
            var b = r.Box("emoji.panel");
            Assert.AreEqual(work.Left + 200, b.X, 2, "left of the pointer's place");
            Assert.AreEqual(work.Top + 120 + 6 * s, b.Y, 2, "not right under the pointer");
            Assert.AreEqual("Enter types it \u00B7 Shift+Enter types and closes", r.El("emoji.hint")!.Name);
            Host.Screenshot("emoji-hand-under");

            At(Mid(r.Box("emoji.cell.2")).X, Mid(r.Box("emoji.cell.2")).Y);
            Mouse.Click();
            r.Is(() => r.Picks == 1, "a click did not pick");
            Thread.Sleep(500);
            Assert.AreNotEqual(IntPtr.Zero, r.Shown(), "a plain click closed the panel");
            Keyboard.Press(VirtualKeyShort.SHIFT);
            try { Thread.Sleep(80); Mouse.Click(); Thread.Sleep(80); } finally { Keyboard.Release(VirtualKeyShort.SHIFT); }
            r.Is(() => r.Picks == 2, "Shift+click did not pick");
            r.Gone("Shift+click left the panel open");

            At(work.Left + 200, work.Bottom - 40);
            r.Open();
            b = r.Box("emoji.panel");
            Assert.AreEqual(work.Bottom - 40 - 6 * s, b.Bottom, 2, "near the foot of the screen it does not end right over the pointer");
            Host.Screenshot("emoji-hand-over");
            r.Chord();
            r.Gone("Win+. again did not close it");
        }
        using (var r = new Rig("uitest-emoji-hand-close", closeAfter: true, keys: false))
        {
            var work = FrameProbe.WorkArea();
            At(work.Left + 200, work.Top + 120);
            r.Open();
            Assert.AreEqual("Enter types it and closes \u00B7 Shift+Enter keeps it open", r.El("emoji.hint")!.Name, "the line with Close after picking on");
            var c = Mid(r.Box("emoji.cell.2"));
            At(c.X, c.Y);
            Keyboard.Press(VirtualKeyShort.SHIFT);
            try { Thread.Sleep(80); Mouse.Click(); Thread.Sleep(80); } finally { Keyboard.Release(VirtualKeyShort.SHIFT); }
            r.Is(() => r.Picks == 1, "Shift+click did not pick with Close after picking on");
            Thread.Sleep(500);
            Assert.AreNotEqual(IntPtr.Zero, r.Shown(), "with Close after picking on, Shift+click must keep it open");
            Mouse.Click();
            r.Is(() => r.Picks == 2, "a click did not pick with Close after picking on");
            r.Gone("with Close after picking on, a click must close it");
        }
    }

    [TestMethod]   // EMO-015, 019, 035, 045, 046
    public void It_springs_in_the_ring_glides_the_picked_one_swells_and_nothing_moves_with_animations_off()
    {
        using var under = new Host.Fixture("Emoji ground", 40, 40, Host.Fixture.Native);
        MoveWindow(under.Hwnd, 40, 40, 900, 640, true);
        var travel = new Dictionary<bool, double>();
        foreach (bool on in new[] { true, false })
        {
            using var set = new WindowsAnimations(on);
            using var r = new Rig("uitest-emoji-hand-move-" + (on ? "on" : "off"));
            At(160, 130);
            r.Open();                                                      // the first one makes the window
            var b = r.Box("emoji.panel");
            Keyboard.Type(VirtualKeyShort.ESCAPE);
            r.Gone("Esc did not close it");
            string how = on ? "with" : "without";

            // ---- in and out: a strip down the middle of the panel ----
            var strip = new Rectangle(b.X + b.Width / 2 - 40, b.Y - 10, 80, b.Height + 20);
            var f = Frames.Burst(strip, 3500, r.Chord);
            travel[on] = Frames.Travel(f);
            Console.WriteLine($"EMOJI-MOVE animations {how}: in: {f.Count - 2} between, travel {travel[on]:0.00}");
            Assert.IsTrue(Frames.Apart(f[0], f[^1]) > 5, "the panel is not there");
            if (on) Assert.IsTrue(f.Count >= 4, $"it was there at once: {f.Count - 2} pictures between");
            r.Win = Host.Uia.FromHandle(r.Shown());

            // ---- the ring: from the fourth row to the first ----
            r.Is(() => r.Chosen(0), "the first is not chosen");
            var c0 = r.Box("emoji.cell.0");
            var first = Win32.Grab(c0.X, c0.Y - 2, c0.Width, c0.Height);
            var ring = Frames.Edge(first, c0.Width, 8);
            int home = Frames.Line(first, c0.Width, ring);
            Assert.IsTrue(home >= 0, $"no ring in {ring} round the first emoji");
            var rows = new Rectangle(c0.X, c0.Y - 2, c0.Width, c0.Height * 6);
            int Ring() => Frames.Line(Win32.Grab(rows.X, rows.Y, rows.Width, rows.Height), rows.Width, ring);
            List<int> Between(Action a)
            {
                for (int i = 0; i < 3; i++) { Keyboard.Type(VirtualKeyShort.DOWN); Thread.Sleep(120); }
                Thread.Sleep(500);
                int low = Ring();
                Assert.IsTrue(low > home + 60, $"three times Down left the ring at {low}, it began at {home}");
                var seen = Frames.Burst(rows, 1500, a).Select(p => Frames.Line(p, rows.Width, ring)).Where(y => y >= 0).ToList();
                Console.WriteLine($"EMOJI-RING animations {how}: from {low} to {home}: {string.Join(" ", seen)}");
                return seen.Where(y => y > home + 4 && y < low - 4).ToList();
            }
            int glided = Between(() => Keyboard.Type(VirtualKeyShort.HOME)).Count;
            Assert.IsTrue(r.Chosen(0), "Home did not choose the first");
            if (on) Assert.IsTrue(glided > 0, "the ring jumped"); else Assert.AreEqual(0, glided, "the ring glided with animations off");
            Assert.AreEqual(0, Between(() => Keyboard.Type(VirtualKeyShort.KEY_F)).Count, "the ring glided to its place in a new list");

            // ---- the search: the letters, the caret after them ----
            foreach (var k in new[] { VirtualKeyShort.KEY_I, VirtualKeyShort.KEY_R, VirtualKeyShort.KEY_E }) Keyboard.Type(k);
            r.Is(() => r.El("emoji.q")!.Name.Contains("fire", StringComparison.Ordinal), "the letters are not in the search");
            Thread.Sleep(700);
            var q = r.Box("emoji.q");
            var after = Frames.Burst(new Rectangle(q.Right, q.Y, 5, q.Height), 2600, () => { });
            Console.WriteLine($"EMOJI-CARET animations {how}: {after.Count} pictures");
            if (on) Assert.IsTrue(after.Count is >= 3 and <= 8, $"the caret after the letters does not blink about once a second: {after.Count} changes in 2.6 s");
            else
            {
                Assert.AreEqual(1, after.Count, "the caret blinks with animations off");
                Assert.AreNotEqual(Color.Black.ToArgb(), Frames.Edge(after[0], 5, q.Height).ToArgb(), "no caret after the letters");
            }
            if (on) Host.Screenshot("emoji-hand-search");

            // ---- a new list comes in one after another ----
            var list = r.Box("emoji.list");
            var line = new Rectangle(list.X, r.Box("emoji.cell.0").Y, list.Width, r.Box("emoji.cell.0").Height);
            Keyboard.Type(VirtualKeyShort.DELETE);
            Thread.Sleep(700);
            var come = Frames.Burst(line, 1200, () => Keyboard.Type(VirtualKeyShort.KEY_H));
            Console.WriteLine($"EMOJI-LIST animations {how}: {come.Count - 2} between");
            if (on) Assert.IsTrue(come.Count >= 4, "the results were there at once");

            // ---- the picked one swells ----
            r.Is(() => r.El("emoji.cell.1") != null, "h finds one emoji only");
            var c1 = r.Box("emoji.cell.1");
            At(Mid(c1).X, Mid(c1).Y);
            Thread.Sleep(500);
            int picks = r.Picks;
            var swell = Frames.Burst(new Rectangle(c1.X + 4, c1.Y + 4, c1.Width - 8, c1.Height - 8), 1200, () => Mouse.Click());
            r.Is(() => r.Picks == picks + 1, "the click did not pick");
            Console.WriteLine($"EMOJI-SWELL animations {how}: {swell.Count} pictures, the last is {Frames.Apart(swell[0], swell[^1]):0.0} from the first");
            if (on) Assert.IsTrue(swell.Count >= 3, "the picked emoji did not swell");
            Assert.IsTrue(Frames.Apart(swell[0], swell[^1]) < 3, "the picked emoji did not come back to its size");
        }
        Assert.IsTrue(travel[true] > 1.5 * travel[false], $"with animations off it moved as much as with them: {travel[false]:0.00}, {travel[true]:0.00}");
    }

    [TestMethod]   // EMO-045
    [DataRow("dark")]
    [DataRow("light")]
    public void Over_a_colourful_window_the_corners_are_clear(string theme)
    {
        using var under = new Host.Fixture("Emoji colours", 40, 40, Host.Fixture.Native);
        MoveWindow(under.Hwnd, 40, 40, 900, 640, true);
        Thread.Sleep(400);
        using var r = new Rig("uitest-emoji-hand-look-" + theme, theme);
        At(180, 110);
        Frames.Paint(under.Hwnd, 900, 640);
        Thread.Sleep(200);
        Host.Screenshot("emoji-hand-colours-before-" + theme);
        var bare = Win32.Grab(0, 0, 1000, 700);
        r.Open();
        Host.Screenshot("emoji-hand-colours-" + theme);
        var b = r.Box("emoji.panel");
        var now = Win32.Grab(0, 0, 1000, 700);
        Color Px(byte[] p, int x, int y) { int i = (y * 1000 + x) * 4; return Color.FromArgb(p[i + 2], p[i + 1], p[i]); }
        foreach (var (x, y) in new[] { (b.Left, b.Top), (b.Right - 1, b.Top), (b.Left, b.Bottom - 1), (b.Right - 1, b.Bottom - 1) })
        {
            Color a = Px(bare, x, y), c = Px(now, x, y);
            Console.WriteLine($"EMOJI-CORNER {theme}: {x},{y} was {a} is {c}");
            // the shadow may darken it, the hue stays: what was the strongest colour there still is
            Assert.IsTrue(Math.Abs(a.GetHue() - c.GetHue()) is < 25 or > 335 || a.GetSaturation() < 0.1, $"the corner at {x},{y} was {a} and is {c}: it is not see-through");
        }
    }
}
